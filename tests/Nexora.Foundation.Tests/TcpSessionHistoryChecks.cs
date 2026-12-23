using Nexora.Core;

internal static class TcpSessionHistoryChecks
{
    private sealed class Clock : TimeProvider { public override long TimestampFrequency => 1000; }
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    internal static void Coverage()
    {
        var clock = new Clock();
        var stable = new TcpObservedTraffic.Key(12, 2, 1, "private-a");
        var old = new TcpObservedTraffic.Key(16, 23, 3, "private-b");
        var replaced = old with { ConnectionCreated = 4 };
        var newHistory = new TcpSessionHistory(5, clock);
        TcpObservedTraffic.Snapshot S(long at, ulong bytes, int unavailable,
            params TcpObservedTraffic.Key[] keys) => new(keys.ToDictionary(k => k,
                _ => new TcpObservedTraffic.Row(bytes / 2, bytes, at)), keys.Length, unavailable);
        newHistory.Observe(S(0, 0, 0, stable, old), 0);
        newHistory.Observe(S(3000, 200, 1, stable, old), 3000);
        newHistory.Observe(S(6000, 1000, 0, stable, replaced), 6000);
        newHistory.Observe(S(9000, 2000, 0, stable, replaced), 9000);
        Assert(newHistory.Intervals.Count == 3 && newHistory.MeasuredIntervals == 3 &&
            newHistory.ObservedDuration == TimeSpan.FromSeconds(9), "valid coverage");
        Assert(newHistory.Intervals[0] is { Received: not null, Matched: 2, UnavailableFamilies: 1 } &&
            newHistory.Intervals[0].Received == 400 && newHistory.Intervals[1].Matched == 1, "missing family and counter reuse");
        // 2*200 + 1*800 + 2*1000 = 3200; new (but matched) pairs still count in interval sums.
        Assert(newHistory.Received == 3200 && newHistory.Sent == 1600, "observed coverage totals");
        var top = newHistory.TopContinuousOwners().Single();
        Assert(top.Pid == 12 && top.Received == 2000 && top.Connections == 1, "unrelated/new connection entered continuous leaderboard");
        newHistory.Observe(S(16001, 3000, 2, stable), 16001); // time gap
        newHistory.Observe(S(19001, 1, 0, stable), 19001); // reset
        Assert(newHistory.Received == 3200 && newHistory.MeasuredIntervals == 3 &&
            newHistory.Intervals.Skip(3).All(x => x.Received is null) && newHistory.TopContinuousOwners().Count == 0,
            "gap/reset treated as observed/counted twice");
        try { newHistory.Observe(S(22001, 2, 0, stable), 22001); throw new ArgumentException("maximum not enforced"); }
        catch (InvalidOperationException) { }

        var idle = new TcpSessionHistory(5, clock);
        idle.Observe(S(0, 5, 0, stable), 0);
        idle.Observe(S(3000, 5, 0, stable), 3000);
        Assert(idle.Received == 0 && idle.MeasuredIntervals == 1, "measured zero treated as unavailable");
        var unavailableHistory = new TcpSessionHistory(10, clock);
        unavailableHistory.Observe(S(0, 0, 2), 0);
        unavailableHistory.Observe(S(3000, 0, 2), 3000);
        Assert(unavailableHistory.Received is null && unavailableHistory.ObservedDuration == TimeSpan.Zero,
            "unavailable treated as an idle sample");
    }

    internal static void WideByteCounts()
    {
        var clock = new Clock();
        var a = new TcpObservedTraffic.Key(11, 2, 1, "private-a");
        var b = new TcpObservedTraffic.Key(11, 23, 2, "private-b");
        var history = new TcpSessionHistory(5, clock);
        history.Observe(new(new() { [a] = new(0, 0, 0), [b] = new(0, 0, 0) }, 2, 0), 0);
        history.Observe(new(new()
        {
            [a] = new(ulong.MaxValue, ulong.MaxValue, 3000),
            [b] = new(ulong.MaxValue, ulong.MaxValue, 3000)
        }, 2, 0), 3000);
        UInt128 total = 2 * (UInt128)ulong.MaxValue;
        Assert(history.Received == total && history.TopContinuousOwners().Single().Received == total, "wide counter sum wrapped");

        history.Observe(new(new()
        {
            [a] = new(ulong.MaxValue, ulong.MaxValue, 3000),
            [b] = new(ulong.MaxValue, ulong.MaxValue, 3001)
        }, 2, 0), 6000);
        Assert(history.Intervals[1].Received is null && history.TopContinuousOwners().Count == 0,
            "duplicate/individually too short sample treated as fresh");
    }
}
