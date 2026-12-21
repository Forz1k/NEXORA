using System.Net.NetworkInformation;

namespace Nexora.Core;

/// <summary>Passive interface telemetry. Only identifiers of explicitly selected interfaces are used; no sockets opened.</summary>
public sealed class NetworkMonitorHistory
{
    public sealed record Snapshot(string AdapterId, long Received, long Sent, long? ReceiveErrors, long? SendErrors);
    public sealed record Point(TimeSpan Window, double RxMbps, double TxMbps, long? ReceiveErrors, long? SendErrors);
    private readonly Queue<Point> points = new();
    private Snapshot? previous;
    private long timestamp;
    public const int Limit = 30;
    public IReadOnlyList<Point> Points => points.ToArray();

    public static Snapshot? Read(string id)
    {
        try
        {
            var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(a => a.Id == id && a.OperationalStatus == OperationalStatus.Up);
            if (adapter is null) return null;
            var stats = adapter.GetIPStatistics();
            static long? Optional(Func<long> read)
            {
                try { var n = read(); return n >= 0 ? n : null; }
                catch (Exception ex) when (Unavailable(ex)) { return null; }
            }
            return new(id, stats.BytesReceived, stats.BytesSent,
                Optional(() => stats.IncomingPacketsWithErrors), Optional(() => stats.OutgoingPacketsWithErrors));
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    private static bool Unavailable(Exception ex) => ex is NetworkInformationException or NotSupportedException or UnauthorizedAccessException;
    public Point? Observe(Snapshot? current, long now, TimeProvider clock)
    {
        var before = previous;
        var elapsed = clock.GetElapsedTime(timestamp, now);
        previous = current; timestamp = now;
        if (current is null || current.Received < 0 || current.Sent < 0) { previous = null; points.Clear(); return null; }
        if (before is null || current.AdapterId != before.AdapterId || current.Received < before.Received || current.Sent < before.Sent ||
            elapsed < TimeSpan.FromSeconds(.5) || elapsed > TimeSpan.FromSeconds(10)) { points.Clear(); return null; }
        static long? Diff(long? a, long? b) => a is >= 0 && b is >= 0 && b >= a ? b - a : null;
        var point = new Point(elapsed, (current.Received - before.Received) * 8d / elapsed.TotalSeconds / 1e6,
            (current.Sent - before.Sent) * 8d / elapsed.TotalSeconds / 1e6, Diff(before.ReceiveErrors, current.ReceiveErrors),
            Diff(before.SendErrors, current.SendErrors));
        if (points.Count >= Limit) points.Dequeue();
        points.Enqueue(point);
        return point;
    }
}
