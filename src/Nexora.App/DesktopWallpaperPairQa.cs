using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;
using Rectangle=System.Drawing.Rectangle;

namespace Nexora.App;

public partial class MainWindow
{
    // Actual Windows decoder and two sibling HWNDs under a dedicated owned
    // synthetic parent. No shell/physical monitor discovery or attachment.
    internal async Task VerifyIndependentWallpaperPairHostedAsync(string root,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"||safeMode||readOnly||desktopAllowed||
            desktopWidgetsReady||desktopWidgets!=null||!guard()||!string.Equals(root,store.DirectoryPath,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Owned hosted pair required.");
        IntPtr studio=new WindowInteropHelper(this).Handle;
        var checks=new List<string>();var evidence=new List<object>();var clock=Stopwatch.StartNew();
        var originalPrefs=File.ReadAllBytes(store.FilePath);
        void Require(bool good,string name)
        {if(!guard()||!IsGifQaWindow(studio)||!good)throw new InvalidOperationException("Independent pair QA: "+name);checks.Add(name);}
        async Task Wait(Func<bool> done,string name,int limit=10000)
        {var elapsed=Stopwatch.StartNew();while(!done()&&elapsed.ElapsedMilliseconds<limit)await Task.Delay(20);Require(done(),name);}
        bool Reject(Action operation){try{operation();return false;}catch(Exception ex)when(DesktopWorkerWallpaper.Expected(ex)){return true;}}
        var library=new StudioLibrary(root);var config=new DesktopWallpaperSelectionStore(root);
        void SavePairSnapshot(DesktopWallpaperPair pair)
        {config.Save(pair.Entries[0]);config.SavePair(pair,config.LoadConfiguration());}
        byte[] gifA=BuildOwnedGif(false),gifB=(byte[])gifA.Clone();
        gifB[16]=224;gifB[17]=192;
        var sourceHashes=new List<string>();
        foreach(var (name,bytes) in new[]{("pair-red",gifA),("pair-yellow",gifB)})
        {
            string original=Path.Combine(root,name+".gif");File.WriteAllBytes(original,bytes);
            Require(library.AddGif(original,x=>GifFrameDecoder.Decode(x)),"actual_import_"+name);
            sourceHashes.Add(Convert.ToHexString(SHA256.HashData(bytes)));
        }
        byte[] mp4=Convert.FromBase64String(PlaylistQaMp4);
        string videoHash=Convert.ToHexString(SHA256.HashData(mp4)),videoPath=Path.Combine(root,"synthetic-blue.mp4");
        Require(videoHash=="40FCB94E5EF7B601B91D8FAC17AFBA3A202338D1A0E572900FB54164EC809BE1","exact_synthetic_h264_bytes");
        File.WriteAllBytes(videoPath,mp4);new WallpaperProjects(root).ImportVideo(videoPath,default);
        WallpaperNav.IsChecked=true;LoadGallery();UpdateLayout();
        var itemA=catalogItems.Single(x=>x.Animation!=null&&x.Key==Path.GetFileName(library.FindImportedGif(sourceHashes[0])));
        var itemB=catalogItems.Single(x=>x.Animation!=null&&x.Key==Path.GetFileName(library.FindImportedGif(sourceHashes[1])));
        var itemVideo=catalogItems.Single(x=>x.Video!=null&&Path.GetFileName(Path.GetDirectoryName(x.Video.Path))==videoHash);
        MediaGrid.SelectedItem=MediaGrid.Items.OfType<GalleryCard>().Single(x=>x.Item.Key==itemA.Key);UpdateLayout();UpdateWorkerWallpaperControls();
        Require(!WorkerWallpaperAddSecond.IsEnabled&&!MaySetWorkerPair&&WorkerWallpaperAddSecond.Focusable&&WorkerWallpaperAddSecond.IsTabStop,
            "actual_product_pair_control_unanchored_denied");
        WorkerWallpaperAddSecond.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(config.LoadConfiguration().Pair is null&&config.Load() is null,"unanchored_event_cannot_write");
        string left=DesktopWallpaperSelection.TokenFor("synthetic left"),right=DesktopWallpaperSelection.TokenFor("synthetic right");
        var first=WorkerWallpaperChoice(itemA,@"\\.\DISPLAY1",left,new StudioChoice(),30,false,30);
        var secondGif=WorkerWallpaperChoice(itemB,@"\\.\DISPLAY2",right,new StudioChoice(),30,false,30);
        var secondVideo=WorkerWallpaperChoice(itemVideo,@"\\.\DISPLAY2",right,new StudioChoice(),30,false,30);
        var mixed=MakeWorkerPair(first,secondVideo);var dual=MakeWorkerPair(first,secondGif);
        Require(mixed.Valid&&dual.Valid&&mixed.Entries[0]==first&&mixed.Entries[1]==secondVideo&&
            Reject(()=>MakeWorkerPair(first,first))&&Reject(()=>MakeWorkerPair(first with{SourceKind=DesktopWallpaperSource.Mp4},secondVideo)),
            "actual_shared_studio_mapper_preserves_first_and_rejects_duplicate_two_mp4");
        SavePairSnapshot(mixed);var configured=config.LoadConfiguration();
        Require(mixed.Matches(configured,configured.Identity),"actual_schema4_fixed_pair");
        await using(var v19=new DesktopWorkerWallpaper(root,onlySyntheticSecondary:true))
            Require(!await v19.ApplyConfiguredAsync()&&!v19.HasConfiguration&&!v19.IsAttached&&v19.Status=="scope_rejected","actual_v19_fixture_rejects_schema4");
        // Exercise real coordinator opt-in, grouped hold and serial replacement
        // without any activation on the actual hosted desktop.
        await using(var manager=new DesktopWorkerWallpapers(root,false))
        {
            manager.SetPaused(true);
            Require(!await manager.ApplyConfiguredAsync()&&manager.HasConfiguration&&manager.PairedTargets==2&&!manager.AnyAttached,
                "actual_coordinator_pair_configuration_not_playback");
            SavePairSnapshot(dual);
            Require(!await manager.ApplyConfiguredAsync()&&manager.HasConfiguration&&manager.PairedTargets==2&&!manager.AnyAttached,
                "actual_coordinator_held_generation_replace");
            config.Save(null);
            Require(!await manager.ApplyConfiguredAsync()&&!manager.HasConfiguration&&manager.PairedTargets==0&&!manager.AnyAttached,
                "actual_coordinator_disable_retires_pair_before_single");
        }
        var oldPreview=videoPreview;MediaGrid.SelectedItem=null;ClearGif();ClearVideo();HomeNav.IsChecked=true;UpdateLayout();
        if(oldPreview!=null)await oldPreview.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Require(gifClip is null&&!gifClock.IsEnabled&&videoPreview is null,"studio_preview_retired_before_pair");

        // A separate owned parent ensures all direct observed child HWNDs
        // belong to this scenario, not arbitrary WPF/Explorer children.
        using var container=PairQaWindow(studio,32,32,432,180);
        IntPtr parent=container.Handle;
        container.RootVisual=new Grid{Background=Brushes.Black,Focusable=false,IsHitTestVisible=false};
        Require(ShowGifQa(parent,true)&&GifQaParent(parent)==studio,"actual_owned_synthetic_parent");
        int opens=0,retired=0;
        try
        {
            await RunPair(mixed,"mixed",0xff0000,0x313fe1,16,true);
            await RunPair(dual,"dual-gif",0xff0000,0xe0c000,0,false);
        }
        finally
        {
            _=ShowGifQa(parent,false);container.RootVisual=null;container.Dispose();
            Require(!IsGifQaWindow(parent),"exact_parent_destroyed");
        }
        Require(opens==4&&retired==4&&File.ReadAllBytes(store.FilePath).SequenceEqual(originalPrefs)&&
            File.ReadAllBytes(videoPath).SequenceEqual(mp4)&&File.ReadAllBytes(Path.Combine(root,"pair-red.gif")).SequenceEqual(gifA)&&
            File.ReadAllBytes(Path.Combine(root,"pair-yellow.gif")).SequenceEqual(gifB),"both_cohorts_retired_and_original_files_preserved");
        File.WriteAllText(Path.Combine(root,"pair-worker-result.json"),JsonSerializer.Serialize(new{commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),
            physical=false,actualExplorerAttachment=false,fullProtectedWorker=false,actualTwoOwnedChildren=true,actualSharedRegistry=true,actualWindowsDecoders=true,
            actualStudioMapper=true,actualHeldCoordinator=true,configOptInOnly=true,independentTargetHolds=true,opens,retired,
            logicalGifPerTarget=DesktopWallpaperPair.GifBytesPerTarget,logicalGifAggregate=2*DesktopWallpaperPair.GifBytesPerTarget,
            peakProcessMemory="NOT_MEASURED",checkedScenarios=checks.Count,checks,evidence}));

        async Task RunPair(DesktopWallpaperPair snapshot,string cohort,int color0,int color1,int tolerance1,bool mixedMode)
        {
            SavePairSnapshot(snapshot);var loaded=config.LoadConfiguration();
            var scope=new DesktopWallpaperPairScope(config,snapshot,loaded.Identity);
            var targets=scope.Targets;
            var children=new HwndSource?[2];var leases=new DesktopWorkerMedia.Lease?[2];var gifs=new DesktopGifPlayback?[2];var movies=new SilentVideo?[2];
            var visuals=new Grid?[2];var handles=new IntPtr[2];var bounds=new Rectangle[2];var fresh=new int[2];var failed=new bool[2];var held=new[]{true,true};
            var cover=new bool[2];var needMp4Fresh=new[]{true,true};bool global=false;
            bool Visible(int i)=>children[i] is {IsDisposed:false} child&&child.Handle==handles[i]&&GifQaParent(handles[i])==parent&&GifQaVisible(handles[i])&&!held[i];
            bool Own(int i)=>children[i] is {IsDisposed:false} child&&child.Handle==handles[i]&&GifQaParent(handles[i])==parent&&
                DesktopWallpaperLayer.RegisteredChildrenAllow(parent,bounds[i],handles[i],scope.Registered);
            BitmapSource? Frame(int i)=>gifs[i]?.Frame??movies[i]?.Source as BitmapSource;
            long Commits(int i)=>gifs[i]?.CommittedFrames??movies[i]?.Counters[3]??0;
            bool Released(int i)=>gifs[i]?.DecoderReleased??(movies[i]?.Source is null&&movies[i]?.Completion.IsCompletedSuccessfully==true);
            void Fresh(int i)
            {
                if(held[i]||!scope.Authority()||!snapshot.MatchesTarget(targets[i].Choice,targets[i].Choice.TargetToken)||!Own(i)||!ShowGifQa(handles[i],true))
                {failed[i]=true;return;}
                fresh[i]++;
            }
            void Hold(int i,bool value)
            {
                if(held[i]==value)return;
                held[i]=value;
                if(value&&!ShowGifQa(handles[i],false))throw new InvalidOperationException("Exact child hide failed.");
                if(gifs[i] is {} gif)gif.SetHeld(value);
                else if(movies[i] is {} video)
                {
                    if(value){needMp4Fresh[i]=true;video.ReleasePlayback();}
                    else video.Play();
                }
            }
            void HoldAll(){for(int i=0;i<2;i++)Hold(i,global||cover[i]);}
            var grouped=new DesktopRuntimeHoldsV20(value=>{global=value;HoldAll();});
            try
            {
                for(int i=0;i<2;i++)
                {
                    int slot=i;var choice=targets[i].Choice;
                    Require(choice==snapshot.Entries[i]&&snapshot.MatchesTarget(choice,choice.TargetToken)&&
                        !snapshot.MatchesTarget(choice,snapshot.Entries[1-i].TargetToken)&&scope.Authority(),cohort+"_target_exact_"+i);
                    leases[i]=await DesktopWorkerMedia.OpenAsync(root,config,choice,false,CancellationToken.None,pair:true);
                    children[i]=PairQaWindow(parent,8+i*216,8,192,144);handles[i]=children[i]!.Handle;
                    bounds[i]=PairQaRect(handles[i]);opens++;
                    if(i==1)Require(!DesktopWallpaperLayer.RegisteredChildrenAllow(parent,bounds[0],handles[0],scope.Registered),
                        cohort+"_actual_unregistered_sibling_rejected");
                    Require(targets[i].Register(handles[i])&&!targets[i].Register(handles[i])&&
                        !targets[1-i].Register(handles[i]),cohort+"_exact_unique_registry_"+i);
                    var lease=leases[i]!.Value;
                    if(lease.Gif is {} source)
                    {
                        var gif=gifs[i]=new DesktopGifPlayback(source,choice,DesktopWallpaperPair.GifBytesPerTarget);
                        visuals[i]=gif.Surface;gif.FreshFrame+=()=>Fresh(slot);gif.Failed+=()=>failed[slot]=true;
                    }
                    else
                    {
                        var movie=movies[i]=new SilentVideo{Accelerated=false,FrameLimit=choice.Fps,SpeedRatio=choice.Speed,
                            TrackDecoderLifecycle=true,Focusable=false,IsHitTestVisible=false,Stretch=Stretch.UniformToFill};
                        var visual=visuals[i]=new Grid{Background=Brushes.Black,Focusable=false,IsHitTestVisible=false,Children={movie}};
                        // SilentVideo.MediaOpened is once per object's lifetime,
                        // not each resumed generation. Observe actual newly
                        // committed frames after the prior decoder is drained.
                        movie.ObserveFrame=(_,_,commit,_)=>{
                            if(commit!=0&&!held[slot]&&needMp4Fresh[slot])
                            {needMp4Fresh[slot]=false;Fresh(slot);}
                        };
                        movie.MediaFailed+=(_,_)=>failed[slot]=true;
                        movie.MediaEnded+=(_,_)=>{if(!held[slot])movie.Play();};movie.Open(lease.PlaybackPath!);
                    }
                    children[i]!.RootVisual=visuals[i];
                }
                Require(scope.Registered.Count==2&&!bounds[0].IntersectsWith(bounds[1])&&Own(0)&&Own(1)&&
                    !DesktopWallpaperLayer.RegisteredChildrenAllow(parent,bounds[1],handles[0],scope.Registered),cohort+"_actual_distinct_sibling_rects");
                HoldAll();
                await Wait(()=>fresh.All(x=>x>=1)||failed.Any(x=>x),cohort+"_two_actual_fresh_generations");
                Require(!failed.Any(x=>x)&&Visible(0)&&Visible(1)&&Own(0)&&Own(1)&&
                    gifs.Where(x=>x!=null).Sum(x=>x!.RetainedPixelBytes)<=2*DesktopWallpaperPair.GifBytesPerTarget&&
                    gifs.All(x=>x==null||x.PeakActiveDecoders==1),cohort+"_both_visible_with_bounded_decoders");
                await Capture(0,color0,0);await Capture(1,color1,tolerance1);

                // Target 0 is independently covered; target 1 keeps playing.
                long sibling=Commits(1);int generation=fresh[0];
                cover[0]=true;HoldAll();
                await Wait(()=>Released(0),cohort+"_target0_releases_decoder");
                Require(!Visible(0)&&!GifQaVisible(handles[0])&&Visible(1)&&gifs[0] is {TimerRunning:false,Frame:null},
                    cohort+"_independent_cover_target0");
                await Wait(()=>Commits(1)>sibling,cohort+"_sibling_advances_while_target0_held");
                cover[0]=false;HoldAll();
                await Wait(()=>fresh[0]>generation||failed[0],cohort+"_target0_fresh_resume");
                Require(!failed[0]&&Visible(0)&&Visible(1),cohort+"_same_two_children_resume");
                if(mixedMode)
                {
                    sibling=Commits(0);generation=fresh[1];cover[1]=true;HoldAll();
                    await Wait(()=>Released(1),cohort+"_mp4_independent_release");
                    await Wait(()=>Commits(0)>sibling,cohort+"_gif_advances_while_mp4_held");
                    Require(Visible(0)&&!GifQaVisible(handles[1]),cohort+"_mp4_target_only_hidden");
                    cover[1]=false;HoldAll();await Wait(()=>fresh[1]>generation||failed[1],cohort+"_mp4_fresh_resume");
                    Require(!failed[1]&&Visible(0)&&Visible(1),cohort+"_mixed_two_targets_restored");
                }
                // Independent reasons: global Gaming/Lock cannot release a
                // still-covered target, and no held renderer advances.
                cover[0]=true;HoldAll();grouped.SetGaming(true);grouped.SetLocked(true);grouped.SetGaming(false);
                await Wait(()=>Released(0)&&Released(1),cohort+"_global_hold_drains_both");
                long before0=Commits(0),before1=Commits(1);
                await Task.Delay(300);Require(grouped.IsHeld&&!GifQaVisible(handles[0])&&!GifQaVisible(handles[1])&&
                    before0==Commits(0)&&before1==Commits(1),cohort+"_no_frames_during_multi_reason_hold");
                generation=fresh[1];grouped.SetLocked(false);
                await Wait(()=>fresh[1]>generation||failed[1],cohort+"_global_release_only_uncovered_target");
                Require(!failed[1]&&Visible(1)&&Released(0)&&!GifQaVisible(handles[0]),cohort+"_cover_survives_global_release");
                generation=fresh[0];cover[0]=false;HoldAll();
                await Wait(()=>fresh[0]>generation||failed[0],cohort+"_last_reason_fresh_frame");
                Require(Visible(0)&&Visible(1)&&!failed.Any(x=>x),cohort+"_both_restored");

                // One mutated config generation cannot authorize another
                // frame, even when the previous exact bytes are restored.
                cover[0]=cover[1]=true;HoldAll();await Wait(()=>Released(0)&&Released(1),cohort+"_held_before_replacement");
                SavePairSnapshot(snapshot with{SnapshotId=Guid.NewGuid().ToString("N")});
                Require(!scope.Authority(),cohort+"_changed_config_revokes_scope");
                SavePairSnapshot(snapshot);Require(!scope.Authority()&&!targets[0].Register(handles[0]),cohort+"_observed_aba_cannot_revive_scope");
            }
            finally
            {
                grouped.Stop();
                Exception? cleanup=null;
                for(int i=0;i<2;i++)
                {
                    held[i]=true;
                    try
                    {
                        if(handles[i]!=IntPtr.Zero&&!ShowGifQa(handles[i],false))throw new InvalidOperationException("Owned child hide unconfirmed.");
                    }
                    catch(Exception ex){cleanup??=ex;}
                    try{gifs[i]?.Dispose();movies[i]?.Close();}
                    catch(Exception ex){cleanup??=ex;}
                }
                bool drained=false;
                try
                {
                    await Task.WhenAll(Enumerable.Range(0,2).Select(i=>gifs[i]?.Completion??movies[i]?.Completion??Task.CompletedTask))
                        .WaitAsync(TimeSpan.FromSeconds(10));drained=true;
                }
                catch(Exception ex){cleanup??=ex;}
                for(int i=0;i<2;i++)
                {
                    try
                    {
                        if(children[i] is {} child){try{child.RootVisual=null;}finally{child.Dispose();}}
                        if(handles[i]!=IntPtr.Zero)
                        {
                            Require(!IsGifQaWindow(handles[i])&&targets[i].Retire(handles[i],!IsGifQaWindow(handles[i])),cohort+"_exact_child_retired_"+i);
                            retired++;
                        }
                    }
                    catch(Exception ex){cleanup??=ex;}
                    finally
                    {
                        if(drained&&leases[i] is {} lease)
                            try{try{lease.File.Dispose();}finally{lease.Pins.Dispose();}}
                            catch(Exception ex){cleanup??=ex;}
                    }
                }
                if(cleanup!=null)throw new InvalidOperationException("Paired fixture teardown unconfirmed.",cleanup);
            }
            Require(scope.Registered.Count==0,cohort+"_registry_empty");
            // Renaming the exact owned inputs only now proves pins retired.
            foreach(var choice in snapshot.Entries)
            {
                string path=choice.SourceKind==DesktopWallpaperSource.Gif?library.FindImportedGif(choice.VideoHash):config.ImportedVideoPath(choice);
                File.Move(path,path+".retired");File.Move(path+".retired",path);
            }
            Require(true,cohort+"_source_pins_released_after_retirement");

            async Task Capture(int i,int expected,int tolerance)
            {
                var limit=Stopwatch.StartNew();
                static bool Near(int a,int b,int tol)=>Math.Abs((a>>16&255)-(b>>16&255))<=tol&&
                    Math.Abs((a>>8&255)-(b>>8&255))<=tol&&Math.Abs((a&255)-(b&255))<=tol;
                while(limit.ElapsedMilliseconds<4000)
                {
                    if(!scope.Authority()||!Own(0)||!Own(1)||failed.Any(x=>x))throw new InvalidOperationException("Pair render ownership changed.");
                    if(Visible(0)&&Visible(1)&&Frame(i) is {} frame)
                    {
                        int decoded=ReadGifRgb(frame,frame.PixelWidth/2,frame.PixelHeight/2);
                        if(Near(decoded,expected,tolerance))
                        {
                            long commit=Commits(i);
                            var rendered=RenderGifQaVisual(visuals[i]!);
                            int color=ReadGifRgb(rendered,rendered.PixelWidth/2,rendered.PixelHeight/2);
                            if(color==decoded&&commit>0&&Commits(i)==commit&&ReferenceEquals(Frame(i),frame)&&Visible(0)&&Visible(1))
                            {
                                string file=cohort+"-"+i+".png";SaveGifQaVisual(rendered,Path.Combine(root,file));
                                evidence.Add(new{cohort,target=i,expectedRgb=expected,decodedRgb=decoded,renderedRgb=color,commit,
                                    siblingCommit=Commits(1-i),width=rendered.PixelWidth,height=rendered.PixelHeight,
                                    rect=new{bounds[i].X,bounds[i].Y,bounds[i].Width,bounds[i].Height},bothOwnedVisible=true,ms=clock.ElapsedMilliseconds,file});
                                Require(true,cohort+"_actual_distinct_render_"+i);return;
                            }
                        }
                    }
                    await Task.Delay(20);
                }
                throw new InvalidOperationException("Exact paired owned render unavailable.");
            }
        }
    }

    private static HwndSource PairQaWindow(IntPtr parent,int x,int y,int width,int height)=>new(
        new HwndSourceParameters("NEXORA owned pair QA",width,height)
        {ParentWindow=parent,PositionX=x,PositionY=y,WindowStyle=0x48000000,ExtendedWindowStyle=0x08000020,
         RestoreFocusMode=System.Windows.Input.RestoreFocusMode.None,AcquireHwndFocusInMenuMode=false});
    [StructLayout(LayoutKind.Sequential)] private struct PairRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll",EntryPoint="GetWindowRect")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool PairGetRect(IntPtr window,out PairRect rect);
    private static Rectangle PairQaRect(IntPtr window)=>PairGetRect(window,out var rect)?
        Rectangle.FromLTRB(rect.Left,rect.Top,rect.Right,rect.Bottom):throw new InvalidOperationException("Missing exact owned child rect.");
}
