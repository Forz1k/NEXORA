using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;

namespace Nexora.App;

internal static partial class NamedRuntimePilot
{
    static partial void OnSystemReadingsActivated(string ticket) => EnableV14SystemReadings(ticket);
    static partial void OnSystemReadingsDisabled() => DisableV14SystemReadings();

    private static readonly DemandSystemTelemetry V14Readings = new(ReadExistingSystemAsync, TimeProvider.System);

    internal static void EnableV14SystemReadings(string? ticket = null)
    {
        if (IsPackaged) V14Readings.SelectProvider(ticket ?? StudioTicket);
    }

    internal static void SetGamingCadence(bool active) => V14Readings.SetGamingCadence(active);

    internal static void DisableV14SystemReadings() => V14Readings.SelectProvider(null);

    private static bool IsFresh(NativeSystemTelemetry reading) => Stopwatch.IsHighResolution &&
        NativeSystemTelemetry.IsFreshQpc(reading.SampleMillis, Stopwatch.GetTimestamp(), Stopwatch.Frequency);

    internal static NativeSystemTelemetry? ReadV14SystemOnDemand()
    {
        // Cache readiness and its acquisition time are distinct. A delayed or
        // repeated native snapshot does not become fresh at IPC receipt time.
        return V14Readings.ReadOnDemand() is { } reading && IsFresh(reading) ? reading : null;
    }

    private static Task<NativeSystemTelemetry?> ReadExistingSystemAsync(string ticket, CancellationToken token) =>
        ReadExistingSystemAsync(ticket, token, null);

    // QA additionally pins the process generation of its own disposable Host for every read.
    private static async Task<NativeSystemTelemetry?> ReadExistingSystemAsync(string ticket, CancellationToken token,
        (uint Pid, long Created)? expected)
    {
        // No process launch, new ticket, persistent connection or extra protocol operation.
        try
        {
            token.ThrowIfCancellationRequested();
            using var package = new VerifiedHost();
            token.ThrowIfCancellationRequested();
            using var channel = Channel.Open(package, ticket);
            if (channel is null) return null;
            var peer = new NativeTelemetryGeneration(channel.Pid, channel.CreationFileTime());
            if (expected is {} identity &&
                (peer.ProcessId != identity.Pid || peer.CreationFileTime != identity.Created)) return null;
            ulong[] snapshot = await Snapshot(channel, token).ConfigureAwait(false);
            return NativeSystemTelemetry.FromSnapshot(snapshot) is { } reading && IsFresh(reading)
                ? reading with { ProcessGeneration = peer } : null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null; // Only the optional telemetry source falls back, not the current-process view.
        }
    }
}
