using System.Text.Json;

namespace Nexora.Core;

public sealed record WallpaperPlaylist(string Id, string Name, int Seconds, bool Shuffle, string[] Keys);
public sealed record WallpaperPlaylistBinding(string PlaylistId, string? LastKey = null);
public sealed record WallpaperPlaylistData(WallpaperPlaylist[] Lists, Dictionary<string, WallpaperPlaylistBinding> Displays)
{
    public static WallpaperPlaylistData Empty() => new([], new(StringComparer.Ordinal));
}

public sealed record WallpaperCollectionBatch(string[] Additions, int Remaining);

public static class WallpaperPlaylistDraft
{
    // Plans a UI draft only. It never writes metadata, imports media, or starts playback.
    public static WallpaperCollectionBatch AddCollection(IEnumerable<StudioItem> catalog,
        IReadOnlyDictionary<string, StudioChoice> choices, string collection, IReadOnlyList<string> draft)
    {
        if (!WallpaperCollections.TryNormalize(collection, out string name) || name.Length == 0)
            return new([], 0);

        int slots = Math.Max(0, WallpaperPlaylistStore.MaxEntries - draft.Count);
        var known = new HashSet<string>(draft, StringComparer.Ordinal);
        var additions = new List<string>(slots);
        int remaining = 0;
        var candidates = catalog.Where(item => WallpaperPlaylistStore.ValidString(item.Key, 300) &&
                choices.TryGetValue(item.Key, out var saved) && !saved.Hidden &&
                string.Equals(saved.Collection, name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Key, StringComparer.Ordinal);
        foreach (var item in candidates)
        {
            if (!known.Add(item.Key)) continue;
            if (additions.Count < slots) additions.Add(item.Key);
            else remaining++;
        }
        return new(additions.ToArray(), remaining);
    }
}

public sealed class WallpaperPlaylistStore(string directory)
{
    public const int MaxPlaylists = 32, MaxEntries = 128, MaxDisplays = 32, MinSeconds = 10, MaxSeconds = 86400;
    private const int MaxBytes = 512 * 1024;
    private readonly string path = Path.Combine(directory, "wallpaper-playlists-v1.json");

    public WallpaperPlaylistData Load()
    {
        WallpaperLibrary.RequireLocal(path, false);
        if (!File.Exists(path)) return WallpaperPlaylistData.Empty();
        using var input = File.OpenRead(path);
        if (input.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Playlist data exceeds its bounds.");
        var data = JsonSerializer.Deserialize<WallpaperPlaylistData>(input,
            new JsonSerializerOptions { AllowDuplicateProperties = false }) ?? throw new InvalidDataException();
        Validate(data);
        return data;
    }

    public void Save(WallpaperPlaylistData data)
    {
        Validate(data);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Playlist data exceeds its bounds.");
        WallpaperLibrary.RequireLocal(path, false);
        Directory.CreateDirectory(directory);
        WallpaperLibrary.RequireLocal(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (created && File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void Validate(WallpaperPlaylistData data)
    {
        if (data.Lists == null || data.Displays == null || data.Lists.Length > MaxPlaylists ||
            data.Displays.Count > MaxDisplays) throw new InvalidDataException();
        var lists = new Dictionary<string, WallpaperPlaylist>(StringComparer.Ordinal);
        foreach (var list in data.Lists)
        {
            if (list == null || !Guid.TryParseExact(list.Id, "N", out _) ||
                !ValidString(list.Name, 60) || list.Seconds is < MinSeconds or > MaxSeconds ||
                list.Keys == null || list.Keys.Length > MaxEntries || list.Keys.Any(key => !ValidString(key, 300)) ||
                list.Keys.Distinct(StringComparer.Ordinal).Count() != list.Keys.Length || !lists.TryAdd(list.Id, list))
                throw new InvalidDataException("Invalid playlist.");
        }
        foreach (var (display, binding) in data.Displays)
            if (!ValidString(display, 160) || binding == null || binding.PlaylistId == null ||
                !lists.TryGetValue(binding.PlaylistId, out var list) ||
                (binding.LastKey != null && !list.Keys.Contains(binding.LastKey, StringComparer.Ordinal)))
                throw new InvalidDataException("Invalid monitor assignment.");
    }

    internal static bool ValidString(string? value, int length) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= length && !value.Any(char.IsControl);
}

/// <summary>Monotonic rotation clock. Suspended time never advances a playlist.</summary>
public sealed class WallpaperPlaylistClock(int seconds)
{
    private readonly long interval = Math.Clamp(seconds, WallpaperPlaylistStore.MinSeconds, WallpaperPlaylistStore.MaxSeconds) * 1000L;
    private long remaining, previous;
    private bool armed, held;

    public void Reset(long now, bool paused)
    {
        previous = now;
        remaining = interval;
        armed = true;
        held = paused;
    }

    /// <summary>Change an externally suspended interval without treating elapsed sleep as playback.</summary>
    internal void RebaseSuspension(long now,bool paused)
    {
        if (!armed) return;
        previous = now;
        held = paused;
    }

    internal void ParkTransition(long now,bool paused)
    {
        if (armed) RebaseSuspension(now,paused);
        else Reset(now,paused); // An already consumed due event is abandoned, not left disarmed.
    }

    public bool Advance(long now, bool paused)
    {
        if (!armed) return false;
        long elapsed = Math.Clamp(now - previous, 0, interval);
        previous = now;
        if (!held && !paused) remaining -= elapsed;
        held = paused;
        if (remaining > 0) return false;
        armed = false;
        return true;
    }
}

public sealed class WallpaperPlaylistOrder
{
    private readonly string[] ordered;
    private readonly bool shuffle;
    private readonly Random random;
    private readonly Queue<string> bag = new();

    public WallpaperPlaylistOrder(IEnumerable<string> keys, bool shuffle, Random? random = null)
    {
        ordered = keys.Distinct(StringComparer.Ordinal).ToArray();
        this.shuffle = shuffle;
        this.random = random ?? Random.Shared;
    }

    public IEnumerable<string> Next(string? current, ISet<string> rejected, bool resume)
    {
        if (resume && current != null && ordered.Contains(current) && !rejected.Contains(current))
            yield return current;
        if (!shuffle)
        {
            int from = Array.IndexOf(ordered, current);
            for (int step = 1; step <= ordered.Length; step++)
            {
                string key = ordered[(from + step) % ordered.Length];
                if (key != current && !rejected.Contains(key)) yield return key;
            }
            yield break;
        }

        // If a round ends in a missing file, start a new round without repeating
        // the currently displayed item or retrying failed entries in this run.
        var attempted = new HashSet<string>(StringComparer.Ordinal);
        for (int round = 0; round < 2; round++)
        {
            if (bag.Count == 0)
            {
                var next = ordered.Where(key => key != current && !rejected.Contains(key)).ToArray();
                random.Shuffle(next);
                foreach (var key in next) bag.Enqueue(key);
            }
            while (bag.TryDequeue(out var key))
                if (key != current && !rejected.Contains(key) && attempted.Add(key))
                    yield return key;
        }
    }
}
