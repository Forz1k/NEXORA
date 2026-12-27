using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

// Same outer app-local manifest, same path/limits, fixed Connect subtree only.
// Not publisher signature or an adversarial same-user/whole-slot rollback fence.
internal sealed class ConnectPackagePin : IDisposable
{
    internal const string FolderName = "connect";
    internal const string ExeName = "Nexora.Connect.exe";
    internal const string Manifest = "nexora-app-local.sha256";
    internal const string LaunchArgument = "--owner-setup";
    internal const string WindowedLaunchArgument = "--owner-setup-windowed";
    private const int MaxManifest = 256 * 1024, MaxFile = 64 * 1024 * 1024;
    private const long MaxTotal = 384L * 1024 * 1024;
    private readonly List<SafeFileHandle> directories = [];
    private readonly List<(string Path,FileStream Stream)> files = [];
    private readonly string root;
    private readonly Dictionary<string,byte[]> expected;
    private readonly HashSet<string> expectedDirectories;
    private bool disposed;
    internal string ExePath { get; }

    internal static string? EmbeddedDigest(Assembly consumer) =>
        consumer.GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(x => x.Key == "NexoraConnectPackage")?.Value == "owner-setup-v1"
        ? consumer.GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(x => x.Key == "NexoraPortableRuntimeSha256")?.Value : null;
    internal static bool IsPackaged(string? digest) => NativeRuntimePackagePin.IsPackaged(digest);
    internal static ConnectPackagePin Open(Assembly consumer) => new(AppContext.BaseDirectory, EmbeddedDigest(consumer));

    // Parse only authenticated exact outer manifest bytes. Strict grammar and
    // collision/size limits match the native tray's existing app-local V1 closure.
    internal static Dictionary<string, byte[]> ReadConnectManifest(byte[] bytes, string expected)
    {
        if (bytes.Length is < 21 or > MaxManifest || expected.Length != 64 || !expected.All(char.IsAsciiHexDigit) ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(expected)) ||
            bytes.Any(b => b > 127) || bytes[^1] != (byte)'\n') throw new InvalidDataException("Connect manifest anchor mismatch.");
        var lines = Encoding.ASCII.GetString(bytes).Split('\n');
        if (lines[0] != "NEXORA-APP-LOCAL-V1" || lines.Length > 1026) throw new InvalidDataException("Connect manifest format.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Manifest, "Nexora.exe", "Nexora.dll", "Nexora.Core.dll", "Nexora.deps.json", "Nexora.runtimeconfig.json" };
        var selected = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string previous = "";
        foreach (var line in lines[1..^1])
        {
            if (line.Length < 67 || line[64] != ' ' || line[65] != ' ' || !line[..64].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
                throw new InvalidDataException("Invalid Connect manifest row.");
            string name = line[66..];
            if (name.Length > 240 || string.CompareOrdinal(name, previous) <= 0 || !seen.Add(name) || !AllowedLeaf(name))
                throw new InvalidDataException("Conflicting Connect manifest row.");
            previous = name;
            if (name.StartsWith(FolderName + "/", StringComparison.OrdinalIgnoreCase))
            {
                if (!name.StartsWith(FolderName + "/", StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid Connect subtree spelling.");
                selected.Add(name, Convert.FromHexString(line[..64]));
            }
        }
        foreach (var required in new[] { ExeName, "Nexora.Connect.dll", "Nexora.Connect.runtimeconfig.json", "Nexora.Connect.deps.json", "hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "QR_LICENSE.txt" })
            if (!selected.ContainsKey(FolderName + "/" + required)) throw new InvalidDataException("Incomplete Connect package.");
        return selected;
    }

    private static bool AllowedLeaf(string path)
    {
        var parts = path.Split('/');
        return parts.Length <= 5 && parts.All(p => p.Length is > 0 and <= 100 && (char.IsAsciiLetterOrDigit(p[0]) || p[0] is '_' or '-') &&
            p.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') && !p.EndsWith('.') && !Reserved(p.Split('.')[0]));
    }
    private static bool Reserved(string stem)
    {
        string upper = stem.ToUpperInvariant();
        return upper is "CON" or "NUL" or "PRN" or "AUX" || upper.Length == 4 && (upper.StartsWith("COM") || upper.StartsWith("LPT")) && char.IsAsciiDigit(upper[3]);
    }

    // Internal explicit fixture entry also takes a digest and fixed subtree;
    // product always takes the assembly anchor and AppContext.BaseDirectory.
    internal ConnectPackagePin(string package, string? digest)
    {
        if (!IsPackaged(digest)) throw new NotSupportedException("Verified Connect package unavailable.");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(package));
        string driveRoot = Path.GetPathRoot(root) ?? "";
        ExePath = Path.Combine(root, FolderName, ExeName);
        if (driveRoot.Length != 3 || driveRoot[1] != ':' || ExePath.Length > 240 ||
            new DriveInfo(driveRoot) is not { DriveType: DriveType.Fixed } drive || drive.DriveFormat != "NTFS")
            throw new InvalidDataException("Connect requires fixed local NTFS.");
        var chain = new Stack<string>();
        for (string? p = root; p is not null && !string.Equals(p, driveRoot, StringComparison.OrdinalIgnoreCase); p = Path.GetDirectoryName(p))
            chain.Push(p);
        if (chain.Count > 64) throw new InvalidDataException("Connect package path too deep.");
        string manifest = Path.Combine(root, Manifest);
        try
        {
            foreach (var dir in chain) directories.Add(NativeRuntimePackagePin.PinPackageDirectory(dir));
            var pinnedManifest = PinFile(manifest);
            if (pinnedManifest.Length is < 21 or > MaxManifest) throw new InvalidDataException("Connect manifest too large.");
            byte[] data = new byte[(int)pinnedManifest.Length]; pinnedManifest.ReadExactly(data);
            expected = ReadConnectManifest(data, digest!);
            expectedDirectories = new HashSet<string>(StringComparer.Ordinal) { FolderName };
            foreach (var leaf in expected.Keys)
                for (int i = leaf.IndexOf('/'); i >= 0; i = leaf.IndexOf('/', i + 1)) expectedDirectories.Add(leaf[..i]);
            if (expectedDirectories.Count > 128) throw new InvalidDataException("Connect package directory bound.");
            foreach (var relative in expectedDirectories.OrderBy(s => s.Count(c => c == '/')).ThenBy(s => s, StringComparer.Ordinal))
                directories.Add(NativeRuntimePackagePin.PinPackageDirectory(Path.Combine(root, relative.Replace('/', '\\'))));
            VerifyTree(root, expected.Keys, expectedDirectories);
            long total = 0;
            foreach (var row in expected)
            {
                string path = Path.Combine(root, row.Key.Replace('/', '\\'));
                if (path.Length > 240) throw new InvalidDataException("Connect package path length.");
                var file = PinFile(path);
                if (file.Length is <= 0 or > MaxFile || (total += file.Length) > MaxTotal ||
                    !CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), row.Value))
                    throw new InvalidDataException("Connect package file digest mismatch.");
            }
            VerifyTree(root, expected.Keys, expectedDirectories);
        }
        catch { Dispose(); throw; }
    }

    private FileStream PinFile(string path)
    {
        var file = NativeRuntimePackagePin.PinPackageFile(path);
        try { _ = WindowsCatalogFile.ReadIdentity(file, path); files.Add((path,file)); return file; }
        catch { file.Dispose(); throw; }
    }

    private static void VerifyTree(string root, IEnumerable<string> expected, HashSet<string> expectedDirectories)
    {
        var remaining = expected.ToHashSet(StringComparer.Ordinal);
        var dirs = new HashSet<string>(expectedDirectories, StringComparer.Ordinal); dirs.Remove(FolderName);
        var pending = new Stack<string>(); pending.Push(Path.Combine(root, FolderName));
        int count = 0;
        while (pending.TryPop(out var folder))
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                string relative = Path.GetRelativePath(root, item.FullName).Replace('\\', '/');
                if (++count > 1152 || (item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0)
                    throw new InvalidDataException("Unexpected Connect package object.");
                if ((item.Attributes & FileAttributes.Directory) != 0)
                {
                    if (!dirs.Remove(relative)) throw new InvalidDataException("Unrepresented Connect directory.");
                    pending.Push(item.FullName);
                }
                else if (!remaining.Remove(relative)) throw new InvalidDataException("Unrepresented Connect file.");
            }
        if (remaining.Count != 0 || dirs.Count != 0) throw new InvalidDataException("Missing Connect package object.");
    }

    internal void RequireActive()
    {
        if (disposed || files.Any(p => p.Stream.SafeFileHandle.IsClosed) || directories.Any(p => p.IsClosed))
            throw new ObjectDisposedException(nameof(ConnectPackagePin));
    }

    // An ordinary read share blocks writes/rename of held files; directory
    // pins block rename, not insertion. Recheck exact subtree and held file
    // identities immediately before create and before resuming the child.
    internal void Recheck()
    {
        RequireActive();
        VerifyTree(root, expected.Keys, expectedDirectories);
        foreach (var file in files) _ = WindowsCatalogFile.ReadIdentity(file.Stream,file.Path);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var file in files) file.Stream.Dispose();
        foreach (var dir in directories.AsEnumerable().Reverse()) dir.Dispose();
    }
}
