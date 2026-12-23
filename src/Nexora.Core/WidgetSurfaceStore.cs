namespace Nexora.Core;

public sealed class WidgetSurfaceStore(string directory)
{
    private readonly string root = Path.GetFullPath(directory);
    private string SurfacePath => Path.Combine(root, "surface-v1.txt");

    public string Load()
    {
        WidgetBoardStore.RequireUnredirected(root);
        if (!File.Exists(SurfacePath)) return "standard";
        if ((File.GetAttributes(SurfacePath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("A redirected widget style is not supported.");
        using var stream = File.Open(SurfacePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 7 or > 8) throw new InvalidDataException("Invalid widget style size.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        string value = System.Text.Encoding.ASCII.GetString(bytes);
        if (!IsKnown(value)) throw new InvalidDataException("Unknown widget style.");
        return value;
    }

    public void Save(string value)
    {
        if (!IsKnown(value)) throw new InvalidDataException("Unknown widget style.");
        _ = Load();
        Directory.CreateDirectory(root);
        WidgetBoardStore.RequireUnredirected(root);
        string staging = Path.Combine(root, ".surface-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(System.Text.Encoding.ASCII.GetBytes(value));
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, SurfacePath, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    private static bool IsKnown(string value) => value is "standard" or "outline" or "minimal";
}
