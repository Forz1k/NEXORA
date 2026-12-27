using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

// Internal shared verifier; holds the exact executable and ancestor directory handles.
// This is package consistency, not publisher authentication or a same-user sandbox.
internal enum RuntimePinScope {Adjacent,ConnectSibling}

internal sealed class NativeRuntimePackagePin : IDisposable
{
    // The consumer must carry a compile-time anchor; no file/argument or network
    // supplied digest. The fixed adjacent native-runtime path is unchanged.
    internal static string? EmbeddedDigest(Assembly consumer) => consumer
        .GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(x => x.Key == "NexoraRuntimeHostSha256")?.Value;
    internal static bool IsPackaged(string? digest) => digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit) &&
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045) && RuntimeInformation.ProcessArchitecture == Architecture.X64;

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder name, uint capacity, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct FileTag { public uint Attributes; public uint ReparseTag; }
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, out FileTag tag, uint size);

    private readonly Stack<SafeFileHandle> dirs = new();
    private readonly List<(FileStream Stream,string Path,WindowsCatalogFile.Identity? Identity)> connectFiles=[];
    private readonly RuntimePinScope scope;
    private WindowsCatalogFile.Identity? hostIdentity;
    private FileStream? stream;
    internal string PathName { get; }

    // Only the two deliberately compiled Connect sibling variants may
    // resolve the fixed application slot's one Host. No caller path/ticket
    // or digest is accepted from a remote/client command.
    internal static string? ConnectSiblingDigest(Assembly consumer)
    {
        if(!ReferenceEquals(Assembly.GetEntryAssembly(),consumer)||consumer.GetName().Name!="Nexora.Connect")return null;
        var meta=consumer.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray();
        string? normal=meta.SingleOrDefault(x=>x.Key=="NexoraConnectNormalSharedMonitor")?.Value;
        string? hosted=meta.SingleOrDefault(x=>x.Key=="NexoraConnectHostedSharedMonitor")?.Value;
        if(!((normal=="v1"&&hosted is null)||(hosted=="v1"&&normal is null))||
            meta.Any(x=>x.Key is "NexoraConnectHostedMonitor" or "NexoraConnectHostedPreview" or "NexoraRuntimeHostSha256"))return null;
        return meta.SingleOrDefault(x=>x.Key=="NexoraConnectSharedHostSha256")?.Value;
    }

    internal NativeRuntimePackagePin(Assembly embeddedConsumer,RuntimePinScope scope=RuntimePinScope.Adjacent)
    {
        this.scope=scope;
        string? HostHash=scope switch
        {RuntimePinScope.Adjacent=>EmbeddedDigest(embeddedConsumer),RuntimePinScope.ConnectSibling=>ConnectSiblingDigest(embeddedConsumer),_=>null};
        if (!IsPackaged(HostHash)) throw new NotSupportedException("Named Runtime requires a dedicated verified package.");
        string? connect=null;
        string appRoot=AppContext.BaseDirectory;
        if(scope==RuntimePinScope.ConnectSibling)
        {
            connect=Path.TrimEndingDirectorySeparator(Path.GetFullPath(appRoot));
            if(Path.GetFileName(connect)!="connect"||Path.GetDirectoryName(connect) is not {} parent||
                !string.Equals(Environment.ProcessPath,Path.Combine(connect,"Nexora.Connect.exe"),StringComparison.Ordinal)||
                !string.Equals(embeddedConsumer.Location,Path.Combine(connect,"Nexora.Connect.dll"),StringComparison.Ordinal))
                throw new InvalidDataException("Verified Connect sibling layout required.");
            appRoot=parent;
        }
        var folder = Path.GetFullPath(Path.Combine(appRoot, "native-runtime"));
        PathName = Path.Combine(folder, "nexora-host.exe");
        string root = Path.GetPathRoot(folder) ?? "";
        if (root.Length != 3 || root[1] != ':' || PathName.Length > 240)
            throw new InvalidDataException("Named Runtime package is not on a supported local path.");
        var drive = new DriveInfo(root);
        if (drive.DriveType != DriveType.Fixed || !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Named Runtime package requires fixed NTFS.");
        var chain = new Stack<string>();
        for (string? p = folder; p is not null && !string.Equals(p, root, StringComparison.OrdinalIgnoreCase);
            p = Path.GetDirectoryName(p))
            chain.Push(p);
        if (chain.Count > 64) throw new InvalidDataException("Named Runtime package path is too deep.");
        try
        {
            foreach (var part in chain)
            {
                if(scope==RuntimePinScope.ConnectSibling)dirs.Push(WindowsCatalogFile.PinWorkflowDirectory(part));
                else
                {
                    var pinned = CreateFileW(part, 0x80, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                    dirs.Push(pinned);
                    RequireExact(pinned, part, true);
                }
            }
            if(connect is not null)
            {
                // Both children of the same held slot directory must be
                // plain exact NTFS objects, never a redirected alias.
                dirs.Push(WindowsCatalogFile.PinWorkflowDirectory(connect));
                foreach(var leaf in new[]{"Nexora.Connect.exe","Nexora.Connect.dll"})
                {
                    string path=Path.Combine(connect,leaf);var pin=PinPackageFile(path);
                    try{connectFiles.Add((pin,path,WindowsCatalogFile.ReadIdentity(pin,path,true)));}
                    catch{pin.Dispose();throw;}
                }
            }
            var file = CreateFileW(PathName, 0x80000000, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
            try
            {
                RequireExact(file, PathName, false);
                stream = new FileStream(file, FileAccess.Read);
            }
            catch { file.Dispose(); throw; }
            if(scope==RuntimePinScope.ConnectSibling)hostIdentity=WindowsCatalogFile.ReadIdentity(stream,PathName,true);
            if (stream.Length is < 4096 or > (16 * 1024 * 1024) ||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), Convert.FromHexString(HostHash!)))
                throw new InvalidDataException("Named Runtime executable digest does not match the embedded package digest.");
        }
        catch { Dispose(); throw; }
    }

    internal static void RequireExact(SafeFileHandle handle, string expected, bool directory)
    {
        var name = new StringBuilder(1024);
        var count = handle.IsInvalid ? 0u : GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 0);
        if (count == 0 || count >= name.Capacity || !string.Equals(name.ToString(), @"\\?\" + expected, StringComparison.OrdinalIgnoreCase) ||
            !GetFileInformationByHandleEx(handle, 9, out var file, 8) ||
            (file.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != (directory ? 0x10u : 0u))
            throw new InvalidDataException("The verified Host or its directory could not be pinned.");
    }

    // Same exact-handle primitive for the fixed, separately manifest-bound
    // app-local Connect closure. No file/path supplied by the UI.
    internal static SafeFileHandle PinPackageDirectory(string path)
    {
        var handle = CreateFileW(path, 0x80, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        try { RequireExact(handle, path, true); return handle; }
        catch { handle.Dispose(); throw; }
    }

    internal static FileStream PinPackageFile(string path)
    {
        var handle = CreateFileW(path, 0x80000000, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        try { RequireExact(handle, path, false); return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }

    // Only the closed verified sibling scope can name its Studio parent.
    internal string ConnectStudioExe()
    {
        RequireActive();
        if(scope!=RuntimePinScope.ConnectSibling||Path.GetDirectoryName(Path.GetDirectoryName(PathName)) is not {} slot)
            throw new InvalidDataException("Verified sibling slot required.");
        return Path.Combine(slot,"Nexora.exe");
    }

    internal void RequireActive()
    {
        if (stream is null || stream.SafeFileHandle.IsClosed || dirs.Any(d => d.IsClosed))
            throw new ObjectDisposedException(nameof(NativeRuntimePackagePin));
        if(scope==RuntimePinScope.ConnectSibling)
        {
            if(WindowsCatalogFile.ReadIdentity(stream,PathName,true)!=hostIdentity)
                throw new InvalidDataException("Sibling Host identity changed.");
            foreach(var item in connectFiles)
                if(WindowsCatalogFile.ReadIdentity(item.Stream,item.Path,true)!=item.Identity)
                    throw new InvalidDataException("Connect source identity changed.");
        }
    }

    public void Dispose()
    {
        try { stream?.Dispose(); }
        finally { foreach(var file in connectFiles)file.Stream.Dispose();foreach (var dir in dirs) dir.Dispose(); }
    }

}
