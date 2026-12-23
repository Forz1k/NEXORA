namespace Nexora.Core;

/// <summary>A static wallpaper that can be reapplied without selecting a different image.</summary>
public sealed class StaticBackdropRefresh
{
    private readonly DesktopWallpaperState state;
    private readonly int position;
    private readonly FileStamp stamp;
    private sealed record FileStamp(long Length, DateTime CreatedUtc, DateTime ModifiedUtc);

    private StaticBackdropRefresh(DesktopWallpaperState state, int position, FileStamp stamp)
    {
        this.state = state;
        this.position = position;
        this.stamp = stamp;
    }

    public string DisplayId => state.DisplayId;
    public string Path => state.Path!;

    public static StaticBackdropRefresh? Capture(DesktopWallpaperState? state, int position, uint status)
    {
        // DSS_ENABLED only. Do not select or reset an active slideshow, disabled wallpaper or a span.
        if (status != 1 || position is < 0 or >= 5 ||
            state is not { IsRestorable: true, Path: { Length: > 0 } path } ||
            string.IsNullOrWhiteSpace(state.DisplayId) || !System.IO.Path.IsPathFullyQualified(path))
            return null;
        return Inspect(path) is { } stamp ? new StaticBackdropRefresh(state, position, stamp) : null;
    }

    public bool Matches(DesktopWallpaperState? current, int currentPosition, uint currentStatus)
    {
        if (currentStatus != 1 || currentPosition != position ||
            current is not { IsRestorable: true, Path: { Length: > 0 } path } ||
            current.DisplayId != DisplayId || !string.Equals(path, Path, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return false;
        return Inspect(path) == stamp;
    }

    internal bool SameSnapshot(StaticBackdropRefresh other) => position == other.position && stamp == other.stamp &&
        DisplayId == other.DisplayId && string.Equals(Path, other.Path, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static FileStamp? Inspect(string path)
    {
        try
        {
            WallpaperLibrary.RequireLocal(path);
            if (OperatingSystem.IsWindows() && new DriveInfo(System.IO.Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
                return null;
            var file = new FileInfo(path);
            return file.Exists && file.Length > 0 ? new(file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
