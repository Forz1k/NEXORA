using System.Threading.Channels;
using Nexora.Core;

internal static class NetworkSubscriptionChecks
{
    private sealed class Clock : TimeProvider
    {
        private long ms;
        internal void Set(long time) => Interlocked.Exchange(ref ms, time);
        public override long GetTimestamp() => Interlocked.Read(ref ms);
        public override long TimestampFrequency => 1000;
    }

    private sealed record Request(string Adapter, TaskCompletionSource<PassiveNetworkReading?> Complete);
    private sealed record Pause(TimeSpan Interval, TaskCompletionSource Resume, TaskCompletionSource Cancelled);
    private static T Next<T>(ChannelReader<T> from)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        return from.ReadAsync(limit.Token).AsTask().GetAwaiter().GetResult();
    }

    internal static void Lifecycle()
    {
        Channel<Request> calls = Channel.CreateUnbounded<Request>();
        Channel<Pause> delays = Channel.CreateUnbounded<Pause>();
        var timer = new Clock();
        var broker = new NetworkSubscriptions(id =>
        {
            var next = new TaskCompletionSource<PassiveNetworkReading?>(TaskCreationOptions.RunContinuationsAsynchronously);
            calls.Writer.TryWrite(new(id, next));
            return next.Task;
        }, async (interval, stop) =>
        {
            var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            delays.Writer.TryWrite(new(interval, next, cancelled));
            try { await next.Task.WaitAsync(stop).ConfigureAwait(false); }
            finally { if (stop.IsCancellationRequested) cancelled.TrySetResult(); }
        }, timer);

        void Check(bool allowed, string label)
        {
            if (!allowed) throw new InvalidDataException(label);
        }
        PassiveNetworkReading Reading(string key, long instant, long received, long sent) =>
            new(new(key, received, sent, null, null), instant, instant);

        Check(!calls.Reader.TryRead(out _), "sampling happened without subscribers");
        using var monitor = broker.TrySubscribe(" adapter ")!;
        using var desktop = broker.TrySubscribe(" adapter ")!;
        using var spare = broker.TrySubscribe(" adapter ")!;
        var firstRead = Next(calls.Reader);
        Check(firstRead.Adapter == " adapter " && !calls.Reader.TryRead(out _), "adapter identity altered or duplicate physical acquisition");
        timer.Set(1000);
        firstRead.Complete.SetResult(Reading(" adapter ", 1000, 0, 0));
        var one = Next(monitor.Channel.Reader);
        var shadow = Next(desktop.Channel.Reader);
        var standby = Next(spare.Channel.Reader);
        Check(one == shadow && one == standby && one.Sequence == 1 && one.Reading?.Counters.Received == 0,
            "overlapping subscribers didn't receive identical original reading");
        var pauseOne = Next(delays.Reader);
        Check(pauseOne.Interval == TimeSpan.FromSeconds(2), "valid capture cadence");
        spare.Dispose();
        Check(!pauseOne.Cancelled.Task.IsCompleted && !calls.Reader.TryRead(out _), "one consumer stopped others");

        pauseOne.Resume.SetResult();
        var lost = Next(calls.Reader);
        timer.Set(3000);
        lost.Complete.SetResult(Reading("other adapter",3000,0,0));
        var second = Next(monitor.Channel.Reader);
        Check(second.Sequence == 2 && second.Reading is null, "unavailable adapter emitted a zero or wrong-source value");
        var pauseTwo = Next(delays.Reader);
        Check(pauseTwo.Interval == TimeSpan.FromSeconds(4), "unavailable attempt didn't back off");

        pauseTwo.Resume.SetResult();
        var recovered = Next(calls.Reader);
        timer.Set(7000);
        recovered.Complete.SetResult(Reading(" adapter ",7000,100,100));
        // Sample invokes delay only after publishing to every subscriber. Reading
        // monitor first is not a barrier: its write precedes desktop's write.
        var pauseThree = Next(delays.Reader);
        var three = Next(monitor.Channel.Reader);
        var skipped = Next(desktop.Channel.Reader);
        Check(three == skipped && skipped.Sequence == 3 && !skipped.IsAdjacentTo(one.Sequence) &&
              skipped.Reading?.MeasuredTimestamp == 7000 && !desktop.TryRead(out _),
              "slow subscriber retained a backlog or concealed a skipped/outage publication");

        using var late = broker.TrySubscribe(" adapter ")!;
        Check(Next(late.Channel.Reader) == three && !calls.Reader.TryRead(out _), "fresh replay duplicated a physical read");
        desktop.Dispose();
        monitor.Dispose();
        Check(!pauseThree.Cancelled.Task.IsCompleted, "last real consumer still active");
        late.Dispose();
        Check(pauseThree.Cancelled.Task.Wait(TimeSpan.FromSeconds(5)) && !calls.Reader.TryRead(out _), "final lease did not stop sampling");
    }

    internal static void Bounds()
    {
        var held = new TaskCompletionSource<PassiveNetworkReading?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var broker = new NetworkSubscriptions(_ => held.Task, Task.Delay, TimeProvider.System);
        var subscriptions = new List<PassiveNetworkSubscription>();
        try
        {
            for (int i=0; i<8; i++) subscriptions.Add(broker.TrySubscribe("same") ?? throw new InvalidDataException("premature consumer rejection"));
            if (broker.TrySubscribe("same") is not null) throw new InvalidDataException("unbounded subscribers");
            for (int i=1; i<8; i++) subscriptions.Add(broker.TrySubscribe($"adapter-{i}") ?? throw new InvalidDataException("premature adapter rejection"));
            if (broker.TrySubscribe("ninth") is not null ||
                broker.TrySubscribe(new string('x', 257)) is not null ||
                broker.TrySubscribe("") is not null)
                throw new InvalidDataException("unbounded adapter IDs");
        }
        finally
        {
            foreach (var subscription in subscriptions) subscription.Dispose();
            held.TrySetResult(null);
        }
    }
}
