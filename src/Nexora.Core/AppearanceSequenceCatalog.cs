using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

internal enum CatalogOutcome { Saved, Opened, Unchanged, Conflict, DuplicateName, Full, Invalid, Unavailable }
internal sealed record SavedAppearanceSequence(Guid Id, AppearanceSequence Sequence);
internal sealed class SequenceCatalogSnapshot(string scope, string? stamp, SavedAppearanceSequence[] entries)
{
    internal string Scope { get; } = scope;
    internal string? Stamp { get; } = stamp;
    internal ReadOnlyCollection<SavedAppearanceSequence> Entries { get; } = Array.AsReadOnly(entries.ToArray());
}
internal sealed record SequenceCatalogResult(CatalogOutcome Outcome, SequenceCatalogSnapshot? Snapshot = null, Guid? EntryId = null);

// One app-owned JSON document; no external paths, plans, triggers, credentials or
// permission to apply a sequence. Scope and raw-byte stamp are local CAS tokens,
// not authentication against an adversarial process in the owner's session.
internal sealed class AppearanceSequenceCatalog
{
    internal const int MaximumEntries = 32, MaximumBytes = 144 * 1024;
    internal const string FileName = "appearance-sequences.json";
    private sealed record EntryDocument(Guid Id, JsonElement Sequence);
    private sealed record Document(int Schema, Guid Revision, EntryDocument[] Entries);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 9
    };

    private readonly string root, path, scope;
    internal AppearanceSequenceCatalog(SettingsStore profile)
    {
        root = Path.TrimEndingDirectorySeparator(profile.DirectoryPath);
        path = Path.Combine(root, FileName);
        scope = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    }

    // Reading never creates a directory/file, repairs corrupt data or discovers
    // extra files. Only an explicit mutation can persist a valid catalog.
    internal SequenceCatalogSnapshot? Load()
    {
        try { return ReadCurrent(); }
        catch (Exception ex) when (StorageFailure(ex)) { return null; }
    }

    internal SequenceCatalogResult Open(SequenceCatalogSnapshot expected, Guid id)
    {
        var current = Load();
        if (current is null) return new(CatalogOutcome.Unavailable);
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

    // All catalog writers take the same nonblocking named lease per canonical
    // profile path in this session. The existing ordinary Studio is a singleton.
    // Re-read raw content before publication, including after staging/flush.
    private SequenceCatalogResult Change(SequenceCatalogSnapshot expected,
        Func<SavedAppearanceSequence[], (CatalogOutcome Status, SavedAppearanceSequence? Replacement)> plan, Guid? replaceId)
    {
        string? pending = null;
        bool created = false;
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
                var current = ReadCurrent();
                if (!Same(expected, current)) return new(CatalogOutcome.Conflict, current);

                var entries = current.Entries.ToArray();
                var (status, replacement) = plan(entries);
                if (status != CatalogOutcome.Saved) return new(status, current, replacement?.Id);
                var next = replaceId is null
                    ? entries.Append(replacement!).ToArray()
                    : entries.Where(e => e.Id != replaceId || replacement is not null)
                        .Select(e => e.Id == replaceId ? replacement! : e).ToArray();
                byte[] data = Encode(next);
                // The exact serialized replacement itself must meet the reader's
                // limits before touching disk. Each write gets a fresh revision.
                var updated = Decode(data);
                Directory.CreateDirectory(root);
                WallpaperLibrary.RequireLocal(path, requireLeaf: false);
                pending = Path.Combine(root, ".nexora-sequences-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    WindowsLocalReadPath.Check(stream, pending);
                    stream.Write(data);
                    stream.Flush(flushToDisk: true);
                }
                var rechecked = ReadCurrent();
                if (!Same(current, rechecked)) return new(CatalogOutcome.Conflict, rechecked);
                WallpaperLibrary.RequireLocal(pending);
                if (current.Stamp is null) File.Move(pending, path); // first save never overwrites a concurrent creation
                else File.Replace(pending, path, null); // same-directory atomic replacement; no additional user files
                created = false;
                return new(CatalogOutcome.Saved, updated, replacement?.Id);
            }
            finally { lease.ReleaseMutex(); }
        }
        catch (Exception ex) when (StorageFailure(ex)) { return new(CatalogOutcome.Unavailable); }
        finally
        {
            // Only our uniquely created staging file, not stray files left by
            // another process or an interrupted earlier run.
            if (created && pending is not null)
                try { WallpaperLibrary.RequireLocal(pending, requireLeaf: false); File.Delete(pending); }
                catch (Exception ex) when (StorageFailure(ex)) { }
        }
    }

    private SequenceCatalogSnapshot ReadCurrent()
    {
        WallpaperLibrary.RequireLocal(path, requireLeaf: false);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return new(scope, null, []); }
        catch (DirectoryNotFoundException) { return new(scope, null, []); }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new InvalidDataException("Not an ordinary catalog file.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        WindowsLocalReadPath.Check(stream, path);
        if (stream.Length is < 2 or > MaximumBytes) throw new InvalidDataException("Catalog size.");
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Catalog changed during read.");
        WallpaperLibrary.RequireLocal(path);
        return Decode(bytes);
    }

    private SequenceCatalogSnapshot Decode(byte[] bytes)
    {
        if (bytes.Length is < 2 or > MaximumBytes) throw new InvalidDataException("Catalog size.");
        _ = AppearanceSequence.StrictUtf8.GetCharCount(bytes);
        var document = JsonSerializer.Deserialize<Document>(bytes, Json);
        if (document is not { Schema: 1, Entries.Length: <= MaximumEntries } || document.Revision == Guid.Empty)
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
        return new(scope, Convert.ToHexString(SHA256.HashData(bytes)), entries.ToArray());
    }

    private static byte[] Encode(SavedAppearanceSequence[] entries) =>
        JsonSerializer.SerializeToUtf8Bytes(new Document(1, Guid.NewGuid(), entries.Select(e =>
        {
            using var document = JsonDocument.Parse(e.Sequence.Export());
            return new EntryDocument(e.Id, document.RootElement.Clone());
        }).ToArray()), Json);

    private static bool Same(SequenceCatalogSnapshot a, SequenceCatalogSnapshot b) => a.Scope == b.Scope && a.Stamp == b.Stamp;
    private static bool SameName(string a, string b) =>
        string.Equals(a.Normalize(NormalizationForm.FormC), b.Normalize(NormalizationForm.FormC), StringComparison.OrdinalIgnoreCase);
    private static bool StorageFailure(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or
        JsonException or ArgumentException or NotSupportedException or WaitHandleCannotBeOpenedException or System.Security.SecurityException;
}
