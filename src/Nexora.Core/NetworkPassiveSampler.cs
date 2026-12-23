using System.Net.NetworkInformation;

namespace Nexora.Core;

/// <summary>One read-only, time-stamped Windows interface counter snapshot.</summary>
public sealed record PassiveNetworkReading(NetworkMonitorHistory.Snapshot Counters, long MeasuredTimestamp, long MeasuredMilliseconds);

/// <summary>Process-local network snapshot cache shared by the visible monitor and desktop badge.</summary>
public sealed class NetworkPassiveSampler(TimeProvider clock)
{
    internal static readonly NetworkPassiveSampler Shared = new(TimeProvider.System);
    private sealed class Entry
    {
        public Task<PassiveNetworkReading?> Work = null!;
        public long CompletedAt;
    }

    private const int Capacity = 8;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMilliseconds(850);
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public static Task<PassiveNetworkReading?> Request(string id) =>
        Shared.Request(id, () => ReadNow(id));

    public static Task<PassiveNetworkReading?> Request(NetworkInterface adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        return Shared.Request(adapter.Id, () => ReadNow(adapter));
    }

    internal Task<PassiveNetworkReading?> Request(string id, Func<NetworkMonitorHistory.Snapshot?> read)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 256)
            return Task.FromResult<PassiveNetworkReading?>(null);

        lock (gate)
        {
            long now = clock.GetTimestamp();
            if (entries.TryGetValue(id, out var existing))
            {
                if (!existing.Work.IsCompleted ||
                    (now >= existing.CompletedAt && clock.GetElapsedTime(existing.CompletedAt, now) < Lifetime))
                    return existing.Work;
            }
            else if (entries.Count >= Capacity)
            {
                var ready = entries.Where(x => x.Value.Work.IsCompleted)
                    .OrderBy(x => x.Value.CompletedAt).Select(x => x.Key).FirstOrDefault();
                if (ready is null) return Task.FromResult<PassiveNetworkReading?>(null);
                entries.Remove(ready);
            }

            var entry = new Entry();
            entry.Work = Task.Run(() =>
            {
                try
                {
                    var item = read();
                    return item is { AdapterId: var identity, Received: >= 0, Sent: >= 0 } && identity == id
                        ? new PassiveNetworkReading(item, clock.GetTimestamp(), Environment.TickCount64)
                        : null;
                }
                finally
                {
                    lock (gate) entry.CompletedAt = clock.GetTimestamp();
                }
            });
            entries[id] = entry;
            return entry.Work;
        }
    }

    internal static NetworkMonitorHistory.Snapshot? ReadNow(string id)
    {
        try
        {
            var adapter = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(a => a.Id == id && a.OperationalStatus == OperationalStatus.Up);
            return adapter is null ? null : ReadNow(adapter);
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    private static NetworkMonitorHistory.Snapshot? ReadNow(NetworkInterface adapter)
    {
        try
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.Id.Length == 0) return null;
            var stats = adapter.GetIPStatistics();
            static long? Optional(Func<long> read)
            {
                try { var n = read(); return n >= 0 ? n : null; }
                catch (Exception ex) when (Unavailable(ex)) { return null; }
            }
            long received = stats.BytesReceived, sent = stats.BytesSent;
            return received >= 0 && sent >= 0
                ? new(adapter.Id, received, sent, Optional(() => stats.IncomingPacketsWithErrors),
                    Optional(() => stats.OutgoingPacketsWithErrors))
                : null;
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    private static bool Unavailable(Exception ex) =>
        ex is NetworkInformationException or NotSupportedException or UnauthorizedAccessException;
}
