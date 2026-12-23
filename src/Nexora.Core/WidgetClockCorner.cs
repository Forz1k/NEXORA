namespace Nexora.Core;

public enum WidgetClockCorner { TopRight, TopLeft, BottomRight, BottomLeft }

public static class WidgetClockPlacement
{
    public static (int X, int Y)? Fit(WidgetClockCorner corner, int left, int top, int right, int bottom,
        int width, int height, int inset)
    {
        if (width <= 0 || height <= 0 || inset < 0 ||
            (long)right - left < width + 2L * inset || (long)bottom - top < height + 2L * inset ||
            !Enum.IsDefined(corner)) return null;

        bool rightSide = corner is WidgetClockCorner.TopRight or WidgetClockCorner.BottomRight;
        bool bottomSide = corner is WidgetClockCorner.BottomLeft or WidgetClockCorner.BottomRight;
        return (rightSide ? right - width - inset : left + inset,
            bottomSide ? bottom - height - inset : top + inset);
    }
}
