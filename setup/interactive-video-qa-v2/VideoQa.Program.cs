using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string root = AppContext.BaseDirectory;
        string expectedHost = Path.Join(root, "dotnet.exe");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045) || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !string.Equals(Environment.ProcessPath, expectedHost, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Run with the verified Win-x64 runtime from this package.");
            return 2;
        }
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.Error.WriteLine("Start from a standard, non-elevated session.");
                return 2;
            }
            var source = Provenance(root);
            if (args is [var suite] && (suite=="fixtures" || FixtureQa.Names.Contains(suite))) return FixtureQa.Run(root, source, suite);
            if (args is ["network"]) return AuxiliaryQa.Network(root, source);
            if (!DesktopProbe.PrepareProcess())
            {
                Console.Error.WriteLine("Per-monitor DPI awareness unavailable in this process.");
                return 2;
            }
            if (args is ["worker", "single" or "secondary", "rgb" or "shared" or "native", var workerId, var result] &&
                Guid.TryParseExact(workerId, "N", out _) &&
                string.Equals(Path.GetFileName(result), "worker-" + workerId + ".v2.json", StringComparison.Ordinal))
                return VideoWorker.Run(args[1], args[2], workerId, result);

            if (args is ["presentmon", "single" or "secondary"]) return AuxiliaryQa.Composition(root, source, args[1]);
            if (args is not ["run" or "preflight", "single" or "secondary", var input] ||
                !int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var repeats) ||
                repeats is < 1 or > 6)
            {
                Console.Error.WriteLine("Expected: run|preflight single|secondary 1..5");
                return 2;
            }
            var selection = args[1];
            var display = DesktopProbe.Read(selection, out var reason);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                schema = "nexora.videoqa.preflight", schema_version = 3, source,
                status = display == null ? "NOT_RUN" : "PASS", reason, display,
                windows_build = Environment.OSVersion.Version.Build,
                runtime = RuntimeInformation.FrameworkDescription
            }, Contract.Json));
            if (display == null) return 2;
            if (args[0] == "preflight") return 0;
            Console.WriteLine("Visible synthetic video will use a separate non-activating window. Keep this desktop and display configuration unchanged until the run ends.");
            Console.WriteLine("No system settings, games or wallpaper are modified. No administrator access. Type RUN to start:");
            if (Console.ReadLine() != "RUN") return 2;
            return Run(root, expectedHost, selection, display, repeats, source);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message);
            return 3;
        }
    }

    private static Contract.BuildIdentity Provenance(string root)
    {
        var embedded = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(a => a.Key == "SourceCommit")?.Value;
        var declared = File.ReadAllText(Path.Join(root, "BUILD_SOURCE.txt")).Trim();
        if (declared.Length != 40 || declared.Any(c => !"0123456789abcdef".Contains(c)) || embedded != declared)
            throw new InvalidDataException("Build source missing or mismatched.");
        using var sums = File.OpenRead(Path.Join(root, "SHA256SUMS.txt"));
        return new(declared, Convert.ToHexString(SHA256.HashData(sums)).ToLowerInvariant());
    }

    private static int Run(string root, string host, string selection, DesktopProbe.Snapshot display, int repeats, Contract.BuildIdentity identity)
    {
        var started = DateTimeOffset.UtcNow;
        string id = Guid.NewGuid().ToString("N");
        string folder = Path.Join(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root))!, "NEXORA-QA-V3-" + id);
        if (Directory.Exists(folder)) throw new IOException("Unexpected run directory already exists");
        Directory.CreateDirectory(folder);
        var outcomes = new List<Contract.ModeResult>();
        Contract.Check outcome = new("NOT_RUN", "capture_not_started");
        using var cancelled = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancelled.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            bool abandon = false;
            for (int repeat = 1; repeat <= repeats && !abandon; repeat++)
            {
                string[] modes = Contract.Order(repeat);
                foreach (var mode in modes)
                {
                    if (cancelled.IsCancellationRequested || DesktopProbe.Read(selection, out _) != display)
                    {
                        abandon = true;
                        break;
                    }
                    var result = Measure(root, folder, host, selection, repeat, mode, cancelled.Token);
                    outcomes.Add(result);
                    Console.WriteLine($"{mode}-{repeat}: collection {result.Collection.Status} ({result.Collection.Reason})");
                    if (result.Collection.Reason is "desktop_changed" or "worker_stop_unconfirmed")
                    {
                        abandon = true;
                        break;
                    }
                }
            }
            outcome = Contract.Summarize(repeats, outcomes, cancelled.IsCancellationRequested, abandon);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
            Contract.WriteAtomic(Path.Join(folder, "result.v3.json"), new Contract.RunReport(Contract.RunnerSchema,
                3, id, Assembly.GetExecutingAssembly().GetName().Version!.ToString(), identity, started,
                DateTimeOffset.UtcNow, Contract.MetricsScope, display, repeats, outcome,
                new("NOT_RUN", "separate_explicit_presentmon_scenario"), new("NOT_RUN", "not_part_of_video_runner"), outcomes));
            Contract.WriteMetricCsv(Path.Join(folder, "app-metrics.v2.csv"), outcomes);
            Console.WriteLine("Report: " + Path.Join(folder, "result.v3.json"));
        }
        return outcome.Status == "PASS" ? 0 : 1;
    }

    private static Contract.ModeResult Measure(string root, string folder, string host, string selection,
        int repeat, string mode, CancellationToken cancellation)
    {
        string workerId = Guid.NewGuid().ToString("N");
        string reportPath = Path.Join(folder, "worker-" + workerId + ".v2.json");
        var info = new ProcessStartInfo(host) { WorkingDirectory = root, UseShellExecute = false };
        foreach (var token in new[] { Path.Join(root, "Nexora.VideoQa.V3.dll"), "worker", selection, mode, workerId, reportPath })
            info.ArgumentList.Add(token);
        int? exit = null;
        Contract.ModeResult Missing(string state, string reason) => new(repeat, mode, exit, new(state, reason),
            Contract.Clips.Select(c => new Contract.ClipResult(c.Name,
                new("NOT_RUN", reason), new("NOT_RUN", reason), null)).ToArray(),
            File.Exists(reportPath) ? Path.GetFileName(reportPath) : null);
        using var child = new Process { StartInfo = info };
        try
        {
            if (!child.Start()) return Missing("NOT_RUN", "worker_not_started");
            var watch = Stopwatch.StartNew();
            while (!child.WaitForExit(200))
            {
                if (!cancellation.IsCancellationRequested && watch.Elapsed < TimeSpan.FromSeconds(mode == "rgb" ? 350 : 135)) continue;
                try
                {
                    if (!child.HasExited) child.Kill();
                    if (!child.WaitForExit(5000)) return Missing("INVALID", "worker_stop_unconfirmed");
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    if (!child.HasExited) return Missing("INVALID", "worker_stop_unconfirmed");
                }
                exit = child.ExitCode;
                return cancellation.IsCancellationRequested ? Missing("CANCELLED", "user_cancelled") :
                    Missing("INVALID", "worker_timeout");
            }
            exit = child.ExitCode;
            if (cancellation.IsCancellationRequested) return Missing("CANCELLED", "user_cancelled");
            if (exit.Value == 2) return Missing("NOT_RUN", "desktop_changed");
            if (exit.Value != 0) return Missing("INVALID", "worker_nonzero_exit");
            var worker = Contract.ReadWorker(reportPath, workerId, mode, child.Id);
            if (worker.WorkerOutcome != "complete") return Missing("INVALID", "worker_incomplete");
            var clips = worker.Clips.Select((row, i) => Contract.Classify(mode, Contract.Clips[i], row)).ToArray();
            return new(repeat, mode, exit, new("PASS", "validated_worker_result"), clips, Path.GetFileName(reportPath));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Missing("INVALID", ex.GetType().Name);
        }
        finally
        {
            if (exit == null && child.StartTimeOrNull() != null && !child.HasExited)
            {
                try { child.Kill(); child.WaitForExit(5000); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                { Console.Error.WriteLine("Worker stop could not be confirmed."); }
            }
        }
    }

    private static DateTime? StartTimeOrNull(this Process process)
    {
        try { return process.StartTime; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
}
