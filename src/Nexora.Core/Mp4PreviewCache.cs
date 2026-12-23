namespace Nexora.Core;

/// <summary>Temporary private copy for WPF. Original media is never moved or rewritten.</summary>
public static class Mp4PreviewCache
{
    public static string Create(string appDirectory, Mp4PreviewSource clip)
    {
        using var input = new MemoryStream(clip.Bytes, writable: false);
        Mp4PreviewProbe.Inspect(input);
        return WriteCopy(appDirectory, input);
    }

    public static string Create(string appDirectory, string path)
    {
        using var input = Mp4PreviewProbe.OpenVerified(path);
        return WriteCopy(appDirectory, input);
    }

    private static string WriteCopy(string appDirectory, Stream input)
    {
        string directory = Path.Combine(Path.GetFullPath(appDirectory), "mp4-preview-cache");
        WallpaperLibrary.RequireLocal(directory, requireLeaf: false);
        Directory.CreateDirectory(directory);
        WallpaperLibrary.RequireLocal(directory);
        if (Directory.EnumerateFiles(directory, "preview-*.mp4").Take(8).Count() >= 8)
            throw new InvalidDataException("Temporary MP4 storage is full.");
        Mp4PreviewProbe.RequireSpace(directory, input.Length);
        string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
        input.Position = 0;
        string target = Path.Combine(directory, $"preview-{Guid.NewGuid():N}-{digest}.mp4");
        try
        {
            using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(stream, 65536);
        }
        catch
        {
            File.Delete(target);
            throw;
        }
        return target;
    }
}
