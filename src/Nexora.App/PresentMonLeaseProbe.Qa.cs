#if NEXORA_PM_WATCH_QA
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;
namespace Nexora.App;
public partial class App
{
    private async Task RunBoundedPresentHosted()
    {
        int result=2;string? outDir=null;
        try{
            if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA")throw new InvalidDataException("scope");
            string root=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")??""),dir=Path.Combine(root,"NX-Gaming-Stream-QA");
            if(!Path.IsPathFullyQualified(root) || !Directory.Exists(dir) || (File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("fixture-dir");
            string target=Path.Combine(dir,"NexoraSyntheticPresent.exe");
            int pid=int.Parse(File.ReadAllText(Path.Combine(dir,"renderer-pid.txt"),System.Text.Encoding.ASCII));
            using var renderer=Process.GetProcessById(pid);
            var gen=new GameProcessGeneration(pid,renderer.StartTime.ToUniversalTime().ToFileTimeUtc());
            if(!gen.IsVerified || GameProcessProbe.Observe(target,pid).Generation!=gen)throw new InvalidDataException("renderer-identity");
            outDir=dir;long firstEnd=0,lastEnd=0;List<object> points=[];int windows=0;bool live=true,busy=false,foreignWindow=false;int cleared=0;
            // Deliberately stale generation for our own renderer: must not acquire even an ETW preflight.
            var bad=await PresentMonGameCapture.StreamHostedLease(target,new(pid,gen.CreationFileTime-1),v=>{
                if(v!=null)foreignWindow=true;},CancellationToken.None,(_,_)=>foreignWindow=true);
            bool staleRefused=bad.Status=="target-changed" && !foreignWindow;
            if(!staleRefused)throw new InvalidDataException("generation-reuse-not-refused");
            bool full=Environment.GetEnvironmentVariable("NX_GH_FULL_LEASE")=="1";
            if(full && (Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/feature/gaming-hub-full-lease-qa" ||
                Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"))throw new InvalidDataException("full-fixture-scope");
            List<object> frames=[],focus=[];long q0=Stopwatch.GetTimestamp(),latestFocus=0;
            void EvidenceFrame(PresentMonFrame f){if(frames.Count>=100000)throw new InvalidDataException("raw-frame-evidence-cap");
                frames.Add(new{q=f.Tick-q0,ms=f.IntervalMs,focus_at_read=latestFocus==0?(long?)null:latestFocus-q0});}
            void EvidenceFocus(PresentMonFocus f){if(focus.Count>=10000)throw new InvalidDataException("raw-focus-evidence-cap");
                latestFocus=f.Tick;focus.Add(new {q=f.Tick-q0,foreground=f.Window!=0});}
            using var token=new CancellationTokenSource(full?620_000:43_000);
            var r=await PresentMonGameCapture.StreamHostedLease(target,gen,v=>{
                if(v==null){cleared++;return;}if(v.Current is not {} p || p.EndQpc==lastEnd)return;
                if(firstEnd==0)firstEnd=p.EndQpc;
                live &= p.EndQpc>lastEnd && Stopwatch.GetElapsedTime(p.EndQpc).TotalSeconds is >=0 and <2.10;
                if(points.Count>=(full?620:60))throw new InvalidDataException("long-evidence-bound");
                points.Add(new {start=p.StartQpc-q0,end=p.EndQpc-q0,run=p.Run,end_from_first_s=(p.EndQpc-firstEnd)/(double)Stopwatch.Frequency,
                    span_s=(p.EndQpc-p.StartQpc)/(double)Stopwatch.Frequency,p.Frames,p.PresentFps,p.MeanMs,
                    callback_age_s=Stopwatch.GetElapsedTime(p.EndQpc).TotalSeconds});
                lastEnd=p.EndQpc;windows++;
            },token.Token,(trace,guard)=>{
                var shared=PresentMonGameCapture.RunAsync(target,gen,CancellationToken.None).GetAwaiter().GetResult();
                busy=shared.Status=="busy" && shared.Summary==null;
                if(!busy)throw new InvalidDataException("duplicate-capture-not-refused");
                // Local temporary nonce receipt for exact process/session lifetimes; intentionally not an artifact.
                string temp=Path.Combine(dir,"arm.tmp");
                using var watcher=Process.GetProcessById(guard);
                File.WriteAllText(temp,JsonSerializer.Serialize(new{trace,guard,guardBorn=watcher.StartTime.ToUniversalTime().ToFileTimeUtc()}));
                File.Move(temp,Path.Combine(dir,"arm.json"));
            },full?EvidenceFrame:null,full?EvidenceFocus:null);
            double wall=Stopwatch.GetElapsedTime(q0).TotalSeconds;
            double seconds=firstEnd==0?0:Stopwatch.GetElapsedTime(firstEnd,lastEnd).TotalSeconds;
            bool ok=staleRefused && busy && live && cleared==1 && (full ? r.Status=="measured-lease" &&
                r.Totals is {Frames:>=10000,CoveredSeconds:>=480,Low1PresentFps:>0,Low01PresentFps:>0}
                && wall is >=598 and <615 && windows>=400 && seconds>=570 :
                r.Status=="cancelled" && windows>=10 && seconds>=30);
            if(full){using var raw=File.Create(Path.Combine(dir,"long-source.json"));JsonSerializer.Serialize(raw,
                new{schema=1,frequency=Stopwatch.Frequency,scope="only original parser values for synthetic WARP target; no PIDs, addresses or window identifiers",frames,focus});}
            File.WriteAllText(Path.Combine(dir,"done.json"),JsonSerializer.Serialize(new{scope="owned D3D11 WARP only",r.Status,full,wall_s=wall,totals=r.Totals,windows,observed_windows=points,stale_generation_refused=staleRefused,concurrent_short_refused=busy,continuous_span_s=seconds,source_fresh=live,terminal_clear_count=cleared,clear_observed=cleared>0,passed=ok}));
            result=ok?0:3;
        }catch(Exception e){if(outDir!=null)File.WriteAllText(Path.Combine(outDir,"failure.txt"),e.GetType().Name);}
        finally{Stop(result);}
    }
}
#endif
