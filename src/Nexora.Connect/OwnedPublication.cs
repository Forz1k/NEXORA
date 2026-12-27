using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Connect;

/// <summary>Disposable hosted synthetic receipt only. No caller-supplied filename,
/// arbitrary filesystem path from a client, or publication of arbitrary bytes.
/// The startup owner selects an empty fixture directory, its exact identity is
/// captured, then re-opened and pinned only for one explicit final publication.</summary>
internal sealed class OwnedPublication
{
    internal enum Result { Denied, Published, Failed, CleanupUnconfirmed, PublicationUnconfirmed }
    internal enum Phase { NotReached, Authorization, Pin, Empty, Create, InitialIdentity, Write,
        StageVerify, PinRecheck, Namespace, FinalAuthorization, Rename, PostRename, Complete }
    internal readonly record struct Diagnostic(Phase Phase, int? NtStatus, int? IoStatus,
        uint? Win32Code, int? CleanupWin32Code)
    {
        internal string Line => $"TRANSFER_PUBLICATION_DIAGNOSTIC phase={Phase} ntstatus={NtStatus?.ToString("X8")??"-"} " +
            $"iostatus={IoStatus?.ToString("X8")??"-"} win32={Win32Code?.ToString()??"-"} cleanup={CleanupWin32Code?.ToString()??"-"}";
    }
    internal Diagnostic LastDiagnostic {get;private set;}
    internal void ResetDiagnostic()=>LastDiagnostic=default;
    private void At(Phase phase)=>LastDiagnostic=LastDiagnostic with {Phase=phase};
    private readonly string path;
    private readonly Identity approved;
    private readonly TimeProvider clock;
    private readonly long since;
    private bool used;
    private OwnedPublication(string path,Identity approved,TimeProvider clock)
    {this.path=path;this.approved=approved;this.clock=clock;since=clock.GetTimestamp();}
    internal bool Available => !used && clock.GetElapsedTime(since)<TimeSpan.FromMinutes(5);

    // InvalidDataException derives SystemException, not IOException. The
    // path/handle trust checks deliberately throw it; classify these expected
    // validation failures without swallowing unrelated programming bugs.
    internal static bool IsExpectedBoundaryFailure(Exception ex) =>
        ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or System.Security.SecurityException;

    internal static OwnedPublication Enroll(string selected, string allowedRunnerRoot,TimeProvider clock)
    {
        if(!OperatingSystem.IsWindows()||RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new InvalidOperationException("The synthetic publication fixture requires Windows x64.");
        string root=Canonical(allowedRunnerRoot);
        string chosen=Canonical(selected);
        string? fixture=Path.GetDirectoryName(chosen);
        // No arbitrary owner/remote destination even in this laboratory mode.
        // Only a freshly provisioned dedicated runner-temp fixture.
        if(fixture==null||Path.GetFileName(chosen)!="receipt"||
            !Path.GetFileName(fixture).StartsWith("nexora-connect-receipt-",StringComparison.Ordinal)||
            !string.Equals(Path.GetDirectoryName(fixture),root,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Not a dedicated publication fixture.");
        using var pin=Pins.Open(chosen);
        RequireEmpty(chosen);
        return new(chosen,pin.Identity,clock);
    }

    internal Result Publish(ReadOnlySpan<byte> exact,Func<bool> valid)
    {
        ResetDiagnostic();At(Phase.Authorization);
        if(!Available||!valid()||!SyntheticTransferLab.IsExactFixture(exact))return Result.Denied;
        used=true; // one authorized attempt; neither failed nor lost receipt can retry
        SafeFileHandle? staged=null;
        bool renamed=false;
        Result result=Result.Failed;
        try
        {
            At(Phase.Pin);
            using var pins=Pins.Open(path);
            if(pins.Identity!=approved)return Result.Denied;
            At(Phase.Empty);RequireEmpty(path);
            if(!valid())return Result.Denied;
            string leaf=".nexora-stage-"+Convert.ToHexString(RandomNumberGenerator.GetBytes(16))+".tmp";
            string stagingPath=Path.Combine(path,leaf);
            At(Phase.Create);staged=CreateRelative(pins.Root,leaf);
            // FILE_CREATE cannot open or overwrite a preexisting object. Check
            // identity, volume, type, link count, path and empty unnamed stream
            // using the very same exclusive handle before any data is written.
            At(Phase.InitialIdentity);
            Identity stage=Inspect(staged,stagingPath,approved.Volume,0);
            At(Phase.Write);RandomAccess.Write(staged,exact,0);
            RandomAccess.FlushToDisk(staged);
            At(Phase.StageVerify);
            if(Inspect(staged,stagingPath,approved.Volume,exact.Length)!=stage||!ReadExact(staged,exact))
                throw new IOException("Staged data not verified.");
            At(Phase.PinRecheck);pins.Recheck();
            // The initially empty selected directory must still contain only
            // this stage. Final rename itself atomically refuses a collision.
            At(Phase.Namespace);
            if(!Directory.EnumerateFileSystemEntries(path).SequenceEqual([stagingPath],StringComparer.OrdinalIgnoreCase))
                throw new IOException("Publication fixture changed.");
            At(Phase.FinalAuthorization);
            if(!valid()||!pins.StillExact())throw new IOException("Publication authorization changed.");
            At(Phase.Rename);
            var (status,ioStatus)=RenameSameDirectory(staged);
            // The stage handle is synchronous. Any unusual nonnegative
            // status is uncertain, not a license to retry or delete a
            // potentially renamed file. Never delete after success.
            renamed=status>=0;
            LastDiagnostic=LastDiagnostic with {NtStatus=status,IoStatus=ioStatus,
                Win32Code=RtlNtStatusToDosError(status!=0?status:ioStatus)};
            if(status<0)throw new IOException("Atomic create-new publication refused.");
            if(status!=0||ioStatus!=0)return Result.PublicationUnconfirmed;
            At(Phase.PostRename);pins.Recheck();
            if(Inspect(staged,Path.Combine(path,SyntheticTransferLab.Name),approved.Volume,exact.Length)!=stage||
                !ReadExact(staged,exact))
                return Result.PublicationUnconfirmed;
            At(Phase.Complete);
            return Result.Published;
        }
        catch(Exception ex) when(IsExpectedBoundaryFailure(ex))
        {result=renamed?Result.PublicationUnconfirmed:Result.Failed;}
        finally
        {
            if(staged is not null)
            {
                if(!renamed && !staged.IsInvalid)
                {
                    // Delete only the handle that this operation created with
                    // FILE_CREATE. No File.Delete, pathname re-open, wildcard,
                    // existing-object cleanup, or later opportunistic sweep.
                    int mark=1;
                    if(!SetDisposition(staged,4,ref mark,4))
                    {
                        LastDiagnostic=LastDiagnostic with {CleanupWin32Code=Marshal.GetLastPInvokeError()};
                        result=Result.CleanupUnconfirmed;
                    }
                }
                staged.Dispose();
            }
        }
        return result;
    }

    private static bool ReadExact(SafeFileHandle h,ReadOnlySpan<byte> expected)
    {
        byte[] read=new byte[expected.Length];
        try
        {
            int offset=0;
            while(offset<read.Length)
            {
                int n=RandomAccess.Read(h,read.AsSpan(offset),offset);
                if(n<=0)return false;offset+=n;
            }
            return CryptographicOperations.FixedTimeEquals(read,expected);
        }
        finally{CryptographicOperations.ZeroMemory(read);}
    }
    private static void RequireEmpty(string dir)
    {
        if(Directory.EnumerateFileSystemEntries(dir).Any())
            throw new IOException("The publication fixture is not empty.");
    }

    private static string Canonical(string input)
    {
        if(input.Length<4||input.Length>1000||!char.IsAsciiLetter(input[0])||input[1]!=':'||input[2]!='\\'||
            input.AsSpan(3).IndexOfAny(':','/')>=0||input.EndsWith('\\'))
            throw new InvalidDataException("A canonical absolute local DOS path is required.");
        foreach(string name in input[3..].Split('\\'))
            if(name.Length==0||name is "." or ".."||name.EndsWith('.')||name.EndsWith(' ')||
                name.Any(c=>c<32||c is '"' or '<' or '>' or '|' or '?' or '*'))
                throw new InvalidDataException("Unsafe path component.");
        string full=Path.GetFullPath(input);
        if(!string.Equals(full,input,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Path not canonical.");
        return full;
    }
    private static string NativePath(string p)=>@"\\?\"+p;
    private record struct Identity(uint Volume, ulong File);
    private static Identity Id(Info info)=>new(info.Volume,((ulong)info.IdHigh<<32)|info.IdLow);
    private static bool Matches(SafeFileHandle h,string path)
    {
        string expected=NativePath(path);
        StringBuilder name=new(expected.Length+1);
        uint n=GetFinalPathNameByHandleW(h,name,(uint)name.Capacity,0);
        return n==expected.Length&&string.Equals(name.ToString(),expected,StringComparison.OrdinalIgnoreCase);
    }
    private static Info InspectDirectory(SafeFileHandle h,string path)
    {
        if(h.IsInvalid||!Matches(h,path)||!GetFileInformationByHandle(h,out var item)||
            (item.Attributes&(0x10|0x400|0x1000))!=0x10)
            throw new InvalidDataException("Publication directory unsafe or changed.");
        return item;
    }
    private static Identity Inspect(SafeFileHandle h,string name,uint volume,long size)
    {
        if(!Matches(h,name)||!GetFileInformationByHandle(h,out var info)||info.Volume!=volume||
            info.Links!=1||(info.Attributes&~(0x20u|0x80u))!=0||
            (((ulong)info.SizeHigh<<32)|info.SizeLow)!=(ulong)size)
            throw new InvalidDataException("Publication file identity or length differs.");
        // Reject named streams. We created a new file, but independently
        // confirm the stream enumeration on the exclusive source handle.
        var data=new byte[256];
        if(!GetFileInformationByHandleEx(h,7,data,(uint)data.Length)||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data)!=0||
            System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(8))!=size)
            throw new InvalidDataException("Publication stream not the unnamed stream.");
        uint nameLength=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        if(!(size==0&&nameLength==0||nameLength==14&&data.AsSpan(24,14).SequenceEqual(":\0:\0$\0D\0A\0T\0A\0"u8)))
            throw new InvalidDataException("Publication stream name not acceptable.");
        return Id(info);
    }

    private sealed class Pins : IDisposable
    {
        private readonly List<(SafeFileHandle Handle,string Name,Identity Id)> chain=[];
        internal SafeFileHandle Root=>chain[^1].Handle;
        internal Identity Identity=>chain[^1].Id;
        internal static Pins Open(string root)
        {
            var scope=new Pins();
            try
            {
                string drive=Path.GetPathRoot(root)??"";
                if(drive.Length!=3||new DriveInfo(drive).DriveType!=DriveType.Fixed)
                    throw new InvalidDataException("Publication requires a local fixed drive.");
                var names=new Stack<string>();
                for(string? p=root;p!=null&&p!=drive;p=Path.GetDirectoryName(p))names.Push(p);
                while(names.TryPop(out string? name))
                {
                    bool final=names.Count==0;
                    // Ancestors cannot be renamed while pinned (no delete
                    // sharing). The exact destination also denies write
                    // sharing and permits relative file creation. No ACL
                    // change, no broad directory write handles.
                    uint access=final?0x001000a3u:0x80u;
                    var h=CreateFileW(NativePath(name),access,final?1u:3u,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
                    try
                    {
                        var info=InspectDirectory(h,name);
                        scope.chain.Add((h,name,Id(info)));h=null!;
                    }
                    finally{h?.Dispose();}
                }
                var fs=new StringBuilder(32);
                if(scope.chain.Count==0||!GetVolumeInformationByHandleW(scope.Root,null,0,out uint serial,out _,out _,fs,(uint)fs.Capacity)||
                    !fs.ToString().Equals("NTFS",StringComparison.OrdinalIgnoreCase)||serial!=scope.Identity.Volume||
                    scope.chain.Any(x=>x.Id.Volume!=scope.Identity.Volume))
                    throw new InvalidDataException("Publication requires the verified fixed NTFS volume.");
                scope.Recheck();return scope;
            }
            catch{scope.Dispose();throw;}
        }
        internal void Recheck()
        {
            foreach(var p in chain)
                if(Id(InspectDirectory(p.Handle,p.Name))!=p.Id)
                    throw new IOException("Pinned directory identity changed.");
        }
        internal bool StillExact()
        {
            try{Recheck();return true;}catch(Exception ex) when(IsExpectedBoundaryFailure(ex)){return false;}
        }
        public void Dispose()
        {
            for(int i=chain.Count-1;i>=0;i--)chain[i].Handle.Dispose();
            chain.Clear();
        }
    }

    private static SafeFileHandle CreateRelative(SafeFileHandle directory,string leaf)
    {
        // This is a fixed single basename relative to our pinned directory,
        // never a path that needs following. FILE_CREATE fails if a leaf
        // already exists, including hard link/reparse aliases.
        IntPtr characters=Marshal.StringToHGlobalUni(leaf), name=IntPtr.Zero;
        try
        {
            var unicode=new UnicodeString{Length=checked((ushort)(leaf.Length*2)),MaximumLength=checked((ushort)(leaf.Length*2+2)),Buffer=characters};
            name=Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());Marshal.StructureToPtr(unicode,name,false);
            var oa=new ObjectAttributes{Length=(uint)Marshal.SizeOf<ObjectAttributes>(),RootDirectory=directory.DangerousGetHandle(),ObjectName=name,Attributes=0x40};
            int status=NtCreateFile(out IntPtr raw,0xc0110000u,ref oa,out var io,IntPtr.Zero,0x80,0,2,0x00200060u,IntPtr.Zero,0);
            var handle=new SafeFileHandle(raw,true);
            if(status<0||handle.IsInvalid||io.Information!=2)
            {handle.Dispose();throw new IOException("Create-new relative file refused.");}
            return handle;
        }
        finally{if(name!=IntPtr.Zero)Marshal.FreeHGlobal(name);Marshal.FreeHGlobal(characters);GC.KeepAlive(directory);}
    }
    private static (int Status,int IoStatus) RenameSameDirectory(SafeFileHandle file)
    {
        // Native FILE_RENAME_INFORMATION on Windows x64, FileRenameInformation
        // class 10. Microsoft documents a bare filename with RootDirectory=NULL
        // as a rename in the source HANDLE's existing parent (not process CWD).
        // Both that parent and its ancestors are still pinned by Publish.
        // Using a target directory handle there would cause a second target
        // open with write access, conflicting with our read-sharing-only pin.
        byte[] bytes=Encoding.Unicode.GetBytes(SyntheticTransferLab.Name);
        IntPtr data=Marshal.AllocHGlobal(24+bytes.Length);
        try
        {
            Marshal.Copy(new byte[24+bytes.Length],0,data,24+bytes.Length);
            // ReplaceIfExists=FALSE and RootDirectory=NULL remain zero.
            // Fixed single basename only; no absolute or relative path fallback.
            Marshal.WriteInt32(data,16,bytes.Length);
            Marshal.Copy(bytes,0,data+20,bytes.Length);
            int status=NtSetInformationFile(file,out var io,data,(uint)(24+bytes.Length),10);
            return (status,unchecked((int)io.Status.ToInt64()));
        }
        finally{Marshal.FreeHGlobal(data);}
    }

    [StructLayout(LayoutKind.Sequential)] private struct UnicodeString{internal ushort Length,MaximumLength;internal IntPtr Buffer;}
    [StructLayout(LayoutKind.Sequential)] private struct ObjectAttributes
    {internal uint Length;internal IntPtr RootDirectory,ObjectName;internal uint Attributes;internal IntPtr SecurityDescriptor,SecurityQualityOfService;}
    [StructLayout(LayoutKind.Sequential)] private struct IoStatusBlock{internal IntPtr Status;internal nuint Information;}
    [StructLayout(LayoutKind.Sequential)] private struct Info
    {internal uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IdHigh,IdLow;}
    [DllImport("ntdll.dll")] private static extern int NtSetInformationFile(SafeFileHandle file,out IoStatusBlock status,IntPtr data,uint size,int informationClass);
    [DllImport("ntdll.dll")] private static extern uint RtlNtStatusToDosError(int status);
    [DllImport("ntdll.dll")] private static extern int NtCreateFile(out IntPtr handle,uint access,ref ObjectAttributes attributes,out IoStatusBlock status,IntPtr allocation,uint fileAttributes,uint share,uint disposition,uint options,IntPtr ea,uint eaLength);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle h,out Info info);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int cls,[Out] byte[] data,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder path,uint size,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle h,StringBuilder? name,uint nameSize,out uint serial,out uint max,out uint flags,StringBuilder filesystem,uint filesystemSize);
    [DllImport("kernel32.dll",EntryPoint="SetFileInformationByHandle",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDisposition(SafeFileHandle h,int cls,ref int data,uint size);
}
