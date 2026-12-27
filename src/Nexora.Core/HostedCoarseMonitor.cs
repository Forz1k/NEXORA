using System.Reflection;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Nexora.Core;

// Shared demand-only coarse adapter. Existing V33 hosted adjacent lab is
// unchanged in admission. The protected normal Connect and independently
// compiled hosted sibling fixture use distinct fixed package anchors.
public sealed class HostedCoarseMonitor : IDisposable
{
    private enum EntryKind { HostedAdjacent, NormalSibling, HostedSibling }
    public sealed class Scope
    {
        internal readonly NativeTelemetryGeneration Generation;
        private readonly NativeRuntimeGenerationFence fence;
        internal Scope(NativeRuntimeGenerationFence fence){this.fence=fence;Generation=fence.Generation;}
        internal bool Live=>fence.IsLive;
        internal void Retire()=>fence.Dispose();
    }

    // Opaque startup-only proof. The completed pipe is already closed.
    // Only the retained creator wait handle transfers once into a normal monitor.
    public sealed class NormalOwnerProof : IDisposable
    {
        private NativeRuntimeGenerationFence? creator;
        internal NormalOwnerProof(NativeRuntimeGenerationFence creator)=>this.creator=creator;
        internal NativeRuntimeGenerationFence? Take()=>Interlocked.Exchange(ref creator,null);
        public void Dispose()=>Take()?.Dispose();
    }

    public readonly record struct Reading(int? CpuPercent, int? RamUsedPercent);
    private readonly Assembly consumer;
    private readonly string selector;
    private readonly EntryKind kind;
    private readonly NativeRuntimeGenerationFence? studioOwner;
    private readonly SemaphoreSlim busy = new(1,1);
    private Scope? current;
    private WidgetResourceObservation<SystemCpuCounters?>? previous;
    private long? lastAttempt;
    private int disposed;
    private RuntimePinScope PinScope=>kind==EntryKind.HostedAdjacent?RuntimePinScope.Adjacent:RuntimePinScope.ConnectSibling;
    private HostedCoarseMonitor(Assembly consumer,string selector,EntryKind kind,NativeRuntimeGenerationFence? studioOwner)
    {
        this.consumer=consumer;this.selector=selector;this.kind=kind;this.studioOwner=studioOwner;
    }

    private static bool Hosted=>Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted";
    private static bool FixtureRedirected=>Console.IsInputRedirected&&Console.IsOutputRedirected&&Console.IsErrorRedirected;
    // Actual kernel console membership, not environment or redirected-stream heuristics.
    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetConsoleProcessList([Out] uint[] ids,uint count);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetConsoleWindow();

    // Microsoft documents NULL for no associated console (pseudoconsoles
    // have a message-only HWND). Actual CREATE_NO_WINDOW proved NULL also
    // with an attached console: the process list returned 1. Neither the
    // HWND result nor process-list failure alone can authorize. Any positive
    // count or non-null console HWND independently vetoes windowed admission.
    // LastError is observation only; the API does not specify a particular
    // no-console error. No raw handle or PID is retained in diagnostics.
    internal static bool MatchesWindowedConsoleObservation(bool windowPresent,uint processCount)=>
        !windowPresent&&processCount==0;
    internal static int ObserveWindowedConsoleDenial(bool windowPresent,uint processCount,int nativeError)=>
        NativeRuntimePeer.ConnectConsoleDiagnosticCode(windowPresent,processCount,nativeError);
    private static bool InspectWindowedConsole(out int denial)
    {
        denial=(int)NativeRuntimePeer.ConnectParentReason.ConsoleAttached;
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045))return false;
        uint count=GetConsoleProcessList(new uint[1],1);
        int error=Marshal.GetLastPInvokeError();
        bool windowPresent=GetConsoleWindow()!=0;
        if(MatchesWindowedConsoleObservation(windowPresent,count))return true;
        denial=ObserveWindowedConsoleDenial(windowPresent,count,error);
        return false;
    }
    public static bool IsWindowedOwnerSession()=>InspectWindowedConsole(out _);
    private static string? Marker(Assembly entry,string name)=>entry.GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(x=>x.Key==name)?.Value;
    private static bool ApprovedEntry(Assembly entry,EntryKind kind)
    {
        if(entry.GetName().Name!="Nexora.Connect"||!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||
            !ReferenceEquals(Assembly.GetEntryAssembly(),entry))return false;
        return kind switch
        {
            EntryKind.HostedAdjacent=>Marker(entry,"NexoraConnectHostedMonitor")=="v33"&&
                Hosted&&Environment.GetEnvironmentVariable("NEXORA_CONNECT_MONITOR_HOSTED")=="1"&&FixtureRedirected&&
                Environment.GetCommandLineArgs()[1..] is ["--tls-loopback",_,_,_,_,"--synthetic-fixture-stdin","--synthetic-monitor-lab"],
            EntryKind.NormalSibling=>Marker(entry,"NexoraConnectNormalSharedMonitor")=="v1"&&!Hosted&&IsWindowedOwnerSession()&&
                Environment.GetCommandLineArgs()[1..] is ["--owner-setup-windowed"],
            EntryKind.HostedSibling=>Marker(entry,"NexoraConnectHostedSharedMonitor")=="v1"&&Hosted&&FixtureRedirected&&
                Environment.GetEnvironmentVariable("NEXORA_CONNECT_SHARED_MONITOR_HOSTED")=="1"&&OwnedHostedSource()&&OwnedSiblingFixturePath(allowProducer:false)&&
                Environment.GetCommandLineArgs()[1..] is ["--tls-loopback",_,_,_,_,"--synthetic-fixture-stdin","--synthetic-shared-monitor-lab"],
            _=>false
        };
    }

    private static bool OwnedHostedSource()
    {
        return Environment.GetEnvironmentVariable("RUNNER_OS")=="Windows"&&
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")=="Forz1k/NEXORA"&&
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")=="push"&&
            Environment.GetEnvironmentVariable("GITHUB_SHA") is {Length:40} sha&&sha.All(char.IsAsciiHexDigit)&&
            Environment.GetEnvironmentVariable("GITHUB_REF") is "refs/heads/feature/nexora-connect-normal-monitor" or
                "refs/heads/integration/intelligent-desktop-v61" or "refs/heads/integration/intelligent-desktop-rc" or "refs/heads/integration/intelligent-desktop-v59" or
                "refs/heads/feature/nexora-integrated-app-local";
    }

    public static HostedCoarseMonitor? CreateHosted()=>Create(EntryKind.HostedAdjacent);
    public static HostedCoarseMonitor? CreateNormalOwner(NormalOwnerProof? proof=null)=>Create(EntryKind.NormalSibling,proof);
    public static HostedCoarseMonitor? CreateHostedSibling()=>Create(EntryKind.HostedSibling);
    private static HostedCoarseMonitor? Create(EntryKind kind,NormalOwnerProof? proof=null)
    {
        if(Assembly.GetEntryAssembly() is not {} entry || !ApprovedEntry(entry,kind)||kind==EntryKind.NormalSibling&&proof is null)return null;
        NativeRuntimeGenerationFence? retainedOwner=null;
        try
        {
            bool adjacent=kind==EntryKind.HostedAdjacent;
            var digest=adjacent?NativeRuntimePackagePin.EmbeddedDigest(entry):NativeRuntimePackagePin.ConnectSiblingDigest(entry);
            if(!NativeRuntimePackagePin.IsPackaged(digest))return null;
            // Initial fixed path verification does not start or connect to a
            // Host. Every actual read repeats the exact file identity proof.
            using var pin=new NativeRuntimePackagePin(entry,adjacent?RuntimePinScope.Adjacent:RuntimePinScope.ConnectSibling);
            pin.RequireActive();
            retainedOwner=kind==EntryKind.NormalSibling?proof!.Take():null;
            if(kind==EntryKind.NormalSibling&&(retainedOwner is not {IsLive:true}||!NativeRuntimePeer.InConnectOwnerJobPolicy()))return null;
            var monitor=new HostedCoarseMonitor(entry,digest![..32].ToLowerInvariant(),kind,retainedOwner);retainedOwner=null;return monitor;
        }
        catch(Exception ex) when(BoundaryFailure(ex)){return null;}
        finally{retainedOwner?.Dispose();}
    }

    // Exact normal EXE's hosted anchor diagnostic. Cannot instantiate a
    // facade/grant/read/pipe/listener or start a process. Scope is limited to
    // the producer's direct GUID scratch and fixed payload/connect subtree.
    public static bool VerifyNormalAnchorHosted()
    {
        if(Assembly.GetEntryAssembly() is not {} entry||!Hosted||!OwnedHostedSource()||!FixtureRedirected||
            Environment.GetCommandLineArgs()[1..] is not ["--qa-normal-shared-monitor-anchor"]||
            Marker(entry,"NexoraConnectNormalSharedMonitor")!="v1")return false;
        try
        {
            if(!OwnedSiblingFixturePath(allowProducer:true))return false;
            using var pin=new NativeRuntimePackagePin(entry,RuntimePinScope.ConnectSibling);
            pin.RequireActive();return true;
        }
        catch(Exception ex) when(BoundaryFailure(ex)){return false;}
    }
    // Called at the exact normal entry BEFORE the potentially long guided
    // setup. No Host IPC, sampling, owner grant or network listener. The
    // one-shot local proof is already closed before returning.
    public static async Task<NormalOwnerProof?> AcquireNormalOwnerProofAsync()
    {
        if(Assembly.GetEntryAssembly() is not {} entry||!ApprovedEntry(entry,EntryKind.NormalSibling))return null;
        NativeRuntimeGenerationFence? creator=null;
        try
        {
            using var pin=new NativeRuntimePackagePin(entry,RuntimePinScope.ConnectSibling);
            creator=NativeRuntimePeer.RetainConnectStudioCreatorForProof(pin);
            if(await ConnectParentProof.VerifyCreatorReplyAsync(creator).ConfigureAwait(false)!=(int)NativeRuntimePeer.ConnectParentReason.Verified)return null;
            pin.RequireActive();
            if(!creator.IsLive||!NativeRuntimePeer.InConnectOwnerJobPolicy())return null;
            var proof=new NormalOwnerProof(creator);creator=null;return proof;
        }
        catch(Exception ex) when(BoundaryFailure(ex)){return null;}
        finally{creator?.Dispose();}
    }
    // Actual normal EXE in the protected Studio child job. Same one-shot
    // parent proof as normal startup, but no setup, network or owner grant.
    public static async Task<int> VerifyNormalParentHostedAsync()
    {
        if(Assembly.GetEntryAssembly() is not {} entry||!Hosted||Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||
            Environment.GetCommandLineArgs()[1..] is not ["--qa-normal-shared-parent-fence"]||
            Marker(entry,"NexoraConnectNormalSharedMonitor")!="v1")return (int)NativeRuntimePeer.ConnectParentReason.EntryDenied;
        NativeRuntimePackagePin pin;
        try{pin=new NativeRuntimePackagePin(entry,RuntimePinScope.ConnectSibling);}
        catch(Exception ex) when(BoundaryFailure(ex)){return (int)NativeRuntimePeer.ConnectParentReason.PackageUnavailable;}
        using(pin)
        try
        {
            using var owner=NativeRuntimePeer.RetainConnectStudioCreatorForProof(pin);
            if(!InspectWindowedConsole(out int consoleDenial))return consoleDenial;
            var result=await ConnectParentProof.VerifyCreatorReplyAsync(owner).ConfigureAwait(false);
            return result;
        }
        catch(NativeRuntimePeer.ConnectParentDenied ex){return ex.DiagnosticCode;}
        catch(Exception ex) when(BoundaryFailure(ex)){return (int)NativeRuntimePeer.ConnectParentReason.Unexpected;}
    }
    // Safe public formatting of the hosted-only diagnostic integer.
    public static string DescribeNormalParentHostedCode(int code)=>NativeRuntimePeer.DescribeConnectParentCode(code);
    private static bool OwnedSiblingFixturePath(bool allowProducer)
    {
        try
        {
            if(Environment.GetEnvironmentVariable("RUNNER_TEMP") is not {} root||!Path.IsPathFullyQualified(root))return false;
            string connect=Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
            string? payload=Path.GetDirectoryName(connect),scratch=payload is null?null:Path.GetDirectoryName(payload);
            return payload is not null&&scratch is not null&&Path.GetFileName(connect)=="connect"&&Path.GetFileName(payload)=="payload"&&
                string.Equals(Path.GetDirectoryName(scratch),Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),StringComparison.Ordinal)&&
                IsOwnedScratch(Path.GetFileName(scratch),allowProducer);
        }
        catch(Exception ex) when(BoundaryFailure(ex)){return false;}
    }
    private static bool IsOwnedScratch(string leaf,bool allowProducer)
    {
        foreach(string prefix in new[]{"nexora-connect-package-","nexora-connect-monitor-proof-"})
            if((allowProducer||prefix=="nexora-connect-monitor-proof-")&&leaf.StartsWith(prefix,StringComparison.Ordinal)&&
                Guid.TryParseExact(leaf[prefix.Length..],"N",out _))return true;
        return false;
    }

    private static bool BoundaryFailure(Exception ex)=>ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
        NotSupportedException or EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or
        System.ComponentModel.Win32Exception or System.Security.SecurityException or ArgumentException;

    private bool OwnerCurrent()
    {
        try{return kind!=EntryKind.NormalSibling||studioOwner is {IsLive:true}&&NativeRuntimePeer.InConnectOwnerJobPolicy();}
        catch(Exception ex) when(BoundaryFailure(ex)){return false;}
    }
    public bool IsCurrent(Scope scope)=>Volatile.Read(ref disposed)==0&&ReferenceEquals(Volatile.Read(ref current),scope)&&
        scope.Live&&ApprovedEntry(consumer,kind)&&OwnerCurrent();

    private bool Begin(CancellationToken token)
    {
        if(token.IsCancellationRequested||Volatile.Read(ref disposed)!=0||!ApprovedEntry(consumer,kind)||!OwnerCurrent()||!busy.Wait(0))return false;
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
        Interlocked.Exchange(ref current,null)?.Retire();previous=null;
    }

    private async Task<NativeSystemTelemetry?> Read(CancellationToken token,NativeTelemetryGeneration? expected=null,
        Action<NativeRuntimeGenerationFence>? retain=null)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        return await NativeRuntimeReadOnlyClient.ReadExistingSystemAsync(consumer,selector,limit.Token,expected,PinScope,retain).ConfigureAwait(false);
    }

    // Only the owner control calls this. Proof of a live pinned generation does
    // not itself grant any device access. Do not retain the qualification reading.
    public async Task<Scope?> QualifyExistingStudioAsync(CancellationToken token)
    {
        if(!Begin(token))return null;
        NativeRuntimeGenerationFence? retained=null;
        try
        {
            var source=await Read(token,retain:fence=>retained=fence).ConfigureAwait(false);
            // Cancellation of a second device's pending grant must not
            // revoke an already authorized peer on the same live source.
            if(token.IsCancellationRequested||Volatile.Read(ref disposed)!=0)return null;
            if(!OwnerCurrent()){Invalidate();return null;}
            if(source?.ProcessGeneration is not {} generation||retained is null||retained.Generation!=generation||!retained.IsLive)
            {Invalidate();return null;}
            // Every successful qualification starts a fresh CPU pair; no
            // pre-grant baseline crosses this explicit authorization.
            previous=null;
            if(current is {} saved && saved.Generation==generation&&saved.Live)return saved;
            var fresh=new Scope(retained);retained=null;
            Interlocked.Exchange(ref current,fresh)?.Retire();
            if(Volatile.Read(ref disposed)!=0){Invalidate();return null;}
            return fresh;
        }
        finally{retained?.Dispose();End();}
    }

    public async Task<Reading?> ReadOnceAsync(Scope scope,CancellationToken token)
    {
        if(!IsCurrent(scope)||!Begin(token))return null;
        try
        {
            if(!IsCurrent(scope))return null;
            var sample=await Read(token,scope.Generation).ConfigureAwait(false);
            if(token.IsCancellationRequested)return null;
            if(sample is not {} actual||actual.ProcessGeneration!=scope.Generation||!IsCurrent(scope)){Invalidate();return null;}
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

    public void Dispose()
    {
        // A pending pull is already bounded by its caller and four-second
        // token. Do not dispose its semaphore concurrently. Revocation is
        // immediate and the retained exact process handle is closed.
        if(Interlocked.Exchange(ref disposed,1)==0)
        {Interlocked.Exchange(ref current,null)?.Retire();studioOwner?.Dispose();}
    }

    internal static int? CoarsePercent(double? value) =>
        value is {} v && double.IsFinite(v) && v>=0 && v<=100
            ? (int)(Math.Round(v/5,MidpointRounding.AwayFromZero)*5):null;
}
