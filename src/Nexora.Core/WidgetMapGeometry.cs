namespace Nexora.Core;

public static class WidgetMapGeometry
{
    // Use the available travel distance, not the full map width (100% keeps the whole card visible).
    public static int? Percent(double origin, double extent, double tile, bool snap)
    {
        if (!double.IsFinite(origin) || !double.IsFinite(extent) || !double.IsFinite(tile) || tile <= 0 || extent <= tile)
            return null;
        int step = snap ? 5 : 1;
        return (int)(Math.Round(Math.Clamp(origin, 0d, extent - tile) * (100d / (extent - tile)) / step,
            MidpointRounding.AwayFromZero) * step);
    }
}
