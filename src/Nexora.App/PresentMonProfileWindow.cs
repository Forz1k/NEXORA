using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;
namespace Nexora.App;

// Different roles share the one bounded stream engine & single collector slot.
// Only the branch-scoped diagnostic role may continue to observe unfocused intervals.
internal sealed record ProfileWindowResult(string Status,StreamFrameTotals? Totals,bool Quiet);
internal sealed class ProfileLeaseAuthority(NextFrameLeasePolicy.Ticket ticket)
{
    internal NextFrameLeasePolicy.Ticket Ticket=>ticket;
    internal readonly GamingLeaseTermination End=new();
    private long refreshed=ticket.Started;
    internal void Heartbeat(long verified)=>Interlocked.Exchange(ref refreshed,verified);
    internal bool Fresh(long now)=>now>=ticket.Started && now>=Volatile.Read(ref refreshed) && now-Volatile.Read(ref refreshed)<=6000;
}
internal static partial class PresentMonGameCapture
{
    private static int profileQuarantine;
    internal static bool ProfileSourceQuarantined=>Volatile.Read(ref profileQuarantine)!=0;
    internal static Task<ProfileWindowResult> CaptureProfileWindow(string executable,ProfileLeaseAuthority authority,
        Action<StreamFrameView?> publish,CancellationToken cancel,GamingEventScope? alertScope=null,CancellationToken alerts=default,
        CancellationToken chart=default)=>
        ProfileStream(executable,authority.Ticket.Target,authority,publish,cancel,alertScope,alerts,chart);

    private static async Task<ProfileWindowResult> ProfileStream(string executable,GameProcessGeneration gen,ProfileLeaseAuthority? grant,
        Action<StreamFrameView?> publish,CancellationToken cancel,GamingEventScope? alertScope=null,CancellationToken alerts=default,
        CancellationToken chart=default,Action<string,int>? acquired=null)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045) || !gen.IsVerified || !GameProcessProbe.IsLocalGamePath(executable))
            return new("target-unavailable",null,true);
#if !NEXORA_PM_WATCH_QA
        if(grant==null)return new("no-profile-grant",null,true);
#endif
        if(grant!=null && (!grant.Fresh(Environment.TickCount64)||Environment.TickCount64>=grant.Ticket.Deadline||
            grant.Ticket.Session==Guid.Empty||grant.Ticket.GrantId==Guid.Empty))return new("permission-expired",null,true);
        if(ProfileSourceQuarantined)return new("prior-cleanup-unconfirmed",null,false);
        if(!Single.Wait(0))return new("busy",null,true);
        int revoked=0;void Revoke(){if(Interlocked.Exchange(ref revoked,1)==0)publish(null);}
        bool quiet=true,absent=false;MainWindow.CaptureWatch? sourceGuard=null;
        bool Quiet()=>quiet||(absent&&sourceGuard?.CleanupConfirmed==true);
        try{
            return await Task.Run(async () => {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);limit.CancelAfter(TimeSpan.FromSeconds(605));var ct=limit.Token;
                using var target=OpenProcess(0x00101000,false,gen.Pid);
                bool Alive()=>!target.IsInvalid && GetProcessTimes(target,out long born,out _,out _,out _) &&
                    born==gen.CreationFileTime && WaitForSingleObject(target,0)==258;
                bool Authorised()=>!ct.IsCancellationRequested && Alive() && (grant==null ||
                    (grant.End.Pending==null&&grant.Fresh(Environment.TickCount64)&&Environment.TickCount64<grant.Ticket.Deadline&&GameProcessProbe.Foreground().Pid==gen.Pid));
                if(!Authorised() || GameProcessProbe.Observe(executable,gen.Pid).Generation!=gen)return new ProfileWindowResult("target-changed",null,true);
                using var file=LockTool(out string exe);
                StreamFrameTotals? totals=null;string reason="unavailable";
                await using(var watch=sourceGuard=
#if NEXORA_PM_WATCH_QA
                    grant==null?await MainWindow.AcquireTraceWatchQa(ct).ConfigureAwait(false):
#endif
                    await MainWindow.AcquireProfileTraceWatch(ct).ConfigureAwait(false)){
                    if(PrivateTrace(watch.Name,0)!=4201)throw new InvalidDataException("trace-preflight");
                    if(!Authorised())return new ProfileWindowResult("target-changed",null,true);
                    quiet=false;
                    using var child=
#if NEXORA_PM_WATCH_QA
                        grant==null?PresentMonAtomicChild.Launch(exe,gen.Pid,watch.Name,()=>Authorised()&&watch.Alive):
#endif
                        PresentMonAtomicChild.LaunchProfileWindow(exe,gen.Pid,watch.Name,()=>Authorised()&&watch.Alive);
                    var stream=new PresentMonStreamWindow(Stopwatch.Frequency,alertScope?.Generation==gen?alertScope:null,alerts);var gate=new object();
                    var parsed=new PresentMonFrames(Path.GetFileName(executable),gen.Pid,r=>{lock(gate)stream.Frame(r);},false);
                    // Do not cancel readers before orderly shutdown: malformed final data, ETW warnings or partial lines invalidate the sample.
                    using var readStop=new CancellationTokenSource(610000);
                    Task stdout=Task.Run(()=>ReadStdoutAsync(child.Output,parsed,readStop.Token,192*1024*1024));
                    var stderr=Task.Run(()=>ReadStderrAsync(child.Error,readStop.Token));
                    long begin=Stopwatch.GetTimestamp(),last=0,acceptedSource=0;
                    bool witnessed=false,ordered=false;
                    try{
                        while(!child.Exited){
                            ct.ThrowIfCancellationRequested();
                            if(stdout.IsFaulted)await stdout.ConfigureAwait(false);if(stderr.IsFaulted)await stderr.ConfigureAwait(false);
                            if(!watch.Alive)throw new InvalidDataException("watchdog-lost");
                            var (w,pid)=GameProcessProbe.Foreground();long tick=Stopwatch.GetTimestamp(),now=Environment.TickCount64;
                            bool alive=Alive();
                            if(!alive&&WaitForSingleObject(target,0)!=0)throw new InvalidDataException("held-target-unknown");
                            if(grant!=null){
                                var stop=grant.End.Pending;
                                if(stop is {Signal:LeaseSignal.Denied}||!grant.Fresh(now)&&!(grant.End.Clean(now)))throw new InvalidDataException("profile-observation-lost");
                                if(!alive){reason="target-exited";break;}
                                if(stop?.Signal==LeaseSignal.Exited)throw new InvalidDataException("target-exit-not-confirmed");
                                if(now>=grant.Ticket.Deadline){reason="lease-limit";break;}
                                if(stop?.Signal==LeaseSignal.Deadline)throw new InvalidDataException("deadline-not-confirmed");
                                // A positively observed loss brackets only the preceding prefix. Unknown is not a background sighting.
                                if(stop?.Signal==LeaseSignal.Background){reason="foreground-ended";break;}
                                if(w==0||pid==0){
                                    // No focus samples or new coverage during this short disambiguation.
                                    if(WaitForSingleObject(target,120)==0){reason="target-exited";break;}
                                    throw new InvalidDataException("foreground-unknown");
                                }
                                if(pid!=gen.Pid){reason="foreground-ended";break;}
                            } else if(!alive){reason="target-exited";break;}
                            StreamFrameView? v=null;
                            lock(gate){
                                stream.Observe(new(tick,pid==gen.Pid?w:0));
                                if(tick-last>=Stopwatch.Frequency/4){last=tick;v=stream.View(tick,chart.CanBeCanceled&&!chart.IsCancellationRequested);}
                            }
                            if(v!=null){
                                if(!witnessed && PrivateTrace(watch.Name,0)==0){witnessed=true;acquired?.Invoke(watch.Name,watch.Id);}
                                if(witnessed){publish(v);if(v.SourceQpc>0)acceptedSource=v.SourceQpc;}
                                if(!witnessed && Stopwatch.GetElapsedTime(begin).TotalSeconds>15)throw new InvalidDataException("source-not-observed");
                                if(grant!=null && Stopwatch.GetElapsedTime(acceptedSource>0?acceptedSource:begin,tick).TotalSeconds>(acceptedSource>0?6:15))
                                    throw new InvalidDataException("frame-source-lost");
                            }
                            await Task.Delay(100,ct).ConfigureAwait(false);
                        }
                        ct.ThrowIfCancellationRequested();
                        if(reason=="unavailable" && child.Exited){
                            reason=grant==null?"measured-lease":WaitForSingleObject(target,0)==0?"target-exited":
                                Environment.TickCount64>=grant.Ticket.Deadline-2000?"lease-limit":"source-ended-early";
                            if(reason=="source-ended-early")throw new InvalidDataException(reason);
                        }
                        ordered=true;
                    }finally{
                        // Immediately clear the screen. Stop authorizing rows at the last genuine preceding
                        // foreground observation: raw packets delivered while draining cannot extend coverage.
                        Revoke();
                        watch.RequestStop();
                        if(grant!=null && reason=="foreground-ended"){
                            // Clear first and request trace shutdown before disambiguating the
                            // window teardown race. No further foreground samples are added.
                            // Only the still-held, already pinned generation may prove exit.
                            uint heldEnd=WaitForSingleObject(target,GamingLeaseTermination.ForegroundCloseWaitMs);
                            bool exact=!target.IsInvalid && GetProcessTimes(target,out long created,out _,out _,out _) &&
                                created==gen.CreationFileTime;
                            var resolved=GamingLeaseTermination.ResolveForegroundClose(exact,heldEnd);
                            if(resolved==LeaseSignal.Exited)reason="target-exited";
                            else if(resolved==LeaseSignal.Denied){reason="held-target-unknown";ordered=false;}
                        }
                        if(!child.Exited){
                            for(int i=0;i<15 && !child.Exited;i++)await Task.Delay(100).ConfigureAwait(false);
                        }
                        bool natural=child.Exited && child.Code==0;
                        if(!child.Stop())throw new InvalidDataException("collector-stop-unconfirmed");
                        watch.RequestStop();
                        for(int i=0;i<20 && PrivateTrace(watch.Name,0)!=4201;i++)await Task.Delay(100).ConfigureAwait(false);
                        if(PrivateTrace(watch.Name,0)!=4201)throw new InvalidDataException("trace-stop-unconfirmed");absent=true;
                        // Guard has acknowledged exact trace absence and its code is verified by DisposeAsync.
                        try{
                            await Task.WhenAll(stdout,stderr).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                            if(ordered && witnessed && !await stderr.ConfigureAwait(false) && !cancel.IsCancellationRequested){
                                // A deliberate early stop can end a monitored pipe with a kill after complete rows.
                                // Never claim whole-window coverage after a forced child termination.
                                if(natural){lock(gate)totals=stream.Finish();}
                                else if(grant!=null && reason is "lease-limit" or "foreground-ended" or "target-exited"){
                                    // All parsed lines finished with a newline and the provider emitted no unknown/lost-events warning.
                                    // The last, possibly buffered, frames are NOT promised; report exactly the observed prefix.
                                    lock(gate)totals=stream.Finish();reason+="-observed-prefix";
                                }else reason="window-drain-unconfirmed";
                            }
                        }catch(Exception e) when(e is IOException or TimeoutException or InvalidDataException or OperationCanceledException){
                            if(ordered){reason="window-drain-unconfirmed";totals=null;}
                        }finally{readStop.Cancel();}
                    }
                }
                quiet=true;
                if(cancel.IsCancellationRequested || grant?.End.Pending?.Signal==LeaseSignal.Denied)
                    return new ProfileWindowResult("cancelled",null,true);
                return new ProfileWindowResult(reason,totals,true);
            }).ConfigureAwait(false);
        }catch(OperationCanceledException){return new(cancel.IsCancellationRequested?"cancelled":"deadline",null,Quiet());}
        catch(InvalidDataException e){return new(e.Message,null,Quiet());}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or NotSupportedException or ArgumentException)
        {return new("source-unavailable",null,Quiet());}
        finally{try{Revoke();}finally{if(!Quiet())Interlocked.Exchange(ref profileQuarantine,1);Single.Release();}}
    }
}
