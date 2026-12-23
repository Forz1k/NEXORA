namespace Nexora.Core;

/// <summary>Pure geometry for a target preview, not display settings.</summary>
public static class WallpaperPreviewLayout
{
    public static PlaybackBounds? Span(IReadOnlyCollection<PlaybackBounds> screens)
    {
        if (screens.Count < 2 || screens.Any(s => !s.IsValid)) return null;
        int left = screens.Min(s => s.Left), top = screens.Min(s => s.Top);
        int right = screens.Max(s => s.Right), bottom = screens.Max(s => s.Bottom);
        if ((long)right - left > int.MaxValue || (long)bottom - top > int.MaxValue) return null;
        return new(left, top, right, bottom);
    }

    /// <summary>Refuses missing, duplicate or uncorroborated wallpaper targets.</summary>
    public static bool MatchesInteractiveDesktop(IReadOnlyCollection<PlaybackBounds> wallpaper, IReadOnlyCollection<PlaybackBounds> active)
    {
        if (wallpaper.Count == 0 || wallpaper.Count != active.Count ||
            wallpaper.Any(s => !s.IsValid) || active.Any(s => !s.IsValid)) return false;
        var wallpaperSet = wallpaper.ToHashSet();
        return wallpaperSet.Count == wallpaper.Count && wallpaperSet.SetEquals(active);
    }

    public static (double Width, double Height) FitFrame(int pixelWidth, int pixelHeight, double maxWidth, double maxHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0 || !double.IsFinite(maxWidth) || !double.IsFinite(maxHeight) ||
            maxWidth <= 0 || maxHeight <= 0)
            return (0, 0);
        double scale = Math.Min(maxWidth / pixelWidth, maxHeight / pixelHeight);
        return (pixelWidth * scale, pixelHeight * scale);
    }
}
