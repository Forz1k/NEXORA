using System.Net.NetworkInformation;
using Nexora.Core;

internal static class NetworkDiagnosticsCases
{
    internal static readonly (string Name, Action<string> Run)[] All =
    [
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
        })
    ];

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
