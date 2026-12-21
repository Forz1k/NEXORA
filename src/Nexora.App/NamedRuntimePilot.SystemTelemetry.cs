using System;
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

    internal static NativeSystemTelemetry? ReadV14SystemOnDemand() => V14Readings.ReadOnDemand();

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
            if (channel is null || expected is {} identity &&
                (channel.Pid != identity.Pid || channel.CreationFileTime() != identity.Created)) return null;
            ulong[] snapshot = await Snapshot(channel, token).ConfigureAwait(false);
            return NativeSystemTelemetry.FromSnapshot(snapshot);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null; // Only the optional telemetry source falls back, not the current-process view.
        }
    }
}
