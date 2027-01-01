using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Nexora.App;
public partial class MainWindow
{
    // No production code consumes a response after the normal handshake. Only the exact
    // isolated fixture below reads one fixed classification from a compile-time diagnostic build.
    private sealed partial class GamingWriteLink
    {
        internal Task<int> ReadOwnedDibProofAsync(byte[] one,CancellationToken cancel)=>
            owned.StandardOutput.BaseStream.ReadAsync(one.AsMemory(0,1),cancel).AsTask();
        internal void EndInputForHostedProof()=>stream.Dispose();
    }

    // GHA-only clean, digest-pinned synthetic package fixture. No desktop/user screen capture.
    // The test surface is the app's own DC and only a written/not-written boolean is retained.
    private async Task VerifyGamingIslandSourceHosted(string directory)
    {
        if(Environment.GetEnvironmentVariable("NEXORA_ISOLATED_CLIPBOARD_QA")!="1" ||
           Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
           IslandWindow!=IntPtr.Zero || IslandDigest==null || !NamedRuntimePilot.HasIslandPortableAnchor)
            throw new InvalidOperationException("An isolated owned package is required.");
        void Mark(string token)=>File.AppendAllText(Path.Combine(directory,"gaming-link-stages.txt"),token+"\n");
        Mark("GAMING_PAIR_START");
        var proof=await Task.Run(()=>LaunchIslandAsync(IslandDigest,true,true));
        using var link=proof.Link;
        if(!proof.Authenticated || link==null || proof.Pid<=0 || proof.Problem!=null)throw new IOException("No verified V2 surface");
        Mark("V2_AUTHENTICATED");using var child=Process.GetProcessById(proof.Pid);
        _=child.SafeHandle;
        if(child.StartTime.ToFileTimeUtc()!=proof.Generation || child.HasExited)throw new IOException("Wrong child");
        Mark("V2_GENERATION_VERIFIED");int oldPid=startedIslandPid;long oldBorn=startedIslandGeneration;
        startedIslandPid=proof.Pid;startedIslandGeneration=proof.Generation;
        try{
            IntPtr window=IntPtr.Zero;
            for(int i=0;i<30;i++){window=IslandWindow;if(IsOwnIslandWindow(window))break;await Task.Delay(100);}
            if(window==IntPtr.Zero || !IsOwnIslandWindow(window))throw new IOException("No verified window");
            Mark("V2_HWND_VERIFIED");
            bool privateProbe=Environment.GetEnvironmentVariable("NEXORA_GAMING_ISLAND_LOCAL_PRINT_QA")=="1";
            if(privateProbe){
                async Task Expect(byte expected,int timeoutMs){
                    var one=new byte[1];using var limit=new CancellationTokenSource(timeoutMs);
                    int n;try{n=await link.ReadOwnedDibProofAsync(one,limit.Token).WaitAsync(limit.Token);}
                    catch(OperationCanceledException){Mark("PRINT_TIMEOUT");throw;}
                    if(n!=1||one[0]!=expected){Mark(n!=1?"PRINT_NO_RESULT":one[0]==(byte)'P'?"PRINT_UNTOUCHED":one[0]==(byte)'C'?"PRINT_DRAWN":"PRINT_SOLID");throw new IOException("Owned-DIB policy could not be verified");}
                }
                await Expect((byte)'C',3500);Mark("BASELINE_PRINT");
                long sent=Stopwatch.GetTimestamp();link.Publish(9,0);
                await Expect((byte)'P',3000);Mark("LIVE_PRINT_DENIED");
                await Expect((byte)'C',8500);
                if(Stopwatch.GetElapsedTime(sent).TotalMilliseconds<5500)throw new IOException("Unexpected early expiry");
                Mark("SILENCE_RESTORED");
                link.Publish(10,0);await Expect((byte)'P',3000);
                link.Publish(null,0);await Expect((byte)'C',3000);Mark("REVOKE_RESTORED");
                if(Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/gaming-hub-v5-live-alerts"){
                    // Same protected owner channel/ordinary setter and two unchanged WM_PRINT sentinels.
                    ulong now=(ulong)Environment.TickCount64;var zero=Stopwatch.GetTimestamp();
                    link.Publish(19,0,null,new Nexora.Core.GamingWireDetails(new(now-800,500,2000),
                        new(now,Nexora.Core.GamingNoticeKind.SustainedPresentSlowdown,100,200)));
                    await Expect((byte)'B',3000);await Expect((byte)'A',3000);
                    if(Stopwatch.GetElapsedTime(zero).TotalMilliseconds<1050)throw new IOException("Meter expired too early");
                    await Expect((byte)'P',3000);
                    if(Stopwatch.GetElapsedTime(zero).TotalMilliseconds<1850)throw new IOException("Advisory expired too early");
                    await Expect((byte)'C',6500);
                    if(Stopwatch.GetElapsedTime(zero).TotalMilliseconds<5700)throw new IOException("Context expired too early");
                    Mark("V2_FIELDS_INDEPENDENTLY_EXPIRED");
                }
                if(Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/gaming-hub-v13-device-slots"){
                    // Explicit synthetic inputs only; proof callback can emit only fixed classifications and only in a separately pinned test package.
                    link.Publish(23,0,deviceOrder:501);await Expect((byte)'U',3000);
                    var begin=Stopwatch.GetTimestamp();long stamp=Environment.TickCount64-3000;
                    link.Publish(24,0,deviceOrder:501,board:new Nexora.Core.GameBoardSample(stamp,64,0,0,3UL<<30));
                    await Expect((byte)'D',1800);await Expect((byte)'U',3100);
                    if(Stopwatch.GetElapsedTime(begin).TotalMilliseconds<1650)throw new IOException("Board capture expired too early");
                    link.Publish(null,0);await Expect((byte)'C',3000);Mark("V9_BOARD_MISSING_ZERO_EXPIRY");
                }
                if(Environment.GetEnvironmentVariable("NEXORA_GAMING_LIFECYCLE_PAIRS")=="1")await VerifyLifecycleOverAuthenticatedPair(directory,link,Expect);
                link.Publish(11,0);await Expect((byte)'P',3000);
                link.EndInputForHostedProof();await Expect((byte)'C',3500);Mark("EOF_RESTORED");
            }else{
                if(Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/gaming-hub-v13-device-slots"){
                    link.Publish(23,0,deviceOrder:501);await Task.Delay(150);
                    link.Publish(24,0,deviceOrder:501,board:new Nexora.Core.GameBoardSample(Environment.TickCount64,64,0,0,3UL<<30));await Task.Delay(150);
                    link.Publish(null,0);await Task.Delay(150);
                    if(child.HasExited||!IsOwnIslandWindow(window))throw new IOException("Ordinary board route closed");
                    Mark("V9_BOARD_ORDINARY_ALIVE");
                }
                if(Environment.GetEnvironmentVariable("NEXORA_GAMING_FOREGROUND_PROOF")=="1")await VerifyOwnedForegroundHud(directory,link,window);
                if(Environment.GetEnvironmentVariable("NEXORA_GAMING_LIFECYCLE_PAIRS")=="1")await VerifyLifecycleOverAuthenticatedPair(directory,link,null);
                link.Publish(9,0);await Task.Delay(150);link.Publish(null,0);await Task.Delay(150);
                if(child.HasExited||!IsOwnIslandWindow(window))throw new IOException("Ordinary verified transport did not stay alive");
                Mark("ORDINARY_TRANSPORT_ALIVE");
            }
            if(!TryCloseOwnIsland(window))throw new IOException("Owned close failed");
            using var timeout=new CancellationTokenSource(6500);await child.WaitForExitAsync(timeout.Token);
            if(child.ExitCode!=0)throw new IOException("Child did not exit naturally");
            File.WriteAllText(Path.Combine(directory,"gaming-island-link.txt"),
                privateProbe?"INSTRUMENTED_VERIFIED_PAIR V2_HELLO APPLIED_PRINT_DENIED EXPIRED_RESTORED REVOKED_RESTORED EOF_RESTORED OWNED_EXIT":"ORDINARY_VERIFIED_PAIR V2_HELLO OWNED_TRANSPORT_ALIVE OWNED_EXIT");
        }finally{
            startedIslandPid=oldPid;startedIslandGeneration=oldBorn;
            if(!child.HasExited){child.Kill();if(!child.WaitForExit(3000))throw new IOException("Exact child stop unconfirmed");}
        }
    }
}
