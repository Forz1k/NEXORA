using System.Globalization;
using System.Text;

namespace Nexora.Core;

public enum PointerTrailResult { Active, AlreadyActive, Restored, NoChange, ExternalChange, Unavailable }

public sealed class PointerTrailPreview(string directory, Func<int?> read, Func<int, bool> write)
{
    public const int PreviewValue = 4;
    private readonly string root = Path.GetFullPath(directory);
    private string Journal => Path.Combine(root, "pointer-trail-preview-v1.txt");

    private static bool Valid(int value) => value is >= 0 and <= 32;
    private static bool Same(int a, int b) => a == b || (a is 0 or 1 && b is 0 or 1);

    public PointerTrailResult Begin()
    {
        try
        {
            if (ReadSnapshot() is not null) return PointerTrailResult.Unavailable;
            if (read() is not { } before || !Valid(before)) return PointerTrailResult.Unavailable;
            if (Same(before, PreviewValue)) return PointerTrailResult.AlreadyActive;

            SaveSnapshot(before); // Persist the original before touching the live setting.
            if (read() is not { } current || !Same(current, before))
            {
                File.Delete(Journal); // This attempt did not touch Windows.
                return PointerTrailResult.ExternalChange;
            }
            if (write(PreviewValue) && read() is { } applied && Same(applied, PreviewValue))
                return PointerTrailResult.Active;

            _ = Restore();
            return PointerTrailResult.Unavailable;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { return PointerTrailResult.Unavailable; }
    }

    public PointerTrailResult Restore()
    {
        try
        {
            if (ReadSnapshot() is not { } before) return PointerTrailResult.NoChange;
            if (read() is not { } current || !Valid(current)) return PointerTrailResult.Unavailable;
            if (Same(current, before))
            {
                File.Delete(Journal);
                return PointerTrailResult.Restored;
            }
            if (!Same(current, PreviewValue))
            {
                File.Delete(Journal);
                return PointerTrailResult.ExternalChange;
            }
            if (!write(before) || read() is not { } restored || !Same(restored, before))
                return PointerTrailResult.Unavailable;
            File.Delete(Journal);
            return PointerTrailResult.Restored;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { return PointerTrailResult.Unavailable; }
    }

    private int? ReadSnapshot()
    {
        RequireLocalRoot();
        if (Directory.Exists(Journal)) throw new InvalidDataException("A directory is not a recovery entry.");
        if (!File.Exists(Journal)) return null;
        if ((File.GetAttributes(Journal) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Redirected recovery entry.");
        using var stream = File.Open(Journal, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 4 or > 5) throw new InvalidDataException("Invalid recovery entry size.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        string data = Encoding.ASCII.GetString(bytes);
        if (stream.ReadByte() != -1 || !data.StartsWith("v1:", StringComparison.Ordinal) ||
            !int.TryParse(data[3..], NumberStyles.None, CultureInfo.InvariantCulture, out int before) ||
            !Valid(before) || Same(before, PreviewValue))
            throw new InvalidDataException("Invalid recovery entry.");
        return before;
    }

    private void SaveSnapshot(int before)
    {
        Directory.CreateDirectory(root);
        RequireLocalRoot();
        string stage = Path.Combine(root, ".pointer-trail-" + Guid.NewGuid().ToString("N"));
        bool ownsStage = false;
        try
        {
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsStage = true;
                stream.Write(Encoding.ASCII.GetBytes("v1:" + before.ToString(CultureInfo.InvariantCulture)));
                stream.Flush(flushToDisk: true);
            }
            File.Move(stage, Journal, overwrite: false);
        }
        finally { if (ownsStage) File.Delete(stage); }
    }

    private void RequireLocalRoot()
    {
        if (OperatingSystem.IsWindows() && (root.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed))
            throw new InvalidDataException("Recovery requires a fixed local drive.");
        for (DirectoryInfo? path = new(root); path is not null; path = path.Parent)
            if (path.Exists && (path.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Redirected recovery storage is unsupported.");
    }
}
