using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;

namespace Nexora.App;

internal static partial class NamedRuntimePilot
{
    // A real, isolated WPF client plus one verified, disposable Host; no desktop,
    // settings, games or user directories. Capturing stdout as JSONL retains partial
    // progress; a run is incomplete without zero exit and a validated final frame.
    internal static async Task<int> QaV17ActiveRuntime(bool hour)
    {
        if (!IsPackaged) return 2;
        using var limit = new CancellationTokenSource(hour ? TimeSpan.FromMinutes(64) : TimeSpan.FromSeconds(90));
        var token = limit.Token;
        using var pin = new VerifiedHost();
        string ticket = Guid.NewGuid().ToString("N");
        if (ticket == StudioTicket || ticket == TrayTicket) return 2;
        using (var probe = Channel.Open(pin, ticket)) if (probe is not null) return 3;
        using var host = pin.Start(ticket, v14Headless: true);
        try { return await MeasureV17(pin, host, ticket, hour, token).ConfigureAwait(false); }
        finally { StopOwnedFixture(host); }
    }

    private static async Task<int> MeasureV17(VerifiedHost pin, Process host, string ticket, bool hour, CancellationToken token)
    {
        static void Emit<T>(T row) { Console.WriteLine(JsonSerializer.Serialize(row)); Console.Out.Flush(); }
        using var studio = Process.GetCurrentProcess();
        var identity = ((uint)host.Id, host.StartTime.ToUniversalTime().ToFileTimeUtc());
        int reads = 0, missing = 0, samples = 0;
        var broker = new DemandSystemTelemetry(async (key, stop) =>
        {
            var data = await ReadExistingSystemAsync(key, stop, identity).ConfigureAwait(false);
            if (data is not { Cpu: not null, Memory: not null }) Interlocked.Increment(ref missing);
            Interlocked.Increment(ref reads);
            return data;
        }, TimeProvider.System);
        var cpuWidget = new WidgetCpuObservation();
        var clock = Stopwatch.StartNew();
        try
        {
            using (var initial = await WaitConnect(pin, ticket, token).ConfigureAwait(false))
            {
                if (initial.Pid != identity.Item1 || initial.CreationFileTime() != identity.Item2) return 1;
                await initial.Hello(token).ConfigureAwait(false);
            }
            Emit(new { kind = "start", schema = "nexora.active-runtime.v17", hour, studioPid = studio.Id,
                hostPid = identity.Item1, hostCreated = identity.Item2.ToString(CultureInfo.InvariantCulture),
                gpuPercent = (double?)null, vramBytes = (long?)null, gpuSource = "not-collected-by-this-scenario" });
            broker.SelectProvider(ticket);
            for (int phase = 0; phase < 5; phase++)
            {
                bool active = phase is >= 1 and <= 3;
                long budget = active ? (hour ? 1_200_000 : 12_000) : 5_000;
                if (phase == 4) broker.SelectProvider(null);
                broker.SetGamingCadence(phase == 2);
                var since = clock.ElapsedMilliseconds;
                int before = reads;
                do
                {
                    token.ThrowIfCancellationRequested();
                    long? tick = null;
                    double? cpu = null;
                    ulong? systemRamTotal = null, systemRamAvailable = null;
                    if (active)
                    {
                        // This idempotent attachment must neither invalidate the
                        // cache nor multiply the two visible metric consumers.
                        broker.SelectProvider(ticket);
                        _ = broker.ReadOnDemand(); _ = broker.ReadOnDemand();
                        if (broker.Pending is {} work) await work.WaitAsync(token).ConfigureAwait(false);
                        var frame = broker.ReadOnDemand();
                        if (frame is not { Cpu: not null, Memory: {} memory } ||
                            ReadOnlySystemCounters.Memory(frame) != memory) return 1;
                        var source = ReadOnlySystemCounters.Cpu(frame);
                        if (!source.FromNativeRuntime) return 1;
                        tick = source.Tick; cpu = cpuWidget.Observe(source);
                        systemRamTotal = memory.Total; systemRamAvailable = memory.Available;
                    }
                    else if (broker.Pending is not null ||
                             (phase == 4 && broker.ReadOnDemand() is not null) || reads != before) return 1;
                    host.Refresh(); studio.Refresh();
                    if (host.HasExited) return 1;
                    Emit(new { kind = "sample", seq = ++samples, phase, ms = clock.ElapsedMilliseconds,
                        reads = Volatile.Read(ref reads), tick, cpu, systemRamTotal, systemRamAvailable, hostCpu = host.TotalProcessorTime.Ticks,
                        hostWs = host.WorkingSet64, hostPrivate = host.PrivateMemorySize64,
                        hostHandles = host.HandleCount, hostThreads = host.Threads.Count,
                        studioCpu = studio.TotalProcessorTime.Ticks, studioWs = studio.WorkingSet64,
                        studioPrivate = studio.PrivateMemorySize64, studioHandles = studio.HandleCount,
                        studioThreads = studio.Threads.Count });
                    await Task.Delay(750, token).ConfigureAwait(false);
                } while (clock.ElapsedMilliseconds - since < budget);
                if (broker.Pending is {} pending) await pending.WaitAsync(token).ConfigureAwait(false);
                if (missing != 0 || (active ? reads - before < 2 : reads != before)) return 1;
            }
            using (var final = await WaitConnect(pin, ticket, token, waitable: true).ConfigureAwait(false))
            {
                if (final.Pid != identity.Item1 || final.CreationFileTime() != identity.Item2) return 1;
                await final.Hello(token).ConfigureAwait(false);
                await final.ShutdownAndWait(token).ConfigureAwait(false);
            }
            await host.WaitForExitAsync(token).ConfigureAwait(false);
            if (host.ExitCode != 0) return 1;
            Emit(new { kind = "end", samples, reads, missing, elapsedMs = clock.ElapsedMilliseconds,
                hostExitVerified = true, hostPid = identity.Item1, hostCreated = identity.Item2.ToString(CultureInfo.InvariantCulture) });
            return 0;
        }
        finally { broker.SelectProvider(null); }
    }
}
