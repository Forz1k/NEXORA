using Nexora.Core;

namespace Nexora.Connect;

// All pulls share one generation-bound facade. No background timer or cache.
internal sealed class MonitorCoordinator(HostedCoarseMonitor source,Pairing state)
{
    internal bool Current(object scope)=>scope is HostedCoarseMonitor.Scope typed && source.IsCurrent(typed);
    internal async Task<bool> Grant(string id,CancellationToken token)
    {
        if(state.MonitorCandidate(id) is not {} candidate)return false;
        var scope=await source.QualifyExistingStudioAsync(token);
        return scope!=null && !token.IsCancellationRequested && state.AllowMonitor(candidate,scope,Current);
    }

    internal async Task<byte[]?> Read(string token,CancellationToken cancellation)
    {
        if(state.CaptureMonitor(token,Current) is not {} permit ||
            permit.Grant.Scope is not HostedCoarseMonitor.Scope scope)return null;
        var result=await source.ReadOnceAsync(scope,cancellation);
        if(cancellation.IsCancellationRequested)return null;
        return state.CompleteMonitor(token,permit,Current,()=>System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new {status=result.HasValue?"available":"unavailable",cpuPercent=result?.CpuPercent,ramUsedPercent=result?.RamUsedPercent}));
    }
}
