using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

internal enum CatalogOutcome { Saved, Opened, Unchanged, Conflict, DuplicateName, Full, Invalid, Unavailable, RecoveryRequired }
internal sealed record SavedAppearanceSequence(Guid Id, AppearanceSequence Sequence);
internal sealed class SequenceCatalogSnapshot(string scope, string? stamp, SavedAppearanceSequence[] entries, DailyAppearanceRule? daily = null)
{
    internal string Scope { get; } = scope;
    internal string? Stamp { get; } = stamp;
    internal ReadOnlyCollection<SavedAppearanceSequence> Entries { get; } = Array.AsReadOnly(entries.ToArray());
    internal DailyAppearanceRule? Daily { get; } = daily;
}
internal sealed record SequenceCatalogResult(CatalogOutcome Outcome, SequenceCatalogSnapshot? Snapshot = null, Guid? EntryId = null);

// One app-owned JSON document; optional explicit daily review metadata, no external paths, credentials or
// permission to apply a sequence. Scope and raw-byte stamp are local CAS tokens,
// not authentication against an adversarial process in the owner's session.
internal sealed class AppearanceSequenceCatalog
{
    internal const int MaximumEntries = 32, MaximumBytes = 144 * 1024;
    internal const string FileName = "appearance-sequences.json";
    // Fixed names make interrupted publication detectable even when the live
    // file has disappeared. Never scan/clean unrelated staging files.
    internal const string PendingName = ".nexora-sequences-pending.tmp";
    internal const string BackupName = "appearance-sequences.replace-backup.json";
    internal const string RecoveryName = "appearance-sequences.recovery.json";
    internal const int MaximumRecoveryBytes = 3 * MaximumBytes + 4096;
    private sealed record EntryDocument(Guid Id, JsonElement Sequence);
    private sealed record Document(int Schema, Guid Revision, EntryDocument[] Entries);
    private sealed record ScheduledDocument(int Schema, Guid Revision, EntryDocument[] Entries, DailyAppearanceRule Daily);
    private sealed record WritePlan(CatalogOutcome Status, SavedAppearanceSequence[]? Entries = null, DailyAppearanceRule? Daily = null, Guid? EntryId = null);
    private sealed record RecoveryDocument(int Schema, Guid Transaction, string? BeforeSha256, string AfterSha256,
        byte[]? BeforeBytes, byte[] AfterBytes);
    private sealed record LocalFile(byte[] Bytes, WindowsCatalogFile.Identity? Id);
    private sealed record Live(SequenceCatalogSnapshot Snapshot, LocalFile? File);
    private sealed class PinnedFile(FileStream stream, LocalFile file) : IDisposable
    {
        internal FileStream Stream { get; } = stream;
        internal LocalFile File { get; } = file;
        public void Dispose() => Stream.Dispose();
    }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 9
    };

    private readonly string root, path, pending, backup, recovery, scope;
    private readonly Action<string, string, string?> publish;
    // The delegate is a narrow compiled test seam, not a document/UI/CLI option.
    internal AppearanceSequenceCatalog(SettingsStore profile, Action<string,string,string?>? testPublication = null)
    {
        root = Path.TrimEndingDirectorySeparator(profile.DirectoryPath);
        path = Path.Combine(root, FileName);
        pending = Path.Combine(root, PendingName);
        backup = Path.Combine(root, BackupName);
        recovery = Path.Combine(root, RecoveryName);
        scope = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        publish = testPublication ?? Publish;
    }

    // Reading never creates a directory/file or repairs corrupt/uncertain data.
    internal SequenceCatalogSnapshot? Load() => Inspect().Snapshot;
    internal SequenceCatalogResult Inspect()
    {
        try
        {
            if (HasRecoveryArtifacts()) return new(CatalogOutcome.RecoveryRequired);
            var current = ReadLive();
            return HasRecoveryArtifacts() ? new(CatalogOutcome.RecoveryRequired) : new(CatalogOutcome.Opened, current.Snapshot);
        }
        catch (Exception ex) when (StorageFailure(ex)) { return new(CatalogOutcome.Unavailable); }
    }

    internal SequenceCatalogResult Open(SequenceCatalogSnapshot expected, Guid id)
    {
        var read = Inspect();
        if (read.Snapshot is not { } current) return read;
        if (!Same(expected, current)) return new(CatalogOutcome.Conflict, current);
        return current.Entries.Any(e => e.Id == id)
            ? new(CatalogOutcome.Opened, current, id) : new(CatalogOutcome.Invalid, current);
    }

    internal SequenceCatalogResult SaveNew(SequenceCatalogSnapshot expected, AppearanceSequence sequence) =>
        Change(expected, current =>
        {
            if (current.Any(e => SameName(e.Sequence.Name, sequence.Name))) return (CatalogOutcome.DuplicateName, null);
            if (current.Length >= MaximumEntries) return (CatalogOutcome.Full, null);
            Guid id = Guid.NewGuid();
            return (CatalogOutcome.Saved, new(id, sequence));
        }, null);

    internal SequenceCatalogResult Rename(SequenceCatalogSnapshot expected, Guid id, string name) =>
        Change(expected, current =>
        {
            var entry = current.SingleOrDefault(e => e.Id == id);
            if (entry is null || AppearanceSequence.Create(name, entry.Sequence.Steps) is not { } replacement)
                return (CatalogOutcome.Invalid, null);
            if (entry.Sequence.Name == name) return (CatalogOutcome.Unchanged, entry);
            if (current.Any(e => e.Id != id && SameName(e.Sequence.Name, name))) return (CatalogOutcome.DuplicateName, null);
            return (CatalogOutcome.Saved, new(id, replacement));
        }, id);

    internal SequenceCatalogResult Remove(SequenceCatalogSnapshot expected, Guid id) =>
        Change(expected, current => current.Any(e => e.Id == id) ? (CatalogOutcome.Saved, null) : (CatalogOutcome.Invalid, null), id);

    internal SequenceCatalogResult EnableDaily(SequenceCatalogSnapshot expected, Guid id, TimeOnly time, TimeZoneInfo zone, DateTimeOffset now) =>
        ChangeDocument(expected,current =>
        {
            if(current.Daily is not null || !current.Entries.Any(e=>e.Id==id) ||
                DailyAppearanceRule.Create(id,time,zone,now) is not {} rule)return new(CatalogOutcome.Invalid);
            return new(CatalogOutcome.Saved,current.Entries.ToArray(),rule,id);
        });

    internal SequenceCatalogResult RevokeDaily(SequenceCatalogSnapshot expected) =>
        ChangeDocument(expected,current => current.Daily is null?new(CatalogOutcome.Unchanged):
            new(CatalogOutcome.Saved,current.Entries.ToArray(),null,current.Daily.EntryId));

    internal SequenceCatalogResult SuspendDaily(SequenceCatalogSnapshot expected) =>
        ChangeDocument(expected,current => current.Daily is not {Suspended:false} rule?new(CatalogOutcome.Invalid):
            new(CatalogOutcome.Saved,current.Entries.ToArray(),rule with {Suspended=true},rule.EntryId));

    // Consumption is durable before a Ready button is exposed. Competing
    // windows must win the same exact CAS; a conflict never retries a claim.
    internal SequenceCatalogResult ClaimDaily(SequenceCatalogSnapshot expected, DateTimeOffset due, TimeZoneInfo zone, TimeProvider clock) =>
        ChangeDocument(expected,current =>
        {
            if(current.Daily is not {} rule||!rule.InWindow(due,zone,clock.GetUtcNow(),claimed:false))return new(CatalogOutcome.Invalid);
            return new(CatalogOutcome.Saved,current.Entries.ToArray(),
                rule with {ConsumedThrough=DateOnly.FromDateTime(due.DateTime)},rule.EntryId);
        });

    // A real catalog edit disarms a daily rule rather than silently retargeting
    // it; no-op/failed edits leave the original bytes intact.
    private SequenceCatalogResult Change(SequenceCatalogSnapshot expected,
        Func<SavedAppearanceSequence[], (CatalogOutcome Status, SavedAppearanceSequence? Replacement)> plan, Guid? replaceId) =>
        ChangeDocument(expected,current =>
        {
            var entries=current.Entries.ToArray();
            var (status,replacement)=plan(entries);
            if(status!=CatalogOutcome.Saved)return new(status,EntryId:replacement?.Id);
            var next=replaceId is null?entries.Append(replacement!).ToArray():
                entries.Where(e=>e.Id!=replaceId||replacement is not null)
                    .Select(e=>e.Id==replaceId?replacement!:e).ToArray();
            return new(CatalogOutcome.Saved,next,null,replacement?.Id);
        });

    // All catalog writers take the same nonblocking named lease per canonical
    // profile path in this session. The existing ordinary Studio is a singleton.
    // Re-read raw content before publication, including after staging/flush.
    private SequenceCatalogResult ChangeDocument(SequenceCatalogSnapshot expected, Func<SequenceCatalogSnapshot,WritePlan> plan)
    {
        bool started = false;
        try
        {
            if (expected.Scope != scope) return new(CatalogOutcome.Conflict);
            string mutexName = "NEXORA.AppearanceCatalog.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
            using var lease = new Mutex(false, mutexName);
            try
            {
                if (!lease.WaitOne(0)) return new(CatalogOutcome.Unavailable);
            }
            catch (AbandonedMutexException) { lease.ReleaseMutex(); return new(CatalogOutcome.Unavailable); }
            try
            {
                if (HasRecoveryArtifacts()) return new(CatalogOutcome.RecoveryRequired);
                var current = ReadLive();
                if (!Same(expected, current.Snapshot)) return new(CatalogOutcome.Conflict, current.Snapshot);

                var change=plan(current.Snapshot);
                if(change.Status!=CatalogOutcome.Saved)return new(change.Status,current.Snapshot,change.EntryId);
                byte[] data=Encode(change.Entries!,change.Daily);
                var updated = Decode(data);
                Directory.CreateDirectory(root);
                WallpaperLibrary.RequireLocal(path, requireLeaf: false);
                if (HasRecoveryArtifacts()) return new(CatalogOutcome.RecoveryRequired);
                var staged = CreateFile(pending, data, () => started = true);
                var rechecked = ReadLive();
                if (!SameLive(current, rechecked))
                {
                    // This is the single known pre-publication conflict path.
                    // It may remove only the exact stage this attempt created.
                    DeleteOwned(pending, staged, MaximumBytes);
                    started = false;
                    return InspectConflict(rechecked);
                }
                if (Exists(backup) || Exists(recovery)) return new(CatalogOutcome.RecoveryRequired);

                // ReplaceFileW is not failure-atomic (notably 1176/1177).
                // Before calling it, persist independently recoverable exact
                // old/new bytes; existence of any fixed artifact blocks reload.
                byte[] guard = JsonSerializer.SerializeToUtf8Bytes(new RecoveryDocument(1, Guid.NewGuid(),
                    current.Snapshot.Stamp, updated.Stamp!, current.File?.Bytes, data), Json);
                if (guard.Length > MaximumRecoveryBytes) throw new InvalidDataException("Recovery size.");
                var marker = CreateFile(recovery, guard, () => started = true);
                if (!SameLive(current, ReadLive()) || Exists(backup)) return new(CatalogOutcome.RecoveryRequired);
                VerifyFile(pending, staged, MaximumBytes);
                VerifyFile(recovery, marker, MaximumRecoveryBytes);
                publish(pending, path, current.File is null ? null : backup);

                // Keep the new live file pinned against writes/replacement on
                // Windows while verifying and cleaning the owned artifacts.
                // Any missing/mismatched file or uncertain publication retains
                // the guard and every surviving copy; no retry or repair.
                using var committed = ReadPinned(path, MaximumBytes);
                if (!Matches(staged, committed.File) || Exists(pending)) return new(CatalogOutcome.RecoveryRequired);
                VerifyFile(recovery, marker, MaximumRecoveryBytes);
                if (current.File is { } prior) DeleteOwned(backup, prior, MaximumBytes);
                else if (Exists(backup)) return new(CatalogOutcome.RecoveryRequired);
                DeleteOwned(recovery, marker, MaximumRecoveryBytes); // guard is last
                started = false;
                return new(CatalogOutcome.Saved, updated, change.EntryId);
            }
            finally { lease.ReleaseMutex(); }
        }
        catch (Exception ex) when (StorageFailure(ex))
        {
            // After a stage exists, even an IO failure before/after Replace is
            // uncertain to the caller. Never delete its possible sole copy.
            if (started) return new(CatalogOutcome.RecoveryRequired);
            var observed = Inspect();
            return new(observed.Outcome == CatalogOutcome.RecoveryRequired ? CatalogOutcome.RecoveryRequired : CatalogOutcome.Unavailable);
        }
    }

    private SequenceCatalogResult InspectConflict(Live rechecked) => HasRecoveryArtifacts()
        ? new(CatalogOutcome.RecoveryRequired) : new(CatalogOutcome.Conflict, rechecked.Snapshot);

    private bool HasRecoveryArtifacts()
    {
        WallpaperLibrary.RequireLocal(root, requireLeaf: false);
        return Exists(pending) || Exists(backup) || Exists(recovery);
    }

    private static bool Exists(string file)
    {
        try { _ = File.GetAttributes(file); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private Live ReadLive()
    {
        WallpaperLibrary.RequireLocal(path, requireLeaf: false);
        if (!Exists(path)) return new(new(scope, null, []), null);
        using var input = ReadPinned(path, MaximumBytes);
        return new(Decode(input.File.Bytes), input.File);
    }

    private static LocalFile CreateFile(string file, byte[] data, Action created)
    {
        WallpaperLibrary.RequireLocal(file, requireLeaf: false);
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        created();
        var id = WindowsCatalogFile.ReadIdentity(stream, file);
        stream.Write(data);
        stream.Flush(flushToDisk: true);
        return new(data, id);
    }

    private static PinnedFile ReadPinned(string file, int maximumBytes, bool deleting = false)
    {
        WallpaperLibrary.RequireLocal(file);
        if ((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0)
            throw new InvalidDataException("Not an ordinary catalog file.");
        FileStream stream = deleting && OperatingSystem.IsWindows() ? WindowsCatalogFile.OpenForDelete(file) :
            new(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var id = WindowsCatalogFile.ReadIdentity(stream, file);
            if (stream.Length is < 2 || stream.Length > maximumBytes) throw new InvalidDataException("Catalog size.");
            byte[] bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Catalog changed during read.");
            WallpaperLibrary.RequireLocal(file);
            return new(stream, new(bytes, id));
        }
        catch { stream.Dispose(); throw; }
    }

    private static void VerifyFile(string file, LocalFile expected, int limit)
    {
        using var actual = ReadPinned(file, limit);
        if (!Matches(expected, actual.File)) throw new InvalidDataException("Catalog publication identity changed.");
    }

    private static void DeleteOwned(string file, LocalFile expected, int limit)
    {
        // Windows opens the exact file with DELETE access and no sharing, then
        // marks that verified handle for deletion, never an unchecked path.
        using (var actual = ReadPinned(file, limit, deleting: true))
        {
            if (!Matches(expected, actual.File)) throw new InvalidDataException("Catalog recovery identity changed.");
            if (OperatingSystem.IsWindows()) WindowsCatalogFile.MarkDelete(actual.Stream);
        }
        if (!OperatingSystem.IsWindows()) { WallpaperLibrary.RequireLocal(file); File.Delete(file); }
        if (Exists(file)) throw new IOException("Catalog artifact was not removed.");
    }

    private static bool Matches(LocalFile a, LocalFile b) => a.Id == b.Id && a.Bytes.AsSpan().SequenceEqual(b.Bytes);
    private static bool SameLive(Live a, Live b) => Same(a.Snapshot, b.Snapshot) &&
        (a.File is null ? b.File is null : b.File is not null && Matches(a.File, b.File));
    private static void Publish(string stage, string destination, string? oldBackup)
    {
        if (oldBackup is null) File.Move(stage, destination); // first save never overwrites a concurrent creation
        else File.Replace(stage, destination, oldBackup); // preserve old data on the same volume
    }

    private SequenceCatalogSnapshot Decode(byte[] bytes)
    {
        if (bytes.Length is < 2 or > MaximumBytes) throw new InvalidDataException("Catalog size.");
        _ = AppearanceSequence.StrictUtf8.GetCharCount(bytes);
        using var root=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=9});
        if(root.RootElement.ValueKind!=JsonValueKind.Object||
            !root.RootElement.TryGetProperty("schema",out var schema)||schema.ValueKind!=JsonValueKind.Number||
            !schema.TryGetInt32(out int version))throw new InvalidDataException("Unsupported catalog schema.");
        Document? document;
        DailyAppearanceRule? daily=null;
        if(version==1)document=JsonSerializer.Deserialize<Document>(bytes,Json);
        else if(version==2)
        {
            var scheduled=JsonSerializer.Deserialize<ScheduledDocument>(bytes,Json);
            if(scheduled?.Daily is not {IsValid:true} rule)throw new InvalidDataException("Invalid daily review rule.");
            daily=rule;document=new Document(scheduled.Schema,scheduled.Revision,scheduled.Entries);
        }
        else throw new InvalidDataException("Unsupported catalog schema.");
        if(document is not {Entries.Length: <= MaximumEntries} || document.Revision==Guid.Empty)
            throw new InvalidDataException("Unsupported catalog schema.");
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<SavedAppearanceSequence>(document.Entries.Length);
        foreach (var e in document.Entries)
        {
            if (e is null || e.Id == Guid.Empty || !ids.Add(e.Id) || e.Sequence.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Invalid catalog identity.");
            var sequence = AppearanceSequence.Import(AppearanceSequence.StrictUtf8.GetBytes(e.Sequence.GetRawText()));
            if (sequence is null || !names.Add(sequence.Name.Normalize(NormalizationForm.FormC)))
                throw new InvalidDataException("Invalid or duplicate catalog sequence.");
            entries.Add(new(e.Id, sequence));
        }
        if(daily is not null&&!ids.Contains(daily.EntryId))throw new InvalidDataException("Unknown daily review target.");
        return new(scope,Convert.ToHexString(SHA256.HashData(bytes)),entries.ToArray(),daily);
    }

    private static byte[] Encode(SavedAppearanceSequence[] entries,DailyAppearanceRule? daily)
    {
        var records=entries.Select(e=>
        {
            using var document=JsonDocument.Parse(e.Sequence.Export());
            return new EntryDocument(e.Id,document.RootElement.Clone());
        }).ToArray();
        // Keep the exact legacy format until explicitly creating a schedule;
        // revocation/ordinary catalog edits restore the original schema.
        return daily is null?JsonSerializer.SerializeToUtf8Bytes(new Document(1,Guid.NewGuid(),records),Json):
            JsonSerializer.SerializeToUtf8Bytes(new ScheduledDocument(2,Guid.NewGuid(),records,daily),Json);
    }

    private static bool Same(SequenceCatalogSnapshot a, SequenceCatalogSnapshot b) => a.Scope == b.Scope && a.Stamp == b.Stamp;
    private static bool SameName(string a, string b) =>
        string.Equals(a.Normalize(NormalizationForm.FormC), b.Normalize(NormalizationForm.FormC), StringComparison.OrdinalIgnoreCase);
    private static bool StorageFailure(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or
        JsonException or ArgumentException or NotSupportedException or WaitHandleCannotBeOpenedException or System.Security.SecurityException;
}
