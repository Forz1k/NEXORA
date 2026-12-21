using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

/// <summary>Token must change on every successful write, including independent edits to the same value.</summary>
public sealed record GameSettingValue(string Value, Guid Stamp);
public sealed record GameSettingRequest(string Capability, string Value);

public interface IGameSettingBackend
{
    /// <summary>Check capability allowlist and both values (including recovery values).</summary>
    bool Supports(string capability, string value);
    GameSettingValue Read(string capability);
    /// <summary>Atomically compares the complete expected state and writes the caller-supplied new stamp.</summary>
    bool CompareExchange(string capability, GameSettingValue expected, GameSettingValue replacement);
}

public enum GameRecoveryOutcome { Applied, AlreadyActive, Contended, RolledBack, Pending, Released, ExternalChange }
public sealed record GameRecoveryEvent(string Capability, GameRecoveryOutcome Outcome, DateTimeOffset Time);
public sealed record GameRecoveryResult(GameRecoveryOutcome Outcome, int PendingCount);

internal enum GameJournalPhase { Prepared, Active, Releasing }

internal sealed record GameJournalEntry(string Capability, GameSettingValue Original, GameSettingValue Applied,
    Guid[] Owners, GameJournalPhase Phase, Guid RestoreStamp = default);
internal sealed record GameJournal(int Version, GameJournalEntry[] Entries, GameRecoveryEvent[] History);

/// <summary>One protected local directory per user/backend. No runtime backend registers itself.</summary>
public sealed class GameRecoveryEngine(string directory, IGameSettingBackend backend)
{
    private static readonly JsonSerializerOptions JournalFormat=new() {
        AllowDuplicateProperties=false, RespectRequiredConstructorParameters=true,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow };
    private const int MaxEntries = 32, MaxOwners = 16, MaxHistory = 40, MaxJournalBytes = 131072;
    private readonly string root = Path.GetFullPath(directory);
    private string JournalPath => Path.Combine(root, "game-recovery.json");

    public IReadOnlyList<GameRecoveryEvent> History()
    {
        using var guard = Enter();
        return Read().History;
    }

    /// <summary>
    /// A new session begins with one complete request. Do not retry with the same id after closing it.
    /// The caller can only request capabilities exposed by the explicitly supplied backend.
    /// </summary>
    public GameRecoveryResult Begin(Guid session, IReadOnlyList<GameSettingRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (session == Guid.Empty || requests.Count is < 1 or > MaxEntries) throw new ArgumentException("Invalid session.");
        var requestList = requests.ToArray();
        if (requestList.Any(x => x is null || !ValidId(x.Capability) || !ValidValue(x.Value)) ||
            requestList.Select(x => x.Capability).Distinct(StringComparer.Ordinal).Count() != requestList.Length)
            throw new ArgumentException("Invalid or repeated capability.");

        using var guard = Enter();
        var journal = Read();
        if (journal.Entries.Any(e => e.Phase != GameJournalPhase.Active))
            return Result(GameRecoveryOutcome.Pending, journal);
        var existing = journal.Entries.Where(e => e.Owners.Contains(session)).ToArray();
        if (existing.Length != 0)
            return Result(existing.All(e => requestList.Any(r => r.Capability == e.Capability && r.Value == e.Applied.Value))
                && requestList.All(r => existing.Any(e => e.Capability == r.Capability) ||
                    (!journal.Entries.Any(e => e.Capability == r.Capability) && Supports(r.Capability, r.Value) &&
                     ReadBackend(r.Capability)?.Value == r.Value))
                ? GameRecoveryOutcome.AlreadyActive : GameRecoveryOutcome.Contended, journal);

        var planned = journal.Entries.ToList();
        bool changes = false;
        foreach (var request in requestList)
        {
            if (!Supports(request.Capability, request.Value))
                return Result(GameRecoveryOutcome.Contended, journal);
            var prior = ReadBackend(request.Capability);
            if (prior is null || !Supports(request.Capability, prior.Value))
                return Result(GameRecoveryOutcome.Pending, journal);
            int i = planned.FindIndex(e => e.Capability == request.Capability);
            if (i >= 0)
            {
                var old = planned[i];
                if (old.Applied.Value != request.Value || old.Applied != prior || old.Owners.Length >= MaxOwners)
                    return Result(GameRecoveryOutcome.Contended, journal);
                planned[i] = old with { Owners = [..old.Owners, session] };
                changes = true;
            }
            else if (prior.Value != request.Value)
            {
                if (planned.Count >= MaxEntries) return Result(GameRecoveryOutcome.Contended, journal);
                planned.Add(new(request.Capability, prior, new(request.Value, Guid.NewGuid()), [session], GameJournalPhase.Prepared));
                changes = true;
            }
        }

        if (!changes) return Result(GameRecoveryOutcome.AlreadyActive, journal);
        journal = journal with { Entries = [..planned] };
        Save(journal); // Batch intent, before any backend write.
        foreach (var entry in planned.Where(e => e.Phase == GameJournalPhase.Prepared))
        {
            var committed = Swap(entry.Capability, entry.Original, entry.Applied);
            if (!committed || ReadBackend(entry.Capability) != entry.Applied)
            {
                var release = MarkReleasing(journal, session);
                Save(release);
                var result = Recover(release);
                return result.Outcome == GameRecoveryOutcome.Released
                    ? result with { Outcome = GameRecoveryOutcome.RolledBack } : result;
            }
            journal = Replace(journal, entry with { Phase = GameJournalPhase.Active }, GameRecoveryOutcome.Applied);
            Save(journal);
        }
        return Result(GameRecoveryOutcome.Applied, journal);
    }

    /// <summary>Release this owner's references; only the last owner can cause a restore.</summary>
    public GameRecoveryResult End(Guid session)
    {
        if (session == Guid.Empty) throw new ArgumentException("Invalid session.");
        using var guard = Enter();
        var journal = Read();
        var release = MarkReleasing(journal, session);
        if (release != journal) Save(release);
        return Recover(release);
    }

    /// <summary>Explicit cold restart recovery after determining that no live owners remain.</summary>
    public GameRecoveryResult RecoverAll()
    {
        using var guard = Enter();
        var journal = Read();
        var release = MarkReleasing(journal, null);
        if (release != journal) Save(release);
        return Recover(release);
    }

    private GameRecoveryResult Recover(GameJournal journal)
    {
        bool conflict = false;
        foreach (var entry in journal.Entries.Where(e => e.Phase == GameJournalPhase.Releasing).Reverse())
        {
            if (!Supports(entry.Capability, entry.Original.Value) || !Supports(entry.Capability, entry.Applied.Value))
                continue;
            var actual = ReadBackend(entry.Capability);
            if (actual is null) continue;
            var restored = new GameSettingValue(entry.Original.Value, entry.RestoreStamp);
            if (actual == entry.Applied)
            {
                // Both successful writes and uncertain exceptions get observed on another pass.
                Swap(entry.Capability, entry.Applied, restored);
                actual = ReadBackend(entry.Capability);
                if (actual is null || actual == entry.Applied) continue;
            }
            bool external = actual != entry.Original && actual != restored;
            conflict |= external;
            journal = Replace(journal, entry, external ? GameRecoveryOutcome.ExternalChange : GameRecoveryOutcome.Released, remove: true);
            Save(journal);
        }
        return Result(journal.Entries.Any(e => e.Phase == GameJournalPhase.Releasing) ? GameRecoveryOutcome.Pending :
            conflict ? GameRecoveryOutcome.ExternalChange : GameRecoveryOutcome.Released, journal);
    }

    private bool Supports(string capability, string value) =>
        Attempt(() => backend.Supports(capability, value));
    private GameSettingValue? ReadBackend(string capability)
    {
        var value = Attempt(() => backend.Read(capability));
        return value is not null && ValidValue(value.Value) && value.Stamp != Guid.Empty ? value : null;
    }
    private bool Swap(string capability, GameSettingValue expected, GameSettingValue replacement) =>
        Attempt(() => backend.CompareExchange(capability, expected, replacement));

    private static T? Attempt<T>(Func<T> operation)
    {
        try { return operation(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        { return default; }
    }

    private static GameJournal MarkReleasing(GameJournal journal, Guid? session)
    {
        if (!journal.Entries.Any(e => e.Owners.Any(o => session is null || o == session))) return journal;
        return journal with { Entries = journal.Entries.Select(e =>
        {
            var owners = e.Owners.Where(o => session is not null && o != session).ToArray();
            return owners.Length == e.Owners.Length ? e : owners.Length == 0
                ? e with { Phase = GameJournalPhase.Releasing, Owners = [], RestoreStamp = Guid.NewGuid() }
                : e with { Owners = owners };
        }).ToArray() };
    }

    private static GameJournal Replace(GameJournal journal, GameJournalEntry entry, GameRecoveryOutcome outcome, bool remove = false) =>
        journal with
        {
            Entries = journal.Entries.Where(e => !remove || e.Capability != entry.Capability)
                .Select(e => e.Capability == entry.Capability ? entry : e).ToArray(),
            History = [..journal.History.TakeLast(MaxHistory - 1), new(entry.Capability, outcome, DateTimeOffset.UtcNow)]
        };

    private static GameRecoveryResult Result(GameRecoveryOutcome outcome, GameJournal journal) =>
        new(outcome, journal.Entries.Count(e => e.Phase is not GameJournalPhase.Active));

    private FileStream Enter()
    {
        WallpaperLibrary.RequireLocal(root, requireLeaf: false);
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "game-recovery.lock");
        WallpaperLibrary.RequireLocal(path, requireLeaf: false);
        return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private GameJournal Read()
    {
        WallpaperLibrary.RequireLocal(JournalPath, requireLeaf: false);
        FileStream opened;
        try { opened = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (FileNotFoundException) { return new(1, [], []); }
        using var f = opened;
        if (f.Length is < 1 or > MaxJournalBytes) throw new InvalidDataException("Invalid game recovery journal size.");
        var bytes = new byte[(int)f.Length];
        f.ReadExactly(bytes);
        if (f.ReadByte() != -1) throw new InvalidDataException("Game recovery journal grew during read.");
        GameJournal? journal;
        try { journal=JsonSerializer.Deserialize<GameJournal>(bytes,JournalFormat); }
        catch(JsonException error) { throw new InvalidDataException("Malformed or unsupported game recovery journal.",error); }
        if (journal is not { Version: 1, Entries: { Length: <= MaxEntries }, History: { Length: <= MaxHistory } } ||
            journal.Entries.Any(e => e is null || !ValidId(e.Capability) ||
                e.Original is null || e.Applied is null || !ValidValue(e.Original.Value) || !ValidValue(e.Applied.Value) ||
                e.Original.Stamp == Guid.Empty || e.Applied.Stamp == Guid.Empty || e.Original.Stamp == e.Applied.Stamp ||
                e.Original.Value == e.Applied.Value || !Enum.IsDefined(e.Phase) || e.Owners is not { Length: <= MaxOwners } ||
                e.Owners.Any(o => o == Guid.Empty) || e.Owners.Distinct().Count() != e.Owners.Length ||
                (e.Phase == GameJournalPhase.Releasing ? e.Owners.Length != 0 || e.RestoreStamp == Guid.Empty ||
                    e.RestoreStamp == e.Applied.Stamp || e.RestoreStamp == e.Original.Stamp
                    : e.Owners.Length == 0 || e.RestoreStamp != Guid.Empty) ||
                (e.Phase == GameJournalPhase.Prepared && e.Owners.Length != 1)) ||
            journal.Entries.Select(e => e.Capability).Distinct(StringComparer.Ordinal).Count() != journal.Entries.Length ||
            journal.History.Any(e => e is null || !ValidId(e.Capability) || e.Time==default ||
                e.Outcome is not (GameRecoveryOutcome.Applied or GameRecoveryOutcome.Released or GameRecoveryOutcome.ExternalChange)))
            throw new InvalidDataException("Invalid game recovery journal.");
        return journal;
    }

    private void Save(GameJournal journal)
    {
        WallpaperLibrary.RequireLocal(JournalPath, requireLeaf: false);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(journal);
        if (bytes.Length > MaxJournalBytes) throw new InvalidDataException("Game recovery journal exceeded its size limit.");
        var temp = Path.Combine(root, $"game-recovery-{Guid.NewGuid():N}.tmp");
        bool ownsTemp = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, JournalPath, overwrite: true);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp) File.Delete(temp);
        }
    }

    private static bool ValidId(string? value) => value is { Length: > 0 and <= 48 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static bool ValidValue(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
