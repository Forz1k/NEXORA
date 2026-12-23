using System.Net.NetworkInformation;

namespace Nexora.Core;

public sealed record NetworkTrafficAdapter(string? Id, string Name);

public sealed record NetworkTrafficSample(string AdapterId, TimeSpan Duration, long BytesReceived, long BytesSent)
{
    public double ReceiveMegabitsPerSecond => BytesReceived * 8d / Duration.TotalSeconds / 1_000_000;
    public double SendMegabitsPerSecond => BytesSent * 8d / Duration.TotalSeconds / 1_000_000;
}

/// <summary>Two read-only interface counter samples around an explicitly requested diagnostic.</summary>
public static class NetworkInterfaceTraffic
{
    internal readonly record struct Counters(string AdapterId, long BytesReceived, long BytesSent);
    private static readonly TimeSpan MinimumWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumWindow = TimeSpan.FromSeconds(20);

    public static IReadOnlyList<NetworkTrafficAdapter> GetAvailableAdapters()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(x => x.OperationalStatus == OperationalStatus.Up && x.Id.Length != 0)
                .Select(x => new NetworkTrafficAdapter(x.Id, x.Name))
                .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (IsUnavailable(ex)) { return []; }
    }

    /// <summary>Does not generate traffic itself. The chosen adapter need not carry the diagnostic's traffic.</summary>
    public static Task<(T Result, NetworkTrafficSample? Traffic)> ObserveAsync<T>(string adapterId,
        Func<CancellationToken, Task<T>> measure, CancellationToken token) =>
        Task.Run(() => ObserveAsync(adapterId, measure, ReadCounters, TimeProvider.System, token), token);

    internal static async Task<(T Result, NetworkTrafficSample? Traffic)> ObserveAsync<T>(string adapterId,
        Func<CancellationToken, Task<T>> measure, Func<string, Counters?> read, TimeProvider clock,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Counters? Capture()
        {
            try { return read(adapterId); }
            catch (Exception ex) when (IsUnavailable(ex)) { return null; }
        }

        var before = Capture();
        var started = clock.GetTimestamp();
        token.ThrowIfCancellationRequested();
        var result = await measure(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var after = before.HasValue ? Capture() : null;
        var elapsed = clock.GetElapsedTime(started, clock.GetTimestamp());
        token.ThrowIfCancellationRequested();

        if (before is not { } a || after is not { } b || a.AdapterId != adapterId || b.AdapterId != adapterId ||
            a.BytesReceived < 0 || a.BytesSent < 0 || b.BytesReceived < a.BytesReceived || b.BytesSent < a.BytesSent ||
            elapsed < MinimumWindow || elapsed > MaximumWindow)
            return (result, null);
        return (result, new(adapterId, elapsed, b.BytesReceived - a.BytesReceived, b.BytesSent - a.BytesSent));
    }

    private static Counters? ReadCounters(string adapterId)
    {
        // Explicit diagnostics bracket their exact interval; use the same OS counter
        // reader, but bypass the passive display cache to avoid borrowing a prior tick.
        var sample = NetworkPassiveSampler.ReadNow(adapterId);
        return sample is null ? null : new(sample.AdapterId, sample.Received, sample.Sent);
    }

    private static bool IsUnavailable(Exception ex) =>
        ex is NetworkInformationException or PlatformNotSupportedException or UnauthorizedAccessException;
}
