namespace Nexora.Core;

// Volatile, opt-in observation. No endpoint, executable path or counter settings
// leave this object; its lifetime is one bounded diagnostics session.
internal sealed class TcpSessionHistory(int intervals, TimeProvider clock)
{
    internal const int CadenceSeconds = 3;
    private const int MaxRows = 512; // existing Capture cap, two families
    internal static readonly int[] SupportedSeconds = [15, 30, 60];

    internal sealed record Interval(int Matched, int VisibleEstablished, int UnavailableFamilies, TimeSpan Window,
        UInt128? Received, UInt128? Sent);
    internal sealed record Owner(int Pid, int Connections, UInt128 Received, UInt128 Sent);
    private sealed record Continuity(UInt128 Received, UInt128 Sent);

    private readonly int maxIntervals = intervals is 5 or 10 or 20 ? intervals : throw new ArgumentOutOfRangeException(nameof(intervals));
    private readonly List<Interval> history = [];
    private readonly Dictionary<TcpObservedTraffic.Key, Continuity> stable = [];
    private TcpObservedTraffic.Snapshot? previous;
    private long previousAt;
    internal IReadOnlyList<Interval> Intervals => history;
    internal int MeasuredIntervals { get; private set; }
    internal TimeSpan ObservedDuration { get; private set; }
    internal UInt128? Received { get; private set; }
    internal UInt128? Sent { get; private set; }

    internal void Observe(TcpObservedTraffic.Snapshot snapshot, long timestamp)
    {
        if (history.Count >= maxIntervals) throw new InvalidOperationException("TCP session is full");
        if (snapshot.Measured.Count > MaxRows) snapshot = new([], snapshot.VisibleEstablished, 2);
        if (previous is null)
        {
            foreach (var key in snapshot.Measured.Keys) stable.Add(key, new(0, 0));
        }
        else
        {
            TimeSpan window = clock.GetElapsedTime(previousAt, timestamp);
            UInt128 received = 0, sent = 0;
            int matched = 0;
            var survivors = new Dictionary<TcpObservedTraffic.Key, Continuity>();
            // A long gap, duplicate or reversed time prevents bridging two observations.
            // Every counter pair must also have a valid interval of its own.
            if (timestamp > previousAt && window.TotalSeconds is >= 1.5 and <= 6)
            {
                foreach (var (key, b) in snapshot.Measured)
                {
                    if (!previous.Measured.TryGetValue(key, out var a) ||
                        !TryDelta(a, b, out ulong rx, out ulong tx)) continue;
                    received += rx;
                    sent += tx;
                    matched++;
                    if (stable.TryGetValue(key, out var prior))
                        survivors.Add(key, new(prior.Received + rx, prior.Sent + tx));
                }
            }
            stable.Clear();
            foreach (var item in survivors) stable.Add(item.Key, item.Value);
            history.Add(new(matched, snapshot.VisibleEstablished, Math.Max(previous.UnavailableFamilies, snapshot.UnavailableFamilies),
                window > TimeSpan.Zero ? window : TimeSpan.Zero, matched > 0 ? received : null, matched > 0 ? sent : null));
            if (matched > 0)
            {
                MeasuredIntervals++;
                ObservedDuration += window;
                Received = (Received ?? 0) + received;
                Sent = (Sent ?? 0) + sent;
            }
        }
        previous = snapshot;
        previousAt = timestamp;
    }

    private bool TryDelta(TcpObservedTraffic.Row a, TcpObservedTraffic.Row b, out ulong rx, out ulong tx)
    {
        rx = tx = 0;
        if (b.At <= a.At || b.Received < a.Received || b.Sent < a.Sent ||
            clock.GetElapsedTime(a.At, b.At).TotalSeconds is < 1.5 or > 6) return false;
        rx = b.Received - a.Received;
        tx = b.Sent - a.Sent;
        return true;
    }

    // PIDs identify a continuous tracked *connection*, not a process name or later PID lifetime.
    // Once an identity disappears, it cannot rejoin the continuous list in this session.
    internal IReadOnlyList<Owner> TopContinuousOwners()
    {
        if (MeasuredIntervals == 0) return [];
        return stable.GroupBy(item => item.Key.Pid).Select(items =>
        {
            UInt128 rx = 0, tx = 0;
            int n = 0;
            foreach (var item in items) { rx += item.Value.Received; tx += item.Value.Sent; n++; }
            return new Owner(items.Key, n, rx, tx);
        }).Where(x => x.Received > 0).OrderByDescending(x => x.Received).ThenBy(x => x.Pid).Take(5).ToArray();
    }
}
