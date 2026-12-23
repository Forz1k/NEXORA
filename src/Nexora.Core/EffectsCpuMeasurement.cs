namespace Nexora.Core;

public readonly record struct EffectsCpuReading(string Status, double? OneLogicalCorePercent, double? AllLogicalCoresPercent);

public static class EffectsCpuMeasurement
{
    // Cycles corroborate progress, but cannot be converted to wall time or CPU percent.
    public static EffectsCpuReading Evaluate(long? processTimeTicks, ulong? cycles, double wallSeconds,
        int logicalProcessors, bool workExpected)
    {
        if (processTimeTicks is null || processTimeTicks < 0 || !double.IsFinite(wallSeconds) ||
            wallSeconds <= 0 || logicalProcessors <= 0) return new("unavailable", null, null);
        if (processTimeTicks == 0)
            return new(cycles is > 0 ? "cycles-without-reported-time" :
                workExpected ? "expected-work-but-no-reported-time" : "no-reportable-process-time", null, null);
        if (cycles == 0) return new("time-without-reported-cycles", null, null);
        double oneCore = processTimeTicks.Value * (100d / TimeSpan.TicksPerSecond) / wallSeconds;
        if (oneCore > logicalProcessors * 102d) return new("counter-out-of-range", null, null);
        return new(cycles is null ? "process-time-only" : "process-time-and-cycle-progress",
            oneCore, oneCore / logicalProcessors);
    }
}
