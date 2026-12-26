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

    // Existing WPF demand broker and QA generation checks use the same verified
    // shared read-only client. Explicit Runtime lifecycle is still Studio-only.
    private static Task<NativeSystemTelemetry?> ReadExistingSystemAsync(string ticket, CancellationToken token,
        (uint Pid, long Created)? expected) => NativeRuntimeReadOnlyClient.ReadExistingSystemAsync(
            typeof(NamedRuntimePilot).Assembly, ticket, token,
            expected is { } identity ? new NativeTelemetryGeneration(identity.Pid, identity.Created) : null);
}
