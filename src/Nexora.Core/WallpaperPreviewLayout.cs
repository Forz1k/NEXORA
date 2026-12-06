namespace Nexora.Core;

/// <summary>Pure geometry for a target preview, not display settings.</summary>
public static class WallpaperPreviewLayout
{
    public static (double Width, double Height) FitFrame(int pixelWidth, int pixelHeight, double maxWidth, double maxHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0 || !double.IsFinite(maxWidth) || !double.IsFinite(maxHeight) ||
            maxWidth <= 0 || maxHeight <= 0)
            return (0, 0);
        double scale = Math.Min(maxWidth / pixelWidth, maxHeight / pixelHeight);
        return (pixelWidth * scale, pixelHeight * scale);
    }
}
