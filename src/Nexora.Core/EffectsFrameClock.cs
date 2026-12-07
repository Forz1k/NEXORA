namespace Nexora.Core;

public sealed class EffectsFrameClock
{
    private long interval;
    private long nextDeadline;

    public void Reset(TimeSpan elapsed, TimeSpan cadence)
    {
        if (cadence <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(cadence));
        interval = cadence.Ticks;
        nextDeadline = SaturatingAdd(Math.Max(0, elapsed.Ticks), interval);
    }

    public bool TryAdvance(TimeSpan elapsed)
    {
        long now = Math.Max(0, elapsed.Ticks);
        if (interval == 0 || now < nextDeadline) return false;
        // Anchor to the original cadence, but skip missed slots rather than drawing a burst.
        long untilNext = interval - (now - nextDeadline) % interval;
        nextDeadline = SaturatingAdd(now, untilNext);
        return true;
    }

    public TimeSpan DelayFrom(TimeSpan elapsed)
    {
        long remainder = nextDeadline - Math.Max(0, elapsed.Ticks);
        return TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond, remainder));
    }

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right ? long.MaxValue : left + right;
}
