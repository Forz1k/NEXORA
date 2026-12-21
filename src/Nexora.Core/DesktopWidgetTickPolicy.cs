namespace Nexora.Core;

// Widget geometry and shell identity still need periodic confirmation. Only
// values with true second-scale sampling should impose that cadence on a board.
public static class DesktopWidgetTickPolicy
{
    public const int LiveMs = 1000;
    public const int QuietMs = DesktopWidgetGeometryCadence.WorkAreaConfirmationMs;
    public const int MinBoundaryMs = 50;
    public static int Delay(bool visible, bool liveMetrics, int? wallMinuteMs, long? uptimeMs, int geometryRemainingMs)
    {
        if (!visible) return QuietMs;
        int delay = Math.Clamp(geometryRemainingMs, MinBoundaryMs, liveMetrics ? LiveMs : QuietMs);
        if (wallMinuteMs is >= 0 and < 60000) delay = Math.Min(delay, 60000 - wallMinuteMs.Value);
        if (uptimeMs is >= 0) delay = Math.Min(delay, (int)(60000 - uptimeMs.Value % 60000));
        return Math.Max(MinBoundaryMs, delay);
    }
}
