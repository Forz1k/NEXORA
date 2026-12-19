using System.Diagnostics;

namespace Nexora.Core;

public sealed record DiskUsageEntry(string RelativeName, long Bytes);
public sealed record DiskUsageReport(long Bytes, int Files, int Folders, int Skipped, bool Limited,
    DiskUsageEntry[] LargestFolders, DiskUsageEntry[] LargestFiles);

/// <summary>Bounded, read-only analysis of a user-selected local directory.</summary>
public static class DiskUsageScan
{
    private sealed record Visit(string? FirstFolder, int Depth, IEnumerator<string> Entries);
    private const int MaxDepth = 32, Top = 12;
    public const int EntryLimit = 50_000;

    public static DiskUsageReport Scan(string selectedPath, CancellationToken token, int entryLimit = EntryLimit)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entryLimit);
        entryLimit = Math.Min(entryLimit, EntryLimit);
        if (!Path.IsPathFullyQualified(selectedPath)) throw new InvalidDataException("A local directory is required.");
        string root = Path.GetFullPath(selectedPath);
        WallpaperLibrary.RequireLocal(root);
        if (!Usable(File.GetAttributes(root)) || !Directory.Exists(root)) throw new InvalidDataException("Unsupported disk scan root.");
        var start = Stopwatch.GetTimestamp();
        var pending = new Stack<Visit>();
        pending.Push(new(null, 0, Directory.EnumerateFileSystemEntries(root).GetEnumerator()));
        using var release = new ReleaseVisits(pending);
        var folderBytes = new Dictionary<string, long>(StringComparer.Ordinal);
        var largest = new PriorityQueue<string, long>();
        int visited = 0, files = 0, folders = 0, skipped = 0;
        bool limited = false;
        long bytes = 0;
        while (pending.TryPeek(out var dir))
        {
            token.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(15))
            {
                limited = true;
                break;
            }
            string path;
            try
            {
                if (!dir.Entries.MoveNext()) { pending.Pop().Entries.Dispose(); continue; }
                path = dir.Entries.Current;
            }
            catch (Exception ex) when (Unavailable(ex))
            {
                skipped++;
                pending.Pop().Entries.Dispose();
                continue;
            }

            if (visited >= entryLimit) { limited = true; break; }
            visited++;
            try
            {
                var attributes = File.GetAttributes(path);
                if (!Usable(attributes)) { skipped++; continue; }
                string? topFolder = dir.FirstFolder;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (dir.Depth >= MaxDepth) { skipped++; continue; }
                    WallpaperLibrary.RequireLocal(path);
                    if (!Usable(File.GetAttributes(path))) { skipped++; continue; }
                    topFolder ??= Path.GetFileName(path);
                    var next = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
                    folderBytes.TryAdd(topFolder, 0);
                    folders++;
                    pending.Push(new(topFolder, dir.Depth + 1, next));
                    continue;
                }

                // FileInfo.Length is logical size; no file is opened for reading.
                var info = new FileInfo(path);
                if (!Usable(info.Attributes)) { skipped++; continue; }
                long size = info.Length;
                bytes = SaturatingAdd(bytes, size);
                files++;
                if (topFolder != null) folderBytes[topFolder] = SaturatingAdd(folderBytes[topFolder], size);
                if (largest.Count < Top || largest.TryPeek(out _, out long smallest) && size > smallest)
                {
                    largest.Enqueue(Path.GetRelativePath(root, path), size);
                    if (largest.Count > Top) largest.Dequeue();
                }
            }
            catch (Exception ex) when (Unavailable(ex)) { skipped++; }
        }
        token.ThrowIfCancellationRequested();
        return new(bytes, files, folders, skipped, limited,
            folderBytes.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Take(Top)
                .Select(x => new DiskUsageEntry(x.Key, x.Value)).ToArray(),
            largest.UnorderedItems.OrderByDescending(x => x.Priority).ThenBy(x => x.Element, StringComparer.Ordinal)
                .Select(x => new DiskUsageEntry(x.Element, x.Priority)).ToArray());
    }

    private static bool Usable(FileAttributes attributes) =>
        (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) == 0;
    private static long SaturatingAdd(long left, long right) => left > long.MaxValue - right ? long.MaxValue : left + right;
    private static bool Unavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException;

    private sealed class ReleaseVisits(Stack<Visit> pending) : IDisposable
    {
        public void Dispose()
        {
            while (pending.TryPop(out var dir)) dir.Entries.Dispose();
        }
    }
}
