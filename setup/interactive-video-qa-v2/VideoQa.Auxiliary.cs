using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Windows.Threading;
using Nexora.Core;

internal static class AuxiliaryQa
{
    private static string NewFolder(string root)
    {
        string p = Path.Join(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root))!,
            "NEXORA-QA-V3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(p);
        return p;
    }

    internal static int Network(string root, Contract.BuildIdentity source)
    {
        var adapters = NetworkInterfaceTraffic.GetAvailableAdapters().ToArray();
        if (adapters.Length == 0) { Console.WriteLine("NOT_RUN: no active interface."); return 2; }
        for (int i = 0; i < adapters.Length; i++) Console.WriteLine($"{i+1}. {adapters[i].Name}");
        Console.WriteLine("Select one interface for a 6 s passive sample. No packets sent; empty cancels.");
        if (!int.TryParse(Console.ReadLine(), out int choice) || choice < 1 || choice > adapters.Length) return 2;
        var id = adapters[choice-1].Id!;
        var history = new NetworkMonitorHistory();
        var clock = TimeProvider.System;
        var data = new List<NetworkMonitorHistory.Point?>();
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            for (int i=0; i<4; i++)
            {
                if (i > 0 && cancel.Token.WaitHandle.WaitOne(2000)) break;
                var point = history.Observe(NetworkMonitorHistory.Read(id), clock.GetTimestamp(), clock);
                if (i > 0) data.Add(point);
            }
        }
        finally { Console.CancelKeyPress -= handler; }
        var state = cancel.IsCancellationRequested ? "CANCELLED" :
            data.Count == 3 && data.All(x => x is not null) ? "PASS" : "NOT_RUN";
        string output = Path.Join(NewFolder(root), "network.v3.json");
        Contract.WriteAtomic(output, new { schema="nexora.networkqa.passive", schema_version=3, source,
            outcome=state, scope="selected_interface_all_processes", intervals=data, utc=DateTimeOffset.UtcNow });
        Console.WriteLine($"{state}: {output}");
        return state == "PASS" ? 0 : 2;
    }

    // Standard user; never changes group membership or requests elevation. Capture our own PID only.
    internal static int Composition(string root, Contract.BuildIdentity source, string selection)
    {
        string directory = NewFolder(root);
        var display = DesktopProbe.Read(selection, out var reason);
        var startUtc = DateTimeOffset.UtcNow;
        string state="NOT_RUN", why=reason;
        long from=0,to=0; int? exit=null; int? capturedPid=null;
        var raw = new List<Contract.PresentRow>();
        List<double> timings = [];
        string? chain = null;
        void Save()
        {
            var ordered=timings.Order().ToArray();
            double? Percent(double q) => ordered.Length > 0 ? ordered[(int)Math.Ceiling(ordered.Length*q)-1] : null;
            Contract.WriteAtomic(Path.Join(directory,"presentmon.v3.json"), new {
                schema="nexora.presentmon.synthetic", schema_version=3, source, started_utc=startUtc,
                finished_utc=DateTimeOffset.UtcNow, outcome=state, reason=why, target_pid=capturedPid,
                collector_exit=exit, scope="synthetic WPF process presentation intervals, not a game or physical scan-out",
                warmup_excluded=true, qpc_frequency=Stopwatch.Frequency, start_qpc=from, end_qpc=to,
                swap_chain=chain, observations=ordered.Length, p95_present_interval_ms=Percent(.95),
                p99_present_interval_ms=Percent(.99), rows=raw });
            Console.WriteLine($"{state}: {why}; {directory}");
        }
        if (display == null) { Save(); return 2; }
        string pm=Path.Join(root,"pm261.exe");
        const string expected="809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a";
        if (!File.Exists(pm)) { why="collector_missing"; Save(); return 2; }
        using (var file=File.OpenRead(pm)) if (!string.Equals(Convert.ToHexString(SHA256.HashData(file)),expected,StringComparison.OrdinalIgnoreCase))
        { why="unrecognized_collector"; Save(); return 2; }
        Console.WriteLine("RUN starts a 20 s bounded PresentMon ETW capture of this synthetic window only. No administrator prompt or system changes.");
        if (Console.ReadLine()!="RUN") { why="user_declined"; Save(); return 2; }

        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        var sprite=new Rectangle { Width=64, Height=64, Fill=Brushes.SteelBlue, RenderTransform=new TranslateTransform() };
        var w=new Window { Width=300, Height=180, Title="NEXORA | PresentMon QA", ShowActivated=false,
            ShowInTaskbar=false, IsHitTestVisible=false, ResizeMode=ResizeMode.NoResize, Content=sprite };
        var hwnd=new WindowInteropHelper(w).EnsureHandle();
        if (!DesktopProbe.SetWindowPos(hwnd,IntPtr.Zero,display.Left+30,display.Top+30,320,180,0x14))
        { w.Close(); why="window_placement_failed"; Save(); return 2; }
        var originalForeground=DesktopProbe.GetForegroundWindow();
        var psi=new ProcessStartInfo(pm) { WorkingDirectory=root, UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardOutput=true, RedirectStandardError=true };
        int pid=Environment.ProcessId; capturedPid=pid;
        foreach(var a in new[]{"--process_id",pid.ToString(CultureInfo.InvariantCulture),"--session_name","NexoraV9_"+Guid.NewGuid().ToString("N"),
            "--timed","20","--terminate_after_timed","--output_stdout","--no_console_stats","--no_track_input","--qpc_time"})
            psi.ArgumentList.Add(a);
        using var collector=new Process {StartInfo=psi};
        var rows=new List<Contract.PresentRow>();
        var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string[]? header=null; bool overflow=false;
        collector.OutputDataReceived+=(_,e)=>{
            if (e.Data is not string line || line.Length>8192) return;
            var cells=line.Split(',',StringSplitOptions.TrimEntries);
            if (header==null)
            {
                if (cells.Contains("ProcessID") && cells.Contains("SwapChainAddress") && cells.Contains("CPUStartQPC") && cells.Contains("MsBetweenPresents")) header=cells;
                return;
            }
            if (!Contract.TryPresentRow(header,cells,pid,out var row)) return;
            lock(rows){ if(rows.Count>=8192){overflow=true;return;} rows.Add(row!); }
            ready.TrySetResult(true);
        };
        collector.ErrorDataReceived+=(_,_)=>{}; // Drain; no unrelated diagnostics copied.
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(27));
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        Console.CancelKeyPress+=handler;
        bool started=false, topologyChanged=false;
        var pulse=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(16)};
        int tick=0;
        pulse.Tick+=(_,_)=>{ ((TranslateTransform)sprite.RenderTransform).X=50*Math.Sin(++tick*.12);
            if(tick%20==0 && (w.IsActive || DesktopProbe.GetForegroundWindow()!=originalForeground ||
                DesktopProbe.Read(selection,out _)!=display)){topologyChanged=true;cancel.Cancel();} };
        w.Closing+=(_,_)=>cancel.Cancel();
        w.Loaded+=async (_,_)=>{
            try
            {
                if (DesktopProbe.Read(selection,out _)!=display || w.IsActive || DesktopProbe.GetForegroundWindow()!=originalForeground)
                {why="desktop_changed";return;}
                started=collector.Start();
                if(!started){why="collector_unavailable";return;}
                collector.BeginOutputReadLine(); collector.BeginErrorReadLine();
                pulse.Start();
                var stopped=collector.WaitForExitAsync();
                var winner=await Task.WhenAny(ready.Task,stopped,Task.Delay(10000,cancel.Token));
                if(cancel.IsCancellationRequested) {why=topologyChanged?"desktop_changed":"cancelled";return;}
                if(winner!=ready.Task || collector.HasExited){why="collector_not_ready_or_permission_denied";return;}
                from=Stopwatch.GetTimestamp();
                await Task.Delay(5000,cancel.Token);
                to=Stopwatch.GetTimestamp();
                pulse.Stop();
                await stopped.WaitAsync(TimeSpan.FromSeconds(24),cancel.Token);
                collector.WaitForExit();
                exit=collector.ExitCode;
                lock(rows) raw=rows.Where(r=>r.Qpc>=from&&r.Qpc<=to).ToList();
                if(exit!=0 || overflow){why="collector_error_or_overflow";return;}
                var groups=raw.GroupBy(x=>x.Chain).Where(g=>g.Count()>=2).ToArray();
                if(groups.Length!=1){why="ambiguous_or_missing_swap_chain";return;}
                var series=groups[0].Select(x=>x.Qpc).ToArray();
                if(series.Length<10 || (series[^1]-series[0])/(double)Stopwatch.Frequency <4.5 ||
                   series.Zip(series.Skip(1)).Any(x=>x.Second<=x.First)) {why="insufficient_ordered_coverage";return;}
                chain=groups[0].Key;
                // Drop the first interval: its preceding Present may predate the measured window.
                timings=groups[0].Skip(1).Select(x=>x.MsBetweenPresents).ToList();
                state="PASS";why="same_pid_qpc_window_covered";
            }
            catch(OperationCanceledException){why=topologyChanged?"desktop_changed":"cancelled_or_timed_out";}
            catch(Exception ex) when(ex is IOException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {why=ex.GetType().Name;}
            finally
            {
                pulse.Stop();
                // Do not kill an ETW owner or any other session: its own timed stop is bounded.
                if(started && !collector.HasExited) {try {await collector.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(22));} catch(TimeoutException){state="NOT_RUN";why="collector_stop_unconfirmed";}}
                if(started && collector.HasExited) exit=collector.ExitCode;
                w.Close();app.Shutdown();
            }
        };
        try {app.Run(w);}
        finally {Console.CancelKeyPress-=handler;Save();}
        return state=="PASS"?0:2;
    }

}
