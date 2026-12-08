namespace Nexora.Core;

public sealed class WidgetClockCornerStore(string directory)
{
    private readonly string root = Path.GetFullPath(directory);
    private string CornerPath => Path.Combine(root, "clock-corner-v1.txt");

    public WidgetClockCorner Load()
    {
        WidgetBoardStore.RequireUnredirected(root);
        if (!File.Exists(CornerPath)) return WidgetClockCorner.TopRight;
        if ((File.GetAttributes(CornerPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("A redirected clock position is not supported.");
        using var stream = File.Open(CornerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 7 or > 12) throw new InvalidDataException("Invalid clock position size.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        string value = System.Text.Encoding.ASCII.GetString(bytes);
        return value switch
        {
            "top-right" => WidgetClockCorner.TopRight,
            "top-left" => WidgetClockCorner.TopLeft,
            "bottom-right" => WidgetClockCorner.BottomRight,
            "bottom-left" => WidgetClockCorner.BottomLeft,
            _ => throw new InvalidDataException("Unknown clock position.")
        };
    }

    public void Save(WidgetClockCorner corner)
    {
        string value = corner switch
        {
            WidgetClockCorner.TopRight => "top-right",
            WidgetClockCorner.TopLeft => "top-left",
            WidgetClockCorner.BottomRight => "bottom-right",
            WidgetClockCorner.BottomLeft => "bottom-left",
            _ => throw new InvalidDataException("Unknown clock position.")
        };
        _ = Load();
        Directory.CreateDirectory(root);
        WidgetBoardStore.RequireUnredirected(root);
        string staging = Path.Combine(root, ".clock-corner-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(System.Text.Encoding.ASCII.GetBytes(value));
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, CornerPath, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

}
