namespace Nexora.Core;

public static class WinterBackdropBudget
{
    public const int SnowOpacitySteps = 64;
    public const long MaximumPixels = 1_600_000;

    public static (int Width, int Height)? PixelSize(double width, double height, double dpiX, double dpiY)
    {
        double w = Math.Ceiling(width * dpiX), h = Math.Ceiling(height * dpiY);
        if (!double.IsFinite(w) || !double.IsFinite(h) || width <= 0 || height <= 0 || dpiX <= 0 || dpiY <= 0 ||
            w is < 1 or > 2400 || h is < 1 or > 1100 || w * h > MaximumPixels) return null;
        return ((int)w, (int)h);
    }

    public static int OpacityIndex(double opacity) => double.IsFinite(opacity)
        ? (int)Math.Round(Math.Clamp(opacity, 0, 1) * (SnowOpacitySteps - 1)) : 0;
}
