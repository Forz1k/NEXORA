using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow
{
    // Same exact GHA-held, pinned synthetic WPF/native QA packages as the pair proof. Nothing
    // starts from the app. A separate script launches the one prebuilt disposable fixture; no
    // observer pref, desktop permission, system mode or user history is changed by the probe.
    private async Task VerifyLifecycleOverAuthenticatedPair(string directory,GamingWriteLink link,Func<byte,int,Task>? expect){
        if(IsHitTestVisible||ShowActivated||CanEditGames||!NamedRuntimePilot.HasIslandPortableAnchor||
           Environment.GetEnvironmentVariable("NEXORA_GAMING_LIFECYCLE_PAIRS")!="1"||Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||
           Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"||Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/feature/gaming-hub-v8-lifecycle")
            throw new InvalidDataException("Owned lifecycle fixture only");
        string home=Environment.GetEnvironmentVariable("RUNNER_TEMP")??"";if(!Path.IsPathFullyQualified(home))throw new IOException("Fixture root");
        string image=Path.Combine(home,"gaming-life-own-bin","NexoraLifecycleFixture.exe");var info=new FileInfo(image);
        if(!info.Exists||info.Length is <1024 or >1048576||(info.Attributes&FileAttributes.ReparsePoint)!=0||(info.Directory!.Attributes&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Wrong fixture image");
        var profile=new GameProfile("Own synthetic window",image){RecordSessions=true};
        var allow=new HashSet<string>(StringComparer.OrdinalIgnoreCase){image};var sessions=new GamingHubSessions();var cues=new GamingLifecycleCues();
        var disk=new GameLibraryStore(Path.Combine(directory,"lifecycle-data"));HubLive[] before=[];HubRecord[] saved=[];
        var stages=new List<string>();var packets=new List<object>();bool detected=false,finished=false,background=false,resumed=false;Guid original=Guid.Empty;long started=Environment.TickCount64,prior=0;
        var ready=Path.Combine(directory,"gaming-lifecycle.ready");using(File.Open(ready,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
        const int timeout=50000;
        while(Environment.TickCount64-started<timeout&&!finished){
            long tick=Stopwatch.GetTimestamp(),cycle=Environment.TickCount64;var (batch,fg)=await Task.Run(()=>GameProcessProbe.ReadBatch([profile],tick,hub:true));
            GameProcessProbe.ValidateFreshness(batch,fg,tick,hub:true);var update=sessions.Advance(batch,prior!=0&&Stopwatch.GetElapsedTime(prior,tick).TotalSeconds<9,
                DateTimeOffset.UtcNow,tick);prior=tick;
            bool current=update.Live.Length==1&&update.Live[0].Focus==GameFocusState.Foreground&&GameProcessProbe.IsSameForegroundGeneration(update.Live[0].Generation);
            if(detected&&update.Live.Length==1&&update.Live[0].Id==original&&batch[0].Presence==GamePresence.Running){
                if(!current&&!background){background=true;stages.Add("FOREGROUND_LOST_SESSION_RETAINED");}
                if(current&&background&&!resumed){resumed=true;stages.Add("SAME_SESSION_FOREGROUND_RESTORED");}
            }
            if(update.Ended.Length>0){if(update.Ended.Length!=1||update.Ended[0].End!=HubEnd.NoLongerRunning||!detected)throw new IOException("Unexpected actual exit");
                disk.SaveHubHistory(update.Ended);saved=disk.LoadHubHistory();stages.Add("VERIFIED_ABSENCE_SAVED");}
            var now=Environment.TickCount64;cues.Observe(before,update.Live,update.Ended,saved,[],now,true,current,GameBoostAction.Nothing,false,false,5000,allow);
            var projected=cues.Project(now,true,false,current,allow);before=update.Live;
            if(projected!=null){
                if(projected.Catalog!=GamingCatalog.Generic||projected.Receipt!=GamingModeReceipt.NotClaimed||projected.Measurements!=GamingMeasuredSpan.Missing)
                    throw new InvalidDataException("Invented receipt");
                if(projected.Phase==GamingCuePhase.Detected&&!detected){
                    detected=true;original=update.Live.Single().Id;stages.Add("VERIFIED_FOREGROUND_DETECTED");link.Publish(null,0,cue:projected,heartbeat:cues.Heartbeat);
                    if(expect!=null){await expect((byte)'L',2500);await expect((byte)'C',4500);stages.Add("OWN_HWND_DETECTED_THEN_HIDDEN");}
                }else if(projected.Phase==GamingCuePhase.Finished&&!finished){
                    if(!detected||saved.Single().ElapsedSeconds!=projected.SpanSeconds||saved[0].ForegroundSeconds!=projected.FocusSeconds)throw new InvalidDataException("Wrong completed scope");
                    finished=true;stages.Add("AUTHENTICATED_FINISHED_SNAPSHOT");link.Publish(null,0,cue:projected,heartbeat:cues.Heartbeat);
                    if(expect!=null){await expect((byte)'E',2500);stages.Add("OWN_HWND_FINISHED_VISIBLE");}
                    else await Task.Delay(200);
                }else throw new InvalidOperationException("Replayed transition");
                packets.Add(new{phase=projected.Phase.ToString(),span_seconds=projected.SpanSeconds,sampled_focus_seconds=projected.FocusSeconds,
                    display_ms=projected.DisplayMs,completed_windows=0,fps=(double?)null,applied_boost=false,elapsed_since_start_ms=now-started});
            }
            if(!finished){int delay=(int)Math.Max(0,4000-(Environment.TickCount64-cycle));if(delay>0)await Task.Delay(delay);}
        }
        if(!detected||!finished||!background||!resumed||saved.Length!=1||saved[0].Id!=original||saved[0].ElapsedSeconds<15||saved[0].ElapsedSeconds>38||saved[0].ForegroundSeconds>=saved[0].ElapsedSeconds)throw new IOException("Both natural lifecycle transitions required");
        link.Publish(null,0);if(expect!=null){await expect((byte)'C',2500);stages.Add("OWN_HWND_REVOKE_RESTORED");}
        File.WriteAllText(Path.Combine(directory,"gaming-life-observation.json"),JsonSerializer.Serialize(new{schema=1,stages,packets,
            separate_foreground_executable=true,natural_exit=true,temporary_background_same_session=true,ordinary_profile_gate_was_disabled=true,read_only_detection=true,real_game=false,
            instrumented_native_handler=expect!=null,source="4 s product observer + bounded local store + verified owned pair; hosted synthetic external window only"}));
    }
}
