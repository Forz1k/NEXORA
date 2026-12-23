using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Nexora.App;

internal static partial class NamedRuntimePilot
{
    // Documented PROCESS_POWER_THROTTLING_STATE: three ULONGs, never a pointer-sized mask.
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerState { internal uint Version, ControlMask, StateMask; }
    private const int PowerThrottling = 4;
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessInformation(SafeProcessHandle process, int kind, ref PowerState power, uint size);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(SafeProcessHandle process, int kind, ref PowerState power, uint size);
    private static bool PowerRead(Process owned, out PowerState value)
    {
        value = new() { Version = 1 };
        return Marshal.SizeOf<PowerState>() == 12 && !owned.HasExited &&
            GetProcessInformation(owned.SafeHandle, PowerThrottling, ref value, 12) && value.Version == 1;
    }

    // Only private callers supplying the exact child returned by VerifiedHost.Start; no caller-supplied PID.
    // A changed baseline is never normalized. On an uncertain set/readback the caller ends only its own
    // newly created child. Nothing is written to a system policy, another program or a persistent profile.
    private static string ApplyOwnedEco(Process owned, Channel authenticated)
    {
        if (owned.HasExited || authenticated.Pid != (uint)owned.Id ||
            authenticated.CreationFileTime() != owned.StartTime.ToUniversalTime().ToFileTimeUtc())
            throw new InvalidDataException("Fresh background Host identity mismatch.");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return "unsupported_os";
        if (!PowerRead(owned, out var before)) return "query_unavailable";
        if (before.ControlMask != 0 || before.StateMask != 0) return "existing_policy_preserved";
        var requested = new PowerState { Version = 1, ControlMask = 1, StateMask = 1 };
        if (!SetProcessInformation(owned.SafeHandle, PowerThrottling, ref requested, 12)) return "set_denied";
        return PowerRead(owned, out var after) && after.ControlMask == 1 && after.StateMask == 1
            ? "verified" : "readback_failed";
    }

    internal static async Task<int> QaV17HostCrash()
    {
        if (!IsPackaged) return 2;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var package = new VerifiedHost();
        var token = limit.Token;
        var ticket = Guid.NewGuid().ToString("N");
        if (ticket == StudioTicket || ticket == TrayTicket) return 2;
        using (var occupied = Channel.Open(package,ticket)) if (occupied is not null) return 2;
        using var first = package.Start(ticket);
        var old = ((uint)first.Id, first.StartTime.ToUniversalTime().ToFileTimeUtc());
        string qos;
        try
        {
            HostFence fence;
            using (var channel = await WaitConnect(package,ticket,token,waitable:true).ConfigureAwait(false))
            {
                var before = await Snapshot(channel,token).ConfigureAwait(false);
                if (before[0] == 0) return 1;
                qos = ApplyOwnedEco(first,channel);
                if (qos == "readback_failed") return 1;
                fence = channel.WatchExit();
            }
            // Deliberate abrupt exit by retained process handle. Never a real user Host or arbitrary process.
            using (fence)
            {
                // The guard changes only its own disposable process. The same cancellation source
                // as a connected Studio lease closes consent without a second UI action.
                string? hostExe = Environment.ProcessPath;
                if (hostExe is null || !string.Equals(Path.GetFileName(hostExe),"Nexora.exe",StringComparison.OrdinalIgnoreCase)) return 1;
                using var fixture = Process.Start(new ProcessStartInfo(hostExe,"--qa-priority-fixture") {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
                }) ?? throw new InvalidOperationException();
                try
                {
                    var baseline = await fixture.StandardOutput.ReadLineAsync(token).ConfigureAwait(false);
                    if (baseline?.Split(' ') is not ["fixture_baseline", _, "32"] ||
                        await fixture.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) != "ready" ||
                        fixture.PriorityClass != ProcessPriorityClass.Normal) return 1;
                    using var revoked = fence.Stopped.Register(() => { try { fixture.StandardInput.Close(); }
                        catch (Exception ex) when (ex is IOException or InvalidOperationException) { } });
                    if (fence.Stopped.IsCancellationRequested) return 1;
                    await fixture.StandardInput.WriteLineAsync("apply").ConfigureAwait(false);
                    await fixture.StandardInput.FlushAsync().ConfigureAwait(false);
                    if (await fixture.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) != "active") return 1;
                    fixture.Refresh();
                    if (fixture.PriorityClass != ProcessPriorityClass.BelowNormal) return 1;
                    first.Kill();
                    await first.WaitForExitAsync(token).ConfigureAwait(false);
                    // Fixture timeout is 20 s: restoration must demonstrably beat its own watchdog.
                    using var shortWait=CancellationTokenSource.CreateLinkedTokenSource(token);
                    shortWait.CancelAfter(TimeSpan.FromSeconds(5));
                    if (await fixture.StandardOutput.ReadLineAsync(shortWait.Token).ConfigureAwait(false) != "final_priority_32") return 1;
                    await fixture.WaitForExitAsync(shortWait.Token).ConfigureAwait(false);
                    if (fixture.ExitCode != 0 || !fence.Stopped.IsCancellationRequested) return 1;
                }
                finally { StopOwnedFixture(fixture); }
            }
            if (first.ExitCode == 0 || await ReadExistingSystemAsync(ticket,token,old).ConfigureAwait(false) is not null) return 1;
        }
        finally { StopOwnedFixture(first); }
        using var second = package.Start(ticket);
        var fresh = ((uint)second.Id, second.StartTime.ToUniversalTime().ToFileTimeUtc());
        try
        {
            if (fresh == old) return 1;
            using (var ready = await WaitConnect(package,ticket,token).ConfigureAwait(false))
            {
                await ready.Hello(token).ConfigureAwait(false);
                if (ready.Pid != fresh.Item1 || ready.CreationFileTime() != fresh.Item2) return 1;
            }
            if (await ReadExistingSystemAsync(ticket,token,old).ConfigureAwait(false) is not null) return 1;
            // A just-closed pipe instance can be briefly busy. Do not equate transport contention
            // to a sample or to physical failure: require a real new-generation read before deadline.
            var retry = Stopwatch.StartNew();
            while (await ReadExistingSystemAsync(ticket,token,fresh).ConfigureAwait(false) is not { Cpu: not null, Memory: not null })
            {
                if (retry.Elapsed > TimeSpan.FromSeconds(4)) return 1;
                await Task.Delay(100,token).ConfigureAwait(false);
            }
            if (qos == "verified" && (!PowerRead(second,out var state) || state.ControlMask != 0 || state.StateMask != 0)) return 1;
            using (var stop = await WaitConnect(package,ticket,token,waitable:true).ConfigureAwait(false))
            {
                if (stop.Pid != fresh.Item1 || stop.CreationFileTime() != fresh.Item2) return 1;
                await stop.Hello(token).ConfigureAwait(false);
                await stop.ShutdownAndWait(token).ConfigureAwait(false);
            }
            await second.WaitForExitAsync(token).ConfigureAwait(false);
            if (second.ExitCode != 0) return 1;
            Console.WriteLine(JsonSerializer.Serialize(new { schema="nexora.owned-host-recovery.v17",status="PASS",
                studioPid=Environment.ProcessId, firstHost=old.Item1, firstBorn=old.Item2.ToString(),
                replacementHost=fresh.Item1,replacementBorn=fresh.Item2.ToString(),
                abruptExit=first.ExitCode,ownedPriorityRestoredOnHostExit=true,oldGenerationRejected=true,telemetryRestored=true,replacementExit=second.ExitCode,
                ownedEcoQoS=qos,physicalAcceptance=false }));
            return 0;
        }
        finally { StopOwnedFixture(second); }
    }
}
