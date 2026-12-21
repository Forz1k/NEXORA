using System.Net.NetworkInformation;
using Nexora.Core;

internal static class NetworkDiagnosticsCases
{
    internal static readonly (string Name, Action<string> Run)[] All =
    [
        ("Read-only BITS snapshot rejects invalid or truncated summaries and distinguishes absence from missing data", _directory =>
        {
            var none=NetworkBackgroundDownloads.Parse("OBS 0 0 0 0\r\n",0);
            Assert(none.State=="available" && none.Downloads==0,"empty state");
            Assert(NetworkBackgroundDownloads.Parse("OBS 6 1 2 2",0) is { State:"available", Downloads:6,Transferring:1,QueuedOrConnecting:2,Suspended:2 },"actual job states");
            Assert(NetworkBackgroundDownloads.Parse("STOPPED",0).State=="service_inactive"&&NetworkBackgroundDownloads.Parse("BOUND",0).State=="bounded","bounded vs stopped");
            foreach(var bad in new[]{"OBS 3 2 2 0","OBS 65 0 0 0","OBS -1 0 0 0","WARN\nOBS 2 1 0 1","OBS 1 0 0","UNAVAILABLE"})
                Assert(NetworkBackgroundDownloads.Parse(bad,0).State=="unavailable","unexpected status");
            Assert(NetworkBackgroundDownloads.Parse("OBS 0 0 0 0",1).State=="unavailable","process failure reported as zero");
        }),
        ("Network V18 TCP session retains partial coverage, missing windows and continuous exact connections", _ => TcpSessionHistoryChecks.Coverage()),
        ("Network V18 TCP session bounds samples, wide sums and stale counter intervals", _ => TcpSessionHistoryChecks.WideByteCounts()),
        ("Network V17 distinguishes sustained paired TCP receive from bursts, missing data and PID reuse", _ => TcpObservedTrafficChecks.PersistentRx()),
        ("Network V16 joins only comparable TCP counter samples and rejects malformed owner tables", _ => TcpObservedTrafficChecks.LayoutAndCounters()),
        ("Network V16 reduces polling only after distinct idle observations", _ => TcpObservedTrafficChecks.AdaptiveCadence()),
        ("Network V16 authenticates x64 TCP topology on Windows; unsupported platforms report unavailable", _ => TcpObservedTrafficChecks.PlatformShape()),
        ("Network V15 shares live subscriptions, reports unavailable, and cancels last demand", _ => NetworkSubscriptionChecks.Lifecycle()),
        ("Network V15 subscriptions cap adapters and consumers without allocating unbounded queues", _ => NetworkSubscriptionChecks.Bounds()),
        ("Passive network consumers share a bounded single flight per exact adapter", _directory =>
        {
            var clock = new TrafficClock();
            var sampler = new NetworkPassiveSampler(clock);
            using var release = new ManualResetEventSlim();
            int reads = 0;
            NetworkMonitorHistory.Snapshot? Reading(string id)
            {
                Interlocked.Increment(ref reads);
                if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Test gate");
                return new(id, 50, 20, null, null);
            }
            var first = sampler.Request("selected", () => Reading("selected"));
            var same = sampler.Request("selected", () => throw new InvalidOperationException("Duplicate kernel read"));
            Assert(ReferenceEquals(first,same), "desktop and monitor should share the same operation");
            Task<PassiveNetworkReading?>[] more = Enumerable.Range(1,7)
                .Select(i => sampler.Request("other-" + i, () => Reading("other-" + i))).ToArray();
            Assert(sampler.Request("too-many", () => throw new InvalidOperationException("Unbounded read")).Result is null,
                "busy keys should not allocate an unbounded queue");
            release.Set();
            Assert(Task.WhenAll(more.Append(first)).Wait(TimeSpan.FromSeconds(6)) && reads == 8,
                "bounded adapter reads did not finish exactly once");
            clock.Milliseconds = 400;
            var cached = sampler.Request("selected", () => throw new InvalidOperationException("Unneeded refresh")).Result;
            Assert(cached is { MeasuredTimestamp: 0, Counters.AdapterId: "selected" } && reads == 8,
                "consumer time replaced the actual snapshot time");
            clock.Milliseconds = 1000;
            Assert(sampler.Request("selected", () => Reading("wrong")).Result is null &&
                sampler.Request("other-1", () => Reading("other-1")).Result is { Counters.AdapterId: "other-1" } && reads == 10,
                "stale or cross-adapter sample was accepted");
        }),
        ("Passive adapter averages are time-weighted; shared acquisition is not a new interval", _directory =>
        {
            var clock = new TrafficClock();
            var history = new NetworkMonitorHistory();
            var sample = new NetworkMonitorHistory.Snapshot("only", 0, 0, null, null);
            history.Observe(sample, 0, clock);
            history.Observe(sample with { Received = 1_000_000, Sent = 250_000 }, 1000, clock);
            var third = sample with { Received = 2_000_000, Sent = 250_000 };
            history.Observe(third, 5000, clock);
            Assert(history.Observe(third, 5000, clock) is null && history.Points.Count == 2,
                "duplicate physical reading cleared or extended history");
            Assert(history.Aggregate() is { AverageRxMbps:3.2, AverageTxMbps:.4, PeakRxMbps:8, PeakTxMbps:2 } roll &&
                roll.Observed == TimeSpan.FromSeconds(5), "unweighted rate or consumer timestamp");
            history.Observe(third with { AdapterId = "changed" }, 6000, clock);
            Assert(history.Aggregate() is null, "old adapter history was reused");
        }),
        ("Runtime telemetry is opt-in, shared on demand, and only contains system fields", _directory =>
        {
            var clock = new TrafficClock();
            ulong[] packet = new ulong[22];
            packet[0] = 0x1ff; packet[1] = 10_000_000;
            packet[2] = 4; packet[3] = 50; packet[4] = 150; packet[5] = 75;
            packet[6] = 1000; packet[7] = 400; packet[9] = 99999;
            var reading = NativeSystemTelemetry.FromSnapshot(packet);
            Assert(reading is { SampleMillis:1000, Memory: { Total:1000, Available:400 } },
                "system memory confused with the native host working set");
            Assert(reading is { Cpu: not null }, "system CPU counters not decoded");
            packet[0] = 1 << 8;
            Assert(NativeSystemTelemetry.FromSnapshot(packet) is null, "host-only metrics masqueraded as system metrics");
            packet[0] = 0x7f; packet[7] = 1001;
            Assert(NativeSystemTelemetry.FromSnapshot(packet) is { Memory:null, Cpu:not null }, "invalid physical RAM was exposed");
            var gate = new TaskCompletionSource<NativeSystemTelemetry?>(TaskCreationOptions.RunContinuationsAsynchronously);
            int reads = 0;
            var broker = new DemandSystemTelemetry(async (ticket, stop) =>
            {
                Assert(ticket == "opted-in", "global provider was selected");
                Interlocked.Increment(ref reads);
                return await gate.Task.WaitAsync(stop);
            }, clock);
            broker.SelectProvider("opted-in");
            Assert(broker.Pending is null && reads == 0, "selection began automatic sampling");
            Assert(broker.ReadOnDemand() is null, "unmeasured reading was synthesized");
            Task original = broker.Pending ?? throw new InvalidOperationException("no demand job");
            broker.ReadOnDemand();
            Assert(ReferenceEquals(original, broker.Pending), "widgets started a duplicate read");
            gate.SetResult(reading);
            Assert(original.Wait(TimeSpan.FromSeconds(5)) && broker.ReadOnDemand() == reading && reads == 1,
                "cached actual system result wasn't reused");
            broker.SelectProvider(null);
            Assert(broker.ReadOnDemand() is null && broker.Pending is null && reads == 1, "disabled provider kept sampling");
        }),
        ("Gaming cadence throttles shared demand without scheduling work or stretching freshness", _directory =>
        {
            var clock = new TrafficClock();
            int reads = 0;
            var broker = new DemandSystemTelemetry((_,_) =>
            {
                Interlocked.Increment(ref reads);
                return Task.FromResult<NativeSystemTelemetry?>(new(clock.Milliseconds, null, (1024, 512)));
            }, clock);
            void Read() { broker.ReadOnDemand(); (broker.Pending ?? Task.CompletedTask).GetAwaiter().GetResult(); }
            broker.SelectProvider("owned");
            Read();
            broker.SetGamingCadence(true);
            clock.Milliseconds = 1500; Read();
            clock.Milliseconds = 2999; Read();
            Assert(reads == 1, "gaming reused no shared frame");
            clock.Milliseconds = 3000; Read();
            Assert(reads == 2, "gaming cadence never refreshed");
            broker.SetGamingCadence(false);
            clock.Milliseconds = 4499; Read();
            clock.Milliseconds = 4500; Read();
            Assert(reads == 3, "normal cadence not restored");
            clock.Milliseconds = 9000;
            broker.SetGamingCadence(true);
            Assert(reads == 3 && broker.Pending is null, "profile switch sampled an idle host");
            Assert(broker.ReadOnDemand() is null, "stale frame reused during game");
            (broker.Pending ?? Task.CompletedTask).GetAwaiter().GetResult();
            broker.SelectProvider(null); broker.SetGamingCadence(false); Read();
            Assert(reads == 4, "disabled source was polled");
        }),
        ("Native system broker cannot reopen a disabled scope and backs off when unavailable", _directory =>
        {
            var clock = new TrafficClock();
            int reads = 0;
            var failure = new DemandSystemTelemetry((_,_) =>
            {
                Interlocked.Increment(ref reads);
                return Task.FromResult<NativeSystemTelemetry?>(null);
            },clock);
            failure.SelectProvider("opted");
            failure.ReadOnDemand();
            (failure.Pending ?? Task.CompletedTask).GetAwaiter().GetResult();
            clock.Milliseconds = 7999;
            Assert(failure.ReadOnDemand() is null && failure.Pending is null && reads == 1, "fast failure loop");
            clock.Milliseconds++;
            failure.ReadOnDemand();
            (failure.Pending ?? Task.CompletedTask).GetAwaiter().GetResult();
            Assert(reads == 2, "retry was not demand-driven");

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finished = new TaskCompletionSource<NativeSystemTelemetry?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var broker = new DemandSystemTelemetry(async (_, token) =>
            {
                using var observed = token.Register(() => cancelled.TrySetResult());
                started.SetResult();
                return await finished.Task; // Simulates a completed OS read racing cancellation.
            }, clock);
            broker.SelectProvider("old");
            broker.ReadOnDemand();
            Assert(started.Task.Wait(TimeSpan.FromSeconds(5)), "could not start scoped read");
            var owned = broker.Pending ?? throw new InvalidOperationException("missing scoped task");
            broker.SelectProvider(null);
            Assert(cancelled.Task.Wait(TimeSpan.FromSeconds(5)), "scope did not cancel its read");
            finished.SetResult(new(1,null,(1024,512)));
            Assert(owned.Wait(TimeSpan.FromSeconds(5)) && broker.ReadOnDemand() is null && broker.Pending is null,
                "late cancelled read was resurrected");
        }),
        ("Local and Native Host clock origins never form a CPU pair", _directory =>
        {
            var obs = new WidgetCpuObservation();
            var host = new NativeTelemetryGeneration(12, 1000);
            Assert(obs.Observe(new(1000,new SystemCpuCounters(0,100,100))) is null,"first measurement borrowed stale state");
            Assert(obs.Observe(new(1000,new SystemCpuCounters(0,200,100),true,host)) is null,
                "equal timestamp from another clock origin reused rate");
            Assert(obs.Observe(new(2000,new SystemCpuCounters(20,250,150),true,host)) is > 0,
                "consecutive host readings did not produce CPU usage");
            Assert(obs.Observe(new(2500,new SystemCpuCounters(20,300,200))) is null, "host-to-Studio fallback blended clocks");
        }),
        ("V18 shared telemetry independently validates source age and rebaselines reused Host PID generations", _ =>
        {
            Assert(NativeSystemTelemetry.IsFreshQpc(10_000, 139_990, 10_000), "fresh QPC at 3999 ms rejected");
            Assert(!NativeSystemTelemetry.IsFreshQpc(10_000, 140_000, 10_000), "expired frame became fresh at receipt");
            Assert(!NativeSystemTelemetry.IsFreshQpc(10_001, 100_000, 10_000) &&
                   !NativeSystemTelemetry.IsFreshQpc(0, 100_000, 10_000) &&
                   !NativeSystemTelemetry.IsFreshQpc(1, long.MaxValue, 0), "invalid or future QPC accepted");
            Assert(NativeSystemTelemetry.IsFreshQpc(long.MaxValue, long.MaxValue, 1_000), "QPC scaling overflowed");

            var first = new WidgetResourceObservation<SystemCpuCounters?>(1000, new SystemCpuCounters(10,50,100),
                true, new(13, 101));
            var second = first with { Tick = 2000, Value = new SystemCpuCounters(20,80,150) };
            var restarted = second with { Tick = 3000, Value = new SystemCpuCounters(30,120,190),
                ProcessGeneration = new(13, 102) }; // same PID, different Windows creation time
            var later = restarted with { Tick = 4000, Value = new SystemCpuCounters(40,150,230) };
            var local = later with { Tick = 5000, Value = new SystemCpuCounters(50,200,250), FromNativeRuntime = false,
                ProcessGeneration = null };
            var unknown = later with { ProcessGeneration = null };
            var obs = new WidgetCpuObservation();
            Assert(obs.Observe(first) is null && obs.Observe(second) is > 0 &&
                   obs.Observe(second) is > 0 && obs.Observe(second with { Value = null }) is null,
                "duplicate freshness or contradictory repeated counter");
            Assert(WidgetCpuObservation.PairedRate(second, restarted) is null &&
                   WidgetCpuObservation.PairedRate(restarted, later) is > 0 && obs.Observe(restarted) is null &&
                   obs.Observe(later) is > 0, "reused Host PID was paired, or did not rebaseline");
            Assert(WidgetCpuObservation.PairedRate(later, local) is null &&
                   WidgetCpuObservation.PairedRate(later, unknown) is null && obs.Observe(local) is null,
                "fallback or unpinned native generations were paired");
        }),
        ("Passive adapter history: actual rates, bounded history, no stale gaps, null errors are not zero", _directory =>
        {
            var clock = new TrafficClock();
            var history = new NetworkMonitorHistory();
            var a = new NetworkMonitorHistory.Snapshot("selected", 0, 0, null, 2);
            Assert(history.Observe(a, 0, clock) is null, "single sample not a rate");
            for (int i=1;i<=35;i++)
            {
                var point = history.Observe(a with { Received=i*250000L, Sent=i*125000L, SendErrors=2+i }, i*2000, clock);
                Assert(point is { RxMbps:1, TxMbps:.5, ReceiveErrors:null, SendErrors:1 }, "units, direction or unsupported counter");
            }
            Assert(history.Points.Count==30, "bounded ring");
            Assert(history.Observe(a with { Received=1, Sent=5 },72000,clock) is null && history.Points.Count==0,"reset carried prior rows");
            Assert(history.Observe(null,74000,clock) is null && history.Observe(a,76000,clock) is null,"crossed missing snapshot");
            Assert(history.Observe(a,78000,clock) is {RxMbps:0, TxMbps:0},"valid idle lost");
            Assert(history.Observe(a with {AdapterId="other"},80000,clock) is null && history.Points.Count==0,"mixed interfaces");
            Assert(history.Observe(a with {AdapterId="other"},92000,clock) is null,"stale outage called current");
        }),
        ("Network probes accept one literal scoped address and reject unsafe or ambiguous targets", _directory =>
        {
            foreach (string input in new[] { "https://example.test", "game.example.test", "1.1.1.1:53", "1", "010.0.0.1",
                "0.0.0.0", "224.1.1.1", "255.255.255.255", "192.168.1.63", "::", "ff02::1", "::ffff:192.0.2.1",
                "fe80::1", "127.0.0.1", "192.0.2.1 192.0.2.2" })
                Assert(!NetworkProbeTarget.TryCreate(input, NetworkProbeScope.GameHost, out _),
                    "unsafe or ambiguous address accepted: " + input);
            Assert(NetworkProbeTarget.TryCreate(" 192.0.2.1 ", NetworkProbeScope.GameHost, out var host) &&
                host!.Address == "192.0.2.1", "numeric endpoint rejected");
            Assert(NetworkProbeTarget.TryCreate("::1", NetworkProbeScope.ThisPc, out _), "IPv6 loopback rejected");
            Assert(NetworkProbeTarget.TryCreate("127.0.0.1", NetworkProbeScope.ThisPc, out _), "IPv4 loopback rejected");
            Assert(!NetworkProbeTarget.TryCreate("192.0.2.1", NetworkProbeScope.ThisPc, out _), "remote endpoint mislabeled local");
        }),
        ("Explicit network run sends at most one bounded sequential series", _directory =>
        {
            int calls = 0, gaps = 0;
            var target = Target();
            var series = Guid.NewGuid();
            var result = NetworkDiagnostics.MeasureSeriesAsync(target, series, ReportedNetworkCondition.Download, _ =>
                Task.FromResult(new NetworkEcho(NetworkEchoKind.Reply, ++calls)),
                _ => { gaps++; return Task.CompletedTask; }, TimeProvider.System, CancellationToken.None).GetAwaiter().GetResult();

            Assert(calls == 12 && gaps == 11 && result.Complete && result.Replies == 12 &&
                result.Condition == ReportedNetworkCondition.Download && result.SeriesId == series &&
                result.MedianRttMs == 6.5 && result.P95RttMs == 12 && result.MeanAdjacentRttChangeMs == 1 &&
                result.EchoWithoutReplyPercent == 0, "bounded sample and RTT calculation did not match");
        }),
        ("Network timeout, other status, missing RTT, and local probe failure stay distinct", _directory =>
        {
            int calls = 0;
            var result = NetworkDiagnostics.MeasureSeriesAsync(Target(), Guid.NewGuid(), ReportedNetworkCondition.Idle, _ =>
            {
                return (++calls) switch
                {
                    1 => Task.FromResult(new NetworkEcho(NetworkEchoKind.Reply, 12)),
                    2 => Task.FromResult(new NetworkEcho(NetworkEchoKind.Timeout)),
                    3 => Task.FromResult(new NetworkEcho(NetworkEchoKind.Reply, 20)),
                    4 => Task.FromResult(new NetworkEcho(NetworkEchoKind.OtherIpStatus)),
                    _ => throw new PingException("simulated local ping error")
                };
            }, _ => Task.CompletedTask, TimeProvider.System, CancellationToken.None).GetAwaiter().GetResult();

            Assert(calls == 5 && result.ProbeUnavailable && !result.Complete && result.AccountedAttempts == 4 &&
                result.Replies == 2 && result.Timeouts == 1 && result.OtherIpStatuses == 1 &&
                result.EchoWithoutReplyPercent == 50 && result.MedianRttMs == 16 &&
                result.MeanAdjacentRttChangeMs is null, "local failure counted as loss or jitter bridged a gap");
            var unavailable = result with { Replies = 0, Timeouts = 0, OtherIpStatuses = 0, MedianRttMs = null };
            Assert(unavailable.EchoWithoutReplyPercent is null, "no attempts turned into zero loss");
        }),
        ("Network cancellation performs no extra probes or successful report", _directory =>
        {
            using var cancel = new CancellationTokenSource();
            int calls = 0;
            try
            {
                _ = NetworkDiagnostics.MeasureSeriesAsync(Target(), Guid.NewGuid(), ReportedNetworkCondition.Idle,
                    _ => { calls++; return Task.FromResult(new NetworkEcho(NetworkEchoKind.Reply, 1)); },
                    _ => { cancel.Cancel(); return Task.CompletedTask; }, TimeProvider.System, cancel.Token).GetAwaiter().GetResult();
                throw new InvalidOperationException("canceled series completed");
            }
            catch (OperationCanceledException) { }
            Assert(calls == 1, "another probe ran after cancellation");
        }),
        ("Network comparison validates scope, series, time, and load evidence", _directory =>
        {
            var target = Target();
            var series = Guid.NewGuid();
            var start = DateTimeOffset.UtcNow;
            var before = Result(target, series, ReportedNetworkCondition.Idle, start, 20);
            var after = Result(target, series, ReportedNetworkCondition.Upload, start.AddSeconds(10), 85);
            var comparison = NetworkDiagnostics.Compare(before, after);
            Assert(comparison is { Kind: NetworkComparisonKind.IdleVsReportedLoad, MedianDeltaMs: 65,
                P95DeltaMs: 65, EchoWithoutReplyDeltaPoints: 0 }, "load comparison or sign wrong");
            Assert(NetworkDiagnostics.Compare(before, after with { Condition = ReportedNetworkCondition.Idle })
                is { Kind: NetworkComparisonKind.RepeatedCondition }, "same-condition comparison mislabeled");
            Assert(NetworkDiagnostics.Compare(before, after with { Condition = ReportedNetworkCondition.Unknown }) is null,
                "unknown condition was inferred");
            Assert(NetworkDiagnostics.Compare(before, after with { SeriesId = Guid.NewGuid() }) is null,
                "different series compared");
            NetworkProbeTarget.TryCreate(target.Address, NetworkProbeScope.ProviderReference, out var provider);
            Assert(NetworkDiagnostics.Compare(before, after with { Target = provider! }) is null, "different scope compared");
            Assert(NetworkDiagnostics.Compare(before, after with { StartedAt = start.AddHours(1), FinishedAt = start.AddHours(2) }) is null,
                "separated observations compared");
            Assert(NetworkDiagnostics.Compare(before, after with { Replies = 8, Timeouts = 4 }) is
                { MedianDeltaMs: null, P95DeltaMs: null, EchoWithoutReplyDeltaPoints: > 33 },
                "strongly censored RTT sample used for a comparison");
            Assert(NetworkDiagnostics.Compare(before, after with { ProbeUnavailable = true }) is null,
                "incomplete measurement compared");
        }),
        ("Adapter counters bracket the same diagnostic and report real per-direction rates", _directory =>
        {
            var clock = new TrafficClock();
            List<string> calls = [];
            var result = NetworkInterfaceTraffic.ObserveAsync("chosen", _ =>
            {
                calls.Add("diagnostic");
                clock.Milliseconds += 4_000;
                return Task.FromResult(123);
            }, id =>
            {
                Assert(id == "chosen", "selected adapter not passed to counter source");
                calls.Add("read");
                return calls.Count == 1 ? new(id, 500, 60) : new(id, 2_000_500, 500_060);
            }, clock, default).GetAwaiter().GetResult();

            Assert(calls.SequenceEqual(["read", "diagnostic", "read"]) && result.Result == 123 &&
                result.Traffic is { AdapterId: "chosen", BytesReceived: 2_000_000, BytesSent: 500_000,
                    ReceiveMegabitsPerSecond: 4, SendMegabitsPerSecond: 1 } sample &&
                sample.Duration == TimeSpan.FromSeconds(4), "bracketing, direction or units were incorrect");
        }),
        ("Adapter counters distinguish valid zero from unavailable, stale and reset data", _directory =>
        {
            NetworkInterfaceTraffic.Counters start = new("chosen", 10_000, 20_000);
            NetworkTrafficSample? Sample(NetworkInterfaceTraffic.Counters? before,
                NetworkInterfaceTraffic.Counters? after, long milliseconds = 3_000)
            {
                var clock = new TrafficClock();
                int reads = 0;
                var result = NetworkInterfaceTraffic.ObserveAsync("chosen", _ =>
                {
                    clock.Milliseconds += milliseconds;
                    return Task.FromResult(true);
                }, _ => ++reads == 1 ? before : after, clock, default).GetAwaiter().GetResult();
                Assert(result.Result && reads == (before.HasValue ? 2 : 1), "missing counters changed the diagnostic");
                return result.Traffic;
            }

            Assert(Sample(start, start) is { BytesReceived: 0, BytesSent: 0 }, "valid idle interval was omitted");
            Assert(Sample(null, start) is null && Sample(start, null) is null &&
                Sample(start, start with { AdapterId = "changed" }) is null &&
                Sample(start, start with { BytesReceived = 9_999 }) is null &&
                Sample(start, start with { BytesSent = 19_999 }) is null &&
                Sample(start with { BytesSent = -1 }, start) is null &&
                Sample(start, start, 21_000) is null && Sample(start, start, 999) is null &&
                Sample(start, start, -1) is null, "unusable observation was reported as actual traffic");

            var missing = NetworkInterfaceTraffic.ObserveAsync("chosen", _ => Task.FromResult("complete"),
                _ => throw new NetworkInformationException(), new TrafficClock(), default).GetAwaiter().GetResult();
            Assert(missing.Result == "complete" && missing.Traffic is null, "counter failure hid the diagnostic");
        }),
        ("Cancelling adapter observation does not read or publish an additional counter sample", _directory =>
        {
            foreach (bool alreadyCancelled in new[] { true, false })
            {
                using var cancel = new CancellationTokenSource();
                int reads = 0, calls = 0;
                if (alreadyCancelled) cancel.Cancel();
                try
                {
                    _ = NetworkInterfaceTraffic.ObserveAsync("chosen", _ =>
                    {
                        calls++;
                        cancel.Cancel();
                        return Task.FromResult(1);
                    }, id => { reads++; return new(id, 0, 0); }, new TrafficClock(), cancel.Token).GetAwaiter().GetResult();
                    throw new InvalidOperationException("cancellation did not stop the observation");
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    Assert(reads == (alreadyCancelled ? 0 : 1) && calls == reads, "unexpected work after cancellation");
                }
            }
        })
    ];

    private sealed class TrafficClock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1_000;
        public override long GetTimestamp() => Milliseconds;
    }

    private static NetworkProbeTarget Target()
    {
        Assert(NetworkProbeTarget.TryCreate("192.0.2.1", NetworkProbeScope.GameHost, out var target), "test target");
        return target!;
    }

    private static NetworkProbeResult Result(NetworkProbeTarget target, Guid series, ReportedNetworkCondition condition,
        DateTimeOffset start, int milliseconds) =>
        NetworkDiagnostics.Summarize(target, series, condition, start, start.AddSeconds(3),
            Enumerable.Repeat(new NetworkEcho(NetworkEchoKind.Reply, milliseconds), NetworkDiagnostics.ProbeCount).ToArray());

    private static void Assert(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
