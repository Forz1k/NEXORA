using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;

namespace Nexora.Core;

internal enum DesktopNoteStatus { Hidden, Unavailable, Stale, Snapshot }
internal sealed record DesktopNoteSnapshot(int Schema, string Text, long IssuedUnixMs, long IssuedTick, string LayoutSha256);
internal readonly record struct DesktopNoteReading(DesktopNoteStatus Status, DesktopNoteSnapshot? Data = null)
{
    internal const long LifetimeMs = 300_000;

    internal long Remaining(long utc, long tick, long issuedAfter)
    {
        if (Status != DesktopNoteStatus.Snapshot || Data is not { } note || utc < 0 || tick < 0 ||
            note.IssuedTick <= issuedAfter || utc < note.IssuedUnixMs || tick < note.IssuedTick) return 0;
        long age = utc - note.IssuedUnixMs, elapsed = tick - note.IssuedTick;
        return age >= LifetimeMs || elapsed >= LifetimeMs || Math.Abs(age - elapsed) > 30_000
            ? 0 : LifetimeMs - Math.Max(age, elapsed);
    }

    internal DesktopNoteReading At(long utc, long tick, long issuedAfter) =>
        Status == DesktopNoteStatus.Snapshot && Remaining(utc, tick, issuedAfter) == 0 ? new(DesktopNoteStatus.Stale) : this;
}

/// <summary>Fixed, bounded, owner-selected local transport; never opens the Studio note board.</summary>
internal sealed class DesktopNoteStore(string directory)
{
    internal const string FileName = "desktop-note-snapshot-v1.json";
    internal const int MaximumCharacters = 120, MaximumLines = 4;
    private const int MaxBytes = 2048;
    private static readonly byte[] Disabled = "disabled"u8.ToArray();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string root = Path.GetFullPath(directory);
    private string SnapshotPath => Path.Combine(root, FileName);
    private string LayoutPath => Path.Combine(root, DesktopWidgetRollback.LayoutName);

    internal static bool ValidText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaximumCharacters ||
            text.Count(c => c == '\n') >= MaximumLines) return false;
        // Reject unpaired surrogates, control and explicit bidi/format overrides. Plain
        // Unicode letters, marks and emoji are allowed; only LF is a line separator.
        try { _ = Utf8.GetByteCount(text); }
        catch (EncoderFallbackException) { return false; }
        foreach (Rune rune in text.EnumerateRunes())
            if (rune.Value != '\n' && Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or
                UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return false;
        return true;
    }

    private static bool Valid(DesktopNoteSnapshot? note) => note is { Schema: 1, IssuedUnixMs: >= 0 and <= 253402300799999,
        IssuedTick: >= 0, LayoutSha256.Length: 64 } && ValidText(note.Text) &&
        note.LayoutSha256.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');

    private static bool HasNoteCard(byte[] layout)
    {
        if (layout.Length is <= 0 or > DesktopWidgetLayout.MaxBytes) return false;
        var rows = JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(layout, DesktopWidgetLayout.Json);
        return rows is not null && DesktopWidgetLayout.IsValid(rows) && rows.Any(p => p.Kind == "note");
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static bool Same(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);
    private sealed record LocalFile(byte[] Bytes, WindowsCatalogFile.Identity? Id);
    private static bool SameFile(LocalFile? a, LocalFile? b) => a is null ? b is null : b is not null && a.Id == b.Id && Same(a.Bytes,b.Bytes);

    private LocalFile? Read(string path, int bound)
    {
        WidgetBoardStore.RequireUnredirected(root);
        FileAttributes attrs;
        try { attrs = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0)
            throw new InvalidDataException("A plain profile file is required.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return ReadPinned(stream, path, bound);
    }

    private static LocalFile ReadPinned(FileStream stream, string path, int bound)
    {
        var id = WindowsCatalogFile.ReadIdentity(stream, path);
        if (stream.Length is <= 0 || stream.Length > bound) throw new InvalidDataException("Profile file size invalid.");
        var bytes = new byte[(int)stream.Length];
        stream.Position = 0;
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Profile file changed during read.");
        return new(bytes, id);
    }

    internal void Publish(byte[] exactLayout, string text, long utc, long tick)
    {
        if (!HasNoteCard(exactLayout)) throw new InvalidDataException("No selected note card.");
        var note = new DesktopNoteSnapshot(1, text, utc, tick, Hash(exactLayout));
        if (!Valid(note)) throw new InvalidDataException("Invalid note snapshot.");
        WidgetBoardStore.RequireUnredirected(root);
        // Deny layout writes/deletion while the new snapshot is committed on Windows.
        if ((File.GetAttributes(LayoutPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0)
            throw new InvalidDataException("A plain layout is required.");
        using var layoutPin = new FileStream(LayoutPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var layout = ReadPinned(layoutPin, LayoutPath, DesktopWidgetLayout.MaxBytes);
        if (!Same(exactLayout, layout.Bytes)) throw new InvalidDataException("The selected saved desktop layout changed.");
        var prior = Read(SnapshotPath, MaxBytes);
        Replace(JsonSerializer.SerializeToUtf8Bytes(note, DesktopWidgetLayout.Json), prior,
            () => SameFile(layout, ReadPinned(layoutPin, LayoutPath, DesktopWidgetLayout.MaxBytes)));
    }

    internal void Revoke()
    {
        var prior = Read(SnapshotPath, MaxBytes);
        if (prior is null || prior.Bytes.AsSpan().SequenceEqual(Disabled)) return;
        Replace(Disabled, prior, () => true);
    }

    private void Replace(byte[] payload, LocalFile? prior, Func<bool> stillPermitted)
    {
        if (payload.Length > MaxBytes) throw new InvalidDataException("Snapshot size.");
        string stage = Path.Combine(root, ".desktop-note-" + Guid.NewGuid().ToString("N") + ".tmp");
        WidgetBoardStore.RequireUnredirected(root);
        bool windows = OperatingSystem.IsWindows(), published = false, renameAttempted = false, verified = false, writeStarted = false;
        WindowsCatalogFile.Identity? stageId = null;
        using var output = windows ? WindowsCatalogFile.CreateOwnedStage(stage) :
            new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var id = stageId = WindowsCatalogFile.ReadIdentity(output, stage);
            writeStarted = true;
            output.Write(payload);
            output.Flush(true);
            if (!stillPermitted() || !SameFile(prior, Read(SnapshotPath, MaxBytes)) ||
                !SameFile(new(payload,id), ReadPinned(output,stage,MaxBytes)))
                throw new IOException("Note publication changed externally.");
            WidgetBoardStore.RequireUnredirected(root);
            // Fixed destination only. The Windows source handle denies write and
            // delete sharing, so a different stage cannot be substituted. Exact prior
            // checks are not an OS-level adversarial compare-and-swap of destination.
            if (windows)
            {
                renameAttempted = true;
                var result = WindowsCatalogFile.RenameNoteStage(output, FileName, replace: prior is not null);
                // A success or indeterminate nonnegative status may have renamed
                // the handle; never delete it as a stage in that case.
                published = result.Status >= 0;
                if (result.Status != 0 || result.IoStatus != 0)
                    throw new IOException($"Note stage rename not confirmed ({result.Status:X8}/{result.IoStatus:X8}).");
            }
            else { File.Move(stage, SnapshotPath, overwrite: prior is not null); published = true; } // isolated portable tests
            if (!SameFile(new(payload,id), ReadPinned(output, SnapshotPath, MaxBytes)))
                throw new IOException("Note publication identity changed.");
            verified = true;
        }
        finally
        {
            if (!verified)
            {
                try
                {
                    // A nonconfirmed native rename might already have made the
                    // exact new owned object final. While this write handle is
                    // still held, cooperating note readers cannot open it. Clear
                    // its content, never delete an uncertain final. If redaction
                    // itself fails the caller receives failure, not success.
                    if (writeStarted)
                    {
                        output.Position=0;output.SetLength(0);output.Write(Disabled);output.Flush(true);
                    }
                }
                finally
                {
                    if (!published)
                    {
                        // No name-based deletion on target Windows. Never mark
                        // a potentially renamed final object for deletion.
                        if (windows)
                        {
                            if (!renameAttempted || (stageId is not null && WindowsCatalogFile.ReadIdentity(output,stage) == stageId))
                                WindowsCatalogFile.MarkDelete(output);
                        }
                        else { output.Dispose(); WidgetBoardStore.RequireUnredirected(root); File.Delete(stage); }
                    }
                }
            }
        }
    }

    internal DesktopNoteReading ReadForLayout(byte[] expected)
    {
        try
        {
            if (!HasNoteCard(expected)) return new(DesktopNoteStatus.Hidden);
            var bytes = Read(SnapshotPath, MaxBytes)?.Bytes;
            if (bytes is null || bytes.AsSpan().SequenceEqual(Disabled)) return new(DesktopNoteStatus.Hidden);
            var note = JsonSerializer.Deserialize<DesktopNoteSnapshot>(bytes, DesktopWidgetLayout.Json);
            if (!Valid(note)) return new(DesktopNoteStatus.Unavailable);
            if (note!.LayoutSha256 != Hash(expected) || !Same(expected, Read(LayoutPath, DesktopWidgetLayout.MaxBytes)?.Bytes))
                return new(DesktopNoteStatus.Stale);
            return new(DesktopNoteStatus.Snapshot, note);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { return new(DesktopNoteStatus.Unavailable); }
    }
}

/// <summary>Uses the existing board cadence, never revives a prior renderer's private note.</summary>
internal sealed class DesktopNotePoller(Func<DesktopNoteReading> read, long createdTick)
{
    internal const long MinimumReadIntervalMs = 5000;
    private long issuedAfter = createdTick;
    private long? lastRead, lastObserved;
    private DesktopNoteReading cached = new(DesktopNoteStatus.Hidden);
    internal int Reads { get; private set; }

    internal void Invalidate(long tick)
    {
        issuedAfter = Math.Max(issuedAfter, Math.Max(tick, lastObserved ?? 0));
        cached = new(DesktopNoteStatus.Hidden);
        lastRead = null;
        lastObserved = tick;
    }

    internal DesktopNoteReading Observe(long utc, long tick)
    {
        if (lastObserved is long prior && tick < prior) Invalidate(prior);
        lastObserved = tick;
        bool observedFile = lastRead is null || tick - lastRead >= MinimumReadIntervalMs;
        if (observedFile)
        {
            lastRead = tick;
            Reads++;
            cached = read();
        }
        bool heldText = cached.Status == DesktopNoteStatus.Snapshot;
        cached = cached.At(utc, tick, issuedAfter);
        if (cached.Status != DesktopNoteStatus.Snapshot && (observedFile || heldText))
            issuedAfter = Math.Max(issuedAfter, tick); // stale/invalid data cannot revive after a clock correction
        return cached;
    }

    internal void RequestRead() => lastRead = null;
    internal long Remaining(long utc, long tick) => cached.Remaining(utc, tick, issuedAfter);
}
