using Nexora.Core;

namespace Nexora.Connect;

// All pulls share one generation-bound facade. No background timer or cache.
internal sealed class MonitorCoordinator(HostedCoarseMonitor source,Pairing state,Func<bool> eligible)
{
    internal bool Current(object scope)=>eligible()&&scope is HostedCoarseMonitor.Scope typed&&source.IsCurrent(typed);
    internal Task<bool> Grant(string id,CancellationToken token)=>GrantCandidate(state.MonitorCandidate(id),token);
    internal Task<bool> Grant(Pairing.OwnerRow exact,CancellationToken token)=>GrantCandidate(state.MonitorCandidate(exact),token);
    private async Task<bool> GrantCandidate(object? candidate,CancellationToken token)
    {
        if(candidate is null||token.IsCancellationRequested||!eligible())return false;
        var scope=await source.QualifyExistingStudioAsync(token);
        // Recheck local grant/lifecycle under Pairing's same gate.
        return scope!=null&&state.AllowMonitor(candidate,scope,Current,()=>!token.IsCancellationRequested&&eligible());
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
