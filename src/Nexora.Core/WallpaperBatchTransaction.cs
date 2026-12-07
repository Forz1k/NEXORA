using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nexora.Core;

public interface IWallpaperBatchDesktop : IWallpaperDesktop
{
    string[] ActiveDisplayIds();
}

public sealed record WallpaperBatchTarget(DesktopWallpaperState Existing, string ProposedPath);
public sealed record WallpaperBatchRecord(int Version, string Operation, string[] Displays);
public sealed record WallpaperBatchRecovery(int Restored, int Remaining);
public enum WallpaperBatchStatus { Applied, NoChange, AlreadyPending, Unsupported, Stale, Partial }

/// <summary>Reversible, explicit one-image-per-display plans; not used by automatic backgrounds.</summary>
public sealed class WallpaperBatchTransaction(IWallpaperBatchDesktop desktop, WallpaperBatchStore batch)
{
    public WallpaperBatchStatus Apply(IReadOnlyCollection<WallpaperBatchTarget> targets)
    {
        if (batch.Read() is not null) return WallpaperBatchStatus.AlreadyPending;
        if (targets.Count is < 2 or > 8 || targets.Any(t => t.Existing is not { IsRestorable: true, Path.Length: > 0 } ||
            !WallpaperBatchStore.ValidDisplay(t.Existing.DisplayId) || !Path.IsPathFullyQualified(t.ProposedPath)))
            return WallpaperBatchStatus.Unsupported;

        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var target in targets)
            if (!expected.TryAdd(target.Existing.DisplayId, target.Existing.Path!)) return WallpaperBatchStatus.Unsupported;
        if (!Matches(expected)) return WallpaperBatchStatus.Stale;
        var changed = targets.Where(t => !Same(t.Existing.Path, t.ProposedPath)).OrderBy(t => t.Existing.DisplayId, StringComparer.Ordinal).ToArray();
        if (changed.Length == 0) return WallpaperBatchStatus.NoChange;

        // The operation and every selected baseline must be persisted before the first desktop write.
        var record = batch.Begin(changed.Select(t => t.Existing.DisplayId).ToArray());
        var prepared = new List<(WallpaperUndoStore Store, WallpaperUndoRecord Undo)>();
        bool writeAttempted = false;
        try
        {
            foreach (var target in changed)
            {
                var store = batch.ForDisplay(record, target.Existing.DisplayId);
                prepared.Add((store, store.Prepare(target.Existing.DisplayId, target.Existing.Path!, target.ProposedPath)));
            }
            foreach (var (store, undo) in prepared)
            {
                if (!Matches(expected) || !store.OriginalUnchanged(undo) || !store.AppliedUnchanged(undo))
                    return writeAttempted ? WallpaperBatchStatus.Partial : WallpaperBatchStatus.Stale;
                writeAttempted = true;
                desktop.Set(undo.DisplayId, undo.AppliedPath);
                expected[undo.DisplayId] = undo.AppliedPath;
                if (!Matches(expected) || !store.AppliedUnchanged(undo)) return WallpaperBatchStatus.Partial;
            }
            return WallpaperBatchStatus.Applied;
        }
        finally
        {
            // If preparation failed, no desktop write happened, so these copies need not remain pending.
            // After any possible write, even if the native provider threw, do not discard evidence.
            if (!writeAttempted)
            {
                foreach (var (store, undo) in prepared) store.Finish(undo, keepBackup: false);
                batch.Complete(record);
            }
        }
    }

    public WallpaperBatchRecovery RestoreAvailable()
    {
        var record = batch.Read();
        if (record is null) return new(0, 0);
        int restored = 0, remaining = 0;
        foreach (string display in record.Displays)
        {
            var store = batch.ForDisplay(record, display);
            try
            {
                if (store.Read() is null) continue;
                var outcome = new WallpaperTransaction(desktop, store).Restore();
                if (outcome == WallpaperOperation.Restored) restored++;
                else if (outcome != WallpaperOperation.NoBackup) remaining++;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or
                InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.ExternalException or JsonException)
            {
                remaining++;
            }
        }
        if (remaining == 0) batch.Complete(record);
        return new(restored, remaining);
    }

    public WallpaperOperation RestoreConfirmedDisplay(DesktopWallpaperState acknowledged)
    {
        var record = batch.Read();
        if (record is null || !record.Displays.Contains(acknowledged.DisplayId, StringComparer.Ordinal))
            return WallpaperOperation.NoBackup;
        var store = batch.ForDisplay(record, acknowledged.DisplayId);
        var outcome = new WallpaperTransaction(desktop, store).RestoreAfterConfirmation(acknowledged);
        if (outcome == WallpaperOperation.Restored &&
            record.Displays.All(id => batch.ForDisplay(record, id).Read() is null))
            batch.Complete(record);
        return outcome;
    }

    private bool Matches(Dictionary<string, string> expected)
    {
        string[] active = desktop.ActiveDisplayIds();
        if (active.Length != expected.Count || active.Distinct(StringComparer.Ordinal).Count() != active.Length ||
            active.Any(display => !expected.ContainsKey(display))) return false;
        foreach (var pair in expected)
        {
            var actual = desktop.Read(pair.Key);
            if (actual is not { IsRestorable: true } || actual.DisplayId != pair.Key || !Same(actual.Path, pair.Value)) return false;
        }
        return true;
    }

    private static bool Same(string? a, string? b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

public sealed class WallpaperBatchStore(string directory)
{
    private readonly string root = Path.GetFullPath(directory);
    private string Marker => Path.Combine(root, "batch-pending.json");

    public WallpaperBatchRecord? Read()
    {
        WallpaperLibrary.RequireLocal(Marker, requireLeaf: false);
        if (!File.Exists(Marker)) return null;
        using var stream = new FileStream(Marker, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 2 or > 16384) throw new InvalidDataException("Wallpaper batch marker size is invalid.");
        var result = JsonSerializer.Deserialize<WallpaperBatchRecord>(stream);
        if (result is not { Version: 1, Displays.Length: >= 1 and <= 8 } ||
            !Guid.TryParseExact(result.Operation, "N", out _) || result.Displays.Any(id => !ValidDisplay(id)) ||
            result.Displays.Distinct(StringComparer.Ordinal).Count() != result.Displays.Length)
            throw new InvalidDataException("Unknown wallpaper batch marker.");
        return result;
    }

    public WallpaperBatchRecord Begin(string[] changed)
    {
        if (Read() is not null) throw new InvalidOperationException("Resolve the current wallpaper batch first.");
        if (changed.Length is < 1 or > 8 || changed.Any(id => !ValidDisplay(id)) ||
            changed.Distinct(StringComparer.Ordinal).Count() != changed.Length)
            throw new InvalidDataException("Invalid wallpaper batch selection.");
        Directory.CreateDirectory(root);
        WallpaperLibrary.RequireLocal(root);
        if (Directory.EnumerateDirectories(root, "batch-*", SearchOption.TopDirectoryOnly).Take(4).Count() >= 4)
            throw new InvalidDataException("Retained multi-display snapshots filled the local rollback storage.");
        var result = new WallpaperBatchRecord(1, Guid.NewGuid().ToString("N"), (string[])changed.Clone());
        string staging = Path.Combine(root, ".pending-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, result);
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, Marker);
        }
        finally { File.Delete(staging); }
        return result;
    }

    public WallpaperUndoStore ForDisplay(WallpaperBatchRecord record, string displayId) =>
        new(DisplayDirectory(record, displayId));

    public void Complete(WallpaperBatchRecord record)
    {
        var current = Read();
        if (current is null || current.Operation != record.Operation ||
            !current.Displays.SequenceEqual(record.Displays, StringComparer.Ordinal))
            throw new InvalidOperationException("Wallpaper batch changed before cleanup.");
        if (current.Displays.Any(id => ForDisplay(current, id).Read() is not null))
            throw new InvalidOperationException("Cannot discard an unresolved snapshot.");
        File.Delete(Marker);
        foreach (string id in current.Displays) RemoveEmpty(DisplayDirectory(current, id));
        RemoveEmpty(OperationDirectory(current));
    }

    private static void RemoveEmpty(string folder)
    {
        if (!Directory.Exists(folder)) return;
        WallpaperLibrary.RequireLocal(folder);
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    private string OperationDirectory(WallpaperBatchRecord record)
    {
        if (!Guid.TryParseExact(record.Operation, "N", out _)) throw new InvalidDataException("Invalid batch identifier.");
        return Path.Combine(root, "batch-" + record.Operation);
    }

    private string DisplayDirectory(WallpaperBatchRecord record, string displayId)
    {
        if (!ValidDisplay(displayId) || !record.Displays.Contains(displayId, StringComparer.Ordinal))
            throw new InvalidDataException("Unknown batch display.");
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(displayId)));
        return Path.Combine(OperationDirectory(record), "display-" + digest);
    }

    internal static bool ValidDisplay(string? id) =>
        id is { Length: > 0 and <= 512 } && !id.StartsWith('@') && !id.Any(char.IsControl);
}
