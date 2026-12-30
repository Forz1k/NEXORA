using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

// Closed-purpose internal transaction storage. No caller-supplied filename,
// external import/export path, permission to act, or automatic recovery.
internal enum CatalogPurpose { Appearance, Workflow, Standby }
internal sealed record CatalogVersion(string Scope,string? Stamp,WindowsCatalogFile.Identity? FileId);
internal sealed record CatalogStoreResult<T>(CatalogOutcome Outcome,T? Snapshot=null,Guid? EntryId=null) where T:class;
internal sealed record CatalogWrite(CatalogOutcome Status,byte[]? Bytes=null,Guid? EntryId=null);

// Shared exact-byte V31 transaction; the codecs remain separate. Existing
// appearance filenames, mutex, schema and recovery bytes stay unchanged.
internal sealed class FixedCatalogStore<T> where T:class
{
    private sealed record RecoveryDocument(int Schema, Guid Transaction, string? BeforeSha256, string AfterSha256,
        byte[]? BeforeBytes, byte[] AfterBytes);
    private sealed record LocalFile(byte[] Bytes, WindowsCatalogFile.Identity? Id);
    private sealed record Live(T Snapshot,LocalFile? File);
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
    private readonly string root,path,pending,backup,recovery,scope,mutexPrefix;
    private readonly int maximumBytes,maximumRecoveryBytes;
    private readonly CatalogPurpose purpose;
    private readonly Func<CatalogVersion,byte[]?,T> decode;
    private readonly Func<T,CatalogVersion> versionOf;
    private readonly Action<string,string,string?> publish;

    internal FixedCatalogStore(SettingsStore profile,CatalogPurpose purpose,Func<CatalogVersion,byte[]?,T> decode,
        Func<T,CatalogVersion> versionOf,Action<string,string,string?>? testPublication=null)
    {
        this.purpose=purpose;this.decode=decode;this.versionOf=versionOf;
        var names=purpose switch
        {
            CatalogPurpose.Appearance=>(AppearanceSequenceCatalog.FileName,AppearanceSequenceCatalog.PendingName,AppearanceSequenceCatalog.BackupName,AppearanceSequenceCatalog.RecoveryName,AppearanceSequenceCatalog.MaximumBytes,"NEXORA.AppearanceCatalog.v1."),
            CatalogPurpose.Workflow=>(WorkflowCatalog.FileName,WorkflowCatalog.PendingName,WorkflowCatalog.BackupName,WorkflowCatalog.RecoveryName,WorkflowCatalog.MaximumBytes,"NEXORA.WorkflowCatalog.v1."),
            CatalogPurpose.Standby=>(StandbyStore.FileName,StandbyStore.PendingName,StandbyStore.BackupName,StandbyStore.RecoveryName,StandbyStore.MaximumBytes,"NEXORA.Standby.v1."),
            _=>throw new ArgumentOutOfRangeException(nameof(purpose))
        };
        root=Path.TrimEndingDirectorySeparator(profile.DirectoryPath);
        path=Path.Combine(root,names.Item1);pending=Path.Combine(root,names.Item2);backup=Path.Combine(root,names.Item3);recovery=Path.Combine(root,names.Item4);
        maximumBytes=names.Item5;maximumRecoveryBytes=3*maximumBytes+4096;mutexPrefix=names.Item6;
        scope=OperatingSystem.IsWindows()?path.ToUpperInvariant():path;publish=testPublication??Publish;
    }

    internal CatalogStoreResult<T> Inspect()
    {
        try
        {
            using var pins=PinProfile(create:false);
            if(pins is {Exists:false})return new(CatalogOutcome.Opened,Empty());
            if (HasRecoveryArtifacts()) return new(CatalogOutcome.RecoveryRequired);
            var current=ReadLive();
            return HasRecoveryArtifacts()?new(CatalogOutcome.RecoveryRequired):new(CatalogOutcome.Opened,current.Snapshot);
        }
        catch(Exception ex) when(StorageFailure(ex)){return new(CatalogOutcome.Unavailable);}
    }

    internal T? Load()=>Inspect().Snapshot;
    internal bool Same(CatalogVersion a,CatalogVersion b)=>a.Scope==b.Scope&&a.Stamp==b.Stamp&&
        (purpose==CatalogPurpose.Appearance||a.FileId==b.FileId);
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private T Decode(byte[] bytes, WindowsCatalogFile.Identity? id)=>decode(new(scope,Hash(bytes),id),bytes);

    // Workflow profile paths get stronger Windows ancestor pins throughout
    // the transaction. Existing appearance behavior deliberately unchanged.
    private T Empty()=>decode(new(scope,null,null),null);
    private WorkflowProfilePins? PinProfile(bool create)
    {
        if(purpose==CatalogPurpose.Appearance)return null;
        return new WorkflowProfilePins(root,create);
    }

    // All catalog writers take the same nonblocking named lease per canonical
    // profile path in this session. The existing ordinary Studio is a singleton.
    // Re-read raw content before publication, including after staging/flush.
    internal CatalogStoreResult<T> Change(CatalogVersion expected, Func<T,CatalogWrite> plan)
    {
        bool started = false;
        try
        {
            if (expected.Scope != scope) return new(CatalogOutcome.Conflict);
            string mutexName = mutexPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
            using var lease = new Mutex(false, mutexName);
            try
            {
                if (!lease.WaitOne(0)) return new(CatalogOutcome.Unavailable);
            }
            catch (AbandonedMutexException) { lease.ReleaseMutex(); return new(CatalogOutcome.Unavailable); }
            try
            {
                using var readPin = PinProfile(create:false);
                bool absent=readPin is {Exists:false};
                if (!absent&&HasRecoveryArtifacts()) return new(CatalogOutcome.RecoveryRequired);
                var current=absent?new Live(Empty(),null):ReadLive();
                if (!Same(expected, versionOf(current.Snapshot))) return new(CatalogOutcome.Conflict, current.Snapshot);

                var change=plan(current.Snapshot);
                if(change.Status!=CatalogOutcome.Saved)return new(change.Status,current.Snapshot,change.EntryId);
                byte[] data=change.Bytes!;
                if (data.Length is < 2 || data.Length > maximumBytes) throw new InvalidDataException("Catalog size.");
                _ = Decode(data, null); // validate exact serialized payload before creating files
                if (purpose==CatalogPurpose.Appearance) Directory.CreateDirectory(root);
                using var writePin = PinProfile(create:true);
                WallpaperLibrary.RequireLocal(path, requireLeaf: false);
                if (HasRecoveryArtifacts()) return new(CatalogOutcome.RecoveryRequired);
                if (purpose!=CatalogPurpose.Appearance&&!SameLive(current,ReadLive()))return new(CatalogOutcome.Conflict);
                var staged = CreateFile(pending, data, () => started = true);
                var rechecked = ReadLive();
                if (!SameLive(current, rechecked))
                {
                    // This is the single known pre-publication conflict path.
                    // It may remove only the exact stage this attempt created.
                    DeleteOwned(pending, staged, maximumBytes);
                    started = false;
                    return InspectConflict(rechecked);
                }
                if (Exists(backup) || Exists(recovery)) return new(CatalogOutcome.RecoveryRequired);

                // ReplaceFileW is not failure-atomic (notably 1176/1177).
                // Before calling it, persist independently recoverable exact
                // old/new bytes; existence of any fixed artifact blocks reload.
                byte[] guard = JsonSerializer.SerializeToUtf8Bytes(new RecoveryDocument(1, Guid.NewGuid(),
                    versionOf(current.Snapshot).Stamp, Hash(data), current.File?.Bytes, data), Json);
                if (guard.Length > maximumRecoveryBytes) throw new InvalidDataException("Recovery size.");
                var marker = CreateFile(recovery, guard, () => started = true);
                if (!SameLive(current, ReadLive()) || Exists(backup)) return new(CatalogOutcome.RecoveryRequired);
                VerifyFile(pending, staged, maximumBytes);
                VerifyFile(recovery, marker, maximumRecoveryBytes);
                publish(pending, path, current.File is null ? null : backup);

                // Keep the new live file pinned against writes/replacement on
                // Windows while verifying and cleaning the owned artifacts.
                // Any missing/mismatched file or uncertain publication retains
                // the guard and every surviving copy; no retry or repair.
                using var committed = ReadPinned(path, maximumBytes);
                if (!Matches(staged, committed.File) || Exists(pending)) return new(CatalogOutcome.RecoveryRequired);
                VerifyFile(recovery, marker, maximumRecoveryBytes);
                if (current.File is { } prior) DeleteOwned(backup, prior, maximumBytes);
                else if (Exists(backup)) return new(CatalogOutcome.RecoveryRequired);
                DeleteOwned(recovery, marker, maximumRecoveryBytes); // guard is last
                started = false;
                return new(CatalogOutcome.Saved, Decode(data, committed.File.Id), change.EntryId);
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

    private CatalogStoreResult<T> InspectConflict(Live rechecked) => HasRecoveryArtifacts()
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
        if (!Exists(path)) return new(Empty(),null);
        using var input = ReadPinned(path, maximumBytes);
        return new(Decode(input.File.Bytes,input.File.Id), input.File);
    }

    private LocalFile CreateFile(string file, byte[] data, Action created)
    {
        WallpaperLibrary.RequireLocal(file, requireLeaf: false);
        using var stream = purpose!=CatalogPurpose.Appearance&&OperatingSystem.IsWindows()?WindowsCatalogFile.CreateOwnedStage(file):
            new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        created();
        var id = WindowsCatalogFile.ReadIdentity(stream,file,purpose!=CatalogPurpose.Appearance);
        stream.Write(data);
        stream.Flush(flushToDisk: true);
        return new(data, id);
    }

    private PinnedFile ReadPinned(string file, int maximumBytes, bool deleting = false)
    {
        WallpaperLibrary.RequireLocal(file);
        if ((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0)
            throw new InvalidDataException("Not an ordinary catalog file.");
        FileStream stream = deleting && OperatingSystem.IsWindows() ? WindowsCatalogFile.OpenForDelete(file) :
            purpose!=CatalogPurpose.Appearance && OperatingSystem.IsWindows()?WindowsCatalogFile.OpenOwnedRead(file):
            new(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var id = WindowsCatalogFile.ReadIdentity(stream,file,purpose!=CatalogPurpose.Appearance);
            if (stream.Length is < 2 || stream.Length > maximumBytes) throw new InvalidDataException("Catalog size.");
            byte[] bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Catalog changed during read.");
            WallpaperLibrary.RequireLocal(file);
            return new(stream, new(bytes, id));
        }
        catch { stream.Dispose(); throw; }
    }

    private void VerifyFile(string file, LocalFile expected, int limit)
    {
        using var actual = ReadPinned(file, limit);
        if (!Matches(expected, actual.File)) throw new InvalidDataException("Catalog publication identity changed.");
    }

    private void DeleteOwned(string file, LocalFile expected, int limit)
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
    private bool SameLive(Live a, Live b) => Same(versionOf(a.Snapshot), versionOf(b.Snapshot)) &&
        (a.File is null ? b.File is null : b.File is not null && Matches(a.File, b.File));
    private static void Publish(string stage, string destination, string? oldBackup)
    {
        if (oldBackup is null) File.Move(stage, destination); // first save never overwrites a concurrent creation
        else File.Replace(stage, destination, oldBackup); // preserve old data on the same volume
    }


    private static bool StorageFailure(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or
        JsonException or ArgumentException or NotSupportedException or WaitHandleCannotBeOpenedException or System.Security.SecurityException;
}
