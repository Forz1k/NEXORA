// Existing push-only fixture: no user game, actual renderer started by the separate hosted script.
// This entry cannot enable ordinary UI consent, select an executable, write personal data or alter the guard.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow
{
    internal async Task VerifyProfileWindowHosted(string output){
        bool race=(Environment.GetEnvironmentVariable("GITHUB_REF") is "refs/heads/feature/gaming-hub-v12-clean-prefix" or "refs/heads/feature/gaming-hub-v1-1-physical-visual") && Environment.GetEnvironmentVariable("NEXORA_GAMING_PROFILE_ARM")=="race";
        bool history=Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/gaming-hub-v11-hardware-and-reports" && Environment.GetEnvironmentVariable("NEXORA_GAMING_PROFILE_ARM")=="history";
        if(IsHitTestVisible||ShowActivated||CanEditGames||Environment.GetEnvironmentVariable("NEXORA_GAMING_PROFILE_LEASE_PROOF")!="1"||
           (!race&&!history&&Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/feature/gaming-hub-v10-foreground-lease")||
           Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"||Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||!NamedRuntimePilot.HasIslandPortableAnchor)
            throw new InvalidDataException("e10-proof-scope");
        string root=Environment.GetEnvironmentVariable("RUNNER_TEMP")??"";if(!Path.IsPathFullyQualified(root))throw new IOException("fixture-dir");
        var dir=new DirectoryInfo(Path.Combine(root,"NX-Gaming-Profile-QA"));if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("fixture-dir");
        string target=Path.Combine(dir.FullName,"NexoraSyntheticPresent.exe");
        if(!File.Exists(target)||(File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)throw new IOException("fixture-executable");
        bool crash=Environment.GetEnvironmentVariable("NEXORA_GAMING_PROFILE_ARM")=="crash";
        int[] spans=race?[1,4]:history?[1]:crash?[0]:[1,2,3];
        void Write(string name,object o){string tmp=Path.Combine(output,name+".pending");File.WriteAllText(tmp,JsonSerializer.Serialize(o));File.Move(tmp,Path.Combine(output,name),true);}
        if(nextGameFrameOpt.IsChecked==true||nextGameFrameOpt.IsEnabled||runningProfileLease!=null)throw new InvalidDataException("safe-ui-not-off");
        var profile=new GameProfile("Synthetic DXGI E10",target){RecordSessions=true};
        var reducer=new GamingHubSessions();var gate=new NextFrameLeasePolicy();
        GameProcessGeneration previous=default;var sampleMemory=new List<object>();var timer=Stopwatch.StartNew();
        void Snapshot(string stage){
            if(sampleMemory.Count>=105)throw new InvalidDataException("e10-resource-bound");
            using var self=Process.GetCurrentProcess();var info=GC.GetGCMemoryInfo();
            sampleMemory.Add(new{stage,elapsed_s=timer.Elapsed.TotalSeconds,private_bytes=self.PrivateMemorySize64,working_set=self.WorkingSet64,
                handles=self.HandleCount,managed_alloc_total=GC.GetTotalAllocatedBytes(false),managed_estimate=GC.GetTotalMemory(false),
                gc_heap_at_previous_gc=info.HeapSizeBytes,gc_committed_at_previous_gc=info.TotalCommittedBytes,
                gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2)});
            Write("e10-resources.json",sampleMemory);
        }
        foreach(int i in spans){
            HubRecord? realClosed=null;
            GameProfileObservation[] sampled=[];HubLive[] latest=[];long began=0;
            var grant=new NextFrameLeasePolicy.Grant(Guid.NewGuid(),target);
            gate.Observe(grant,[],false,default,0,Environment.TickCount64,true,true);
            (NextFrameLeasePolicy.Decision Decision,GameProcessGeneration Target,long Now) Scan(bool free){
                long begin=Stopwatch.GetTimestamp();var (observed,focus)=GameProcessProbe.ReadBatch([profile],begin,hub:true);
                GameProcessProbe.ValidateFreshness(observed,focus,begin,hub:true);
                var update=reducer.Advance(observed,true,DateTimeOffset.UtcNow,begin);
                if(race){sampled=observed;latest=update.Live;began=begin;}
                if((history||race) && update.Ended.Length==1)realClosed=update.Ended[0];
                return ProfileLeaseScan(gate,grant,update.Live,observed,true,begin,free);
            }
            if(GameProcessProbe.Observe(target).State!=GamePresence.NotRunning)throw new InvalidDataException("no-clean-renderer");
            for(int j=0;j<3;j++){if(Scan(true).Decision.Action!=NextFrameLeasePolicy.Action.Hold)throw new InvalidDataException("empty-armed");await Task.Delay(320);}
            Snapshot("before-"+i);Write("ready-"+i+".json",new{no_renderer=true,index=i});
            NextFrameLeasePolicy.Ticket? ticket=null;
            for(int j=0;j<42 && ticket==null;j++){var s=Scan(true);ticket=s.Decision.Ticket;if(ticket!=null &&
                (!GameProcessProbe.IsSameForegroundGeneration(s.Target)||!gate.TryTakeStart(ticket,Environment.TickCount64,s.Target)))throw new InvalidDataException("stale-offer");
                if(ticket==null)await Task.Delay(440);}
            if(ticket==null||ticket.Target==previous)throw new InvalidDataException("foreground-generation-not-armed");
            previous=ticket.Target;var authority=new ProfileLeaseAuthority(ticket);int bins=0,terminal=0,maxBins=0;
            var rawBins=new List<(long Start,long End,int Frames,double Ms)>(610);long pw=0;uint maxCoverage=0;bool live=true,chartV6=false;ulong seq=0;var guard=new object();
            long lastMeasuredQpc=0;double retainedPrefix=0;int lastFrames=0;
            using var cancel=new CancellationTokenSource(610000);
            Write("start-"+i+".json",new{actual_pid=ticket.Target.Pid,birth=ticket.Target.CreationFileTime});
            var source=PresentMonGameCapture.CaptureProfileWindow(target,authority,v=>{
                lock(guard){
                    if(v==null){terminal++;return;}
                    if(v.Current is not {} p || p.EndQpc==pw)return;
                    if(rawBins.Count>=610)throw new InvalidDataException("source-bin-cap");rawBins.Add((p.StartQpc,p.EndQpc,p.Frames,p.MeanMs));
                    bins++;live&=p.EndQpc>pw && Stopwatch.GetElapsedTime(p.EndQpc).TotalSeconds is >=0 and <2.10;pw=p.EndQpc;
                    if(GamingIslandWire.MakeChart(v,Stopwatch.Frequency,true) is {} gc){
                        var t=(ulong)Environment.TickCount64;var m=gc.Bins[^1];
                        var frame=GamingIslandWire.EncodeChart(++seq,t,(int)((t-(ulong)ticket.Started)/1000),new(new(t,m.Fps10,m.Mean100),null),gc);
                        chartV6|=frame.Length==680&&frame[4]==6;maxCoverage=Math.Max(maxCoverage,gc.CoveredMs);
                        maxBins=Math.Max(maxBins,gc.Bins.Length);retainedPrefix=v.CoveredSeconds;lastFrames=(int)v.Frames;lastMeasuredQpc=p.EndQpc;
                    }
                }
            },cancel.Token,chart:cancel.Token);
            var busy=await PresentMonGameCapture.RunAsync(target,ticket.Target,CancellationToken.None);
            if(busy.Status!="busy"||busy.Summary!=null)throw new InvalidDataException("single-provider-gate");
            long wall=Environment.TickCount64,nextScan=wall+1000,resource=wall+10000;bool revoked=false,scanRetired=false;
            while(!source.IsCompleted){
                long now=Environment.TickCount64;
                if(now>=nextScan){
                    var scan=Scan(false);
                    if(race){
                        ApplyLeaseScan(authority,grant,latest,sampled,true,began,scan.Target,scan.Now,scan.Decision,cancel,()=>{scanRetired=true;});
                    }else if(scan.Target==ticket.Target&&scan.Decision.Action!=NextFrameLeasePolicy.Action.Stop)authority.Heartbeat(scan.Now);
                    nextScan=now+(race?95:1000);
                }
                if(now>=resource){Snapshot("active-"+i);resource=now+10000;}
                if(i==2 && !revoked && now-wall>=10000){revoked=true;cancel.Cancel();}
                if(now-wall>611500)throw new InvalidDataException("window-ceiling");
                await Task.WhenAny(source,Task.Delay(100));
            }
            var result=await source;
            if(race){
                // If native convergence won the race, still re-enter the exact dispatcher reducer once.
                // Receipt distinguishes that order from an actually concurrent closing callback.
                var scan=Scan(false); ApplyLeaseScan(authority,grant,latest,sampled,true,began,scan.Target,scan.Now,scan.Decision,cancel,()=>{});
            }
            gate.Quiesced(ticket,result.Quiet);
            bool measured=result.Totals is {Frames:>100,AveragePresentFps:>0} p1 && p1.CoveredSeconds>2 && p1.CoveredSeconds<=600.01;
            bool valid=i switch{
                1=>result.Status.StartsWith("foreground-ended",StringComparison.Ordinal) && measured,
                4=>race&&result.Status.StartsWith("target-exited",StringComparison.Ordinal)&&measured,
                2=>result.Status=="cancelled" && result.Totals==null && revoked,
                3=>result.Status.StartsWith("lease-limit",StringComparison.Ordinal) && measured && result.Totals!.CoveredSeconds>=565&&maxCoverage>560000 && maxBins>=55,
                _=>false};
            bool raceProof=!race||(authority.End.Clean(Environment.TickCount64)&& !cancel.IsCancellationRequested&&
                authority.End.Pending?.Signal==(i==1?LeaseSignal.Background:LeaseSignal.Exited));
            bool passed=raceProof && result.Quiet && valid && chartV6 && live && terminal==1 && bins>=3;
            Write("cycle-"+i+".json",new{passed,source=result.Status,totals=result.Totals,quiet=result.Quiet,wall_s=(Environment.TickCount64-wall)/1000d,
                meter_bins=bins,terminal_clear=terminal,source_fresh=live,max_chart_count=maxBins,max_chart_coverage_ms=maxCoverage,same_process_concurrency_blocked=true,
                dispatcher_terminal_seen=scanRetired,dispatcher_end=authority.End.Pending?.Signal.ToString(),hard_cancel=cancel.IsCancellationRequested,
                source_sample_frames=lastFrames,source_sample_s=retainedPrefix,last_measured_positive=lastMeasuredQpc>0});
            Write("bins-"+i+".json",new{hz=Stopwatch.Frequency,bins=rawBins.Select(b=>new{start=b.Start,end=b.End,frames=b.Frames,mean_ms=b.Ms})});
            if(!passed)throw new InvalidDataException("ordinary-profile-observation-failed");
            if(gate.TryTakeStart(ticket,Environment.TickCount64,ticket.Target))throw new InvalidDataException("replayed-old-ticket");
            for(int j=0;j<60 && GameProcessProbe.Observe(target).State!=GamePresence.NotRunning;j++)await Task.Delay(200);
            if(GameProcessProbe.Observe(target).State!=GamePresence.NotRunning)throw new InvalidDataException("test-renderer-not-closed");
            if(history){
                for(int j=0;j<4 && realClosed==null;j++){Scan(false);if(realClosed==null)await Task.Delay(320);}
                if(realClosed==null||realClosed.Id!=ticket.Session||realClosed.End!=HubEnd.NoLongerRunning||result.Totals==null)
                    throw new InvalidDataException("long-history-session-end-not-witnessed");
                ProveMeasuredLongPage(output,realClosed,result);
            }
            await Task.Delay(2500);Snapshot("idle-"+i);
        }
    }
}
