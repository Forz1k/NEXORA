namespace Nexora.Core;

public readonly record struct SystemCpuCounters(ulong Idle, ulong KernelIncludingIdle, ulong User);

/// <summary>Paired Windows FILETIME counter semantics; never turn missing data into a zero reading.</summary>
public static class SystemCpuRate
{
    public static double? FromSamples(SystemCpuCounters before, SystemCpuCounters after, TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.FromMilliseconds(500) || elapsed > TimeSpan.FromSeconds(8) ||
            after.Idle < before.Idle || after.KernelIncludingIdle < before.KernelIncludingIdle || after.User < before.User)
            return null;
        ulong idle = after.Idle - before.Idle, kernel = after.KernelIncludingIdle - before.KernelIncludingIdle;
        ulong user = after.User - before.User;
        if (idle > kernel || kernel > ulong.MaxValue - user) return null;
        ulong total = kernel + user;
        return total == 0 ? null : 100d * (total - idle) / total;
    }
}

public enum PressureStatus { Unknown, WithinThreshold, Sustained }

/// <summary>Three-sample indicators, not a diagnosis of a game's bottleneck and not an actuator.</summary>
public sealed class ResourcePressure
{
    private bool established, elevated;
    private int streak;

    public PressureStatus Observe(double? percent, bool memoryAvailable, TimeSpan elapsed)
    {
        if (percent is not double p || !double.IsFinite(p) || p is < 0 or > 100 ||
            elapsed < TimeSpan.FromMilliseconds(500) || elapsed > TimeSpan.FromSeconds(8))
        {
            Reset();
            return PressureStatus.Unknown;
        }
        bool pressure = memoryAvailable ? p <= 10 : p >= 90;
        bool clear = memoryAvailable ? p >= 15 : p <= 80;
        // An intermediate sample does not count towards either transition.
        bool transitionSample = elevated ? clear : pressure;
        streak = transitionSample ? streak + 1 : 0;
        if (!established && !pressure) established = true;
        else if (streak >= 3)
        {
            established = true;
            elevated = !elevated;
            streak = 0;
        }
        return !established ? PressureStatus.Unknown : elevated ? PressureStatus.Sustained : PressureStatus.WithinThreshold;
    }

    private void Reset() { established = elevated = false; streak = 0; }
}
