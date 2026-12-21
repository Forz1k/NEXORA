using System.Threading.Channels;

namespace Nexora.Core;

/// <summary>A versioned interface observation; unavailable never carries a zero counter.</summary>
public readonly record struct PassiveNetworkUpdate(long Sequence, PassiveNetworkReading? Reading)
{
    public bool IsAdjacentTo(long previous) => previous > 0 && Sequence == previous + 1;
}

// A consumer holds only its most recent unread publication. A missed publication is
// visible as a sequence gap; consumers must not carry a baseline across that gap.
public sealed class PassiveNetworkSubscription : IDisposable
{
    private Action? stop;
    internal Channel<PassiveNetworkUpdate> Channel { get; } =
        System.Threading.Channels.Channel.CreateBounded<PassiveNetworkUpdate>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            AllowSynchronousContinuations = false
        });

    internal PassiveNetworkSubscription(Action release) => stop = release;
    public bool TryRead(out PassiveNetworkUpdate update) => Channel.Reader.TryRead(out update);
    public bool IsCompleted => Channel.Reader.Completion.IsCompleted;
    public IAsyncEnumerable<PassiveNetworkUpdate> ReadAllAsync(CancellationToken token) => Channel.Reader.ReadAllAsync(token);
    public void Dispose() => Interlocked.Exchange(ref stop, null)?.Invoke();
}

/// <summary>One read-only sampling loop per selected adapter, only while consumers exist.</summary>
public sealed class NetworkSubscriptions
{
    private static readonly TimeSpan RateCadence = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan UnavailableCadence = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ReplayFreshness = TimeSpan.FromSeconds(6);
    // After three distinct unchanged intervals, halve OS polling. A measured change,
    // error delta or recovery immediately returns the next interval to normal.
    internal static TimeSpan NextCadence(PassiveNetworkReading? previous, PassiveNetworkReading? current, ref int quiet)
    {
        bool unchanged = previous is not null && current is not null &&
            current.MeasuredTimestamp > previous.MeasuredTimestamp && current.Counters == previous.Counters;
        quiet = unchanged ? Math.Min(3, quiet + 1) : 0;
        return current is null ? UnavailableCadence : quiet == 3 ? TimeSpan.FromSeconds(4) : RateCadence;
    }

    private const int AdapterLimit = 8, ConsumerLimit = 8;

    public static NetworkSubscriptions Shared { get; } = new(
        NetworkPassiveSampler.Request, (interval, token) => Task.Delay(interval, token), TimeProvider.System);

    private readonly Dictionary<string, Stream> streams = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private readonly Func<string, Task<PassiveNetworkReading?>> read;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly TimeProvider clock;

    private sealed class Stream(string adapterId)
    {
        internal readonly string AdapterId = adapterId;
        internal readonly List<PassiveNetworkSubscription> Subscribers = [];
        internal readonly CancellationTokenSource Stop = new();
        internal Task? Cancellation;
        internal long Sequence;
        internal PassiveNetworkUpdate? Last;
    }

    internal NetworkSubscriptions(Func<string, Task<PassiveNetworkReading?>> probe,
        Func<TimeSpan, CancellationToken, Task> wait, TimeProvider time)
    {
        read = probe;
        delay = wait;
        clock = time;
    }

    public PassiveNetworkSubscription? TrySubscribe(string adapterId)
    {
        if (string.IsNullOrEmpty(adapterId) || adapterId.Length > 256) return null;
        lock (gate)
        {
            bool start = !streams.TryGetValue(adapterId, out var stream);
            if (start)
            {
                if (streams.Count >= AdapterLimit) return null;
                streams[adapterId] = stream = new Stream(adapterId);
            }
            if (stream!.Subscribers.Count >= ConsumerLimit) return null;
            PassiveNetworkSubscription? subscription = null;
            subscription = new(() => Leave(stream, subscription!));
            stream.Subscribers.Add(subscription);
            if (stream.Last is { } recent &&
                (recent.Reading is null || IsFresh(recent.Reading, clock.GetTimestamp(), ReplayFreshness)))
                subscription.Channel.Writer.TryWrite(recent);
            if (start) _ = Task.Run(() => Sample(stream));
            return subscription;
        }
    }

    private bool IsFresh(PassiveNetworkReading reading, long now, TimeSpan maxAge) =>
        now >= reading.MeasuredTimestamp && clock.GetElapsedTime(reading.MeasuredTimestamp, now) <= maxAge;

    private void Leave(Stream stream, PassiveNetworkSubscription subscription)
    {
        lock (gate)
        {
            if (!stream.Subscribers.Remove(subscription)) return;
            subscription.Channel.Writer.TryComplete();
            if (stream.Subscribers.Count == 0)
            {
                streams.Remove(stream.AdapterId);
                // Detach immediately and cancel asynchronously: callbacks cannot hold
                // the broker lock. The worker awaits their completion before disposing.
                stream.Cancellation = stream.Stop.CancelAsync();
            }
        }
    }

    private async Task Sample(Stream stream)
    {
        CancellationToken token = stream.Stop.Token;
        int quiet = 0;
        PassiveNetworkReading? previous = null;
        try
        {
            while (true)
            {
                // Starting the asynchronous acquisition under the gate linearizes it
                // with final unsubscribe. The underlying OS query runs on a worker.
                Task<PassiveNetworkReading?> next;
                lock (gate)
                {
                    if (stream.Subscribers.Count == 0) return;
                    next = read(stream.AdapterId);
                }
                PassiveNetworkReading? reading;
                try { reading = await next.WaitAsync(ReadDeadline, token).ConfigureAwait(false); }
                catch (TimeoutException) { reading = null; }
                if (reading is not null &&
                    (reading.Counters.AdapterId != stream.AdapterId || reading.Counters.Received < 0 ||
                     reading.Counters.Sent < 0 || !IsFresh(reading, clock.GetTimestamp(), ReplayFreshness)))
                    reading = null;

                lock (gate)
                {
                    if (stream.Subscribers.Count == 0 || token.IsCancellationRequested) return;
                    var item = new PassiveNetworkUpdate(++stream.Sequence, reading);
                    stream.Last = item;
                    foreach (var subscriber in stream.Subscribers) subscriber.Channel.Writer.TryWrite(item);
                }

                var interval = NextCadence(previous, reading, ref quiet);
                previous = reading;
                await delay(interval, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            Task? cancellation;
            lock (gate)
            {
                // A new subscription may already have restarted the same adapter.
                if (streams.TryGetValue(stream.AdapterId, out var current) && ReferenceEquals(current, stream))
                    streams.Remove(stream.AdapterId);
                foreach (var subscriber in stream.Subscribers) subscriber.Channel.Writer.TryComplete();
                stream.Subscribers.Clear();
                cancellation = stream.Cancellation;
            }
            try
            {
                if (cancellation is not null) await cancellation.ConfigureAwait(false);
            }
            finally { stream.Stop.Dispose(); }
        }
    }
}
