using System;
using System.Collections.Generic;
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
    // One staged Studio entry point, one uniquely named headless Host. Same production
    // request/response transport, data projection, cache, game cadence, CPU and RAM
    // consumer paths. It does NOT start a game or claim Explorer/video interaction.
    internal static async Task<int> QaV16ActiveRuntime()
    {
        if (!IsPackaged) return 2;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var token = limit.Token;
        using var scoped = new VerifiedHost();
        string ticket = Guid.NewGuid().ToString("N");
        if (ticket == StudioTicket || ticket == TrayTicket) return 2;
        using (var preexisting = Channel.Open(scoped, ticket))
            if (preexisting is not null) return 3;
        using var child = scoped.Start(ticket, v14Headless: true);
        try { return await ExerciseActiveRuntime(scoped, child, ticket, token).ConfigureAwait(false); }
        finally { StopOwnedFixture(child); }
    }

    private static async Task<int> ExerciseActiveRuntime(VerifiedHost scoped, Process child, string ticket, CancellationToken token)
    {
        using var studio = Process.GetCurrentProcess();
        var generation = ((uint)child.Id, child.StartTime.ToUniversalTime().ToFileTimeUtc());
        int reads = 0, missing = 0;
        var broker = new DemandSystemTelemetry(async (key, stop) =>
        {
            Interlocked.Increment(ref reads);
            var data = await ReadExistingSystemAsync(key, stop, generation).ConfigureAwait(false);
            if (data is not { Cpu: not null, Memory: not null }) Interlocked.Increment(ref missing);
            return data;
        }, TimeProvider.System);
        var clock = Stopwatch.StartNew();
        var resources = new List<object>(100);
        var phases = new List<object>(4);
        var cpuWidget = new WidgetCpuObservation();
        var requests = new Dictionary<string, int>(StringComparer.Ordinal);
        void Observe(string phase, long? systemSampleMs = null, double? systemCpuPercent = null)
        {
            child.Refresh();
            studio.Refresh();
            if (child.HasExited || child.WorkingSet64 <= 0 || child.PrivateMemorySize64 <= 0 ||
                child.HandleCount <= 0 || child.Threads.Count <= 0)
                throw new InvalidDataException("Owned Host counters unavailable.");
            resources.Add(new { phase, systemSampleMs, systemCpuPercent, providerReads = reads, elapsedMs = clock.ElapsedMilliseconds, hostWorkingSet = child.WorkingSet64,
                hostPrivateBytes = child.PrivateMemorySize64, hostCpu100ns = child.TotalProcessorTime.Ticks,
                hostHandles = child.HandleCount, hostThreads = child.Threads.Count,
                studioWorkingSet = studio.WorkingSet64, studioPrivateBytes = studio.PrivateMemorySize64,
                studioCpu100ns = studio.TotalProcessorTime.Ticks });
        }
        try
        {
            using (var hello = await WaitConnect(scoped, ticket, token).ConfigureAwait(false))
            {
                if (hello.Pid != generation.Item1 || hello.CreationFileTime() != generation.Item2) return 1;
                await hello.Hello(token).ConfigureAwait(false);
            }
            broker.SelectProvider(ticket);
            var start = clock.ElapsedMilliseconds;
            for (var index = 0; index < 6; index++)
            {
                Observe("idle");
                await Task.Delay(350, token).ConfigureAwait(false);
            }
            if (reads != 0 || broker.Pending is not null) return 1;
            phases.Add(new { name = "idle", elapsedMs = clock.ElapsedMilliseconds - start, reads, consumerPolls = 0, cpuRates = 0 });

            long lastRateSample = -1;
            foreach (var phase in new[] { "normal", "gaming", "restored" })
            {
                broker.SetGamingCadence(phase == "gaming");
                start = clock.ElapsedMilliseconds;
                int before = reads, polls = 0, rates = 0;
                do
                {
                    token.ThrowIfCancellationRequested();
                    // Two consumers with one cache, not two OS samplers. Wait only for this owned request.
                    _ = broker.ReadOnDemand();
                    _ = broker.ReadOnDemand();
                    if (broker.Pending is {} pending) await pending.WaitAsync(token).ConfigureAwait(false);
                    var sample = broker.ReadOnDemand();
                    if (sample is not { Cpu: not null, Memory: {} memory } ||
                        ReadOnlySystemCounters.Memory(sample) != memory) return 1;
                    var cpu = ReadOnlySystemCounters.Cpu(sample);
                    if (!cpu.FromNativeRuntime) return 1;
                    var rate = cpuWidget.Observe(cpu);
                    if (rate is >= 0 and <= 100 && cpu.Tick != lastRateSample)
                    {
                        lastRateSample = cpu.Tick;
                        rates++;
                    }
                    polls++;
                    Observe(phase, cpu.Tick, rate);
                    await Task.Delay(350, token).ConfigureAwait(false);
                } while (clock.ElapsedMilliseconds - start < 8000);
                if (broker.Pending is {} endRead) await endRead.WaitAsync(token).ConfigureAwait(false);
                int acquired = reads - before;
                if (acquired < 2 || polls < 8 || rates < 1 || missing != 0) return 1;
                phases.Add(new { name = phase, elapsedMs = clock.ElapsedMilliseconds - start,
                    reads = acquired, consumerPolls = polls, cpuRates = rates });
                requests.Add(phase, acquired);
            }
            if (requests["gaming"] >= requests["normal"] || requests["gaming"] >= requests["restored"]) return 1;
            broker.SelectProvider(null);
            if (broker.ReadOnDemand() is not null || broker.Pending is not null) return 1;
            using (var final = await WaitConnect(scoped, ticket, token, waitable: true).ConfigureAwait(false))
            {
                if (final.Pid != generation.Item1 || final.CreationFileTime() != generation.Item2) return 1;
                await final.Hello(token).ConfigureAwait(false);
                await final.ShutdownAndWait(token).ConfigureAwait(false);
            }
            await child.WaitForExitAsync(token).ConfigureAwait(false);
            if (child.ExitCode != 0) return 1;
            Console.WriteLine(JsonSerializer.Serialize(new { schema = "nexora.active-runtime.v16",
                hostPid = generation.Item1, hostCreated = generation.Item2.ToString(CultureInfo.InvariantCulture),
                studioPid = studio.Id, hostExitVerified = true, status = "PASS",
                physicalAcceptance = false, phases, resources, missing,
                scope = "Owned headless Host + actual packaged WPF telemetry paths; demand cadence modes, not a game, tray, visible widgets, wallpaper or interactive profile session." }));
            return 0;
        }
        finally
        {
            broker.SelectProvider(null);
        }
    }
}
