#if NEXORA_PM_V2_QA
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;
namespace Nexora.App;
public partial class App
{
    private async Task RunPresentV2Hosted(){
        int code=2; string? dir=null;PresentV2Fixture? data=null;
        try{
            if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA" ||
                Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/feature/gaming-hub-v1-1-display-probe-qa" ||
                Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push")throw new InvalidDataException("scope");
            string root=Environment.GetEnvironmentVariable("RUNNER_TEMP")??"";
            if(!Path.IsPathFullyQualified(root))throw new InvalidDataException("fixture-root");
            var d=new DirectoryInfo(Path.Combine(Path.GetFullPath(root),"NX-Gaming-V2-QA"));
            if(!d.Exists || (d.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("fixture-directory");
            dir=d.FullName;
            string target=Path.Combine(dir,"NexoraSyntheticPresent.exe");
            int pid=int.Parse(File.ReadAllText(Path.Combine(dir,"renderer-pid.txt"),System.Text.Encoding.ASCII));
            using var render=Process.GetProcessById(pid);
            var gen=new GameProcessGeneration(pid,render.StartTime.ToUniversalTime().ToFileTimeUtc());
            if(!gen.IsVerified || GameProcessProbe.Observe(target,pid).Generation!=gen)throw new InvalidDataException("fixture-generation");
            string probe=Environment.GetEnvironmentVariable("NEXORA_DISPLAY_PROBE")??"";
            if(probe is not ("v1-display" or "v2-no-frame-type"))throw new InvalidDataException("display-probe-mode");
            data=new PresentV2Fixture(pid,probe);
            using var limit=new CancellationTokenSource(45_000);
            var r=await PresentMonGameCapture.V2HostedOnly(target,gen,data,limit.Token);
            if(r.Status!="v2-source-only" || r.Summary!=null || render.HasExited)throw new InvalidDataException("v2-run-unknown");
            // Only temporary source fixture. The upload step independently validates, redacts & normalizes;
            // it does not upload PIDs, addresses, paths, absolute QPC or the complete vendor CSV.
            File.WriteAllText(Path.Combine(dir,"source.json"),JsonSerializer.Serialize(new{header=data.ObservedHeader,mode=probe,
                frequency=Stopwatch.Frequency,rows=data.ProbeRows,focus=data.Focus.Select(x=>new{x.Tick,x.Foreground})}));
            File.WriteAllText(Path.Combine(dir,"state.txt"),"complete");code=0;
        }catch(Exception e){if(dir!=null)File.WriteAllText(Path.Combine(dir,"state.txt"),e is InvalidDataException?e.Message:e.GetType().Name);}
        finally{
            if(dir!=null && data!=null)File.WriteAllText(Path.Combine(dir,"quality-counts.json"),JsonSerializer.Serialize(new{
                complete_lines=data.CompleteLines,known_header=data.SawHeader,parsed_rows=data.ProbeRows.Count,
                focus_observations=data.Focus.Length,focused_observations=data.Focus.Count(x=>x.Foreground)}));
            if(dir!=null && data?.ObservedHeader is {} header)
                File.WriteAllText(Path.Combine(dir,"schema.txt"),header);
            Stop(code);
        }
    }
}
internal static partial class PresentMonGameCapture
{
    internal static async Task<PresentMonCaptureResult> V2HostedOnly(string exe,GameProcessGeneration gen,PresentV2Fixture v2,CancellationToken cancel){
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045) || !Single.Wait(0))throw new InvalidDataException("busy-or-unavailable");
        try{return await Task.Run(()=>CaptureAsync(exe,gen,null,cancel,v2:v2)).ConfigureAwait(false);}
        finally{Single.Release();}
    }
}
#endif
