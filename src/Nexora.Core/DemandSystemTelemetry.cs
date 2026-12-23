namespace Nexora.Core;

/// <summary>Identity of the verified running peer, never persisted or displayed.</summary>
public readonly record struct NativeTelemetryGeneration(uint ProcessId, long CreationFileTime);

/// <summary>System-wide NX12 values only: never hosts an own-process or GPU-memory value.</summary>
public readonly record struct NativeSystemTelemetry(long SampleMillis, SystemCpuCounters? Cpu,
    (ulong Total, ulong Available)? Memory, NativeTelemetryGeneration? ProcessGeneration = null)
{
    internal static bool IsFreshQpc(long sampleMillis, long systemTicks, long ticksPerSecond)
    {
        if (sampleMillis <= 0 || systemTicks <= 0 || ticksPerSecond <= 0) return false;
        // The Windows Host also records system-wide QPC normalized to 100ns.
        // Match its floor-to-ms and keep the arithmetic safe for long-uptime values.
        Int128 elapsed = (Int128)systemTicks * 1000 / ticksPerSecond - sampleMillis;
        return elapsed >= 0 && elapsed < 4000;
    }

    internal static NativeSystemTelemetry? FromSnapshot(ulong[] values)
    {
        if (values.Length != 22 || (values[0] >> 21) != 0 || !HasField(0) ||
            values[1] == 0)
            return null;

        var cpu = HasField(1) && HasField(2) && HasField(3) && HasField(4) &&
                  values[2] > 0 && values[4] >= values[3]
            ? new SystemCpuCounters(values[3], values[4], values[5]) : (SystemCpuCounters?)null;
        (ulong Total, ulong Available)? memory = HasField(5) && HasField(6) &&
                      values[6] > 0 && values[7] <= values[6] ? (values[6], values[7]) : null;
        return cpu.HasValue || memory.HasValue ? new((long)(values[1] / 10_000), cpu, memory) : null;

        bool HasField(int field) => (values[0] & (1UL << field)) != 0;
    }
}

/// <summary>Coalesces explicit consumers of an already running read-only provider. No timer or startup action.</summary>
public sealed class DemandSystemTelemetry(
    Func<string, CancellationToken, Task<NativeSystemTelemetry?>> read, TimeProvider clock)
{
    private static readonly TimeSpan CacheAge = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan Refresh = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan GamingRefresh = TimeSpan.FromSeconds(3);
    private bool economy;
    // The game profile only narrows demand. No timer, additional collector, stale-data
    // grace, or global power policy; an in-flight authorized reading is allowed to finish.
    public void SetGamingCadence(bool active) { lock (gate) economy = active; }

    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(8);
    private readonly object gate = new();
    private NativeSystemTelemetry? cached;
    private long completedAt;
    private bool hadResult;
    private object generation = new();
    private string? scope;
    private Task? pending;
    private CancellationTokenSource? cancellation;

    public void SelectProvider(string? selector)
    {
        CancellationTokenSource? old;
        lock (gate)
        {
            // Reopening an already selected provider is not a switch. Keep one
            // in-flight read, its freshness timestamp, and the failure backoff.
            if (string.Equals(scope, selector, StringComparison.Ordinal)) return;
            scope = selector;
            cached = null;
            hadResult = false;
            generation = new object();
            old = cancellation;
        }
        try { old?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Returns a fresh result if ready and, if due, requests at most one new reading.</summary>
    public NativeSystemTelemetry? ReadOnDemand()
    {
        lock (gate)
        {
            if (scope is not { } target) return null;
            long now = clock.GetTimestamp();
            bool usableClock = hadResult && now >= completedAt;
            var age = usableClock ? clock.GetElapsedTime(completedAt, now) : TimeSpan.Zero;
            if (pending is null && (!usableClock || age >= (cached.HasValue ? (economy ? GamingRefresh : Refresh) : Retry)))
            {
                var request = new CancellationTokenSource();
                cancellation = request;
                object run = generation;
                pending = Task.Run(() => Collect(target, run, request));
            }
            return usableClock && age < CacheAge ? cached : null;
        }
    }

    internal Task? Pending { get { lock (gate) return pending; } }

    private async Task Collect(string target, object run, CancellationTokenSource request)
    {
        NativeSystemTelemetry? result = null;
        try
        {
            request.Token.ThrowIfCancellationRequested();
            result = await read(target, request.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(generation, run))
                {
                    cached = result;
                    completedAt = clock.GetTimestamp();
                    hadResult = true;
                }
                pending = null;
                cancellation = null;
            }
            request.Dispose();
        }
    }
}
