using System.Text.Json;

namespace Nexora.Core;

public sealed record GameProfile(string Name, string Executable, bool Auto = false, string? AlternateExecutable = null)
{
    internal IEnumerable<string> Paths()
    { yield return Executable; if (AlternateExecutable is { } alternative) yield return alternative; }
}
public sealed record GameSessionEntry(string Name, DateTimeOffset StartedUtc, int Seconds);
public sealed record GameLibraryData(GameProfile[] Games, GameSessionEntry[] History)
{
    public const int Limit = 24, HistoryLimit = 40;

    // Exact paths are selected by the user; no executable is launched or modified.
    public GameLibraryData Put(GameProfile game)
    {
        int index = Array.FindIndex(Games, x => string.Equals(x.Executable, game.Executable, StringComparison.OrdinalIgnoreCase));
        if (index < 0 && Games.Length >= Limit) throw new InvalidDataException("Game library is full.");
        GameProfile[] copy = index < 0 ? [.. Games, game] : Games.Select((old, i) => i == index ? game : old).ToArray();
        return this with { Games = copy };
    }

    internal bool ContainsExecutable(string executable) => Games.Any(g=>g.Paths().Contains(executable,StringComparer.OrdinalIgnoreCase));
    public GameLibraryData Remove(string executable) => this with
    {
        Games = Games.Where(x => !string.Equals(x.Executable, executable, StringComparison.OrdinalIgnoreCase)).ToArray()
    };

    public GameLibraryData Record(GameSessionEntry entry) => this with
    {
        History = [entry, .. History.Take(HistoryLimit - 1)]
    };

    public static GamePresence MergePresence(IEnumerable<GamePresence> observations)
    {
        bool uncertain = false;
        foreach (var item in observations)
        {
            if (item == GamePresence.Running) return GamePresence.Running;
            if (item == GamePresence.Unknown) uncertain = true;
        }
        return uncertain ? GamePresence.Unknown : GamePresence.NotRunning;
    }
}

/// <summary>Completed history waiting for the existing atomic library save. Owned by the UI thread.</summary>
internal sealed class GameHistoryOutbox
{
    private readonly Queue<GameSessionEntry> pending = new();
    internal bool HasPending => pending.Count != 0;

    internal void Enqueue(IEnumerable<GameSessionEntry> records)
    {
        foreach (var record in records.OrderBy(x => x.StartedUtc))
        {
            // Retention is the same as the destination's history limit.
            if (pending.Count == GameLibraryData.HistoryLimit) pending.Dequeue();
            pending.Enqueue(record);
        }
    }

    internal bool TryFlush(GameLibraryData current, Func<GameLibraryData, bool> save)
    {
        if (!HasPending) return true;
        var next = current;
        foreach (var entry in pending) next = next.Record(entry);
        if (!save(next)) return false;
        pending.Clear();
        return true;
    }
}

public sealed class GameLibraryStore(string profile)
{
    private readonly string path = Path.Combine(profile, "gaming-library-v1.json");
    private const int FileLimit = 64 * 1024;

    public GameLibraryData? Load()
    {
        WallpaperLibrary.RequireLocal(path, false);
        if (!File.Exists(path)) return null;
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > FileLimit) throw new InvalidDataException();
        var data = JsonSerializer.Deserialize<GameLibraryData>(file,
            new JsonSerializerOptions { AllowDuplicateProperties = false }) ?? throw new InvalidDataException();
        Validate(data);
        return data;
    }

    public void Save(GameLibraryData data)
    {
        Validate(data);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
        if (bytes.Length > FileLimit) throw new InvalidDataException();
        WallpaperLibrary.RequireLocal(path, false);
        Directory.CreateDirectory(profile);
        WallpaperLibrary.RequireLocal(profile);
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

    private static void Validate(GameLibraryData data)
    {
        if (data.Games == null || data.History == null || data.Games.Length > GameLibraryData.Limit ||
            data.History.Length > GameLibraryData.HistoryLimit ||
            data.Games.Any(game => game == null || !Valid(game.Name, 120) || !Valid(game.Executable, 350) ||
                game.AlternateExecutable != null && !Valid(game.AlternateExecutable,350)) ||
            data.Games.SelectMany(x=>x.Paths()).GroupBy(x=>x,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()!=1) ||
            data.History.Any(entry => entry == null || !Valid(entry.Name, 120) || entry.Seconds is < 0 or > 31_536_000 ||
                entry.StartedUtc == default)) throw new InvalidDataException("Invalid game library.");
    }

    private static bool Valid(string? input, int limit) =>
        !string.IsNullOrWhiteSpace(input) && input.Length <= limit && !input.Any(char.IsControl);
}
