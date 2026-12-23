namespace Nexora.Core;

public sealed record CacheEstimate(int Candidates, long LogicalBytes, int Skipped, bool Truncated);

/// <summary>Read-only estimate. A match never grants permission to delete a file.</summary>
public static class SystemCare
{
    public static CacheEstimate AnalyzePreviewCache(string profile, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string root = Path.Combine(profile, "mp4-preview-cache");
        WallpaperLibrary.RequireLocal(root, false);
        if (!Directory.Exists(root)) return new(0, 0, 0, false);
        DateTime cutoff = DateTime.UtcNow.AddDays(-7);
        int count = 0, skipped = 0;
        long bytes = 0;
        foreach (var path in Directory.EnumerateFiles(root))
        {
            token.ThrowIfCancellationRequested();
            if (count + skipped >= 512) return new(count, bytes, skipped, true);
            string name = Path.GetFileName(path);
            if (!PreviewCleanup.IsManaged(name) && (name.Length != 44 || !name.StartsWith("preview-", StringComparison.Ordinal) ||
                !name.EndsWith(".mp4", StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.AsSpan(8, 32), "N", out _)))
            {
                skipped++;
                continue;
            }
            try
            {
                WallpaperLibrary.RequireLocal(path);
                var file = new FileInfo(path);
                if (file.LastWriteTimeUtc >= cutoff || file.Length is <= 0 or > Mp4PreviewProbe.MaxBytes ||
                    (file.Attributes & ~(FileAttributes.Archive | FileAttributes.Normal)) != 0)
                {
                    skipped++;
                    continue;
                }
                using var handle = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                bytes += handle.Length;
                count++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }
        return new(count, bytes, skipped, false);
    }
}
