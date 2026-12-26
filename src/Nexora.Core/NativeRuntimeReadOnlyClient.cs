using System.Diagnostics;
using System.Reflection;

namespace Nexora.Core;

// One pull of an already-existing packaged Host. No listener, timer, launch,
// shutdown, user settings or alternate provider. Internal only: packaged
// Studio and its owned diagnostics use it. Connect has no access to this API.
internal static class NativeRuntimeReadOnlyClient
{
    internal static async Task<NativeSystemTelemetry?> ReadExistingSystemAsync(Assembly embeddedConsumer,
        string ticket, CancellationToken token, NativeTelemetryGeneration? expected = null)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            // Fixed adjacent path and embedded build digest; the existing
            // local ticket is a selector, never authentication by itself.
            if (!NativeRuntimePeer.ValidTicket(ticket)) return null;
            using var package = new NativeRuntimePackagePin(embeddedConsumer);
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
            return NativeSystemTelemetry.FromSnapshot(snapshot) is { } reading && Stopwatch.IsHighResolution &&
                NativeSystemTelemetry.IsFreshQpc(reading.SampleMillis, Stopwatch.GetTimestamp(), Stopwatch.Frequency)
                ? reading with { ProcessGeneration = generation } : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
            NotSupportedException or EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or ArgumentException or
            OperationCanceledException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            return null; // Optional source remains unavailable, never a fabricated zero.
        }
    }
}
