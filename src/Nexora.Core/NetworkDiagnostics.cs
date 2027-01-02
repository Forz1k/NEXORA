using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Nexora.Core;

public enum NetworkProbeScope { ThisPc, Router, ProviderReference, GameHost }
public enum ReportedNetworkCondition { Idle, Download, Upload, MixedLoad, Unknown }

public sealed record NetworkProbeTarget
{
    private NetworkProbeTarget(string address, NetworkProbeScope scope) => (Address, Scope) = (address, scope);

    public string Address { get; }
    public NetworkProbeScope Scope { get; }

    public static bool TryCreate(string? input, NetworkProbeScope scope, out NetworkProbeTarget? target)
    {
        target = null;
        if (!Enum.IsDefined(scope) || input is not { Length: > 0 and <= 64 }) return false;
        string literal = input.Trim();
        if (literal.Any(c => !char.IsAsciiHexDigit(c) && c is not ('.' or ':' or '%')) ||
            !IPAddress.TryParse(literal, out var address)) return false;

        bool loopback = IPAddress.IsLoopback(address);
        if (loopback != (scope == NetworkProbeScope.ThisPc)) return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            // The final two bits are set for every possible directed broadcast on a contiguous
            // IPv4 subnet of /30 or shorter. Reject ambiguous literals even without a route lookup.
            if (literal != address.ToString() || bytes[0] is 0 or >= 224 || (bytes[3] & 3) == 3)
                return false;
        }
        else if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.IsIPv4MappedToIPv6 || address.IsIPv6Multicast ||
                (address.IsIPv6LinkLocal ? address.ScopeId <= 0 || scope != NetworkProbeScope.Router : address.ScopeId != 0))
                return false;
        }
        else return false;

        target = new(address.ToString(), scope);
        return true;
    }
}

public enum NetworkEchoKind { Reply, Timeout, OtherIpStatus, ProbeUnavailable }
internal readonly record struct NetworkEcho(NetworkEchoKind Kind, long? RoundTripMs = null);

public sealed record NetworkProbeResult(NetworkProbeTarget Target, Guid SeriesId, ReportedNetworkCondition Condition,
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, int Planned, int Replies, int Timeouts, int OtherIpStatuses,
    bool ProbeUnavailable, double? MedianRttMs, long? P95RttMs, double? MeanAdjacentRttChangeMs)
{
    // Volatile ordered evidence from the same probe; no additional packets.
    internal IReadOnlyList<NetworkEcho> Echoes { get; init; } = Array.Empty<NetworkEcho>();
    public int AccountedAttempts => Replies + Timeouts + OtherIpStatuses;
    public bool Complete => !ProbeUnavailable && AccountedAttempts == Planned;
    // Not game-packet loss. A timeout can be an ICMP filter/rate-limit; a local error is not an observation.
    public double? EchoWithoutReplyPercent => AccountedAttempts == 0 ? null
        : 100d * (Timeouts + OtherIpStatuses) / AccountedAttempts;
}

public enum NetworkComparisonKind { RepeatedCondition, IdleVsReportedLoad }
public sealed record NetworkProbeComparison(NetworkComparisonKind Kind, double? MedianDeltaMs, long? P95DeltaMs,
    double? MeanAdjacentRttChangeDeltaMs, double EchoWithoutReplyDeltaPoints);

public static class NetworkDiagnostics
{
    public const int ProbeCount = 12;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan ProbeGap = TimeSpan.FromMilliseconds(300);

    /// <summary>Call only after an explicit user request for this one address and condition. No DNS or background sampling.</summary>
    public static async Task<NetworkProbeResult> MeasureAsync(NetworkProbeTarget target, Guid seriesId,
        ReportedNetworkCondition condition, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var ping = new Ping();
        var address = IPAddress.Parse(target.Address);
        var buffer = new byte[32];
        return await MeasureSeriesAsync(target, seriesId, condition, async cancel =>
        {
            var reply = await ping.SendPingAsync(address, ProbeTimeout, buffer, options: null, cancellationToken: cancel)
                .ConfigureAwait(false);
            return reply.Status switch
            {
                IPStatus.Success => new(NetworkEchoKind.Reply, reply.RoundtripTime),
                IPStatus.TimedOut => new(NetworkEchoKind.Timeout),
                _ => new(NetworkEchoKind.OtherIpStatus)
            };
        }, cancel => Task.Delay(ProbeGap, cancel), TimeProvider.System, token).ConfigureAwait(false);
    }

    internal static async Task<NetworkProbeResult> MeasureSeriesAsync(NetworkProbeTarget target, Guid seriesId,
        ReportedNetworkCondition condition, Func<CancellationToken, Task<NetworkEcho>> probe,
        Func<CancellationToken, Task> gap, TimeProvider clock, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (seriesId == Guid.Empty || !Enum.IsDefined(condition)) throw new ArgumentException("Invalid probe context.");
        var start = clock.GetUtcNow();
        var echoes = new List<NetworkEcho>(ProbeCount);
        for (int i = 0; i < ProbeCount; i++)
        {
            token.ThrowIfCancellationRequested();
            NetworkEcho echo;
            try { echo = await probe(token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is PingException or SocketException or PlatformNotSupportedException or UnauthorizedAccessException)
            { echo = new(NetworkEchoKind.ProbeUnavailable); }

            token.ThrowIfCancellationRequested();
            if (!Enum.IsDefined(echo.Kind) ||
                (echo.Kind == NetworkEchoKind.Reply ? echo.RoundTripMs is null or < 0 : echo.RoundTripMs is not null))
                echo = new(NetworkEchoKind.ProbeUnavailable);
            echoes.Add(echo);
            if (echo.Kind == NetworkEchoKind.ProbeUnavailable) break;
            if (i < ProbeCount - 1) await gap(token).ConfigureAwait(false);
        }

        return Summarize(target, seriesId, condition, start, clock.GetUtcNow(), echoes);
    }

    internal static NetworkProbeResult Summarize(NetworkProbeTarget target, Guid seriesId, ReportedNetworkCondition condition,
        DateTimeOffset started, DateTimeOffset finished, IReadOnlyList<NetworkEcho> echoes)
    {
        var sorted = echoes.Where(x => x.Kind == NetworkEchoKind.Reply).Select(x => x.RoundTripMs!.Value).Order().ToArray();
        int n = sorted.Length;
        var changes = new List<double>(Math.Max(0, n - 1));
        for (int i = 1; i < echoes.Count; i++)
            if (echoes[i - 1].RoundTripMs is long prior && echoes[i].RoundTripMs is long current)
                changes.Add(Math.Abs((double)current - prior));

        return new(target, seriesId, condition, started, finished, ProbeCount, n,
            echoes.Count(x => x.Kind == NetworkEchoKind.Timeout), echoes.Count(x => x.Kind == NetworkEchoKind.OtherIpStatus),
            echoes.Any(x => x.Kind == NetworkEchoKind.ProbeUnavailable),
            n == 0 ? null : sorted[n / 2] / 2d + sorted[(n - 1) / 2] / 2d,
            n == 0 ? null : sorted[(int)Math.Ceiling(n * .95) - 1], changes.Count == 0 ? null : changes.Average())
            { Echoes = Array.AsReadOnly(echoes.ToArray()) };
    }

    public static NetworkProbeComparison? Compare(NetworkProbeResult before, NetworkProbeResult after)
    {
        // Series ID is ephemeral and explicitly ties passes on a user-observed unchanged path.
        // Equal IP/scope do not prove the route or radio conditions stayed the same.
        if (before.SeriesId == Guid.Empty || before.SeriesId != after.SeriesId || before.Target != after.Target ||
            !before.Complete || !after.Complete || before.Planned != ProbeCount || after.Planned != ProbeCount ||
            before.FinishedAt < before.StartedAt || after.FinishedAt < after.StartedAt ||
            after.StartedAt < before.FinishedAt || after.StartedAt - before.FinishedAt > TimeSpan.FromMinutes(10) ||
            before.Condition == ReportedNetworkCondition.Unknown || after.Condition == ReportedNetworkCondition.Unknown)
            return null;

        var kind = before.Condition == after.Condition ? NetworkComparisonKind.RepeatedCondition
            : before.Condition == ReportedNetworkCondition.Idle && after.Condition is
                ReportedNetworkCondition.Download or ReportedNetworkCondition.Upload or ReportedNetworkCondition.MixedLoad
                    ? NetworkComparisonKind.IdleVsReportedLoad
                    : (NetworkComparisonKind?)null;
        if (kind is null) return null;

        // Suppress RTT comparisons if the responding subset is too small; still compare observed echo non-replies.
        bool enoughReplies = before.Replies >= 9 && after.Replies >= 9;
        return new(kind.Value, enoughReplies ? after.MedianRttMs - before.MedianRttMs : null,
            enoughReplies ? after.P95RttMs - before.P95RttMs : null,
            enoughReplies ? after.MeanAdjacentRttChangeMs - before.MeanAdjacentRttChangeMs : null,
            after.EchoWithoutReplyPercent!.Value - before.EchoWithoutReplyPercent!.Value);
    }
}
