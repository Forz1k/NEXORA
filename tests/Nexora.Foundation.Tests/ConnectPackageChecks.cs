using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Nexora.Core;

internal static class ConnectPackageChecks
{
    internal static readonly (string Name,Action<string> Run)[] All =
    [
        ("Connect accepts only exact authenticated fixed normal package manifest", Manifest),
        ("Connect rejects missing, tampered, extra, linked and stale package bytes before launch", Pin)
    ];
    private static void Check(bool ok,string step) { if(!ok)throw new InvalidOperationException(step); }
    private static bool Rejected(Action action)
    {
        try{action();return false;}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException){return true;}
    }
    private static readonly string[] Required = ["Nexora.Connect.exe","Nexora.Connect.dll","Nexora.Connect.runtimeconfig.json",
        "Nexora.Connect.deps.json","hostfxr.dll","hostpolicy.dll","coreclr.dll","QR_LICENSE.txt"];
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static byte[] Bytes(params (string Name,byte[] Data)[] rows)=>Encoding.ASCII.GetBytes("NEXORA-APP-LOCAL-V1\n"+
        string.Concat(rows.OrderBy(r=>r.Name,StringComparer.Ordinal).Select(r=>Hash(r.Data)+"  "+r.Name+"\n")));
    private static void Manifest(string unused)
    {
        var items=Required.Select((n,i)=>("connect/"+n,new byte[]{(byte)i,42})).ToArray();
        byte[] manifest=Bytes(items);
        var selected=ConnectPackagePin.ReadConnectManifest(manifest,Hash(manifest));
        Check(selected.Count==Required.Length&&selected.ContainsKey("connect/Nexora.Connect.exe"),"exact fixed manifest");
        Check(Rejected(()=>ConnectPackagePin.ReadConnectManifest(manifest,new string('0',64))),"wrong manifest anchor");
        foreach(var name in new[]{"connect/../bad.dll","connect/a:b.dll","connect/CON.dll","CONNECT/x.dll","connect/hostfxr.DLL",
            "connect/.hidden","connect/bad.","connect/a/b/c/d/e.dll"})
        {
            byte[] bad=Bytes([..items,(name,new byte[]{1})]);
            Check(Rejected(()=>ConnectPackagePin.ReadConnectManifest(bad,Hash(bad))),"unsafe or duplicate entry");
        }
        byte[] missing=Bytes(items.Skip(1).ToArray());
        Check(Rejected(()=>ConnectPackagePin.ReadConnectManifest(missing,Hash(missing))),"missing exact executable");
        var text=Encoding.ASCII.GetString(manifest);
        byte[] changed=Encoding.ASCII.GetBytes(text.Replace("\n","\r\n"));
        Check(Rejected(()=>ConnectPackagePin.ReadConnectManifest(changed,Hash(changed))),"noncanonical manifest CRLF");
        byte[] duplicate=Bytes([..items,items[0]]);
        Check(Rejected(()=>ConnectPackagePin.ReadConnectManifest(duplicate,Hash(duplicate))),"duplicate exact row");
        Check(ConnectPackagePin.LaunchArgument=="--owner-setup"&&ConnectPackagePin.WindowedLaunchArgument=="--owner-setup-windowed","distinct fixed console and protected windowed arguments");
    }

    private static void Pin(string root)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||RuntimeInformation.ProcessArchitecture!=Architecture.X64)
        {Console.WriteLine("CONNECT_NATIVE_PACKAGE_PIN=NOT_RUN_non_windows");return;}
        string folder=Path.Combine(root,"connect-pin-"+Guid.NewGuid().ToString("N"));
        if(new DriveInfo(Path.GetPathRoot(folder)!).DriveType!=DriveType.Fixed||new DriveInfo(Path.GetPathRoot(folder)!).DriveFormat!="NTFS")
        {Console.WriteLine("CONNECT_NATIVE_PACKAGE_PIN=NOT_RUN_non_ntfs");return;}
        string child=Path.Combine(folder,"connect"), manifestPath=Path.Combine(folder,ConnectPackagePin.Manifest);
        Directory.CreateDirectory(child);
        var rows=Required.Select((n,i)=>("connect/"+n,new byte[]{(byte)i,42})).ToArray();
        foreach(var row in rows)File.WriteAllBytes(Path.Combine(folder,row.Item1.Replace('/','\\')),row.Item2);
        byte[] manifest=Bytes(rows);File.WriteAllBytes(manifestPath,manifest);string digest=Hash(manifest);
        string exe=Path.Combine(child,ConnectPackagePin.ExeName), extra=Path.Combine(child,"rogue.dll");
        byte[] original=File.ReadAllBytes(exe);
        using(var pin=new ConnectPackagePin(folder,digest))
        {
            pin.RequireActive();pin.Recheck();Check(pin.ExePath==exe,"fixed exact path");
            Check(Rejected(()=>File.WriteAllBytes(exe,[17,23])),"held executable denies writes");
            Check(Rejected(()=>File.Move(exe,extra)),"held executable denies rename");
            File.WriteAllText(extra,"late unrepresented");try{Check(Rejected(pin.Recheck),"late insertion denied before launch");}finally{File.Delete(extra);}
            pin.Recheck();
        }
        File.WriteAllBytes(exe,[4,5]);Check(Rejected(()=>new ConnectPackagePin(folder,digest).Dispose()),"tampered or rollback binary");
        File.WriteAllBytes(exe,original);
        File.WriteAllText(extra,"unrepresented");Check(Rejected(()=>new ConnectPackagePin(folder,digest).Dispose()),"extra file");File.Delete(extra);
        File.Delete(exe);Check(Rejected(()=>new ConnectPackagePin(folder,digest).Dispose()),"missing executable");
        File.WriteAllBytes(exe,original);
        string link=Path.Combine(folder,"hardlink");
        if(!CreateHardLinkW(link,exe,IntPtr.Zero))throw new InvalidOperationException("Native NTFS hardlink fixture unavailable.");
        try{Check(Rejected(()=>new ConnectPackagePin(folder,digest).Dispose()),"hardlink rejected");}
        finally{File.Delete(link);}
        string alias=Path.Combine(child,"redirected");
        try { Directory.CreateSymbolicLink(alias,folder); }
        catch(Exception e) when(e is UnauthorizedAccessException or IOException)
        {Console.WriteLine("CONNECT_NATIVE_REPARSE=NOT_RUN_symbolic_link_unavailable");}
        if(Directory.Exists(alias))
        {
            try{Check(Rejected(()=>new ConnectPackagePin(folder,digest).Dispose()),"reparse rejected");Console.WriteLine("CONNECT_NATIVE_REPARSE=actual_link_denied");}
            finally{Directory.Delete(alias);}
        }
        using(var pin=new ConnectPackagePin(folder,digest))pin.RequireActive();
        Console.WriteLine("CONNECT_NATIVE_PACKAGE_PIN=actual_windows_held_files_tamper_missing_extra_hardlink");
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLinkW(string newName,string existingName,IntPtr security);
}
