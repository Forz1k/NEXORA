using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Nexora.Core;

// Sole producer: the test process's own D3D11 renderer. Neither screen nor third-party window titles are read.
internal static class ReportFixture
{
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint window,out uint process);
    internal sealed record Span(DateTimeOffset Started,int Elapsed,int Foreground);
    internal static async Task<Span> Observe(Process renderer,Task run)
    {
        long start=Stopwatch.GetTimestamp(),previous=start,focus=0;var utc=DateTimeOffset.UtcNow;bool last=false;
        while(!run.IsCompleted){
            var window=GetForegroundWindow();bool own=!renderer.HasExited&&window!=0&&GetWindowThreadProcessId(window,out uint pid)!=0&&pid==renderer.Id;
            long now=Stopwatch.GetTimestamp();if(last&&own&&Stopwatch.GetElapsedTime(previous,now).TotalMilliseconds<=500)focus+=now-previous;
            last=own;previous=now;await Task.WhenAny(run,Task.Delay(100));
        }
        return new(utc,(int)Stopwatch.GetElapsedTime(start).TotalSeconds,(int)(focus/(double)Stopwatch.Frequency));
    }
    // Actual machine-wide logical-CPU counters on the disposable runner. No process enumeration.
    internal static async Task<object> ReadLogicalProcessors()
    {
        var type=typeof(Nexora.App.MainWindow).Assembly.GetType("Nexora.App.ResourceMeter+CoresOnly",true)!;
        using var sampler=(IDisposable)Activator.CreateInstance(type,nonPublic:true)!;
        var method=type.GetMethod("ReadOnce",BindingFlags.Instance|BindingFlags.NonPublic)!;
        double?[] Read()=>(double?[])method.Invoke(sampler,null)!;
        var cold=Read(); await Task.Delay(1200); var bracket=Read(); sampler.Dispose(); var closed=Read();
        if(cold.Length!=0 || closed.Length!=0 || bracket.Length>64 || bracket.Any(x=>x.HasValue&&(!double.IsFinite(x.Value)||x.Value<0||x.Value>100)))
            throw new InvalidDataException("PDH lifecycle or bounded value invalid");
        return new{source="Windows PDH, machine-wide logical processors",status=bracket.Any(x=>x.HasValue)?"measured":"unavailable",
            cold_count=cold.Length,bracketed_percent=bracket,post_close_count=closed.Length};
    }
    internal static void Save(object summary,Span span)
    {
        var temp=Environment.GetEnvironmentVariable("RUNNER_TEMP")??throw new InvalidOperationException();
        var dir=Path.Combine(temp,"nx-gh-measured-report");
        if(Directory.Exists(dir))throw new IOException("Fresh hosted report directory required");
        Directory.CreateDirectory(dir);Guid id=Guid.NewGuid();
        var fn=typeof(GameLibraryStore).Assembly.GetType("Nexora.Core.HubFrameAnalysis",true)!.GetMethod("From",BindingFlags.Static|BindingFlags.NonPublic)!;
        var window=fn.Invoke(null,[summary,DateTimeOffset.UtcNow])??throw new InvalidOperationException();
        var arr=Array.CreateInstance(window.GetType(),1);arr.SetValue(window,0);
        var reportType=typeof(GameLibraryStore).Assembly.GetType("Nexora.Core.HubFrameReport",true)!;
        var report=Activator.CreateInstance(reportType,[id,arr])??throw new InvalidOperationException();
        var reports=Array.CreateInstance(reportType,1);reports.SetValue(report,0);
        var persist=typeof(GameLibraryStore).GetMethod("SaveFrameReports",BindingFlags.Instance|BindingFlags.NonPublic)!;
        _=persist.Invoke(new GameLibraryStore(dir),[reports]);
        if(!File.Exists(Path.Combine(dir,"gaming-hub-frame-events-v1.json")))throw new InvalidDataException("Actual measured timeline sidecar absent");
        File.WriteAllText(Path.Combine(dir,"gaming-hub-history-v1.json"),JsonSerializer.Serialize(new{Schema=1,Entries=new[]{new{Id=id,Game="Стенд DirectX 11 · WARP",StartUtc=span.Started,ElapsedSeconds=span.Elapsed,ForegroundSeconds=span.Foreground,End=3}}}));
    }
}
