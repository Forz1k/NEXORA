using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

/// <summary>A frozen, lossless V19 layout copy. This does not read or write runtime opt-in, or restore the active profile.</summary>
public static class DesktopWidgetRollback
{
    public const string LayoutName = "desktop-widgets-v1.json";
    public const string SnapshotName = "desktop-widgets-v19-rollback.json";
    // V19 rejects any unrecognized property, even Slot/Panel/Font with zero values.
    private sealed record V19Card(string Kind, string Display, int X, int Y, int Scale = 100, bool Locked = false);
    private static readonly JsonSerializerOptions V19Json = new()
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    internal static bool IsV19Readable(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > DesktopWidgetLayout.MaxBytes) return false;
        try
        {
            var cards = JsonSerializer.Deserialize<V19Card[]>(bytes, V19Json);
            return cards is { Length: <= DesktopWidgetLayout.MaxCards } &&
                cards.All(p => p is not null &&
                    p.Kind is ("clock" or "calendar" or "disk" or "cpu" or "ram" or "uptime" or "summary" or "network" or "gpu" or "vram") &&
                    p.Scale is (80 or 100 or 125) && p.Display is { Length: > 0 and <= 128 } &&
                    p.X is >= 0 and <= 100 && p.Y is >= 0 and <= 100) &&
                cards.Select(p => p.Kind).Distinct(StringComparer.Ordinal).Count() == cards.Length;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Call before explicitly saving an incompatible layout; the live file is never rewritten by this helper.</summary>
    public static void PreserveBeforeWrite(string profile, byte[]? current, ReadOnlySpan<byte> next)
    {
        if (IsV19Readable(next)) return;
        // An older V20 may already have overwritten V19. Never invent its prior layout
        // or silently project Slot/Panel/Font away. Nothing is lost by editing it again.
        if (current is not null && !IsV19Readable(current)) return;
        string root = Path.GetFullPath(profile);
        WidgetBoardStore.RequireUnredirected(root);
        var onDisk = ReadPlain(Path.Combine(root, LayoutName));
        if ((onDisk is null) != (current is null) ||
            (onDisk is not null && !onDisk.AsSpan().SequenceEqual(current!)))
            throw new IOException("Desktop layout changed before the rollback copy.");
        string snapshot = Path.Combine(root, SnapshotName);
        if (ReadPlain(snapshot) is { } existing)
        {
            if (!IsV19Readable(existing)) throw new InvalidDataException("The existing V19 rollback copy is not readable.");
            return;
        }
        // No old layout means no V19 widgets. Save the valid equivalent empty array,
        // not an invented set of defaults. If a file existed preserve its exact bytes.
        var payload = current ?? "[]"u8.ToArray();
        WriteNew(snapshot, payload);
    }

    public enum CopySource { CurrentCompatible, FrozenRollback }
    public sealed record ExportCopy(byte[] Bytes, CopySource Source);

    /// <summary>Read only; does not create a profile, enable a backend, or edit the active layout.</summary>
    public static ExportCopy? ReadExportCopy(string profile)
    {
        string root = Path.GetFullPath(profile);
        WidgetBoardStore.RequireUnredirected(root);
        try
        {
            if (ReadPlain(Path.Combine(root, LayoutName)) is { } current && IsV19Readable(current))
                return new(current, CopySource.CurrentCompatible);
        }
        catch (InvalidDataException) { /* A malformed current layout must not hide an intact frozen copy. */ }
        if (ReadPlain(Path.Combine(root, SnapshotName)) is { } saved && IsV19Readable(saved))
            return new(saved, CopySource.FrozenRollback);
        return null;
    }

    /// <summary>Explicit export to a new file outside the active profile, never a restore.</summary>
    public static void ExportToNewFile(string profile, string outputPath, ExportCopy copy)
    {
        if (!IsV19Readable(copy.Bytes)) throw new InvalidDataException("Not a V19 desktop layout.");
        string root = Path.GetFullPath(profile);
        string output = Path.GetFullPath(outputPath);
        var relative = Path.GetRelativePath(root, output);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!Path.IsPathFullyQualified(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, comparison))
            throw new IOException("Export outside the active profile.");
        WidgetBoardStore.RequireUnredirected(Path.GetDirectoryName(output)!);
        WriteNew(output,copy.Bytes);
    }

    private static byte[]? ReadPlain(string path)
    {
        try
        {
            var kind = File.GetAttributes(path);
            if ((kind & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Only a plain local layout file is allowed.");
            using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if (stream.Length is <= 0 or > DesktopWidgetLayout.MaxBytes) throw new InvalidDataException("Invalid layout length.");
            byte[] data = new byte[(int)stream.Length];
            stream.ReadExactly(data);
            if (stream.ReadByte() != -1) throw new IOException("Layout changed during the read.");
            return data;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void WriteNew(string path, byte[] payload)
    {
        string staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool ownStage = false;
        try
        {
            using (var stream = new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                ownStage = true;
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }
            File.Move(staged,path,overwrite:false);
        }
        finally
        {
            if (ownStage)
            {
                try { File.Delete(staged); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
