namespace Nexora.Core;

public readonly record struct DesktopWidgetGeometryStamp(int X, int Y, int Width, int Height, uint Dpi);

// Work-area enumeration is slower than checking the already-owned parent's client rect.
// Windows can change a monitor's work area (such as the taskbar) without changing the
// parent rectangle or DPI, so the cache has a short independent confirmation deadline.
public sealed class DesktopWidgetGeometryCadence
{
    public const int WorkAreaConfirmationMs = 5000;
    private (DesktopWidgetGeometryStamp Stamp, long Tick)? known;

    public bool NeedsWorkArea(DesktopWidgetGeometryStamp current, long now) =>
        known is not { } previous || current != previous.Stamp ||
        now < previous.Tick || now - previous.Tick >= WorkAreaConfirmationMs;

    public int Remaining(long now) => known is not { } last || now < last.Tick || now - last.Tick >= WorkAreaConfirmationMs
        ? 0 : WorkAreaConfirmationMs - (int)(now - last.Tick);

    public void Record(DesktopWidgetGeometryStamp current, long now) =>
        known = now < 0 ? null : (current, now);

    public void Invalidate() => known = null;
}
