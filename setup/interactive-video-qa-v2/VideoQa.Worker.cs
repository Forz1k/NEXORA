using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

internal static class VideoWorker
{
    internal static int Run(string selection, string mode, string runId, string resultPath)
    {
        var before = DesktopProbe.Read(selection, out _);
        if (before == null) return 2;
        var fg = DesktopProbe.GetForegroundWindow();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var w = new Window
        {
            Width = 1000, Height = 600, ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false,
            ResizeMode = ResizeMode.NoResize, Title = "NEXORA Video QA | " + mode
        };
        var handle = new WindowInteropHelper(w).EnsureHandle();
        if (!DesktopProbe.SetWindowPos(handle, IntPtr.Zero, before.Left + 30, before.Top + 30,
            Math.Min(1000, before.Width - 60), Math.Min(600, before.Height - 60), 0x14))
            return 2;
        int changed = 0;
        var reports = new List<Contract.ClipMetrics>();
        EventHandler change = (_, _) => Interlocked.Exchange(ref changed, 1);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += change;
        bool Good(uint dpi) => Volatile.Read(ref changed) == 0 && !w.IsActive &&
            DesktopProbe.GetForegroundWindow() == fg && DesktopProbe.GetDpiForWindow(handle) == dpi &&
            DesktopProbe.Read(selection, out _) == before &&
            (selection == "single" || !System.Windows.Forms.Screen.FromHandle(handle).Primary);
        string outcome = "desktop_changed";
        int failure = 0;
        w.Loaded += async (_, _) =>
        {
            try
            {
                // Loaded is also checked after WPF has applied placement and DPI.
                var dpi = DesktopProbe.GetDpiForWindow(handle);
                if (dpi == 0 || !Good(dpi)) return;
                var t = typeof(Nexora.App.MainWindow).Assembly.GetType("Nexora.App.SilentVideo", true)!;
                // Same per-process warm-up for each candidate; excluded from every exported metric.
                var warm = await RunClip(t, w, handle, mode, Contract.Clips[0]);
                if (warm.Observation != "ended") { failure = 1; return; }
                foreach (var clip in Contract.Clips)
                {
                    if (!Good(dpi)) return;
                    reports.Add(await RunClip(t, w, handle, mode, clip));
                    if (!Good(dpi)) return;
                }
                outcome = "complete";
            }
            catch (Exception ex) { failure = 1; Console.Error.WriteLine(ex.GetType().Name); }
            finally
            {
                w.Close();
                app.Shutdown();
            }
        };
        try { app.Run(w); }
        finally { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= change; }
        if (failure != 0) return 3;
        Contract.WriteAtomic(resultPath, new Contract.WorkerReport(Contract.WorkerSchema, Contract.Version,
            runId, mode, Environment.ProcessId, outcome, reports.ToArray()));
        return outcome == "complete" ? 0 : 2;
    }

    private static async Task<Contract.ClipMetrics> RunClip(Type t, Window w, IntPtr parent, string mode, Contract.Clip clip)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var video = (Image)Activator.CreateInstance(t, true)!;
        using var native = mode == "native" ? new HwndSource(new HwndSourceParameters("NexoraVideoQa", 960, 540)
        {
            WindowStyle = 0x50000000, ExtendedWindowStyle = 0x08000000, ParentWindow = parent
        }) : null;
        if (native != null) Set("NativeTarget", native.Handle);
        else w.Content = video;
        Set("Accelerated", mode is "shared" or "native");
        var rows = new List<(long pts, long decode, long committed, long write)>(clip.ExpectedFrames);
        bool overflow = false;
        Action<long, long, long, long> observe = (a, b, c, d) =>
        {
            if (rows.Count < clip.ExpectedFrames * 2 + 32) rows.Add((a, b, c, d));
            else overflow = true;
        };
        Set("ObserveFrame", observe);
        object? Call(string key, params object[] args) => t.GetMethod(key, flags)!.Invoke(video, args);
        object? Get(string key) => t.GetProperty(key, flags)!.GetValue(video);
        void Set(string key, object x) => t.GetProperty(key, flags)!.SetValue(video, x);
        var finished = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler ended = (_, _) => finished.TrySetResult("ended");
        EventHandler fail = (_, _) => finished.TrySetResult("media_failed");
        t.GetEvent("MediaEnded", flags)!.GetAddMethod(true)!.Invoke(video, [ended]);
        t.GetEvent("MediaFailed", flags)!.GetAddMethod(true)!.Invoke(video, [fail]);

        using var proc = Process.GetCurrentProcess();
        var cpu = proc.TotalProcessorTime;
        var start = Stopwatch.GetTimestamp();
        string observation = "timeout";
        try
        {
            Call("Open", Path.Join(AppContext.BaseDirectory, clip.Name));
            Call("Play");
            if (await Task.WhenAny(finished.Task, Task.Delay(mode == "rgb" ? 60000 : 17000)) == finished.Task)
                observation = await finished.Task;
        }
        catch (Exception ex)
        {
            observation = "worker_error";
            Console.Error.WriteLine(ex.GetType().Name);
        }
        finally
        {
            try
            {
                Call("Close");
                // Do not continue to a second clip while the first clip still owns decoder or UI resources.
                await ((Task)Get("Completion")!).WaitAsync(TimeSpan.FromSeconds(4));
            }
            finally { w.Content = null; }
        }
        var end = Stopwatch.GetTimestamp();
        var duration = (end - start) / (double)Stopwatch.Frequency;
        proc.Refresh();
        var commits = rows.Where(x => x.committed != 0).ToArray();
        var intervals = commits.Skip(1).Zip(commits).Select(x => Ms(x.First.committed - x.Second.committed)).ToArray();
        var counts = (long[])Get("Counters")!;
        if (counts.Length != 7) throw new InvalidDataException("Unexpected SilentVideo counters");
        if (overflow) observation = "worker_error";
        var usingGpu = (bool)Get("UsingGpu")!;
        var actual = commits.Length == 0 ? "unknown" : usingGpu ? native != null ? "native" : "shared" : "rgb";
        return new(clip.Name, clip.ExpectedFrames, observation, actual, start, end, Stopwatch.Frequency,
            rows.Count, commits.Length, counts[0], counts[1], counts[2], counts[3], counts[4], counts[5], counts[6],
            (int)Get("PresentStatus")!, rows.Count == 0 ? null : rows[^1].pts / 1e7,
            duration == 0 ? null : commits.Length / duration, Pct(intervals, .95), Pct(intervals, .99),
            Pct(rows.Select(x => Ms(x.decode)), .95), Pct(commits.Select(x => Ms(x.write)), .95),
            duration == 0 ? null : (proc.TotalProcessorTime - cpu).TotalSeconds / duration * 100,
            proc.WorkingSet64, proc.PrivateMemorySize64, proc.HandleCount);
    }

    private static double Ms(long counter) => counter * 1000.0 / Stopwatch.Frequency;
    private static double? Pct(IEnumerable<double> values, double q)
    {
        var ordered = values.Order().ToArray();
        return ordered.Length == 0 ? null : ordered[(int)Math.Ceiling(ordered.Length * q) - 1];
    }
}
