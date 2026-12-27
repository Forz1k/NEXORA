using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Connect;

// A form result is only a typed selection for the EXISTING identity routes.
// Validation here is lexical, not certificate enrollment, adapter discovery or
// permission to bind. No file or store access takes place while editing.
internal sealed class OwnerSetupSelection
{
    internal enum Mode { None, Local, PrivateLan }
    internal enum Error { None, ModeRequired, AddressRequired, PublicCaPath, LeafPin, CaPin }
    internal Mode SelectedMode {get;}
    internal string Address {get;}
    internal string PublicCaPath {get;}
    internal string LeafPin {get;}
    internal string CaPin {get;}
    private OwnerSetupSelection(Mode mode,string address,string path,string leaf,string ca)
    { SelectedMode=mode;Address=address;PublicCaPath=path;LeafPin=leaf;CaPin=ca; }
    internal string[] ExistingArguments()=>SelectedMode==Mode.Local
        ? ["--tls-current-user-cert",PublicCaPath,LeafPin,CaPin]
        : ["--tls-private-lan",Address,PublicCaPath,LeafPin,CaPin];

    internal static OwnerSetupSelection? Validate(Mode mode,string address,string path,string leaf,string ca,out Error error)
    {
        error=Error.None;
        if(mode is not (Mode.Local or Mode.PrivateLan))error=Error.ModeRequired;
        else if(mode==Mode.Local?address.Length!=0:PrivateLanPolicy.ParsePrivate(address)==null)error=Error.AddressRequired;
        else if(!IsCanonicalPemPath(path))error=Error.PublicCaPath;
        else if(!ValidPin(leaf))error=Error.LeafPin;
        else if(!ValidPin(ca))error=Error.CaPin;
        return error!=Error.None?null:new(mode,address,path,leaf,ca);
    }
    private static bool ValidPin(string pin)=>pin.Length==64&&pin.All(char.IsAsciiHexDigit);
    internal static bool IsCanonicalPemPath(string p)
    {
        if(p.Length is <8 or >240 || !char.IsAsciiLetter(p[0])||p[1]!=':'||p[2]!='\\'||
            !p.EndsWith(".pem",StringComparison.OrdinalIgnoreCase))return false;
        foreach(string name in p[3..].Split('\\'))
        {
            if(name.Length==0||name is "." or ".."||name.EndsWith('.')||name.EndsWith(' ')||
                name.Any(c=>char.IsControl(c)||c is ':' or '/' or '"' or '<' or '>' or '|' or '?' or '*'))
                return false;
            string stem=name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if(stem is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$" ||
                stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
                ("123456789¹²³".Contains(stem[3])))return false;
        }
        return true;
    }
}

// Read ONLY the explicitly submitted public PEM. Start on a canonical fixed
// local NTFS volume, open single components relative to held directory handles
// without following reparse objects, deny sharing that allows replacing them,
// and read the exact final single-link file from its read-sharing-only handle (no write/delete sharing).
// This is not a picker that enumerates locations or a privileged file reader.
[SupportedOSPlatform("windows")]
internal static class OwnerSetupPublicCa
{
    internal static byte[] Read(string path)
    {
        if(!OwnerSetupSelection.IsCanonicalPemPath(path)||RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new InvalidDataException("Unsafe public CA path.");
        string root=path[..3];
        if(GetDriveTypeW(root)!=3)throw new InvalidDataException("Fixed local volume required.");
        var pins=new List<(SafeFileHandle Handle,string Path,FileInfo Identity)>();
        SafeFileHandle? file=null;
        try
        {
            var drive=CreateFileW(@"\\?\"+root,0x001000a0u,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
            try
            {
                var info=Inspect(drive,root,true,null);
                var fs=new StringBuilder(32);
                if(!GetVolumeInformationByHandleW(drive,null,0,out uint serial,out _,out _,fs,(uint)fs.Capacity)||
                    serial!=info.Volume||!fs.ToString().Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Fixed NTFS public CA required.");
                pins.Add((drive,root,info));drive=null!;
            }
            finally{drive?.Dispose();}
            uint volume=pins[0].Identity.Volume;
            string current=root;
            string[] parts=path[3..].Split('\\');
            for(int i=0;i<parts.Length;i++)
            {
                bool final=i==parts.Length-1;
                // Relative open is anchored to the still-open parent, never a
                // potentially substituted parent pathname or user-supplied share.
                var parent=pins[^1];
                _=Inspect(parent.Handle,parent.Path,true,volume);
                current=Path.Combine(current,parts[i]);
                var h=OpenChild(parent.Handle,parts[i],final);
                try
                {
                    var info=Inspect(h,current,!final,volume);
                    if(final)
                    {
                        if(info.Links!=1||info.SizeHigh!=0||info.SizeLow is <1 or >16384)
                            throw new InvalidDataException("Bounded, single-link public CA required.");
                        file=h;h=null!;
                        byte[] bytes=new byte[info.SizeLow];bool exact=false;
                        try
                        {
                            int n=0;
                            while(n<bytes.Length)
                            {
                                int read=RandomAccess.Read(file,bytes.AsSpan(n),n);
                                if(read<=0)throw new IOException("Incomplete CA read.");
                                n+=read;
                            }
                            var after=Inspect(file,current,false,volume);
                            if(after.IdHigh!=info.IdHigh||after.IdLow!=info.IdLow||after.Links!=1||
                                after.Attributes!=info.Attributes||after.WriteHigh!=info.WriteHigh||after.WriteLow!=info.WriteLow||
                                after.SizeHigh!=info.SizeHigh||after.SizeLow!=info.SizeLow||RandomAccess.GetLength(file)!=bytes.Length)
                                throw new IOException("Public CA changed.");
                            foreach(var (pin,name,expected) in pins)
                            {
                                var observed=Inspect(pin,name,true,volume);
                                if(observed.IdHigh!=expected.IdHigh||observed.IdLow!=expected.IdLow)
                                    throw new IOException("Public CA parent changed.");
                            }
                            exact=true;return bytes;
                        }
                        finally{if(!exact)CryptographicOperations.ZeroMemory(bytes);}
                    }
                    pins.Add((h,current,info));h=null!;
                }
                finally{h?.Dispose();}
            }
            throw new InvalidDataException("Missing public CA basename.");
        }
        finally
        {
            file?.Dispose();
            for(int i=pins.Count-1;i>=0;i--)pins[i].Handle.Dispose();
        }
    }

    private static FileInfo Inspect(SafeFileHandle h,string path,bool directory,uint? volume)
    {
        string expected=@"\\?\"+path;
        StringBuilder actual=new(expected.Length+1);
        if(h.IsInvalid||GetFinalPathNameByHandleW(h,actual,(uint)actual.Capacity,0)!=expected.Length||
            !string.Equals(expected,actual.ToString(),StringComparison.OrdinalIgnoreCase)||
            !GetFileInformationByHandle(h,out var info)||volume.HasValue&&volume!=info.Volume||
            (info.Attributes&(0x10|0x400|0x1000|0x40000|0x400000))!=(directory?0x10u:0u))
            throw new InvalidDataException("Public CA object is non-local, reparse, offline or incorrect type.");
        return info;
    }
    private static SafeFileHandle OpenChild(SafeFileHandle parent,string component,bool final)
    {
        IntPtr chars=Marshal.StringToHGlobalUni(component),name=IntPtr.Zero;
        try
        {
            var u=new UnicodeString {Length=checked((ushort)(component.Length*2)),
                MaximumLength=checked((ushort)(component.Length*2+2)),Buffer=chars};
            name=Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());Marshal.StructureToPtr(u,name,false);
            var oa=new ObjectAttributes{Length=(uint)Marshal.SizeOf<ObjectAttributes>(),RootDirectory=parent.DangerousGetHandle(),ObjectName=name,Attributes=0x40};
            int status=NtCreateFile(out var raw,final?0x80100000u:0x001000a0u,ref oa,out var io,
                IntPtr.Zero,0,final?1u:3u,1,0x00200020u|(final?0x40u:1u),IntPtr.Zero,0);
            var h=new SafeFileHandle(raw,true);
            if(status!=0||h.IsInvalid||io.Information!=1)
            {h.Dispose();throw new IOException("Selected public CA object unavailable.");}
            return h;
        }
        finally{if(name!=IntPtr.Zero)Marshal.FreeHGlobal(name);Marshal.FreeHGlobal(chars);GC.KeepAlive(parent);}
    }

    [StructLayout(LayoutKind.Sequential)] private struct UnicodeString{internal ushort Length,MaximumLength;internal IntPtr Buffer;}
    [StructLayout(LayoutKind.Sequential)] private struct ObjectAttributes
    {internal uint Length;internal IntPtr RootDirectory,ObjectName;internal uint Attributes;internal IntPtr SecurityDescriptor,SecurityQualityOfService;}
    [StructLayout(LayoutKind.Sequential)] private struct IoStatusBlock{internal IntPtr Status;internal nuint Information;}
    [StructLayout(LayoutKind.Sequential)] private struct FileInfo
    {internal uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IdHigh,IdLow;}
    [DllImport("ntdll.dll")] private static extern int NtCreateFile(out IntPtr handle,uint access,ref ObjectAttributes attributes,out IoStatusBlock status,IntPtr allocation,uint fileAttributes,uint share,uint disposition,uint options,IntPtr ea,uint eaLength);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] private static extern uint GetDriveTypeW(string root);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandle(SafeFileHandle h,out FileInfo info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder path,uint size,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle h,StringBuilder? name,uint nameSize,out uint serial,out uint max,out uint flags,StringBuilder filesystem,uint filesystemSize);
}
