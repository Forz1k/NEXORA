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

    public static Snapshot? Read(string id) => NetworkPassiveSampler.ReadNow(id);

    public sealed record Summary(TimeSpan Observed, double AverageRxMbps, double AverageTxMbps, double PeakRxMbps, double PeakTxMbps);

    public Summary? Aggregate()
    {
        double seconds = 0, rx = 0, tx = 0, maxRx = 0, maxTx = 0;
        foreach (var point in points)
        {
            var duration = point.Window.TotalSeconds;
            seconds += duration;
            rx += point.RxMbps * duration;
            tx += point.TxMbps * duration;
            maxRx = Math.Max(maxRx, point.RxMbps);
            maxTx = Math.Max(maxTx, point.TxMbps);
        }
        return seconds > 0 ? new(TimeSpan.FromSeconds(seconds), rx / seconds, tx / seconds, maxRx, maxTx) : null;
    }

    public Point? Observe(Snapshot? current, long now, TimeProvider clock)
    {
        var before = previous;
        var elapsed = clock.GetElapsedTime(timestamp, now);
        // Two callers may share one physical read. Never treat a repeated timestamp
        // as a new idle interval, and do not clear the last valid history because of it.
        if (before is not null && current is not null && current == before && timestamp == now) return null;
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
