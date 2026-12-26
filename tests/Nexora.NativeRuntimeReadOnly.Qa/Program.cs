using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Principal;
using Nexora.Core;

// This executable is never in the app/installer. It can exercise the exact
// deployed client only on disposable hosted Windows with an owned package.
if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045) ||
    Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
    Environment.GetEnvironmentVariable("NEXORA_READONLY_HOST_QA")!="1" ||
    args is not (["--owned-host"] or ["--reject-package"])) return 2;

var consumer = Assembly.GetExecutingAssembly();
using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
var token = limit.Token;
try
{
    if (args[0]=="--reject-package")
    {
        bool denied = false;
        try { using var unexpected = new NativeRuntimePackagePin(consumer); }
        catch (InvalidDataException) { denied = true; }
        Check(denied && await Read(Guid.NewGuid().ToString("N")) is null,"invalid package accepted");
        Console.WriteLine("PASS_PACKAGE_REFUSED_NO_READ");
        return 0;
    }

    using var package = new NativeRuntimePackagePin(consumer);
    string ticket = Guid.NewGuid().ToString("N"); // synthetic selector, not identity or secret
    Check(await Read(ticket) is null && await Read("not-a-local-ticket") is null,"absent/invalid scope");
    using (var canceled = new CancellationTokenSource())
    {
        canceled.Cancel();
        Check(await NativeRuntimeReadOnlyClient.ReadExistingSystemAsync(consumer,ticket,canceled.Token) is null,"canceled scope");
    }
    Console.WriteLine("PASS_ABSENT_INVALID_CANCELLED_NO_LAUNCH");

    // Actual same-SID/session named pipe owned by this disposable QA executable.
    // It must connect locally but send no NX12 bytes to a non-Host image.
    foreach (bool throughAdapter in new[] {false,true})
    {
        string fakeTicket = Guid.NewGuid().ToString("N");
        using var self = WindowsIdentity.GetCurrent();
        using var proc = Process.GetCurrentProcess();
        using var server = new NamedPipeServerStream($"NEXORA.V13.{self.User!.Value}.{proc.SessionId}.{fakeTicket}",
            PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Task connected = server.WaitForConnectionAsync(token);
        if (throughAdapter) Check(await Read(fakeTicket) is null,"same-session unverified executable accepted");
        else
        {
            bool wrongImage = false;
            try { using var wrong = NativeRuntimePeer.Open(package,fakeTicket,waitable:true); }
            catch (UnauthorizedAccessException ex) when (ex.Message=="Runtime peer is not the verified packaged executable.") { wrongImage=true; }
            Check(wrongImage,"fake pipe did not reach actual image identity gate");
        }
        await connected.WaitAsync(TimeSpan.FromSeconds(4),token);
        byte[] buffer = new byte[1];
        int received;
        try { received=await server.ReadAsync(buffer,token); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 109 or 232 or 233) { received=0; } // peer disconnected
        Check(received==0,"read-only request sent to unverified peer");
    }
    Console.WriteLine("PASS_SAME_SESSION_NON_HOST_NO_BYTES");

    using var first = StartOwned(package.PathName,ticket);
    NativeTelemetryGeneration old;
    try
    {
        old = Generation(first);
        var received = await WaitPositive(ticket,old);
        Check(received.ProcessGeneration==old && !first.HasExited,"first exact generation or lifetime");
        Check(await Read(ticket,old with {CreationFileTime=checked(old.CreationFileTime+1)}) is null,"wrong generation accepted");
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Check(await NativeRuntimeReadOnlyClient.ReadExistingSystemAsync(consumer,ticket,cancel.Token,old) is null && !first.HasExited,
            "canceled attached read affected owned Host");
        Check((await WaitPositive(ticket,old)).ProcessGeneration==old && !first.HasExited,"unsubscribed read closed Host");
        Console.WriteLine("PASS_REAL_READ_FRESH_GENERATION_CANCELLATION_HOST_LIVE");
    }
    finally { await StopOwned(first); }
    Check(await Read(ticket,old) is null,"exited process accepted");

    // Reuse only this fixture ticket with a newly launched owned process.
    using var second = StartOwned(package.PathName,ticket);
    try
    {
        var fresh = Generation(second);
        Check(old!=fresh && (await WaitPositive(ticket,fresh)).ProcessGeneration==fresh,"replacement has no fresh observation");
        Check(await Read(ticket,old) is null && !second.HasExited,"stale selector generation accepted or changed replacement");
        Check((await WaitPositive(ticket,fresh)).ProcessGeneration==fresh,"replacement after rejected stale request");
        Console.WriteLine("PASS_REPLACEMENT_OLD_GENERATION_REJECTED");
    }
    finally { await StopOwned(second); }
    Check(await Read(ticket) is null,"owned endpoint remained after test cleanup");
    Console.WriteLine("READONLY_HOST_QA_PASS;actual_owned_host;loopback_named_pipe;no_metrics_logged;controlled_process_cleanup;physical_NOT_RUN");
    return 0;
}
catch (Exception ex)
{
    // No metric content, local user identifiers or arbitrary path logged.
    Console.Error.WriteLine("Owned read-only fixture failed: "+ex.GetType().Name+" / "+ex.Message);
    return 1;
}

static void Check(bool success,string reason) { if(!success) throw new InvalidDataException(reason); }
Task<NativeSystemTelemetry?> Read(string selector,NativeTelemetryGeneration? generation=null) =>
    NativeRuntimeReadOnlyClient.ReadExistingSystemAsync(consumer,selector,token,generation);
async Task<NativeSystemTelemetry> WaitPositive(string selector,NativeTelemetryGeneration generation)
{
    using var bound = CancellationTokenSource.CreateLinkedTokenSource(token);
    bound.CancelAfter(TimeSpan.FromSeconds(6));
    while (true)
    {
        bound.Token.ThrowIfCancellationRequested();
        var result=await NativeRuntimeReadOnlyClient.ReadExistingSystemAsync(consumer,selector,bound.Token,generation);
        if(result is {Cpu:not null,Memory:not null} sample) return sample;
        await Task.Delay(100,bound.Token);
    }
}
static Process StartOwned(string fixedExe,string selector)
{
    // Exact previously pinned package and only this synthetic random ticket.
    // Test harness launch is not reachable through the shared read-only client.
    var start = new ProcessStartInfo(fixedExe) {UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(fixedExe)!};
    start.ArgumentList.Add("--local-runtime-v13"); start.ArgumentList.Add(selector);
    return Process.Start(start) ?? throw new InvalidOperationException("Owned Host launch failed.");
}
static NativeTelemetryGeneration Generation(Process owned) => new((uint)owned.Id,owned.StartTime.ToUniversalTime().ToFileTimeUtc());
static async Task StopOwned(Process child)
{
    // Independent controlled cleanup. Never any process discovery, arbitrary PID,
    // or shutdown via the read-only adapter. No owner PC.
    if(!child.HasExited) child.Kill(entireProcessTree:false);
    using var watchdog=new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await child.WaitForExitAsync(watchdog.Token);
    Check(child.HasExited,"owned process did not exit");
}
