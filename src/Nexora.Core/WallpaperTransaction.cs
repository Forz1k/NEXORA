using System.Security.Cryptography;
using System.Text.Json;

namespace Nexora.Core;

public sealed record DesktopWallpaperState(string DisplayId, string? Path, bool IsRestorable, int? Position = null);
public sealed record WallpaperUndoRecord(int Version, string DisplayId, string PreviousPath, string PreviousSha256,
    string BackupName, string AppliedPath, string? AppliedSha256 = null);

public interface IWallpaperDesktop
{
    DesktopWallpaperState? Read(string displayId);
    void Set(string displayId, string localPath);
    // The Windows adapter overrides this to narrow the race with a final same-COM
    // session check. IDesktopWallpaper itself cannot provide atomic compare-and-set.
    bool TrySet(DesktopWallpaperState expected, string localPath)
    {
        if (!WallpaperTransaction.SameState(expected, Read(expected.DisplayId))) return false;
        Set(expected.DisplayId, localPath);
        return true;
    }
}

public enum WallpaperOperation
{
    Applied, Restored, NoChange, NoBackup, Unsupported, Stale, PendingRecovery, ExternalChange
}

/// <summary>Preparation is durable before the desktop may change. Never overwrites an external change.</summary>
public sealed class WallpaperTransaction(IWallpaperDesktop desktop, WallpaperUndoStore undo)
{
    public WallpaperOperation Apply(DesktopWallpaperState expected, string image)
    {
        if (undo.Read() is not null) return WallpaperOperation.PendingRecovery;
        if (expected is not { IsRestorable: true, Path: { Length: > 0 } previous } || !Path.IsPathFullyQualified(image))
            return WallpaperOperation.Unsupported;
        if (Same(previous, image)) return WallpaperOperation.NoChange;
        if (!SameState(expected, desktop.Read(expected.DisplayId))) return WallpaperOperation.Stale;
        var record = undo.Prepare(expected.DisplayId, previous, image);
        if (!SameState(expected, desktop.Read(expected.DisplayId)) || !undo.OriginalUnchanged(record) || !undo.AppliedUnchanged(record))
        {
            undo.Finish(record, keepBackup: false);
            return WallpaperOperation.Stale;
        }

        if (!desktop.TrySet(expected, record.AppliedPath))
        {
            undo.Finish(record, keepBackup: false);
            return WallpaperOperation.Stale;
        }
        var actual = desktop.Read(expected.DisplayId);
        return SameState(expected with { Path = record.AppliedPath }, actual) && undo.AppliedUnchanged(record)
            ? WallpaperOperation.Applied : WallpaperOperation.PendingRecovery;
    }

    public WallpaperOperation Restore()
    {
        var record = undo.Read();
        if (record is null) return WallpaperOperation.NoBackup;
        var actual = desktop.Read(record.DisplayId);
        if (actual is not { IsRestorable: true }) return WallpaperOperation.Unsupported;
        string backup = undo.GetVerifiedBackup(record);
        if (Same(actual.Path, backup))
        {
            undo.Finish(record, keepBackup: true);
            return WallpaperOperation.Restored;
        }
        if (Same(actual.Path, record.PreviousPath) && undo.OriginalUnchanged(record))
        {
            undo.Finish(record, keepBackup: false);
            return WallpaperOperation.Restored;
        }
        if (!Same(actual.Path, record.AppliedPath)) return WallpaperOperation.ExternalChange;
        return WriteRestore(record, actual, requireAppliedHash: true);
    }

    /// <summary>Separate user command: restore a known snapshot only after acknowledging the current wallpaper.</summary>
    public WallpaperOperation RestoreAfterConfirmation(DesktopWallpaperState acknowledged)
    {
        var record = undo.Read();
        if (record is null) return WallpaperOperation.NoBackup;
        if (!acknowledged.IsRestorable || acknowledged.DisplayId != record.DisplayId)
            return WallpaperOperation.Unsupported;
        if (!SameState(acknowledged, desktop.Read(record.DisplayId))) return WallpaperOperation.Stale;
        return WriteRestore(record, acknowledged);
    }

    private WallpaperOperation WriteRestore(WallpaperUndoRecord record, DesktopWallpaperState actual,
        bool requireAppliedHash = false)
    {
        bool usingBackup;
        using (var held = undo.PinVerifiedRestore(record, out usingBackup))
        {
            // Keep the hashed source read-only until Windows confirms the assignment.
            string restorePath = held.Name;
            if (!SameState(actual, desktop.Read(record.DisplayId))) return WallpaperOperation.Stale;
            if (requireAppliedHash && !undo.AppliedUnchanged(record)) return WallpaperOperation.ExternalChange;
            if (!desktop.TrySet(actual, restorePath)) return WallpaperOperation.Stale;
            if (!SameState(actual with { Path = restorePath }, desktop.Read(record.DisplayId)))
                return WallpaperOperation.PendingRecovery;
        }
        undo.Finish(record, keepBackup: usingBackup);
        return WallpaperOperation.Restored;
    }

    public static bool SameState(DesktopWallpaperState a, DesktopWallpaperState? b) =>
        b is { IsRestorable: true } && a.DisplayId.Equals(b.DisplayId, StringComparison.Ordinal) &&
        (a.Position is null || a.Position == b.Position) && Same(a.Path, b.Path);

    private static bool Same(string? a, string? b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

public sealed class WallpaperUndoStore(string directory)
{
    private const int MaxBackupBytes = 32 * 1024 * 1024;
    private readonly string root = Path.GetFullPath(directory);
    private string Journal => Path.Combine(root, "wallpaper-undo.json");

    public WallpaperUndoRecord? Read()
    {
        WallpaperLibrary.RequireLocal(Journal, requireLeaf: false);
        if (!File.Exists(Journal)) return null;
        byte[] bytes = ReadBounded(Journal, 8192);
        var record = JsonSerializer.Deserialize<WallpaperUndoRecord>(bytes);
        if (record is null || record.Version is not (1 or 2) ||
            (record.Version == 1 ? record.AppliedSha256 is not null : !ValidHash(record.AppliedSha256)) ||
            string.IsNullOrWhiteSpace(record.DisplayId) ||
            record.DisplayId.Length > 512 || record.DisplayId.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(record.PreviousPath ?? "") || !Path.IsPathFullyQualified(record.AppliedPath ?? "") ||
            !ValidHash(record.PreviousSha256) || !ValidBackupName(record.BackupName))
            throw new InvalidDataException("Wallpaper undo journal is not valid.");
        return record;
    }

    public WallpaperUndoRecord Prepare(string display, string prior, string intended)
    {
        if (Read() is not null) throw new InvalidOperationException("The previous wallpaper operation needs attention.");
        if (string.IsNullOrWhiteSpace(display) || display.Length > 512 || display.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(prior) || !Path.IsPathFullyQualified(intended))
            throw new InvalidDataException("Invalid wallpaper state.");
        string appliedHash = Hash(ReadBounded(intended, WallpaperLibrary.MaxFileBytes));
        byte[] data = ReadBounded(prior, MaxBackupBytes);
        string extension = PhotoExtension(data);
        Directory.CreateDirectory(root);
        WallpaperLibrary.RequireLocal(root);
        int existing = Directory.EnumerateFiles(root, "backup-*", SearchOption.TopDirectoryOnly).Take(8).Count();
        if (existing >= 8) throw new InvalidDataException("The local rollback storage is full.");
        string name = "backup-" + Guid.NewGuid().ToString("N") + extension;
        var record = new WallpaperUndoRecord(2, display, prior, Hash(data), name, intended, appliedHash);
        string journalDraft = Path.Combine(root, ".journal-" + Guid.NewGuid().ToString("N"));
        string backup = BackupPath(name);
        try
        {
            WriteNew(backup, data);
            WriteNew(journalDraft, JsonSerializer.SerializeToUtf8Bytes(record));
            File.Move(journalDraft, Journal);
        }
        catch
        {
            File.Delete(backup);
            throw;
        }
        finally { File.Delete(journalDraft); }
        return record;
    }

    public bool OriginalUnchanged(WallpaperUndoRecord record) =>
        MatchesHash(record.PreviousPath, MaxBackupBytes, record.PreviousSha256);

    // Old journals without an applied digest remain readable, but cannot authorize automatic restore.
    public bool AppliedUnchanged(WallpaperUndoRecord record) =>
        record.AppliedSha256 is { } hash && MatchesHash(record.AppliedPath, WallpaperLibrary.MaxFileBytes, hash);

    private static bool MatchesHash(string path, int maxBytes, string expected)
    {
        try { return Hash(ReadBounded(path, maxBytes)) == expected; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    public string GetVerifiedBackup(WallpaperUndoRecord record)
    {
        string backup = BackupPath(record.BackupName);
        if (Hash(ReadBounded(backup, MaxBackupBytes)) != record.PreviousSha256)
            throw new InvalidDataException("The rollback image is damaged.");
        return backup;
    }

    // Returns a live read handle through the actual native call and readback.
    // Always verify the backup as well: an edited journal/copy must not be used.
    public FileStream PinVerifiedRestore(WallpaperUndoRecord record, out bool usingBackup)
    {
        FileStream backup = Pin(BackupPath(record.BackupName), record.PreviousSha256)
            ?? throw new InvalidDataException("The rollback image is damaged.");
        try
        {
            FileStream? original = Pin(record.PreviousPath, record.PreviousSha256);
            usingBackup = original is null;
            if (original is null) return backup;
            backup.Dispose();
            return original;
        }
        catch
        {
            backup.Dispose();
            throw;
        }
    }

    private static FileStream? Pin(string path, string expected)
    {
        FileStream? opened = null;
        try
        {
            WallpaperLibrary.RequireLocal(path);
            opened = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Hash(ReadBounded(opened, MaxBackupBytes)) != expected)
                throw new InvalidDataException("The rollback image changed.");
            return opened;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            opened?.Dispose();
            return null;
        }
    }

    public void Finish(WallpaperUndoRecord record, bool keepBackup)
    {
        if (Read() != record) throw new InvalidOperationException("The wallpaper undo journal changed.");
        File.Delete(Journal);
        if (!keepBackup)
        {
            string backup = BackupPath(record.BackupName);
            WallpaperLibrary.RequireLocal(backup, requireLeaf: false);
            File.Delete(backup);
        }
    }

    private string BackupPath(string name)
    {
        if (!ValidBackupName(name)) throw new InvalidDataException("Invalid wallpaper backup path.");
        return Path.Combine(root, name);
    }

    private static bool ValidBackupName(string? name) =>
        name is { Length: 43 } && name.StartsWith("backup-", StringComparison.Ordinal) &&
        Guid.TryParseExact(name.AsSpan(7, 32), "N", out _) && name[39..] is ".png" or ".jpg" or ".bmp";

    private static bool ValidHash(string? value) => value is { Length: 64 } && value.AsSpan().IndexOfAnyExcept("0123456789ABCDEF".AsSpan()) < 0;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static byte[] ReadBounded(string path, int max)
    {
        WallpaperLibrary.RequireLocal(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ReadBounded(stream, max);
    }

    private static byte[] ReadBounded(FileStream stream, int max)
    {
        long length = stream.Length;
        if (length <= 0 || length > max) throw new InvalidDataException("File size is outside the rollback limit.");
        var data = new byte[(int)length];
        stream.ReadExactly(data);
        if (stream.ReadByte() != -1) throw new InvalidDataException("File changed during rollback capture.");
        return data;
    }

    private static string PhotoExtension(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> png = [137, 80, 78, 71, 13, 10, 26, 10];
        if (data.StartsWith(png)) return ".png";
        if (data.Length >= 4 && data[0] == 255 && data[1] == 216 && data[2] == 255) return ".jpg";
        if (data.Length >= 14 && data.StartsWith("BM"u8)) return ".bmp";
        throw new InvalidDataException("Windows wallpaper does not have a supported static image format.");
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}
