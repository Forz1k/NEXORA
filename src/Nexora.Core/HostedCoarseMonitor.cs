using System.Reflection;
using System.Diagnostics;

namespace Nexora.Core;

// Narrow hosted-lab facade. No public selector, transport, peer identity, launch or stop.
// This is an opt-in isolated package experiment, not a production monitor.
public sealed class HostedCoarseMonitor
{
    public sealed class Scope
    {
        internal readonly NativeTelemetryGeneration Generation;
        internal Scope(NativeTelemetryGeneration generation) => Generation = generation;
    }

    public readonly record struct Reading(int? CpuPercent, int? RamUsedPercent);
    private readonly Assembly consumer;
    private readonly string selector;
    private readonly SemaphoreSlim busy = new(1,1);
    private Scope? current;
    private WidgetResourceObservation<SystemCpuCounters?>? previous;
    private long? lastAttempt;
    private HostedCoarseMonitor(Assembly consumer,string selector)
    {
        this.consumer=consumer;this.selector=selector;
    }

    private static bool ApprovedEntry(Assembly entry)
    {
        return entry.GetName().Name=="Nexora.Connect" &&
            entry.GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(x=>x.Key=="NexoraConnectHostedMonitor")?.Value=="v33" &&
            OperatingSystem.IsWindowsVersionAtLeast(10,0,19045) &&
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" &&
            Environment.GetEnvironmentVariable("NEXORA_CONNECT_MONITOR_HOSTED")=="1" &&
            Console.IsInputRedirected && Console.IsOutputRedirected && Console.IsErrorRedirected &&
            Environment.GetCommandLineArgs()[1..] is ["--tls-loopback",_,_,_,_,"--synthetic-fixture-stdin","--synthetic-monitor-lab"];
    }

    public static HostedCoarseMonitor? CreateHosted()
    {
        if(Assembly.GetEntryAssembly() is not {} entry || !ApprovedEntry(entry))return null;
        try
        {
            var digest=NativeRuntimePackagePin.EmbeddedDigest(entry);
            if(!NativeRuntimePackagePin.IsPackaged(digest))return null;
            // Prove fixed adjacent path and exact embedded digest before listener startup.
            using var pin=new NativeRuntimePackagePin(entry);
            return new HostedCoarseMonitor(entry,digest![..32].ToLowerInvariant());
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
            NotSupportedException or EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or System.ComponentModel.Win32Exception or System.Security.SecurityException or ArgumentException)
        {return null;}
    }

    public bool IsCurrent(Scope scope)=>ReferenceEquals(Volatile.Read(ref current),scope)&&ApprovedEntry(consumer);

    private bool Begin(CancellationToken token)
    {
        if(token.IsCancellationRequested || !ApprovedEntry(consumer) || !busy.Wait(0))return false;
        long now=Stopwatch.GetTimestamp();
        if(lastAttempt is {} before && Stopwatch.GetElapsedTime(before,now)<TimeSpan.FromMilliseconds(1500))
        {busy.Release();return false;}
        lastAttempt=now;
        return true;
    }

    private void End()
    {
        // Space actual provider attempts from completion; slow calls do not
        // permit immediate second reads. Busy/rate rejection never invalidates.
        lastAttempt=Stopwatch.GetTimestamp();
        busy.Release();
    }

    private void Invalidate()
    {
        Volatile.Write(ref current,null);previous=null;
    }

    private async Task<NativeSystemTelemetry?> Read(CancellationToken token,NativeTelemetryGeneration? expected=null)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        return await NativeRuntimeReadOnlyClient.ReadExistingSystemAsync(consumer,selector,limit.Token,expected).ConfigureAwait(false);
    }

    // Only the owner console calls this. Proof of a live pinned generation does
    // not itself grant any device access. Do not retain the qualification reading.
    public async Task<Scope?> QualifyExistingStudioAsync(CancellationToken token)
    {
        if(!Begin(token))return null;
        try
        {
            var source=await Read(token).ConfigureAwait(false);
            if(token.IsCancellationRequested || source?.ProcessGeneration is not {} generation)
            {Invalidate();return null;}
            if(current is {} saved && saved.Generation==generation)return saved;
            previous=null;
            var fresh=new Scope(generation);
            Volatile.Write(ref current,fresh);
            return fresh;
        }
        finally{End();}
    }

    public async Task<Reading?> ReadOnceAsync(Scope scope,CancellationToken token)
    {
        if(!IsCurrent(scope)||!Begin(token))return null;
        try
        {
            if(!IsCurrent(scope))return null;
            var sample=await Read(token,scope.Generation).ConfigureAwait(false);
            if(token.IsCancellationRequested)return null;
            if(sample is not {} actual || actual.ProcessGeneration!=scope.Generation){Invalidate();return null;}
            var observation=new WidgetResourceObservation<SystemCpuCounters?>(actual.SampleMillis,actual.Cpu,true,scope.Generation);
            double? cpu=previous is {} old?WidgetCpuObservation.PairedRate(old,observation):null;
            previous=observation;
            double? ram=actual.Memory is {} memory && memory.Total>0 && memory.Available<=memory.Total
                ? (double)(memory.Total-memory.Available)/memory.Total*100 : null;
            var result=new Reading(CoarsePercent(cpu),CoarsePercent(ram));
            return result.CpuPercent is null && result.RamUsedPercent is null?null:result;
        }
        finally{End();}
    }

    internal static int? CoarsePercent(double? value) =>
        value is {} v && double.IsFinite(v) && v>=0 && v<=100
            ? (int)(Math.Round(v/5,MidpointRounding.AwayFromZero)*5):null;
}
