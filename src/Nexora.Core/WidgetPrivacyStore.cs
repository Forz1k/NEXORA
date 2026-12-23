using System.Text;

namespace Nexora.Core;

/// <summary>Persists visibility only. Not a password, encryption, or clipboard policy.</summary>
public sealed class WidgetPrivacyStore(string directory)
{
    private readonly string root = Path.GetFullPath(directory);
    private string Marker => Path.Combine(root, "note-visibility-v1.txt");

    public bool LoadHidden()
    {
        WidgetBoardStore.RequireUnredirected(root);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(Marker); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("Invalid note visibility file.");
        using var stream = File.Open(Marker, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is not (6 or 7)) throw new InvalidDataException("Invalid note visibility size.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return Encoding.ASCII.GetString(bytes) switch
        {
            "hidden" => true,
            "visible" => false,
            _ => throw new InvalidDataException("Unknown note visibility.")
        };
    }

    public void SaveHidden(bool hidden)
    {
        _ = LoadHidden();
        Directory.CreateDirectory(root);
        WidgetBoardStore.RequireUnredirected(root);
        string staging = Path.Combine(root, ".note-visibility-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.ASCII.GetBytes(hidden ? "hidden" : "visible"));
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, Marker, overwrite: true);
        }
        finally { File.Delete(staging); }
    }
}
