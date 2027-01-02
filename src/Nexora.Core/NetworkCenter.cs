using System.Net.Sockets;

namespace Nexora.Core;

// Local route-table evidence, not a trace of where ICMP packets actually travelled.
internal sealed record NetworkRouteObservation(AddressFamily Family, uint Index, string AdapterId, string Name);
internal sealed record NetworkRouteEvidence(NetworkRouteObservation? Before, NetworkRouteObservation? After)
{
    internal bool Stable => NetworkCenter.SameInterface(Before,After);
}

internal static class NetworkCenter
{
    internal static bool SameInterface(NetworkRouteObservation? a, NetworkRouteObservation? b) =>
        a != null && b != null && a.Index != 0 && a.Index == b.Index &&
        a.Family is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6 && a.Family == b.Family &&
        !string.IsNullOrWhiteSpace(a.AdapterId) && string.Equals(a.AdapterId,b.AdapterId,StringComparison.Ordinal);

    internal static NetworkProbeComparison? Compare(NetworkProbeResult? baseline, NetworkProbeResult current,
        NetworkRouteEvidence? previousRoute, NetworkRouteEvidence route, bool confirmed, long previousEnd, long end)
    {
        if (!confirmed || baseline == null || previousRoute is not { Stable:true } || !route.Stable ||
            !SameInterface(previousRoute.Before,route.Before) ||
            previousEnd < 0 || end < previousEnd || end-previousEnd > 600_000 ||
            Attempts(baseline) == null || Attempts(current) == null)
            return null;
        return NetworkDiagnostics.Compare(baseline,current);
    }

    // Validate receipt against the original reducer, rather than manufacturing missing attempts.
    internal static IReadOnlyList<NetworkEcho>? Attempts(NetworkProbeResult result)
    {
        var list = result.Echoes;
        if (result.Planned != NetworkDiagnostics.ProbeCount || list.Count == 0 || list.Count > result.Planned ||
            list.Any(e => !Enum.IsDefined(e.Kind) ||
                (e.Kind == NetworkEchoKind.Reply ? e.RoundTripMs is null or <0 : e.RoundTripMs != null)) ||
            list.Take(list.Count-1).Any(e => e.Kind == NetworkEchoKind.ProbeUnavailable))
            return null;
        var reduced = NetworkDiagnostics.Summarize(result.Target,result.SeriesId,result.Condition,result.StartedAt,result.FinishedAt,list);
        if (reduced.Replies != result.Replies || reduced.Timeouts != result.Timeouts ||
            reduced.OtherIpStatuses != result.OtherIpStatuses || reduced.ProbeUnavailable != result.ProbeUnavailable ||
            reduced.MedianRttMs != result.MedianRttMs || reduced.P95RttMs != result.P95RttMs ||
            reduced.MeanAdjacentRttChangeMs != result.MeanAdjacentRttChangeMs ||
            (!reduced.ProbeUnavailable && list.Count != result.Planned))
            return null;
        return list;
    }
}
