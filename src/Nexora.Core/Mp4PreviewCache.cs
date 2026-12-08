namespace Nexora.Core;

/// <summary>Temporary private copy for WPF. Original media is never moved or rewritten.</summary>
public static class Mp4PreviewCache
{
    public static string Create(string appDirectory, Mp4PreviewSource clip)
    {
        _ = Mp4PreviewProbe.Parse(clip.Bytes);
        string directory = Path.Combine(Path.GetFullPath(appDirectory), "mp4-preview-cache");
        WallpaperLibrary.RequireLocal(directory, requireLeaf: false);
        Directory.CreateDirectory(directory);
        WallpaperLibrary.RequireLocal(directory);
        var old = Directory.EnumerateFiles(directory, "preview-*.mp4", SearchOption.TopDirectoryOnly).Take(9).ToArray();
        if (old.Length > 8) throw new InvalidDataException("Temporary MP4 storage is full.");
        foreach (string file in old)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (name.Length != 40 || !Guid.TryParseExact(name.AsSpan(8, 32), "N", out _)) continue;
            try
            {
                WallpaperLibrary.RequireLocal(file);
                File.Delete(file);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { }
        }
        if (Directory.EnumerateFiles(directory, "preview-*.mp4", SearchOption.TopDirectoryOnly).Take(2).Count() >= 2)
            throw new InvalidDataException("Close earlier MP4 previews before opening another.");
        string target = Path.Combine(directory, "preview-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(clip.Bytes);
        }
        catch
        {
            File.Delete(target);
            throw;
        }
        return target;
    }
}
