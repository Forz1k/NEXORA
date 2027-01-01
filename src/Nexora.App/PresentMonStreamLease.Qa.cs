#if NEXORA_PM_WATCH_QA
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;
namespace Nexora.App;
// Diagnostic build only. A 600s lease must never silently become an always-on monitor.
// Both the guard and collector are session-scoped, pinned and never launched per metric.
internal static partial class PresentMonGameCapture
{
    internal static async Task<(string Status,StreamFrameTotals? Totals)> StreamHostedLease(string executable,GameProcessGeneration gen,
        Action<StreamFrameView?> publish,CancellationToken cancel,Action<string,int>? acquired=null,Action<PresentMonFrame>? raw=null,Action<PresentMonFocus>? observing=null)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045) || !gen.IsVerified || !GameProcessProbe.IsLocalGamePath(executable))return("target-unavailable",null);
        if(!Single.Wait(0))return("busy",null);
        int ended=0;void Revoke(){if(Interlocked.Exchange(ref ended,1)==0)publish(null);}
        try{
            return await Task.Run(async () => {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);limit.CancelAfter(TimeSpan.FromSeconds(605));var ct=limit.Token;
                using var target=OpenProcess(0x00101000,false,gen.Pid);
                bool Valid()=>!ct.IsCancellationRequested && !target.IsInvalid && GetProcessTimes(target,out long born,out _,out _,out _) &&
                    born==gen.CreationFileTime && WaitForSingleObject(target,0)==258;
                if(!Valid() || GameProcessProbe.Observe(executable,gen.Pid).Generation!=gen)return("target-changed",(StreamFrameTotals?)null);
                using var file=LockTool(out string exe);
                await using var watchdog=await MainWindow.AcquireTraceWatchQa(ct).ConfigureAwait(false);
                for(int i=0;i<20 && PrivateTrace(watchdog.Name,0)!=4201;i++)await Task.Delay(100).ConfigureAwait(false);
                    if(PrivateTrace(watchdog.Name,0)!=4201)throw new InvalidDataException("trace-preflight");
                using var child=PresentMonAtomicChild.Launch(exe,gen.Pid,watchdog.Name,()=>Valid() && watchdog.Alive);
                var online=new PresentMonStreamWindow(Stopwatch.Frequency);var gate=new object();
                var parsed=new PresentMonFrames(Path.GetFileName(executable),gen.Pid,r=>{lock(gate){raw?.Invoke(r);online.Frame(r);}},false);
                Task stdout=Task.Run(()=>ReadStdoutAsync(child.Output,parsed,ct,192*1024*1024));
                Task<bool> stderr=Task.Run(()=>ReadStderrAsync(child.Error,ct));
                long begin=Stopwatch.GetTimestamp(),last=0;bool bound=false;
                try{
                    while(!child.Exited){
                        ct.ThrowIfCancellationRequested();
                        if(!Valid())throw new InvalidDataException("target-changed");
                        if(!watchdog.Alive)throw new InvalidDataException("watchdog-lost");
                        if(stdout.IsFaulted)await stdout.ConfigureAwait(false);if(stderr.IsFaulted)await stderr.ConfigureAwait(false);
                        var (w,pid)=GameProcessProbe.Foreground();long tick=Stopwatch.GetTimestamp();
                        StreamFrameView? v=null;
                        lock(gate){
                            var f=new PresentMonFocus(tick,pid==gen.Pid?w:0);observing?.Invoke(f);online.Observe(f);
                            if(tick-last>=Stopwatch.Frequency/4){last=tick;v=online.View(tick);}
                        }
                        if(v!=null){
                            if(!bound && PrivateTrace(watchdog.Name,0)==0){bound=true;acquired?.Invoke(watchdog.Name,watchdog.Id);}
                            if(bound)publish(v);
                            if(!bound && Stopwatch.GetElapsedTime(begin).TotalSeconds>15)throw new InvalidDataException("source-not-observed");
                        }
                        await Task.Delay(100,ct).ConfigureAwait(false);
                    }
                    await Task.WhenAll(stdout,stderr).WaitAsync(ct).ConfigureAwait(false);
                    if(!bound || child.Code!=0 || await stderr.ConfigureAwait(false))throw new InvalidDataException("etw-unavailable-or-warning");
                    return ("measured-lease",online.Finish());
                }finally{
                    Revoke();limit.Cancel();
                    if(!child.Exited){
                        watchdog.RequestStop();
                        for(int i=0;i<15 && !child.Exited;i++)await Task.Delay(100).ConfigureAwait(false);
                    }
                    if(!child.Stop())throw new InvalidDataException("collector-stop-unconfirmed");
                    try{await Task.WhenAll(stdout,stderr).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);}
                    catch(Exception ex) when(ex is OperationCanceledException or IOException or TimeoutException or InvalidDataException){}
                    // Watchdog duplicates only this exact, pre-cleared session's stop; postcondition is mandatory.
                    for(int i=0;i<20 && PrivateTrace(watchdog.Name,0)!=4201;i++)await Task.Delay(100).ConfigureAwait(false);
                    if(PrivateTrace(watchdog.Name,0)!=4201)throw new InvalidDataException("trace-stop-unconfirmed");
                }
            }).ConfigureAwait(false);
        }catch(OperationCanceledException){return(cancel.IsCancellationRequested?"cancelled":"deadline",null);}
        catch(InvalidDataException e){return(e.Message,null);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or NotSupportedException or ArgumentException){return("source-unavailable",null);}
        finally{try{Revoke();}finally{Single.Release();}}
    }
}
#endif
