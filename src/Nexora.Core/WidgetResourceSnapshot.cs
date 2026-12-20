namespace Nexora.Core;

public readonly record struct WidgetResourceObservation<T>(long Tick, T Value, bool FromNativeRuntime = false);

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
        if (previous is {} before && before.Tick == current.Tick && before.FromNativeRuntime == current.FromNativeRuntime) return rate;
        rate = previous is { Value: {} old } saved && current.Value is {} now &&
               current.FromNativeRuntime == saved.FromNativeRuntime && current.Tick >= saved.Tick && current.Tick - saved.Tick is >= 500 and <= 8000
            ? SystemCpuRate.FromSamples(old, now, TimeSpan.FromMilliseconds(current.Tick - saved.Tick)) : null;
        previous = current;
        return rate;
    }

    public void Reset() { previous = null; rate = null; }
}
