namespace Nexora.Core;

public enum WallpaperQuality { Eco, Balanced, Quality, Ultra, Custom }

/// <summary>Source admission caps; Windows still owns MP4 decoding and composition.</summary>
public readonly record struct WallpaperPlaybackLimits(int LongSide, int ShortSide, int VideoFps, int GifFps, bool Original4kBudget = false)
{
    public static bool IsCustomSize(int shortSide) => shortSide is 720 or 1080 or 1440 or 2160;
    public static bool IsCustomRate(int fps) => fps is 15 or 24 or 30 or 60;

    public static WallpaperPlaybackLimits For(WallpaperQuality quality, int customSize = 1080, int customRate = 30) => quality switch
    {
        WallpaperQuality.Eco => new(1280, 720, 30, 15),
        WallpaperQuality.Balanced => new(1920, 1080, 30, 24),
        WallpaperQuality.Quality => new(2560, 1440, 60, 30),
        WallpaperQuality.Ultra => new(3840, 2160, 60, 60, Original4kBudget: true),
        WallpaperQuality.Custom when IsCustomSize(customSize) && IsCustomRate(customRate) =>
            new(customSize * 16 / 9, customSize, customRate, customRate),
        _ => throw new ArgumentOutOfRangeException(nameof(quality))
    };

    public bool AllowsGeometry(int width, int height) =>
        width > 0 && height > 0 && Math.Max(width, height) <= LongSide && (Original4kBudget ? (long)width * height <= 8_294_400 : Math.Min(width, height) <= ShortSide);

    public bool AllowsVideo(Mp4PreviewProbe.Metadata media) =>
        AllowsGeometry(media.Width, media.Height) && double.IsFinite(media.PeakFps) &&
        media.PeakFps > 0 && media.PeakFps <= VideoFps + 0.0001;

    public static bool ShouldPause(bool manual, bool gaming, bool locked, bool desktopCovered) =>
        manual || gaming || locked || desktopCovered;
}
