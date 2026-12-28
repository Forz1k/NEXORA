using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

// Closed local position-only overlay. The old layout and its opt-in marker
// still exclusively authorize a desktop renderer. A legacy Locked=false is
// NOT consent to receive desktop mouse input. No paths/content/network/actions.
internal enum DesktopWidgetPositionStatus { Missing, Ready, Stale, Unavailable }
// Only NotSupportedAbsent may preserve the legacy pre-overlay canvas path.
// A busy, redirected, corrupt, inaccessible or unknown scope is never that.
internal enum DesktopWidgetPositionSupport { Supported, NotSupportedAbsent, Unavailable }
internal sealed record DesktopWidgetFileStamp(string Sha256, WindowsCatalogFile.Identity Identity);
internal sealed record DesktopWidgetPositionBaseStamp(DesktopWidgetFileStamp Layout,
    DesktopWidgetFileStamp? Marker, bool WorkerEnabled);
internal sealed record DesktopWidgetPositionBase(ImmutableArray<DesktopWidgetPlacement> Rows,
    DesktopWidgetPositionBaseStamp Stamp);
internal sealed record DesktopWidgetPositionStamp(Guid Generation, ulong Revision,
    DesktopWidgetFileStamp Base, DesktopWidgetFileStamp ExpectedMarker, DesktopWidgetFileStamp Sidecar);
internal sealed record DesktopWidgetEditTarget(string Kind, int Slot, string Display, string TargetToken);
internal sealed record DesktopWidgetPositionEntry(string Kind, int Slot, string Display, string TargetToken, int X, int Y);
internal sealed record DesktopWidgetPositionDocument(int Schema, Guid Generation, ulong Revision,
    DesktopWidgetFileStamp Base, DesktopWidgetFileStamp ExpectedMarker, bool Interactive,
    ImmutableArray<DesktopWidgetPositionEntry> Entries);
internal sealed record DesktopWidgetPositionInspection(DesktopWidgetPositionStatus Status,
    DesktopWidgetPositionBase? Base = null, DesktopWidgetFileStamp? SidecarFile = null,
    DesktopWidgetPositionSnapshot? Snapshot = null, DesktopWidgetFileStamp? MarkerFile = null);
internal sealed record DesktopWidgetPositionSnapshot(ImmutableArray<DesktopWidgetPlacement> BaseLayout,
    ImmutableArray<DesktopWidgetPlacement> EffectiveLayout, DesktopWidgetPositionStamp Stamp,
    bool Interactive, bool AuthorityCurrent, ImmutableArray<DesktopWidgetPositionEntry> Entries)
{
    internal bool CanDrag(string kind, int slot, string display, string targetToken) => Interactive && AuthorityCurrent &&
        kind == "clock" && DesktopWidgetPositionPolicy.PublicBoard(BaseLayout) &&
        BaseLayout.Any(p => p.Kind == kind && p.Slot == slot && p.Display == display && !p.Locked) &&
        Entries.Any(p => p.Kind == kind && p.Slot == slot && p.Display == display && p.TargetToken == targetToken);
}

// Pure bounded codec/policy; no OS identity simulation in the production store.
internal static class DesktopWidgetPositionPolicy
{
    internal const int MaximumBytes = 8192;
    internal static bool Hash(string? value) => value is { Length: 64 } &&
        value.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');
    internal static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));
    internal static bool PublicBoard(ImmutableArray<DesktopWidgetPlacement> rows) => !rows.IsDefault &&
        DesktopWidgetLayout.IsValid(rows.ToArray()) && !rows.Any(p => p.Kind is "note" or "photo" or "tasks");
    private static bool Display(string? value) => value is { Length: >= 12 and <= 14 } &&
        value.StartsWith(@"\\.\DISPLAY", StringComparison.Ordinal) && value[11] is >= '1' and <= '9' && value[11..].All(char.IsAsciiDigit);
    internal static bool ValidStamp(DesktopWidgetFileStamp? stamp) => stamp is not null &&
        Hash(stamp.Sha256) && stamp.Identity.FileId != 0;
    internal static bool ValidDocument(DesktopWidgetPositionDocument? doc) => doc is { Schema: 1 } &&
        doc.Generation != Guid.Empty && ValidStamp(doc.Base) && ValidStamp(doc.ExpectedMarker) &&
        !doc.Entries.IsDefault && doc.Entries.Length is > 0 and <= DesktopWidgetLayout.MaxCards &&
        doc.Entries.All(e => e is not null && e.Kind == "clock" && e.Slot is >= 0 and < DesktopWidgetLayout.MaxCards &&
            Display(e.Display) && Hash(e.TargetToken) && e.X is >= 0 and <= 100 && e.Y is >= 0 and <= 100) &&
        doc.Entries.Select(e => (e.Kind, e.Slot)).Distinct().Count() == doc.Entries.Length &&
        doc.Entries.GroupBy(e => e.Display, StringComparer.Ordinal).All(g => g.Select(e => e.TargetToken).Distinct().Count() == 1) &&
        doc.Entries.GroupBy(e => e.TargetToken, StringComparer.Ordinal).All(g => g.Select(e => e.Display).Distinct().Count() == 1);
    internal static byte[] Encode(DesktopWidgetPositionDocument doc)
    {
        if (!ValidDocument(doc)) throw new InvalidDataException("Invalid desktop positions.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, DesktopWidgetLayout.Json);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("Desktop positions size.");
        return bytes;
    }
    internal static DesktopWidgetPositionDocument Decode(byte[] bytes)
    {
        if (bytes.Length is < 2 or > MaximumBytes) throw new InvalidDataException("Desktop positions size.");
        var doc = JsonSerializer.Deserialize<DesktopWidgetPositionDocument>(bytes, DesktopWidgetLayout.Json);
        if (!ValidDocument(doc) || !bytes.AsSpan().SequenceEqual(Encode(doc!))) throw new InvalidDataException("Invalid/noncanonical desktop positions.");
        return doc!;
    }
    internal static ImmutableArray<DesktopWidgetPlacement>? Effective(DesktopWidgetPositionDocument doc, DesktopWidgetPositionBase basis)
    {
        if (!ValidDocument(doc) || basis.Stamp.Layout != doc.Base || !PublicBoard(basis.Rows)) return null;
        // Every position is attached to one exact existing *unlocked* clock
        // on its unchanged display. No arbitrary entries, creation, resize,
        // rebinding to a monitor, or private snapshot/layout mutation.
        if (doc.Entries.Any(e => !basis.Rows.Any(p => p.Kind == e.Kind && p.Slot == e.Slot && p.Display == e.Display && !p.Locked))) return null;
        return basis.Rows.Select(p => doc.Entries.FirstOrDefault(e => e.Kind == p.Kind && e.Slot == p.Slot) is { } e
            ? p with { X = e.X, Y = e.Y } : p).ToImmutableArray();
    }
    internal static DesktopWidgetPositionSnapshot? Project(DesktopWidgetPositionDocument doc,
        DesktopWidgetPositionBase basis, DesktopWidgetFileStamp sidecar)
    {
        if (!ValidStamp(sidecar) || Effective(doc, basis) is not { } rows) return null;
        var authority = basis.Stamp.WorkerEnabled && basis.Stamp.Marker == doc.ExpectedMarker;
        return new(basis.Rows, rows, new(doc.Generation, doc.Revision, doc.Base, doc.ExpectedMarker, sidecar),
            doc.Interactive, authority, doc.Entries);
    }
}

internal sealed class DesktopWidgetPositionStore
{
    internal const string FileName = "desktop-widget-positions-v1.json";
    // Same exact historical settings filenames/marker bytes, no new renderer grant.
    internal const string MarkerName = "desktop-widgets-worker-v19.txt";
    private const string MarkerPrefix = "NEXORA-WIDGETS-V19:";
    private readonly string root, basePath, markerPath, positionPath;
    internal DesktopWidgetPositionStore(string profileRoot)
    {
        if (!Path.IsPathFullyQualified(profileRoot)) throw new ArgumentException("Exact profile root required.", nameof(profileRoot));
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileRoot));
        basePath = Path.Combine(root, DesktopWidgetRollback.LayoutName);
        markerPath = Path.Combine(root, MarkerName);
        positionPath = Path.Combine(root, FileName);
    }
    internal DesktopWidgetPositionSupport ProbeSupport()
    {
        try
        {
            if(OperatingSystem.IsWindows())
            {
                string drive=Path.GetPathRoot(root)??"";
                if(drive.Length!=3||drive[1]!=':'||new DriveInfo(drive) is not {DriveType:DriveType.Fixed} disk)
                    return DesktopWidgetPositionSupport.Unavailable;
                string format=disk.DriveFormat;
                if(string.IsNullOrEmpty(format)) return DesktopWidgetPositionSupport.Unavailable;
                if(RuntimeInformation.ProcessArchitecture==Architecture.X64&&string.Equals(format,"NTFS",StringComparison.OrdinalIgnoreCase))
                {
                    using var pins=new WorkflowProfilePins(root,create:false);
                    if(!pins.Exists)return DesktopWidgetPositionSupport.Unavailable;
                    using var directory=WindowsCatalogFile.PinWorkflowDirectory(root);
                    _=WindowsCatalogFile.ReadPinnedProfileDirectoryIdentity(directory,root);
                    return DesktopWidgetPositionSupport.Supported;
                }
            }
            // Explicitly unsupported platform/known fixed volume only. Mere
            // File.Exists(false) or inaccessible/missing profile is not proof
            // of absence. Windows ancestors stay pinned through the leaf probe.
            return ConfirmUnsupportedAbsence()?DesktopWidgetPositionSupport.NotSupportedAbsent:DesktopWidgetPositionSupport.Unavailable;
        }
        catch(Exception e) when(Expected(e)){return DesktopWidgetPositionSupport.Unavailable;}
    }
    private bool ConfirmUnsupportedAbsence()
    {
        var paths=new Stack<string>();
        var handles=new Stack<SafeFileHandle>();
        try
        {
            for(string? part=root;part is not null;part=Path.GetDirectoryName(part))
            {
                if(paths.Count>=64||part.Length>1024)return false;
                paths.Push(part);
            }
            string? drive=Path.GetPathRoot(root);
            foreach(var part in paths)
            {
                var attrs=File.GetAttributes(part);
                if((attrs&FileAttributes.Directory)==0||
                    (attrs&(FileAttributes.ReparsePoint|FileAttributes.Device|FileAttributes.Offline|(FileAttributes)0x40000|(FileAttributes)0x400000))!=0)return false;
                if(OperatingSystem.IsWindows()&&!string.Equals(part,drive,StringComparison.OrdinalIgnoreCase))
                    handles.Push(WindowsCatalogFile.PinWorkflowDirectory(part));
            }
            try{_=File.GetAttributes(positionPath);return false;} // any existing leaf, even malformed/redirected, blocks fallback
            catch(FileNotFoundException){return true;}
        }
        finally{while(handles.TryPop(out var handle))handle.Dispose();}
    }
    // Both Studio and Desktop Worker use this zero-wait lease on their own STA.
    // Hold only across synchronous fixed-file operations. No arbitrary path API.
    internal static string WriterMutexName(WindowsCatalogFile.Identity id)=>$"NEXORA.DesktopWidgetPositions.v1.{id.Volume:X8}.{id.FileId:X16}";
    internal sealed class WriterLease : IDisposable
    {
        private readonly DesktopWidgetPositionStore owner;
        private readonly Mutex mutex;
        private readonly WorkflowProfilePins profilePins;
        private readonly SafeFileHandle directoryPin;
        private readonly WindowsCatalogFile.Identity profileIdentity;
        private readonly int thread = Environment.CurrentManagedThreadId;
        private bool disposed;
        private WriterLease(DesktopWidgetPositionStore owner, Mutex heldMutex, WorkflowProfilePins profilePins, SafeFileHandle directoryPin, WindowsCatalogFile.Identity identity)
        { this.owner = owner; mutex = heldMutex; this.profilePins=profilePins; this.directoryPin=directoryPin; profileIdentity=identity; }
        internal bool IsOwnedBy(DesktopWidgetPositionStore store)
        {
            if(disposed||!ReferenceEquals(owner,store)||thread!=Environment.CurrentManagedThreadId)return false;
            try{return WindowsCatalogFile.ReadPinnedProfileDirectoryIdentity(directoryPin,owner.root)==profileIdentity;}
            catch(Exception e) when(Expected(e)){return false;}
        }
        internal static WriterLease? Acquire(DesktopWidgetPositionStore owner)
        {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
            Mutex? mutex = null; WorkflowProfilePins? pins=null; SafeFileHandle? directory=null;
            try
            {
                // No alternate mutex for textual aliases of the same NTFS
                // directory, and no separate mutex for another session of the
                // same user. Keep the resolved profile chain and directory
                // pinned throughout the synchronously held writer lease.
                pins=new WorkflowProfilePins(owner.root,create:false);
                if(!pins.Exists)return null;
                directory=WindowsCatalogFile.PinWorkflowDirectory(owner.root);
                var id=WindowsCatalogFile.ReadPinnedProfileDirectoryIdentity(directory,owner.root);
                string name=WriterMutexName(id);
                mutex = new Mutex(false, name, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
                try { if (!mutex.WaitOne(0)) return null; }
                catch (AbandonedMutexException) { mutex.ReleaseMutex(); return null; }
                var lease = new WriterLease(owner, mutex, pins, directory, id); mutex = null; pins=null; directory=null; return lease;
            }
            catch (Exception e) when (Expected(e)) { return null; }
            finally { mutex?.Dispose(); directory?.Dispose(); pins?.Dispose(); }
        }
        public void Dispose()
        {
            if (disposed) return;
            if (thread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Position lease thread changed.");
            disposed = true;
            try{mutex.ReleaseMutex();}
            finally{mutex.Dispose();directoryPin.Dispose();profilePins.Dispose();}
        }
    }
    internal WriterLease? TryAcquireWriter()
    {
        // Fixed local NTFS + same-handle identity is required for actual product writes.
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
        return WriterLease.Acquire(this);
    }

    internal DesktopWidgetPositionInspection Inspect()
    {
        using var lease = TryAcquireWriter();
        return lease is null ? new(DesktopWidgetPositionStatus.Unavailable) : Inspect(lease);
    }
    internal DesktopWidgetPositionInspection Inspect(WriterLease lease)
    {
        if (!lease.IsOwnedBy(this)) return new(DesktopWidgetPositionStatus.Unavailable);
        try
        {
            using var pins = new WorkflowProfilePins(root, create: false);
            if (!pins.Exists) return new(DesktopWidgetPositionStatus.Missing);
            using var captured = Capture();
            return captured.View;
        }
        catch (Exception e) when (Expected(e)) { return new(DesktopWidgetPositionStatus.Unavailable); }
    }
    internal DesktopWidgetPositionSnapshot? Read() => Inspect().Snapshot;

    // Studio explicit activation only, after exact ordinary base/marker save
    // under the same lease. This NEVER writes those settings. New epoch on
    // each explicit configuration; stale valid sidecar can be replaced only
    // under exact file identity/CAS. Corrupt or redirected state is refused.
    internal DesktopWidgetPositionSnapshot? TryConfigure(WriterLease lease, DesktopWidgetPositionBaseStamp expectedBase,
        DesktopWidgetFileStamp? expectedSidecarFile, IReadOnlyList<DesktopWidgetEditTarget> targets)
    {
        return Write(lease, captured =>
        {
            if (captured.View.Status == DesktopWidgetPositionStatus.Unavailable ||
                captured.View.Base is not { } basis || basis.Stamp != expectedBase || !basis.Stamp.WorkerEnabled ||
                basis.Stamp.Marker is not { } marker || captured.View.SidecarFile != expectedSidecarFile ||
                captured.View.Snapshot?.Interactive == true ||
                (captured.View.Snapshot is { } saved && !saved.EffectiveLayout.SequenceEqual(basis.Rows)) ||
                !DesktopWidgetPositionPolicy.PublicBoard(basis.Rows) ||
                targets.Count is <= 0 or > DesktopWidgetLayout.MaxCards) return null;
            var entries = ImmutableArray.CreateBuilder<DesktopWidgetPositionEntry>();
            foreach (var t in targets)
            {
                if (t is null || t.Kind != "clock" || !DesktopWidgetPositionPolicy.Hash(t.TargetToken) ||
                    basis.Rows.SingleOrDefault(p => p.Kind == t.Kind && p.Slot == t.Slot && p.Display == t.Display && !p.Locked) is not { } row) return null;
                entries.Add(new(row.Kind, row.Slot, row.Display, t.TargetToken, row.X, row.Y));
            }
            var doc = new DesktopWidgetPositionDocument(1, Guid.NewGuid(), 0, basis.Stamp.Layout, marker, true, entries.ToImmutable());
            return DesktopWidgetPositionPolicy.ValidDocument(doc) ? doc : null;
        });
    }

    // Revoke edit authority without losing geometry. Studio calls before base
    // changes under the shared lease; even if those writes fail or marker is
    // revoked, exact old base may still display the committed positions.
    internal DesktopWidgetPositionSnapshot? TryDisable(WriterLease lease, DesktopWidgetPositionStamp expected) => Write(lease, captured =>
    {
        if (captured.View.Snapshot is not { } snapshot || snapshot.Stamp != expected || captured.Doc is not { } doc) return null;
        return doc.Interactive ? doc with { Generation = Guid.NewGuid(), Revision = 0, Interactive = false } : doc;
    });

    // Worker only: one exact successful user gesture, no write on any stale,
    // disabled, private, different display, invalid or locked record.
    internal DesktopWidgetPositionSnapshot? TryMove(DesktopWidgetPositionStamp expected, string kind, int slot, string display,
        string targetToken, int x, int y)
    {
        using var lease = TryAcquireWriter();
        if (lease is null || x is < 0 or > 100 || y is < 0 or > 100) return null;
        return Write(lease, captured =>
        {
            if (captured.View.Snapshot is not { } snapshot || snapshot.Stamp != expected || captured.Doc is not { } doc ||
                !snapshot.CanDrag(kind, slot, display, targetToken)) return null;
            int i = -1;
            for (int j = 0; j < doc.Entries.Length; j++) if (doc.Entries[j].Kind == kind && doc.Entries[j].Slot == slot) i = j;
            if (i < 0) return null;
            var prior = doc.Entries[i];
            if (prior.X == x && prior.Y == y) return doc;
            if (doc.Revision == ulong.MaxValue) return null;
            return doc with { Revision = checked(doc.Revision + 1), Entries = doc.Entries.SetItem(i, prior with { X = x, Y = y }) };
        });
    }

    private sealed record FileState(byte[] Bytes, DesktopWidgetFileStamp Stamp);
    private sealed class PinnedFile(FileStream stream, FileState file) : IDisposable
    {
        internal FileStream Stream { get; } = stream;
        internal FileState File { get; } = file;
        public void Dispose() => Stream.Dispose();
    }
    private sealed class Captured(PinnedFile? basis, PinnedFile? marker, FileState? prior,
        DesktopWidgetPositionDocument? doc, DesktopWidgetPositionInspection view) : IDisposable
    {
        internal PinnedFile? Basis { get; } = basis;
        internal PinnedFile? Marker { get; } = marker;
        internal FileState? Prior { get; } = prior;
        internal DesktopWidgetPositionDocument? Doc { get; } = doc;
        internal DesktopWidgetPositionInspection View { get; } = view;
        public void Dispose() { Marker?.Dispose(); Basis?.Dispose(); }
    }
    private static FileState ReadPinned(FileStream stream, string exactPath, int maximum)
    {
        var identity = WindowsCatalogFile.ReadIdentity(stream, exactPath, strictWorkflow: true)
            ?? throw new InvalidDataException("Native position file identity required.");
        if (stream.Length is < 1 || stream.Length > maximum) throw new InvalidDataException("Position file size.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.Position = 0; stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("Position file changed during read.");
        return new(bytes, new(DesktopWidgetPositionPolicy.Sha(bytes), identity));
    }
    private static PinnedFile? Pin(string path, int maximum)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var stream = WindowsCatalogFile.OpenOwnedRead(path); // no leaf reparse, deny writes/deletion
        try { return new(stream, ReadPinned(stream, path, maximum)); }
        catch { stream.Dispose(); throw; }
    }
    private static FileState? ReadPlain(string path, int maximum)
    { using var pin = Pin(path, maximum); return pin?.File; }
    private Captured Capture()
    {
        PinnedFile? basis = null, marker = null;
        try
        {
            basis = Pin(basePath, DesktopWidgetLayout.MaxBytes);
            marker = Pin(markerPath, 96);
            var prior = ReadPlain(positionPath, DesktopWidgetPositionPolicy.MaximumBytes);
            DesktopWidgetPositionBase? current = null;
            if (basis is not null)
            {
                var rows = JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(basis.File.Bytes, DesktopWidgetLayout.Json);
                if (rows is null || !DesktopWidgetLayout.IsValid(rows)) throw new InvalidDataException("Invalid saved widget layout.");
                bool enabled = marker is not null && marker.File.Bytes.AsSpan().SequenceEqual(
                    Encoding.ASCII.GetBytes(MarkerPrefix + basis.File.Stamp.Sha256)) && rows.Length > 0;
                current = new(rows.ToImmutableArray(), new(basis.File.Stamp, marker?.File.Stamp, enabled));
            }
            if (prior is null) return new(basis, marker, null, null, new(DesktopWidgetPositionStatus.Missing, current, MarkerFile: marker?.File.Stamp));
            var doc = DesktopWidgetPositionPolicy.Decode(prior.Bytes);
            if (current is null || doc.Base != current.Stamp.Layout)
                return new(basis, marker, prior, doc, new(DesktopWidgetPositionStatus.Stale, current, prior.Stamp, MarkerFile: marker?.File.Stamp));
            var effective = DesktopWidgetPositionPolicy.Project(doc, current, prior.Stamp);
            if (effective is null) throw new InvalidDataException("Position entries do not match exact local layout.");
            return new(basis, marker, prior, doc, new(DesktopWidgetPositionStatus.Ready, current, prior.Stamp, effective, marker?.File.Stamp));
        }
        catch { marker?.Dispose(); basis?.Dispose(); throw; }
    }
    private DesktopWidgetPositionSnapshot? Write(WriterLease lease, Func<Captured, DesktopWidgetPositionDocument?> plan)
    {
        if (!lease.IsOwnedBy(this)) return null;
        try
        {
            using var pins = new WorkflowProfilePins(root, create: false);
            if (!pins.Exists) return null;
            using var captured = Capture(); // pins exact base and marker during publication
            if (captured.View.Base is not { } basis || plan(captured) is not { } next) return null;
            var payload = DesktopWidgetPositionPolicy.Encode(next);
            if (captured.Prior is { } prior && prior.Bytes.AsSpan().SequenceEqual(payload)) return captured.View.Snapshot;
            // Validate codec/geometry before creating any file.
            if (DesktopWidgetPositionPolicy.Effective(next, basis) is null) return null;
            var published = Publish(captured, payload);
            return DesktopWidgetPositionPolicy.Project(next, basis, published.Stamp);
        }
        catch (Exception e) when (Expected(e)) { return null; }
    }
    private static bool Same(FileState? a, FileState? b) => a is null ? b is null : b is not null &&
        a.Stamp == b.Stamp && a.Bytes.AsSpan().SequenceEqual(b.Bytes);
    private bool CurrentPinned(PinnedFile? pin, string path, int bound) => pin is null
        ? ReadPlain(path, bound) is null : Same(pin.File, ReadPinned(pin.Stream, path, bound));
    private FileState Publish(Captured captured, byte[] payload)
    {
        string stage = Path.Combine(root, ".desktop-widget-positions-" + Guid.NewGuid().ToString("N") + ".tmp");
        WindowsCatalogFile.Identity? id = null;
        bool attempted = false, maybeRenamed = false;
        using var output = WindowsCatalogFile.CreateOwnedStage(stage);
        try
        {
            id = WindowsCatalogFile.ReadIdentity(output, stage, true) ?? throw new InvalidDataException("Stage identity required.");
            output.Write(payload); output.Flush(true);
            var expected = new FileState(payload, new(DesktopWidgetPositionPolicy.Sha(payload), id.Value));
            if (!Same(expected, ReadPinned(output, stage, DesktopWidgetPositionPolicy.MaximumBytes)) ||
                !CurrentPinned(captured.Basis, basePath, DesktopWidgetLayout.MaxBytes) ||
                !CurrentPinned(captured.Marker, markerPath, 96) ||
                !Same(captured.Prior, ReadPlain(positionPath, DesktopWidgetPositionPolicy.MaximumBytes)))
                throw new IOException("Desktop position authority changed.");
            // Source rename is on the held handle, exact fixed sibling only.
            // The profile pins and shared writer mutex serialize cooperating
            // app writers. A target path identity check is not an OS CAS against
            // non-cooperating external processes; do not claim that guarantee.
            attempted = true;
            var result = WindowsCatalogFile.RenameWidgetPositionStage(output, replace: captured.Prior is not null);
            maybeRenamed = result.Status >= 0;
            if (result.Status != 0 || result.IoStatus != 0 || !Same(expected, ReadPinned(output, positionPath, DesktopWidgetPositionPolicy.MaximumBytes)))
                throw new IOException("Desktop position publication not confirmed.");
            return expected;
        }
        finally
        {
            // Never delete a possibly renamed final object or a path belonging
            // to someone else. Uncertain publication is failure, not success.
            if (!maybeRenamed && (!attempted || (id is not null && WindowsCatalogFile.ReadIdentity(output, stage, true) == id)))
                WindowsCatalogFile.MarkDelete(output);
        }
    }
    private static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or
        JsonException or ArgumentException or NotSupportedException or InvalidOperationException or OverflowException or System.Security.SecurityException or WaitHandleCannotBeOpenedException or System.ComponentModel.Win32Exception;
}
