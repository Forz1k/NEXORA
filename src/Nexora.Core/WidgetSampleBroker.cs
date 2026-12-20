namespace Nexora.Core;

// Demand-driven single-flight sampling across widget hosts. There is no timer, listener,
// unbounded queue or work after the last requested sample finishes.
public sealed class WidgetSampleBroker<T>(Func<T> read, Func<long> monotonicMilliseconds, int intervalMilliseconds)
{
    private readonly object gate = new();
    private Task<T>? current;
    private long completedAt;

    public Task<T> Read()
    {
        lock (gate)
        {
            if (current is not null &&
                (!current.IsCompleted || monotonicMilliseconds() - completedAt < intervalMilliseconds))
                return current;
            current = Task.Run(() =>
            {
                try { return read(); }
                finally { lock (gate) completedAt = monotonicMilliseconds(); }
            });
            return current;
        }
    }
}

public readonly record struct WidgetNetworkRoute(int IPv4Index, int IPv6Index)
{
    // Match only the applicable family; indexes from the two families are not interchangeable.
    public bool MatchesIPv4(int? index) => IPv4Index > 0 && index == IPv4Index;
    public bool MatchesIPv6(int? index) => IPv6Index > 0 && index == IPv6Index;
    public bool Unavailable => IPv4Index <= 0 && IPv6Index <= 0;
}
