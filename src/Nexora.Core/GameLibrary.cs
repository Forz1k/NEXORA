using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

public sealed record GameProfile(string Name, string Executable, bool Auto = false, string? AlternateExecutable = null)
{
    // Per-profile restrictions on NEXORA only. Neither setting grants rights over another process.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PauseDetailedSampler { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OwnResourcesOnly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ForegroundOnly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CpuRamSummary { get; init; }
    // A CPU Scheduler laboratory preference only; never authorizes or applies a game affinity.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte CpuSchedulerTrial { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecordSessions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ExcludedFromDetection {get; init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public Guid ComparisonScope {get;init;}
    // 0 = no change to legacy preferences; 1..3 = user-selected slot requesting real game RTT.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public byte NetworkSlot {get;init;}
    // 0 = hide missing RTT; 3 duration, 5 temperature, 6 board load, 7 VRAM. Not a source grant.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public byte NetworkFallback {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? LocalIconPng {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ushort CompactPriority {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public ushort DeviceCompactPriority {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideGamingContext {get;init;}
    // 0 adaptive windowed, 1 deliberate short reveal, 2 hide this owned Island while this foreground is verified.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public byte HudVisibility {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public byte HudShortcut {get;init;}
    // A separate optional grant for retaining an interrupted endpoint, never a live source capability.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid RecoveryGrant {get; init;}
    // Mutually exclusive with Studio recording/recovery; old profiles remain foreground Studio only.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid WorkerGrant {get;init;}


    internal IEnumerable<string> Paths()
    { yield return Executable; if (AlternateExecutable is { } alternative) yield return alternative; }
}
public sealed record GameSessionEntry(string Name, DateTimeOffset StartedUtc, int Seconds)
{
    // One id per completed history entry, not a process identity or permission to replay ProcessLease.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid HistoryOperationId { get; init; }
}
public sealed record GameLibraryData(GameProfile[] Games, GameSessionEntry[] History)
{
    public const int Limit = 24, HistoryLimit = 40;

    // Exact paths are selected by the user; no executable is launched or modified.
    public GameLibraryData Put(GameProfile game)
    {
        int index = Array.FindIndex(Games, x => string.Equals(x.Executable, game.Executable, StringComparison.OrdinalIgnoreCase));
        if (index < 0 && Games.Length >= Limit) throw new InvalidDataException("Game library is full.");
        if(index>=0 && game.RecoveryGrant!=Guid.Empty && game.RecoveryGrant==Games[index].RecoveryGrant &&
            !Games[index].Paths().SequenceEqual(game.Paths(),StringComparer.OrdinalIgnoreCase))
            game=game with{RecoveryGrant=Guid.NewGuid()}; // An alternate-image scope change cannot replay the prior grant.
        if(index>=0 && game.WorkerGrant!=Guid.Empty && game.WorkerGrant==Games[index].WorkerGrant &&
            !Games[index].Paths().SequenceEqual(game.Paths(),StringComparer.OrdinalIgnoreCase))
            game=game with{WorkerGrant=Guid.NewGuid()};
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

/// <summary>History write-ahead queue, owned by the Studio dispatcher. It never authorizes system actions.</summary>
internal sealed class GameHistoryOutbox
{
    private readonly List<GameSessionEntry> pending = new();
    private bool recoveryPending = true;
    internal bool NeedsFlush => recoveryPending || pending.Count != 0;

    internal void Enqueue(IEnumerable<GameSessionEntry> records)
    {
        foreach (var record in records.OrderBy(x => x.StartedUtc))
        {
            pending.Add(record with { HistoryOperationId = Guid.NewGuid() });
            if (pending.Count > GameLibraryData.HistoryLimit) pending.RemoveAt(0);
        }
    }

    internal bool TryFlush(GameLibraryStore store, GameLibraryData current, Func<GameLibraryData, bool> save)
    {
        if (!NeedsFlush) return true;
        recoveryPending = true;
        // An unreadable or future journal is not empty. Refresh it before changing history.
        var staged = store.LoadHistoryJournal();
        var stagedIds = staged.Select(x=>x.HistoryOperationId).ToHashSet();
        var batch = staged.Concat(pending.Where(x=>stagedIds.Add(x.HistoryOperationId)))
            .TakeLast(GameLibraryData.HistoryLimit).ToArray();
        if (batch.Length == 0) { recoveryPending = false; return true; }
        if (!batch.SequenceEqual(staged)) store.ReplaceHistoryJournal(staged,batch);
        pending.Clear();  // All retained entries are now durable.

        // If Studio stopped after the library commit but before the acknowledgement, replay by id
        // without changing order or collapsing two identically named games with equal starts/durations.
        var applied = current.History.Select(x => x.HistoryOperationId).ToHashSet();
        var next = current;
        foreach (var entry in batch)
            if (applied.Add(entry.HistoryOperationId)) next = next.Record(entry);
        if (!ReferenceEquals(next,current) && !save(next)) return false;

        store.ReplaceHistoryJournal(batch,[]);
        recoveryPending = false;
        return true;
    }
}

public sealed partial class GameLibraryStore(string profile)
{
    private readonly string path = Path.Combine(profile, "gaming-library-v1.json");
    private readonly string journal = Path.Combine(profile, "gaming-history-pending-v1.json");
    private const int FileLimit = 64 * 1024;
    private static readonly JsonSerializerOptions ReadJson = new() { AllowDuplicateProperties = false };
    private static readonly JsonSerializerOptions ReadJournal = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
    };
    private sealed record HistoryJournal(int SchemaVersion, GameSessionEntry[] Pending);

    public GameLibraryData? Load()
    {
        WallpaperLibrary.RequireLocal(path, false);
        if (!File.Exists(path)) return null;
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > FileLimit) throw new InvalidDataException();
        var data = JsonSerializer.Deserialize<GameLibraryData>(file,ReadJson) ?? throw new InvalidDataException();
        Validate(data);
        return data;
    }

    public void Save(GameLibraryData data)
    {
        Validate(data);
        WriteAtomic(path,JsonSerializer.SerializeToUtf8Bytes(data));
    }

    internal GameSessionEntry[] LoadHistoryJournal()
    {
        WallpaperLibrary.RequireLocal(journal,false);
        FileStream file;
        try { file = File.OpenRead(journal); }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        using (file)
        {
            if (file.Length is <= 0 or > FileLimit) throw new InvalidDataException("Invalid game history journal length.");
            var value = JsonSerializer.Deserialize<HistoryJournal>(file,ReadJournal);
            if (value is not { SchemaVersion:1 } || !ValidHistory(value.Pending, requireOperationIds:true))
                throw new InvalidDataException("Unsupported or damaged game history journal.");
            return value.Pending;
        }
    }

    internal void ReplaceHistoryJournal(GameSessionEntry[] expected,GameSessionEntry[] pending)
    {
        if (!ValidHistory(pending,requireOperationIds:true)) throw new InvalidDataException("Invalid pending game history.");
        if (!LoadHistoryJournal().SequenceEqual(expected)) throw new IOException("Game history journal changed.");
        WriteAtomic(journal,JsonSerializer.SerializeToUtf8Bytes(new HistoryJournal(1,pending)));
    }

    private void WriteAtomic(string destination,byte[] bytes)
    {
        if (bytes.Length > FileLimit) throw new InvalidDataException();
        WallpaperLibrary.RequireLocal(destination,false);
        Directory.CreateDirectory(profile);
        WallpaperLibrary.RequireLocal(profile);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary,destination,overwrite:true);
        }
        finally { if (created && File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void Validate(GameLibraryData data)
    {
        if (data.Games == null || data.Games.Length > GameLibraryData.Limit ||
            data.Games.Any(game => game == null || !CpuSchedulerPlan.ValidTrial(game.CpuSchedulerTrial) || !GamingNetworkFallback.Valid(game) || (game.LocalIconPng!=null && (!Valid(game.LocalIconPng,350)||!game.LocalIconPng.EndsWith(".png",StringComparison.OrdinalIgnoreCase))) || !GamingDeviceSlots.Joined(game.CompactPriority,game.DeviceCompactPriority) || !GamingHudPreference.Valid(game.HudVisibility,game.HudShortcut) || !Valid(game.Name, 120) || !Valid(game.Executable, 350) ||
                game.AlternateExecutable != null && !Valid(game.AlternateExecutable,350)) ||
            data.Games.Any(g=>g.RecoveryGrant!=Guid.Empty&&!g.RecordSessions || g.WorkerGrant!=Guid.Empty&&(!g.RecordSessions||g.RecoveryGrant!=Guid.Empty)) ||
            data.Games.Where(g=>g.ComparisonScope!=Guid.Empty).GroupBy(g=>g.ComparisonScope).Any(g=>g.Count()!=1) ||
            data.Games.Where(g=>g.WorkerGrant!=Guid.Empty).GroupBy(g=>g.WorkerGrant).Any(g=>g.Count()!=1) ||
            data.Games.Where(g=>g.RecoveryGrant!=Guid.Empty).GroupBy(g=>g.RecoveryGrant).Any(g=>g.Count()!=1) ||
            data.Games.SelectMany(x=>x.Paths()).GroupBy(x=>x,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()!=1) ||
            !ValidHistory(data.History,requireOperationIds:false)) throw new InvalidDataException("Invalid game library.");
    }

    private static bool ValidHistory(GameSessionEntry[]? entries,bool requireOperationIds)
    {
        if (entries is null || entries.Length > GameLibraryData.HistoryLimit) return false;
        var ids = new HashSet<Guid>();
        return entries.All(entry => entry is not null && Valid(entry.Name,120) && entry.Seconds is >= 0 and <= 31_536_000 &&
            entry.StartedUtc != default && (entry.HistoryOperationId == Guid.Empty ? !requireOperationIds : ids.Add(entry.HistoryOperationId)));
    }

    private static bool Valid(string? input, int limit) =>
        !string.IsNullOrWhiteSpace(input) && input.Length <= limit && !input.Any(char.IsControl);
}
