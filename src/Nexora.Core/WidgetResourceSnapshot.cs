namespace Nexora.Core;

public readonly record struct WidgetResourceObservation<T>(long Tick, T Value, bool FromNativeRuntime = false,
    NativeTelemetryGeneration? ProcessGeneration = null);

// For tiny synchronous kernel reads only. Demand-driven, no timer or retained history.
public sealed class WidgetResourceSnapshot<T>(Func<T> read, Func<long> monotonicMilliseconds, int maxAgeMs)
{
    private readonly object gate = new();
    private WidgetResourceObservation<T>? snapshot;

    public WidgetResourceObservation<T> Get()
    {
        lock (gate)
        {
            long now = monotonicMilliseconds();
            if (snapshot is {} current && now >= current.Tick && now - current.Tick < maxAgeMs)
                return current;
            var value = read();
            var fresh = new WidgetResourceObservation<T>(monotonicMilliseconds(), value);
            snapshot = fresh;
            return fresh;
        }
    }
}

public sealed class WidgetCpuObservation
{
    private WidgetResourceObservation<SystemCpuCounters?>? previous;
    private double? rate;

    public double? Observe(WidgetResourceObservation<SystemCpuCounters?> current)
    {
        if (previous is {} before && before == current) return rate;
        rate = previous is {} saved ? PairedRate(saved, current) : null;
        previous = current;
        return rate;
    }

    internal static double? PairedRate(WidgetResourceObservation<SystemCpuCounters?> before,
        WidgetResourceObservation<SystemCpuCounters?> after)
    {
        if (before.FromNativeRuntime != after.FromNativeRuntime ||
            (after.FromNativeRuntime && (after.ProcessGeneration is null || before.ProcessGeneration != after.ProcessGeneration)) ||
            before.Value is not { } old || after.Value is not { } now)
            return null;
        Int128 elapsed = (Int128)after.Tick - before.Tick;
        return elapsed >= 500 && elapsed <= 8000
            ? SystemCpuRate.FromSamples(old, now, TimeSpan.FromMilliseconds((long)elapsed)) : null;
    }

    public void Reset() { previous = null; rate = null; }
}
