namespace Nexora.Core;

public static class ModeProfileFiles
{
    public static ModeProfile? Import(string selectedPath) =>
        ReadLocalJson(selectedPath,ModeProfileDocument.MaximumBytes) is { } data ? ModeProfileDocument.Read(data) : null;

    internal static byte[]? ReadLocalJson(string selectedPath, int maximumBytes)
    {
        try
        {
            string target = ResolveLocalTarget(selectedPath);
            if ((File.GetAttributes(target) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
            using var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < 2 || stream.Length > maximumBytes) return null;
            byte[] data = new byte[maximumBytes + 1];
            int length = 0;
            while (length < data.Length)
            {
                int read = stream.Read(data, length, data.Length - length);
                if (read == 0) break;
                length += read;
            }
            return length is >= 2 && length <= maximumBytes ? data[..length] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    public static bool ExportNew(string selectedPath, ModeProfile profile)
    {
        try { return ModeProfileDocument.Write(profile) is { } data && ExportNewJson(selectedPath,data,ModeProfileDocument.MaximumBytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    internal static bool ExportNewJson(string selectedPath, byte[] data, int maximumBytes)
    {
        string? pending = null;
        bool created = false;
        try
        {
            if (data.Length < 2 || data.Length > maximumBytes) return false;
            string target = ResolveLocalTarget(selectedPath);
            if (File.Exists(target) || Directory.Exists(target)) return false;
            pending = Path.Combine(Path.GetDirectoryName(target)!, $".nexora-profile-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(pending, target); // no overwrite, including a target created during the export.
            created = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
        finally
        {
            if (created && pending is not null)
                try { File.Delete(pending); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string ResolveLocalTarget(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Select an absolute local path.", nameof(path));
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full)!;
        if (OperatingSystem.IsWindows() && (root.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable)))
            throw new ArgumentException("Select a local drive.", nameof(path));

        if (!full.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(full).Contains(':'))
            throw new ArgumentException("Select a JSON file.", nameof(path));
        string? parent = Path.GetDirectoryName(full);
        if (parent is null) throw new ArgumentException("No containing directory.", nameof(path));
        for (DirectoryInfo? part = new(parent); part is not null; part = part.Parent)
            if ((part.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Linked folders are not supported.", nameof(path));
        return full;
    }
}
