// Existing isolated push-only QA path. No new CLI, diagnostic build flag, UI consent, host pin override,
// exception to manifest authentication, administrator request, or user-selected target is granted by this fixture.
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
    internal async Task VerifyHostedThirtySecondProvider(string destination){
        if(IsHitTestVisible || ShowActivated || CanEditGames || Environment.GetEnvironmentVariable("NEXORA_GAMING_30S_PROOF")!="1" ||
           Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA" ||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
           Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push" ||
           Environment.GetEnvironmentVariable("GITHUB_REF") is not ("refs/heads/feature/gaming-hub-v6-guarded-capture" or "refs/heads/feature/gaming-hub-v7-frame-chart" or "refs/heads/feature/gaming-hub-v9-profile-insights"))
            throw new InvalidDataException("ordinary-short-scope");
        string root=Environment.GetEnvironmentVariable("RUNNER_TEMP")??"";
        var dir=new DirectoryInfo(Path.Combine(root,"NX-Gaming-Short-QA"));
        if(!Path.IsPathFullyQualified(root) || !dir.Exists || (dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("test-root");
        string target=Path.Combine(dir.FullName,"NexoraSyntheticPresent.exe"),pidFile=Path.Combine(dir.FullName,"renderer-pid.txt");
        void Write(string file,object value){
            using var stream=new FileStream(Path.Combine(destination,file),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(stream,value);
        }
        var pidInfo=new FileInfo(pidFile);
        if(!pidInfo.Exists || pidInfo.Length is <1 or >12 || (pidInfo.Attributes&FileAttributes.ReparsePoint)!=0 ||
           (File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0 || !int.TryParse(File.ReadAllText(pidFile),out int id) || id<=0)
            throw new InvalidDataException("fixture-id");
        using var renderer=Process.GetProcessById(id);
        var gen=new GameProcessGeneration(id,renderer.StartTime.ToUniversalTime().ToFileTimeUtc());
        if(!gen.IsVerified || GameProcessProbe.Observe(target,id).Generation!=gen)throw new InvalidDataException("wrong-synthetic-generation");
        var mode=Environment.GetEnvironmentVariable("NX_GH_SHORT_ARM");
        if(mode is not ("positive" or "cancel" or "crash" or "without-anchor"))throw new InvalidDataException("fixture-arm");
        int cleared=0;bool fresh=true;long last=0;var bins=new List<(StreamFramePoint p,double age)>();
        var stale=await PresentMonGameCapture.RunAsync(target,new(gen.Pid,gen.CreationFileTime-1),CancellationToken.None);
        if(stale.Status!="target-changed" || stale.Summary!=null)throw new InvalidDataException("stale-generation");
        using var stop=new CancellationTokenSource(mode=="cancel"?6500:50000);
        long origin=Stopwatch.GetTimestamp(),prev=origin,foreground=0;var started=DateTimeOffset.UtcNow;bool was=false;
        bool profileRun=Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/gaming-hub-v9-profile-insights";
        bool graphRun=mode=="positive" && (profileRun || Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/gaming-hub-v7-frame-chart");
        ulong graphSeq=0;
        // E7 hosted source-only numeric mirror. A concurrent Rust fixture reads this bounded packet during
        // the REAL capture on the same runner. Never rebases timestamps or enables external print.
        void Mirror(byte[] b){
            var temp=Path.Combine(dir.FullName,"chart.pending");File.WriteAllBytes(temp,b);
            File.Move(temp,Path.Combine(dir.FullName,"chart.packet"),true);
        }
        var task=PresentMonGameCapture.RunLiveAdvisoryWindowAsync(target,gen,v=>{
            if(v==null){cleared++;if(graphRun)Mirror(GamingIslandWire.Encode(++graphSeq,(ulong)Environment.TickCount64,null));return;}if(v.Current is not {} p || p.EndQpc==last)return;
            double age=Stopwatch.GetElapsedTime(p.EndQpc).TotalSeconds;
            if(bins.Count>=60)throw new InvalidDataException("observed-bin-bound");
            fresh &= age is >=0 and <2.10 && p.EndQpc>last && p.StartQpc<p.EndQpc && p.PresentFps>0;
            bins.Add((p,age));last=p.EndQpc;
            if(graphRun && GamingIslandWire.MakeChart(v,Stopwatch.Frequency) is {} graph && graph.Bins.Length>0){
                var lastBin=graph.Bins[^1];var now=(ulong)Environment.TickCount64;
                ulong end=now-(ulong)Math.Ceiling(age*1000);
                var packet=GamingIslandWire.EncodeChart(++graphSeq,now,(int)Stopwatch.GetElapsedTime(origin).TotalSeconds,
                    new(new(end,lastBin.Fps10,lastBin.Mean100),null),graph);
                Mirror(profileRun?GamingCompactProfile.Wrap(packet,GamingCompactProfile.Pack([1,2,3])):packet);
            }
        },stop.Token,null,default,graphRun?stop.Token:default);
        bool busy=true;
        if(mode!="without-anchor"){
            var parallel=await PresentMonGameCapture.RunAsync(target,gen,stop.Token);
            busy=parallel.Status=="busy" && parallel.Summary==null;
        }
        while(!task.IsCompleted){
            var (_,pid)=GameProcessProbe.Foreground();long t=Stopwatch.GetTimestamp();
            if(was && pid==id && Stopwatch.GetElapsedTime(prev,t).TotalMilliseconds<=500)foreground+=t-prev;
            was=pid==id;prev=t;await Task.WhenAny(task,Task.Delay(100));
        }
        var result=await task;var summary=result.Summary;
        bool passed=mode switch{
            "positive"=>result.Status=="measured-window" && summary is {Frames:>=100} && bins.Count>=3 && fresh,
            "cancel"=>result.Status=="cancelled" && summary==null,
            "without-anchor"=>result.Status=="verified-package-required" && summary==null && bins.Count==0,
            _=>false};
        passed &= busy && cleared==1;
        Write("receipt.json",new{passed,positive=result.Status,distinct_online_qpc_windows=bins.Count,terminal_revoke=cleared,
            stale_generation_refused=true,concurrent_refused=busy,summary,mode,fixture="ordinary verified path; synthetic external D3D11 only"});
        if(!passed)throw new InvalidDataException("short-check-failed");
        if(summary!=null && mode=="positive"){
            long q=summary.CaptureOriginQpc;
            Write("intervals.json",new{schema=3,frequency=summary.QpcFrequency,accepted=summary.Accepted,
                online=bins.Select(x=>new{start=x.p.StartQpc-q,end=x.p.EndQpc-q,count=x.p.Frames,fps=x.p.PresentFps,mean=x.p.MeanMs,age_s=x.age})});
            Guid entry=Guid.NewGuid();
            var reportStore=new GameLibraryStore(destination);
            reportStore.SaveFrameReports([new(entry,[HubFrameAnalysis.From(summary,DateTimeOffset.UtcNow)])]);
            Write("gaming-hub-history-v1.json",new{Schema=1,Entries=new[]{new HubRecord(entry,"Стенд DirectX 11 · WARP",started,(int)Stopwatch.GetElapsedTime(origin).TotalSeconds,(int)(foreground/(double)Stopwatch.Frequency),HubEnd.ObservationStopped)}});
        }
    }
}
