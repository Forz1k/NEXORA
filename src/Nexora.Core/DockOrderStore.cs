using System.Text;

namespace Nexora.Core;

public sealed class DockOrderStore(string directory)
{
    private static readonly UTF8Encoding Encoding = new(false, true);
    private readonly string root = Path.GetFullPath(directory);
    private string OrderPath => Path.Combine(root, "dock-order-v1.txt");

    public string[] Load()
    {
        RequireLocalRoot();
        if (Directory.Exists(OrderPath)) throw new InvalidDataException("A directory is not a dock preference.");
        if (!File.Exists(OrderPath)) return DockCatalog.DefaultOrder();
        if ((File.GetAttributes(OrderPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Redirected dock preference is unsupported.");
        using var stream = File.Open(OrderPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 4 or > 128) throw new InvalidDataException("Invalid preference size.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Preference changed during reading.");
        string[] lines;
        try { lines = Encoding.GetString(bytes).Split('\n'); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Invalid encoding.", ex); }
        var entries = lines.Skip(1).ToArray();
        if (lines[0] != "v1" || !DockCatalog.IsValidOrder(entries))
            throw new InvalidDataException("Unknown dock preference format.");
        return entries;
    }

    public void Save(string[] entries)
    {
        if (!DockCatalog.IsValidOrder(entries)) throw new InvalidDataException("Invalid dock entries.");
        _ = Load();
        Directory.CreateDirectory(root);
        RequireLocalRoot();
        var staging = Path.Combine(root, ".dock-order-" + Guid.NewGuid().ToString("N"));
        bool ownsStaging = false;
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsStaging = true;
                stream.Write(Encoding.GetBytes("v1\n" + string.Join('\n', entries)));
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, OrderPath, overwrite: true);
        }
        finally { if (ownsStaging) File.Delete(staging); }
    }

    private void RequireLocalRoot()
    {
        if (OperatingSystem.IsWindows() && (root.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed))
            throw new InvalidDataException("Dock settings require a fixed local drive.");
        for (DirectoryInfo? path = new(root); path is not null; path = path.Parent)
            if (path.Exists && (path.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Redirected dock settings are unsupported.");
    }
}
