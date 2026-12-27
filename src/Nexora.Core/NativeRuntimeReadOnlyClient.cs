using System.Diagnostics;
using System.Reflection;

namespace Nexora.Core;

// One pull of an already-existing packaged Host. No listener, timer, launch,
// shutdown, user settings or alternate provider. Internal only: packaged
// Studio/diagnostics and the closed Connect monitor facades use it.
internal static class NativeRuntimeReadOnlyClient
{
    internal static async Task<NativeSystemTelemetry?> ReadExistingSystemAsync(Assembly embeddedConsumer,
        string ticket, CancellationToken token, NativeTelemetryGeneration? expected = null,
        RuntimePinScope scope=RuntimePinScope.Adjacent,Action<NativeRuntimeGenerationFence>? retain=null)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            // Fixed adjacent path and embedded build digest; the existing
            // local ticket is a selector, never authentication by itself.
            if (!NativeRuntimePeer.ValidTicket(ticket)) return null;
            using var package = new NativeRuntimePackagePin(embeddedConsumer,scope);
            token.ThrowIfCancellationRequested();
            using var peer = NativeRuntimePeer.Open(package, ticket, waitable: true);
            if (peer is null || !peer.IsLive()) return null;
            var generation = new NativeTelemetryGeneration(peer.Pid, peer.CreationFileTime());
            if (expected is { } require && require != generation) return null;
            var protocol = new NativeRuntimeReadOnlyProtocol(peer.Stream);
            ulong[] snapshot = await protocol.ReadSnapshot(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // The same pinned process generation must remain live when the
            // complete, unsubscribed observation is accepted.
            if (!peer.IsLive() || peer.CreationFileTime() != generation.CreationFileTime) return null;
            token.ThrowIfCancellationRequested();
            package.RequireActive();
            if(NativeSystemTelemetry.FromSnapshot(snapshot) is not {} reading||!Stopwatch.IsHighResolution||
                !NativeSystemTelemetry.IsFreshQpc(reading.SampleMillis,Stopwatch.GetTimestamp(),Stopwatch.Frequency))return null;
            if(retain is not null)
            {
                var fence=peer.RetainGeneration(generation);
                try{retain(fence);}catch{fence.Dispose();throw;}
            }
            return reading with{ProcessGeneration=generation};
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
            NotSupportedException or EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or ArgumentException or
            OperationCanceledException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            return null; // Optional source remains unavailable, never a fabricated zero.
        }
    }
}
