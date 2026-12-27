using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

namespace Nexora.App;

public partial class MainWindow
{
    // Synthetic owned HWND only, using the exact production rotation state,
    // media input lease, decoder and retirement helpers. No Explorer attach.
    internal async Task VerifyIndependentPlaylistHostedAsync(string root,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(root),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Owned hosted playlist scope required.");
        IntPtr parent=new WindowInteropHelper(this).Handle;
        var checks=new List<string>();var events=new List<object>();var timer=Stopwatch.StartNew();
        var originalPrefs=File.ReadAllBytes(store.FilePath);
        void Require(bool yes,string name){if(!guard()||!IsGifQaWindow(parent)||!yes)throw new InvalidOperationException("Independent playlist QA: "+name);checks.Add(name);}
        async Task Wait(Func<bool> done,string name,int limit=10000){var sw=Stopwatch.StartNew();while(!done()&&sw.ElapsedMilliseconds<limit)await Task.Delay(20);Require(done(),name);}
        var library=new StudioLibrary(root);var config=new DesktopWallpaperSelectionStore(root);
        var keys=new List<string>();
        // The last synthetic marker must be unique and satisfy the existing
        // screenshot brightness guard (>128 in a non-alpha channel). The old
        // RGB(128,128,0) frame could never satisfy it even when rendered exactly.
        const int lastMarker=0xe0c000;
        byte[] gifA=BuildOwnedGif(false),gifB=(byte[])gifA.Clone(),bad=(byte[])gifA.Clone();
        gifB[16]=224;gifB[17]=192;bad[16]=96;
        foreach(var (name,bytes) in new[]{("first",gifA),("invalidated",bad),("last",gifB)})
        {
            string original=Path.Combine(root,name+".gif");File.WriteAllBytes(original,bytes);
            Require(library.AddGif(original,x=>GifFrameDecoder.Decode(x)),"actual_import_"+name);
            keys.Add(Path.GetFileName(library.FindImportedGif(Convert.ToHexString(SHA256.HashData(bytes)))));
        }
        byte[] mp4=Convert.FromBase64String(PlaylistQaMp4);
        string mp4Hash=Convert.ToHexString(SHA256.HashData(mp4));
        Require(mp4Hash=="40FCB94E5EF7B601B91D8FAC17AFBA3A202338D1A0E572900FB54164EC809BE1","exact_synthetic_h264_bytes");
        string originalVideo=Path.Combine(root,"synthetic-blue.mp4");File.WriteAllBytes(originalVideo,mp4);
        using(var file=File.OpenRead(originalVideo))Require(Mp4PreviewProbe.Inspect(file) is {Width:64,Height:64,Seconds:16,PeakFps:10},"actual_strict_mp4_parser");
        new WallpaperProjects(root).ImportVideo(originalVideo,default);keys.Insert(2,mp4Hash);
        var list=new WallpaperPlaylist(Guid.NewGuid().ToString("N"),"Owned synthetic rotation",10,false,keys.ToArray());
        PlaylistStore.Save(new([list],new(StringComparer.Ordinal)));
        WallpaperNav.IsChecked=true;LoadGallery();OpenPlaylistPanel(PlaylistTab,new RoutedEventArgs());LoadPlaylistEditor(list.Id);UpdateLayout();RenderPlaylistControls();
        Require(PlaylistPanel.IsVisible&&SelectedPlaylist?.Id==list.Id&&PlaylistDraftIsSaved(list)&&PlaylistItems.Items.Count==4&&
            !WorkerPlaylistSave.IsEnabled&&!WorkerPlaylistDisable.IsEnabled&&config.LoadConfiguration().Playlist is null,"actual_product_playlist_panel_and_no_unanchored_write");
        WorkerPlaylistSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));WorkerPlaylistDisable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(config.LoadConfiguration().Playlist is null&&config.Load() is null,"direct_unanchored_clicks_denied");
        const string display=@"\\.\DISPLAY2";string target=DesktopWallpaperSelection.TokenFor("isolated owned surface only");
        var snapshot=WorkerPlaylistChoice(list,catalogItems,choices,display,target,30,false,30);
        Require(snapshot.Entries.Select(x=>x.SourceKind).SequenceEqual(new[]{DesktopWallpaperSource.Gif,DesktopWallpaperSource.Gif,DesktopWallpaperSource.Mp4,DesktopWallpaperSource.Gif})&&
            snapshot.Entries[2].VideoHash==mp4Hash&&snapshot.Entries.All(x=>x.Display==display&&x.TargetToken==target),"actual_shared_studio_mapper_mixed_exact_target");
        bool Reject(Action operation){try{operation();return false;}catch(Exception ex)when(ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException){return true;}}
        var hidden=new Dictionary<string,StudioChoice>(choices,StringComparer.Ordinal){[keys[0]]=new StudioChoice(Hidden:true)};
        Require(Reject(()=>_=WorkerPlaylistChoice(list,catalogItems,hidden,display,target,30,false,30))&&
            Reject(()=>_=WorkerPlaylistChoice(list with{Keys=[keys[0],"missing"]},catalogItems,choices,display,target,30,false,30)),"actual_mapper_missing_or_hidden_rejected_not_partial");
        config.SavePlaylist(snapshot);var configured=config.LoadConfiguration();
        Require(configured.Playlist is {} copy&&copy.Entries.SequenceEqual(snapshot.Entries),"actual_schema3_saved_copy");
        PlaylistStore.Save(new([list with{Keys=keys.AsEnumerable().Reverse().ToArray()}],new(StringComparer.Ordinal)));
        Require(config.LoadConfiguration().Identity==configured.Identity,"later_editor_change_does_not_reconfigure_snapshot");
        await using(var v19=new DesktopWorkerWallpaper(root,onlySyntheticSecondary:true))
            Require(!await v19.ApplyConfiguredAsync()&&!v19.HasConfiguration&&!v19.IsAttached&&v19.Status=="scope_rejected","actual_legacy_v19_scope_denies_playlist");
        var oldPreview=videoPreview;MediaGrid.SelectedItem=null;ClearGif();ClearVideo();HomeNav.IsChecked=true;UpdateLayout();
        if(oldPreview!=null)await oldPreview.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Require(gifClip is null&&!gifClock.IsEnabled&&videoPreview is null,"studio_preview_closed_before_owned_worker");

        var run=new DesktopWallpaperRotation(configured.Playlist!,configured.Identity);
        // One imported item changes after the explicit copy was saved. No
        // current raw source bytes or path are written into the receipt.
        string invalidated=library.FindImportedGif(snapshot.Entries[1].VideoHash);byte[] damaged=(byte[])bad.Clone();damaged[^1]^=1;File.WriteAllBytes(invalidated,damaged);
        DesktopWorkerMedia.Lease? lease=null;HwndSource? child=null;DesktopGifPlayback? gif=null;SilentVideo? movie=null;Grid? visual=null;
        CancellationTokenSource? activeCancellation=null;int fresh=0,opens=0,retired=0;bool failed=false,held=false;
        DesktopWallpaperSelection? actual=null;
        bool Visible()=>child is {IsDisposed:false} own&&GifQaParent(own.Handle)==parent&&GifQaVisible(own.Handle)&&!held&&
            (gif is {Frame:not null}||movie is {Source:not null}&&movie.Counters[3]>0);
        long initialAwake=DesktopWorkerWallpaper.PlaylistNow();
        bool Tick()=>run.Observe(DesktopWorkerWallpaper.PlaylistNow(),held,Visible(),actual);
        async Task Retire()
        {
            var owned=child;var input=lease;var animation=gif;var video=movie;var stop=activeCancellation;
            child=null;lease=null;gif=null;movie=null;visual=null;actual=null;activeCancellation=null;
            bool hidden=owned is null||ShowGifQa(owned.Handle,false);IntPtr id=owned?.Handle??IntPtr.Zero;
            stop?.Cancel();
            try{animation?.Dispose();video?.Close();}
            finally
            {
                try{if(owned is not null){owned.RootVisual=null;owned.Dispose();}}
                finally
                {
                    if(input is {} opened)
                    {
                        await DesktopSessionRetirement.Drain(Task.CompletedTask,animation?.Completion??video?.Completion??Task.CompletedTask,
                            stop?.Token??default,()=>{try{opened.File.Dispose();}finally{opened.Pins.Dispose();}}).WaitAsync(TimeSpan.FromSeconds(10));
                        retired++;events.Add(new{kind="retired",ms=timer.ElapsedMilliseconds,number=retired});
                    }
                    stop?.Dispose();
                }
            }
            Require(hidden&&(id==IntPtr.Zero||!IsGifQaWindow(id))&&(animation is null||animation.DecoderReleased&&!animation.TimerRunning)&&
                (video is null||video.Completion.IsCompleted),"exact_previous_decoder_hwnd_retired");
        }
        async Task<bool> Open(DesktopWallpaperSelection choice)
        {
            Require(run.RequireRetirement(lease is null&&child is null&&opens==retired)&&run.Target==choice,"single_decoder_before_open");
            activeCancellation=new CancellationTokenSource();
            try{lease=await DesktopWorkerMedia.OpenAsync(root,config,choice,true,activeCancellation.Token);}
            catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {activeCancellation.Dispose();activeCancellation=null;return false;}
            opens++;
            Require(run.Matches(config.LoadConfiguration())&&run.Target==choice,"same_snapshot_before_owned_frame");
            child=MakeGifQaChild(parent);actual=choice;fresh=0;failed=false;held=false;
            IntPtr id=child.Handle;visual=new Grid{Background=Brushes.Black,ClipToBounds=true,IsHitTestVisible=false};child.RootVisual=visual;
            void Presented()
            {
                if(!run.Matches(config.LoadConfiguration())||run.Target!=choice||held||child?.Handle!=id){failed=true;return;}
                Require(ShowGifQa(id,true)&&GifQaParent(id)==parent,"fresh_exact_owned_child");fresh++;
                events.Add(new{kind="fresh",media=choice.SourceKind.ToString(),ms=timer.ElapsedMilliseconds,number=opens});
            }
            if(lease.Value.Gif is {} source)
            {
                gif=new DesktopGifPlayback(source,choice);visual.Children.Add(gif.Surface);gif.FreshFrame+=Presented;gif.Failed+=()=>failed=true;gif.SetHeld(false);
            }
            else
            {
                movie=new SilentVideo{Accelerated=false,FrameLimit=choice.Fps,SpeedRatio=choice.Speed,Stretch=Stretch.Uniform,TrackDecoderLifecycle=true};
                visual.Children.Add(movie);movie.MediaOpened+=(_,_)=>Presented();movie.MediaFailed+=(_,_)=>failed=true;movie.MediaEnded+=(_,_)=>{if(!held)movie.Play();};
                movie.Open(lease.Value.PlaybackPath!);movie.Play();
            }
            await Wait(()=>fresh!=0||failed,"actual_native_first_frame_or_failure",15000);
            Require(!failed&&fresh==1&&Visible(),"actual_native_frame_"+choice.SourceKind+"_stage_"+(movie?.CurrentDecodeStage.ToString()??"gif"));
            return true;
        }
        static bool NearRgb(int actual,int expected,int tolerance)=>actual>=0&&
            Math.Abs((actual>>16&255)-(expected>>16&255))<=tolerance&&
            Math.Abs((actual>>8&255)-(expected>>8&255))<=tolerance&&Math.Abs((actual&255)-(expected&255))<=tolerance;
        async Task CaptureOwnedFrame(int entry,int expected,int tolerance,string name,string path)
        {
            // A committed decoder frame is not itself proof of a rendered
            // child. Wait for the distinct entry marker on BOTH the actual
            // decoded frame and the exact still-owned WPF surface. The very
            // same verified render is encoded, with the old strict brightness
            // check still enforced. No alternate visual/fixture.
            var owned=child??throw new InvalidOperationException("Owned child unavailable.");
            var surface=visual??throw new InvalidOperationException("Owned visual unavailable.");
            IntPtr id=owned.Handle;var elapsed=Stopwatch.StartNew();int decoded=-1,rendered=-1,samples=0;
            BitmapSource? Frame()=>gif?.Frame??movie?.Source as BitmapSource;
            long Commits()=>gif?.CommittedFrames??movie?.Counters[3]??0;
            while(elapsed.ElapsedMilliseconds<4000)
            {
                if(!guard()||child!=owned||owned.IsDisposed||owned.Handle!=id||GifQaParent(id)!=parent||
                    !ReferenceEquals(owned.RootVisual,surface)||run.Target!=snapshot.Entries[entry]||!run.Matches(config.LoadConfiguration()))
                    throw new InvalidOperationException("Owned playlist surface or snapshot changed.");
                if(failed)throw new InvalidOperationException("Native decoder failed before rendered proof.");
                if(Visible()&&Frame() is {} frame)
                {
                    decoded=ReadGifRgb(frame,frame.PixelWidth/2,frame.PixelHeight/2);
                    if(NearRgb(decoded,expected,tolerance))
                    {
                        long commit=Commits();
                        surface.UpdateLayout();var dpi=VisualTreeHelper.GetDpi(surface);
                        int w=(int)Math.Ceiling(surface.ActualWidth*dpi.DpiScaleX),h=(int)Math.Ceiling(surface.ActualHeight*dpi.DpiScaleY);
                        if(w is >=32 and <=1024&&h is >=32 and <=1024)
                        {
                            var capture=RenderGifQaVisual(surface);samples++;
                            rendered=ReadGifRgb(capture,capture.PixelWidth/2,capture.PixelHeight/2);
                            if(rendered==decoded&&commit>0&&Commits()==commit&&ReferenceEquals(Frame(),frame)&&Visible())
                            {
                                SaveGifQaVisual(capture,Path.Combine(root,path));
                                Require(Visible()&&GifQaParent(id)==parent,"actual_"+name+"_unique_rendered");
                                events.Add(new{kind=name,expectedRgb=expected,decodedRgb=decoded,renderedRgb=rendered,
                                    samples,ms=timer.ElapsedMilliseconds,commit});
                                return;
                            }
                        }
                    }
                }
                await Task.Delay(20);
            }
            throw new InvalidOperationException($"Owned {name} marker unavailable: expected={expected:X6},decoded={decoded:X6},rendered={rendered:X6},samples={samples}.");
        }
        async Task Due(string name,int max=13000)
        {
            var sw=Stopwatch.StartNew();bool due=false;
            while(!due&&sw.ElapsedMilliseconds<max){due=Tick();if(!due)await Task.Delay(50);}
            Require(due,name);events.Add(new{kind="due",ms=timer.ElapsedMilliseconds,elapsed=sw.ElapsedMilliseconds});
        }
        try
        {
            Require(run.SelectNext()&&run.Target==snapshot.Entries[0]&&await Open(run.Target!),"actual_order_first_gif");
            Require(!Tick(),"fresh_frame_arms_interval");
            long firstAt=timer.ElapsedMilliseconds;
            await CaptureOwnedFrame(0,0xff0000,0,"first_gif_palette_render","playlist-first.png");
            while(timer.ElapsedMilliseconds-firstAt<2300){if(Tick())throw new InvalidOperationException("Playlist advanced before interval.");await Task.Delay(200);}
            Require(!Tick(),"not_due_early");
            long commits=gif!.CommittedFrames;int starts=gif.DecodeStarts;
            var holds=new DesktopRuntimeHoldsV20(value=>
            {
                held=value;run.ObserveHold(DesktopWorkerWallpaper.PlaylistNow(),value);
                if(value)Require(ShowGifQa(child!.Handle,false),"held_own_child_hidden_first");
                gif.SetHeld(value);
            });
            holds.SetGaming(true);holds.SetLocked(true);holds.SetGaming(false);
            await Wait(()=>gif.DecoderReleased,"actual_first_decoder_drained_during_hold");
            Require(holds.IsHeld&&!Visible()&&!gif.TimerRunning&&gif.Frame is null,"overlap_lock_keeps_hidden");
            var holdWatch=Stopwatch.StartNew();await Task.Delay(11000);
            Require(!Tick()&&holdWatch.ElapsedMilliseconds>=10000&&gif.CommittedFrames==commits&&gif.DecodeStarts==starts,"actual_11s_hold_no_rotation_no_frame_activity");
            holds.SetSuspended(true);holds.SetLocked(false);
            Require(held&&!Visible()&&gif.DecodeStarts==starts,"sleep_retains_hold");
            holds.SetSuspended(false);await Wait(()=>fresh==2||failed,"actual_fresh_resume_same_entry");
            Require(!failed&&Visible()&&gif.PeakActiveDecoders==1&&gif.DecodeStarts==starts+1&&!Tick(),"actual_resume_one_generation_and_remaining_clock");
            holds.Stop();var remaining=Stopwatch.StartNew();await Due("actual_due_after_remaining_visible_interval");
            Require(remaining.ElapsedMilliseconds>=6500&&remaining.ElapsedMilliseconds<=10500,"held_time_excluded_from_actual_due");
            Require(run.SelectNext()&&run.Target==snapshot.Entries[1],"next_exact_saved_order");await Retire();
            Require(!await Open(run.Target!),"tampered_import_rejected_before_decoder");run.Reject(snapshot.Entries[1]);
            Require(run.Rejected==1&&run.SelectNext()&&run.Target==snapshot.Entries[2],"reject_once_then_next_mp4");
            Require(await Open(run.Target!),"actual_mixed_mp4_decoder_start");
            Require(movie is {UsingGpu:false,NaturalVideoWidth:64,NaturalVideoHeight:64}&&movie.Counters[3]>0,"actual_media_foundation_rgb_frame");
            Require(!Tick(),"mp4_interval_armed_on_actual_frame");
            // Independently decoded FFmpeg fixture RGB is (49,63,225).
            // Permit bounded YUV-to-RGB matrix rounding on Media Foundation,
            // but require exact equality of its decoded and rendered pixels.
            await CaptureOwnedFrame(2,0x313fe1,16,"mp4_rgb_render","playlist-video.png");
            await Due("actual_mp4_visible_interval_due");
            Require(run.SelectNext()&&run.Target==snapshot.Entries[3],"next_exact_gif_after_mp4");await Retire();
            Require(await Open(run.Target!),"actual_last_gif_after_mp4_retired");await CaptureOwnedFrame(3,lastMarker,0,"last_gif_palette_render","playlist-last.png");
            Require(opens==retired+1&&gif!.PeakActiveDecoders==1&&run.Rejected==1,"one_live_decoder_mixed_rotation");
            // Exact pending source opened while the owner disables/replaces
            // configuration. The same snapshot fence used by the worker must
            // discard it without any new surface or decoder.
            await Retire();Require(run.SelectNext()&&run.Target==snapshot.Entries[0],"ordered_wrap_never_retries_rejected");
            using(var cancel=new CancellationTokenSource())
            {
                var pending=await DesktopWorkerMedia.OpenAsync(root,config,run.Target!,true,cancel.Token);
                try{config.Save(null);Require(!run.Matches(config.LoadConfiguration())&&child is null&&gif is null&&movie is null,"disable_after_real_open_invalidates_pending_before_show");}
                finally{cancel.Cancel();pending.File.Dispose();pending.Pins.Dispose();}
            }
            // Explicit cancellation of a source activation cannot start a second decoder.
            using(var cancelled=new CancellationTokenSource())
            {
                cancelled.Cancel();bool denied=false;try{var input=await DesktopWorkerMedia.OpenAsync(root,config,snapshot.Entries[0],true,cancelled.Token);input.File.Dispose();input.Pins.Dispose();}catch(OperationCanceledException){denied=true;}
                Require(denied&&opens==retired,"cancelled_source_never_opens_renderer");
            }
        }
        finally{if(lease!=null||child!=null)await Retire();}
        string finalGif=library.FindImportedGif(snapshot.Entries[0].VideoHash),finalVideo=config.ImportedVideoPath(snapshot.Entries[2]);
        foreach(string path in new[]{finalGif,finalVideo}){File.Move(path,path+".retired");File.Move(path+".retired",path);}
        Require(DesktopWorkerWallpaper.PlaylistNow()>initialAwake,"actual_awake_only_native_clock_advances");
        Require(opens==retired&&config.Load() is null&&File.ReadAllBytes(store.FilePath).SequenceEqual(originalPrefs)&&File.ReadAllBytes(originalVideo).SequenceEqual(mp4),"all_exact_inputs_unpinned_settings_and_original_preserved");
        File.WriteAllText(Path.Combine(root,"playlist-worker-result.json"),JsonSerializer.Serialize(new{commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),
            actualWindowsDecoders=true,actualSharedRotation=true,actualOwnedChild=true,actualStudioMapper=true,actualExplorerAttachment=false,physical=false,
            fullProtectedWorker=false,studioClosedPhysical=false,checkedScenarios=checks.Count,checks,events,opens,retired,elapsed=timer.ElapsedMilliseconds}));
    }

    // FFmpeg generated, silent synthetic solid blue 64x64/10fps/16s AVC
    // Baseline fixture. No external recording, user material or audio stream.
    private const string PlaylistQaMp4="""
AAAAIGZ0eXBpc29tAAACAGlzb21pc28yYXZjMW1wNDEAAAXdbW9vdgAAAGxtdmhkAAAAAAAAAAAAAAAAAAAD6AAAPoAAAQAAAQAA
AAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAA
BQh0cmFrAAAAXHRraGQAAAADAAAAAAAAAAAAAAABAAAAAAAAPoAAAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAA
AAAAAAAAAAAAAABAAAAAAEAAAABAAAAAAAAkZWR0cwAAABxlbHN0AAAAAAAAAAEAAD6AAAAAAAABAAAAAASAbWRpYQAAACBtZGhk
AAAAAAAAAAAAAAAAAAAoAAACgABVxAAAAAAALWhkbHIAAAAAAAAAAHZpZGUAAAAAAAAAAAAAAABWaWRlb0hhbmRsZXIAAAAEK21p
bmYAAAAUdm1oZAAAAAEAAAAAAAAAAAAAACRkaW5mAAAAHGRyZWYAAAAAAAAAAQAAAAx1cmwgAAAAAQAAA+tzdGJsAAAAt3N0c2QA
AAAAAAAAAQAAAKdhdmMxAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAEAAQABIAAAASAAAAAAAAAABFUxhdmM2MS4xOS4xMDEgbGli
eDI2NAAAAAAAAAAAAAAAGP//AAAALWF2Y0MBQsAK/+EAFmdCwAraEJsBEAAAAwAQAAADAUjxImoBAARozg/IAAAAEHBhc3AAAAAB
AAAAAQAAABRidHJ0AAAAAAAABRoAAAAAAAAAGHN0dHMAAAAAAAAAAQAAAKAAAAQAAAAAUHN0c3MAAAAAAAAAEAAAAAEAAAALAAAA
FQAAAB8AAAApAAAAMwAAAD0AAABHAAAAUQAAAFsAAABlAAAAbwAAAHkAAACDAAAAjQAAAJcAAAAcc3RzYwAAAAAAAAABAAAAAQAA
AKAAAAABAAAClHN0c3oAAAAAAAAAAAAAAKAAAAJ5AAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAAJAAAAAoA
AAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAACQAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAk
AAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAAJAAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAA
CgAAACQAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAkAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAA
AAoAAAAKAAAAJAAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAACQAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoA
AAAKAAAACgAAAAoAAAAkAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAAJAAAAAoAAAAKAAAACgAAAAoAAAAK
AAAACgAAAAoAAAAKAAAACgAAACQAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAkAAAACgAAAAoAAAAKAAAA
CgAAAAoAAAAKAAAACgAAAAoAAAAKAAAAJAAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAACQAAAAKAAAACgAA
AAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAkAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAACgAAAAoAAAAKAAAAFHN0Y28A
AAAAAAAAAQAABg0AAABhdWR0YQAAAFltZXRhAAAAAAAAACFoZGxyAAAAAAAAAABtZGlyYXBwbAAAAAAAAAAAAAAAACxpbHN0AAAA
JKl0b28AAAAcZGF0YQAAAAEAAAAATGF2ZjYxLjcuMTAzAAAACGZyZWUAAAo9bWRhdAAAAlIGBf//TtxF6b3m2Ui3lizYINkj7u94
MjY0IC0gY29yZSAxNjQgcjMxMDggMzFlMTlmOSAtIEguMjY0L01QRUctNCBBVkMgY29kZWMgLSBDb3B5bGVmdCAyMDAzLTIwMjMg
LSBodHRwOi8vd3d3LnZpZGVvbGFuLm9yZy94MjY0Lmh0bWwgLSBvcHRpb25zOiBjYWJhYz0wIHJlZj0xIGRlYmxvY2s9MDowOjAg
YW5hbHlzZT0wOjAgbWU9ZGlhIHN1Ym1lPTAgcHN5PTEgcHN5X3JkPTEuMDA6MC4wMCBtaXhlZF9yZWY9MCBtZV9yYW5nZT0xNiBj
aHJvbWFfbWU9MSB0cmVsbGlzPTAgOHg4ZGN0PTAgY3FtPTAgZGVhZHpvbmU9MjEsMTEgZmFzdF9wc2tpcD0xIGNocm9tYV9xcF9v
ZmZzZXQ9MCB0aHJlYWRzPTEgbG9va2FoZWFkX3RocmVhZHM9MSBzbGljZWRfdGhyZWFkcz0wIG5yPTAgZGVjaW1hdGU9MSBpbnRl
cmxhY2VkPTAgYmx1cmF5X2NvbXBhdD0wIGNvbnN0cmFpbmVkX2ludHJhPTAgYmZyYW1lcz0wIHdlaWdodHA9MCBrZXlpbnQ9MTAg
a2V5aW50X21pbj0xIHNjZW5lY3V0PTAgaW50cmFfcmVmcmVzaD0wIHJjPWNyZiBtYnRyZWU9MCBjcmY9MjMuMCBxY29tcD0wLjYw
IHFwbWluPTAgcXBtYXg9NjkgcXBzdGVwPTQgaXBfcmF0aW89MS40MCBhcT0wAIAAAAAfZYiEOhGKAAIXscAAQko4AAgFycnJ1111
111111114AAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuAS
oIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIIBShGKAALJscAAVDI4AAiQycnJ1111111111114AAAAAZBmiARoIwAAAAGQZpA
EqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAA
ACBliIQFKEYoAAsmxwABUMjgACJDJycnXXXXXXXXXXXXgAAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwA
AAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIIBWhGKAALZccAAVco4AAicycnJ
1111111111114AAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZB
muASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIQFaEYoAAtlxwABVyjgACJzJycnXXXXXXXXXXXXgAAAAAZBmiARoIwAAAAG
QZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKg
jAAAACBliIIBWhGKAALZccAAVco4AAicycnJ1111111111114AAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoAS
oIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIQFaEYoAAtlxwABVyjgACJz
JycnXXXXXXXXXXXXgAAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAA
AAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIIBWhGKAALZccAAVco4AAicycnJ1111111111114AAAAAZBmiARoIwA
AAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGb
IBKgjAAAACBliIQFaEYoAAtlxwABVyjgACJzJycnXXXXXXXXXXXXgAAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZB
moASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIIBWhGKAALZccAAVco4
AAicycnJ1111111111114AAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKg
jAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIQFaEYoAAtlxwABVyjgACJzJycnXXXXXXXXXXXXgAAAAAZBmiAR
oIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAA
BkGbIBKgjAAAACBliIIBWhGKAALZccAAVco4AAicycnJ1111111111114AAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAA
AAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIQFaEYoAAtlxwAB
VyjgACJzJycnXXXXXXXXXXXXgAAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGa
wBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIIBWhGKAALZccAAVco4AAicycnJ1111111111114AAAAAZB
miARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCM
AAAABkGbIBKgjAAAACBliIQFaEYoAAtlxwABVyjgACJzJycnXXXXXXXXXXXXgAAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKg
jAAAAAZBmoASoIwAAAAGQZqgEqCMAAAABkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjAAAACBliIIBWhGKAALZ
ccAAVco4AAicycnJ1111111111114AAAAAZBmiARoIwAAAAGQZpAEqCMAAAABkGaYBKgjAAAAAZBmoASoIwAAAAGQZqgEqCMAAAA
BkGawBKgjAAAAAZBmuASoIwAAAAGQZsAEqCMAAAABkGbIBKgjA==
""";
}
