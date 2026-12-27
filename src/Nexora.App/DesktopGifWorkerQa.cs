using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Actual Windows decoder and owned WPF child only; never attaches Explorer,
    // sets wallpaper, changes DPI or reads the physical owner's desktop.
    internal async Task VerifyIndependentGifHostedAsync(string root,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(root),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Owned hosted GIF fixture required.");
        IntPtr parent=new WindowInteropHelper(this).Handle;
        var checks=new List<string>();
        var timing=new List<object>();
        var before=File.ReadAllBytes(store.FilePath);
        void Require(bool ok,string step){if(!guard()||!IsGifQaWindow(parent)||!ok)throw new InvalidOperationException("Independent GIF QA: "+step);checks.Add(step);}
        async Task Wait(Func<bool> done,string step,int milliseconds=10000)
        {
            var elapsed=Stopwatch.StartNew();while(!done()&&elapsed.ElapsedMilliseconds<milliseconds)await Task.Delay(10);
            Require(done(),step);
        }
        byte[] source=BuildOwnedGif(delta:false);
        string original=Path.Combine(root,"synthetic-animation.gif");File.WriteAllBytes(original,source);
        var library=new StudioLibrary(root);
        Require(library.AddGif(original,x=>GifFrameDecoder.Decode(x)),"existing_import_decoder_and_copy");
        string hash=Convert.ToHexString(SHA256.HashData(source));
        string path=library.FindImportedGif(hash);
        WallpaperNav.IsChecked=true;LoadGallery();UpdateLayout();
        var tile=MediaGrid.Items.OfType<GalleryCard>().Single(x=>x.Item.Key==Path.GetFileName(path));
        MediaGrid.SelectedItem=tile;UpdateLayout();UpdateWorkerWallpaperControls();
        var config=new DesktopWallpaperSelectionStore(root);
        Require(SelectedMedia?.Animation==path&&!WorkerWallpaperSave.IsEnabled&&!MaySetWorkerWallpaper&&config.Load() is null,
            "actual_imported_gallery_tile_unanchored_desktop_gate");
        WorkerWallpaperSave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Require(config.Load() is null,"no_product_write_without_desktop_gate");
        var selection=WorkerWallpaperChoice(tile.Item,@"\\.\DISPLAY2",DesktopWallpaperSelection.TokenFor("owned synthetic target"),
            new StudioChoice(Fit:1,Speed:1,Quality:WallpaperQuality.Ultra),30,true,60);
        Require(selection.SourceKind==DesktopWallpaperSource.Gif&&!selection.Accelerated&&selection.VideoHash==hash,
            "same_studio_selection_mapping_for_imported_gif");
        await Wait(()=>gifClip is {Frames.Length:3}&&GifSurface.Source is not null,"existing_actual_studio_preview_still_works");
        MediaGrid.SelectedItem=null;ClearGif();HomeNav.IsChecked=true;UpdateLayout();
        Require(gifClip is null&&GifSurface.Source is null&&!gifClock.IsEnabled,"studio_preview_cleared_before_worker_surface");
        config.Save(selection);
        Require(config.Load()==selection,"actual_saved_schema2_selection");
        using(var pins=DesktopVideoDirectoryPins.AcquireGif(root))
        {
            var verified=await config.OpenImportedGifAsync(selection,default);
            using(verified.File)
            {
                Require(verified.Source.Bytes.SequenceEqual(source)&&verified.Source.FrameMilliseconds.SequenceEqual(new[]{120,200,160}),"exact_import_identity_and_variable_delays");
                using var child=MakeGifQaChild(parent);
                IntPtr handle=child.Handle;
                var gif=new DesktopGifPlayback(verified.Source,selection);
                child.RootVisual=gif.Surface;
                int fresh=0;bool failed=false;var clock=Stopwatch.StartNew();
                gif.FreshFrame+=()=>
                {
                    Require(!gif.Held&&GifQaParent(handle)==parent&&gif.Frame is {IsFrozen:true}&&ShowGifQa(handle,true),"fresh_frame_own_child_visible");
                    fresh++;timing.Add(new{kind="fresh",ms=clock.ElapsedMilliseconds,commit=gif.CommittedFrames,decode=gif.DecodeStarts});
                };
                gif.Failed+=()=>failed=true;
                var holds=new DesktopRuntimeHoldsV20(value=>
                {
                    if(value)Require(ShowGifQa(handle,false),"own_child_hidden_first");
                    gif.SetHeld(value);
                });
                try
                {
                    Require(!GifQaVisible(handle)&&gif.Held&&!gif.TimerRunning&&gif.Frame is null,"no_default_frame_or_timer");
                    gif.SetHeld(false);
                    await Wait(()=>fresh==1||failed,"actual_native_first_frame");
                    Require(!failed&&GifQaVisible(handle)&&gif.RetainedPixelBytes==3L*16*16*4&&gif.TimerRunning&&gif.PeakActiveDecoders==1,"native_frozen_frame_budget_and_timer");
                    var colors=new HashSet<int>();var samples=Stopwatch.StartNew();long last=-1;
                    while(samples.ElapsedMilliseconds<2500 && (colors.Count<3||gif.Loops<1))
                    {
                        if(gif.Frame is {} frame && gif.CommittedFrames!=last)
                        {
                            last=gif.CommittedFrames;int color=ReadGifRgb(frame,8,8);
                            colors.Add(color);timing.Add(new{kind="frame",ms=clock.ElapsedMilliseconds,commit=last,rgb=color});
                        }
                        await Task.Delay(15);
                    }
                    Require(colors.SetEquals(new[]{0xff0000,0x00ff00,0x0000ff})&&gif.Loops>=1&&gif.CommittedFrames>=3,
                        "actual_rgb_frames_and_monotonic_loop");
                    SaveGifQaVisual(gif.Surface,Path.Combine(root,"gif-worker-playing.png"));
                    long commits=gif.CommittedFrames;int starts=gif.DecodeStarts;
                    holds.SetGaming(true);holds.SetLocked(true);holds.SetGaming(false);
                    await Wait(()=>gif.DecoderReleased,"held_decoder_and_frames_released");
                    Require(holds.IsHeld&&gif.Held&&!gif.TimerRunning&&gif.Frame is null&&gif.RetainedPixelBytes==0&&!GifQaVisible(handle),
                        "gaming_release_cannot_override_lock");
                    await Task.Delay(400);
                    Require(commits==gif.CommittedFrames&&starts==gif.DecodeStarts,"no_frame_or_poll_activity_during_hold");
                    holds.SetSuspended(true);holds.SetLocked(false);
                    Require(gif.Held&&!GifQaVisible(handle)&&gif.DecodeStarts==starts,"wake_reason_not_released");
                    holds.SetSuspended(false);
                    await Wait(()=>fresh==2||failed,"fresh_generation_after_final_hold");
                    Require(!failed&&gif.DecodeStarts==starts+1&&gif.CommittedFrames>commits&&GifQaVisible(handle)&&gif.TimerRunning,"same_owned_child_fresh_native_resume");
                    SaveGifQaVisual(gif.Surface,Path.Combine(root,"gif-worker-resumed.png"));
                    // A user-held source cannot be replaced during its session.
                    bool denied=false;try{File.Move(path,path+".wrong");}catch(IOException){denied=true;}
                    Require(denied,"actual_input_pin_denies_rename");
                }
                finally
                {
                    holds.Stop();_ = ShowGifQa(handle,false);gif.Dispose();
                    await gif.Completion.WaitAsync(TimeSpan.FromSeconds(10));
                    Require(gif.DecoderReleased&&!gif.TimerRunning&&gif.Frame is null&&gif.RetainedPixelBytes==0&&gif.ActiveDecoders==0,"actual_renderer_retired");
                    child.RootVisual=null;child.Dispose();
                    Require(!IsGifQaWindow(handle),"exact_child_destroyed");
                }
            }
        }
        // The worker has drained before releasing the exact file and directory
        // pins. Prove ordinary rename remains possible only now in our fixture.
        string renamed=path+".retired";File.Move(path,renamed);File.Move(renamed,path);
        Require(File.ReadAllBytes(original).SequenceEqual(source)&&File.ReadAllBytes(path).SequenceEqual(source),"retired_pin_and_original_preserved");

        // A separate genuine delta/transparent/disposal fixture tests actual
        // decoder pixels, not just frame count. Alpha composited over black.
        byte[] delta=BuildOwnedGif(delta:true);
        var composed=await Task.Run(()=>GifFrameDecoder.Decode(GifPreviewProbe.Parse(delta),nativeSize:true));
        Require(composed.Frames.Length==4&&composed.Frames.All(x=>x.IsFrozen&&x.PixelWidth==16&&x.PixelHeight==16),"actual_delta_frame_count");
        int[] deltaSamples=[
            ReadGifRgb(composed.Frames[0],1,1),
            ReadGifRgb(composed.Frames[1],0,0),ReadGifRgb(composed.Frames[1],1,1),ReadGifRgb(composed.Frames[1],12,12),
            ReadGifRgb(composed.Frames[2],1,1),ReadGifRgb(composed.Frames[2],12,1),ReadGifRgb(composed.Frames[2],12,12),
            ReadGifRgb(composed.Frames[3],12,1),ReadGifRgb(composed.Frames[3],1,12),ReadGifRgb(composed.Frames[3],1,1)];
        string sampled=string.Join(",",deltaSamples.Select(rgb=>rgb.ToString("X6",System.Globalization.CultureInfo.InvariantCulture)));
        Require(deltaSamples[..4].SequenceEqual(new[]{0xff0000,0xff0000,0x00ff00,0xff0000}),
            "actual_transparent_delta_preserves_prior_frame_"+sampled);
        Require(deltaSamples[4..7].SequenceEqual(new[]{0x000000,0x0000ff,0xff0000}),
            "actual_disposal_background_and_current_delta_"+sampled);
        Require(deltaSamples[7..].SequenceEqual(new[]{0xff0000,0x00ff00,0x000000}),
            "actual_disposal_restore_previous_"+sampled);

        // Larger real decoder workload, bounded <=24M canvas pixels, to cross
        // the in-flight async decoder boundary deterministically. All pixels
        // generated in this fixture; no real media/source path is used.
        byte[] large=BuildLargeOwnedGif();
        var parsed=GifPreviewProbe.Parse(large);
        string largePath=Path.Combine(root,"synthetic-large.gif");File.WriteAllBytes(largePath,large);
        Require(library.AddGif(largePath),"large_owned_import");
        var largeChoice=selection with {VideoHash=Convert.ToHexString(SHA256.HashData(large)),Speed=2};
        config.Save(largeChoice);
        using(var pins=DesktopVideoDirectoryPins.AcquireGif(root))
        {
            var verified=await config.OpenImportedGifAsync(largeChoice,default);
            using(verified.File)
            using(var child=MakeGifQaChild(parent))
            {
                var gif=new DesktopGifPlayback(verified.Source,largeChoice);child.RootVisual=gif.Surface;
                IntPtr handle=child.Handle;int fresh=0;bool failed=false;
                gif.FreshFrame+=()=>{Require(!gif.Held&&ShowGifQa(handle,true),"rapid_fresh_own_child");fresh++;};
                gif.Failed+=()=>failed=true;
                try
                {
                    gif.SetHeld(false);
                    // DecodeAfter queues to the same dispatcher before the
                    // native Task; this check happens before its continuation
                    // can publish. Native work actually starts, rather than a
                    // fake paused timer yielding a pass.
                    await Task.Yield();
                    Require(gif.ActiveDecoders==1&&fresh==0,$"actual_decoder_generation_in_flight_active={gif.ActiveDecoders}_fresh={fresh}_starts={gif.DecodeStarts}");
                    gif.SetHeld(true);
                    Require(!gif.DecoderReleased&&gif.Frame is null&&!gif.TimerRunning&&!GifQaVisible(handle),"hold_during_decoder_drains_not_false_release");
                    gif.SetHeld(false); // cannot run a second decoder concurrently
                    await Wait(()=>fresh==1||failed,"rapid_exact_fresh_generation",15000);
                    Require(!failed&&gif.PeakActiveDecoders==1&&gif.DecodeStarts==2&&gif.CommittedFrames>=1&&
                        gif.RetainedPixelBytes==(long)parsed.Width*parsed.Height*parsed.FrameMilliseconds.Length*4&&GifQaVisible(handle),
                        "no_stale_generation_visible_or_overlapping_decode");
                }
                finally
                {
                    _=ShowGifQa(handle,false);gif.Dispose();await gif.Completion.WaitAsync(TimeSpan.FromSeconds(10));
                    Require(gif.DecoderReleased&&gif.ActiveDecoders==0&&gif.Frame is null&&!gif.TimerRunning,"large_decoder_terminal_before_pin_release");
                    child.RootVisual=null;child.Dispose();Require(!IsGifQaWindow(handle),"large_owned_child_destroyed");
                }
            }
        }
        config.Save(null);
        Require(config.Load() is null&&File.ReadAllBytes(store.FilePath).SequenceEqual(before),"disable_and_unrelated_preferences_unchanged");
        using var report=new FileStream(Path.Combine(root,"gif-worker-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),syntheticOwnedChild=true,
            actualWindowsDecoder=true,actualWorkerRenderer=true,actualExplorerAttachment=false,activeOwnerDesktop=false,
            checkedScenarios=checks.Count,checks,timing,logicalRetainedBound=96_000_000,peakProcessMemory="NOT_MEASURED"});
    }

    private static HwndSource MakeGifQaChild(IntPtr parent)
    {
        return new HwndSource(new HwndSourceParameters("NEXORA owned GIF QA",192,144)
        {ParentWindow=parent,PositionX=32,PositionY=32,WindowStyle=0x48000000,ExtendedWindowStyle=0x08000020,
         RestoreFocusMode=System.Windows.Input.RestoreFocusMode.None,AcquireHwndFocusInMenuMode=false});
    }
    private static bool ShowGifQa(IntPtr handle,bool visible)=>IsGifQaWindow(handle)&&
        GifQaSetPosition(handle,IntPtr.Zero,0,0,0,0,visible?0x0057u:0x0097u)&&GifQaVisible(handle)==visible;

    private static int ReadGifRgb(BitmapSource frame,int x,int y)
    {
        var converted=new FormatConvertedBitmap(frame,PixelFormats.Pbgra32,null,0);
        byte[] pixel=new byte[4];converted.CopyPixels(new Int32Rect(x,y,1,1),pixel,4,0);
        // Premultiplied components are exact samples composited on black.
        return (pixel[2]<<16)|(pixel[1]<<8)|pixel[0];
    }
    private static RenderTargetBitmap RenderGifQaVisual(System.Windows.Controls.Grid surface)
    {
        surface.UpdateLayout();var dpi=VisualTreeHelper.GetDpi(surface);
        int w=(int)Math.Ceiling(surface.ActualWidth*dpi.DpiScaleX),h=(int)Math.Ceiling(surface.ActualHeight*dpi.DpiScaleY);
        if(w is <32 or >1024||h is <32 or >1024)throw new InvalidOperationException("Owned GIF surface has invalid geometry.");
        var bitmap=new RenderTargetBitmap(w,h,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);bitmap.Render(surface);
        return bitmap;
    }
    private static void SaveGifQaVisual(System.Windows.Controls.Grid surface,string path)=>SaveGifQaVisual(RenderGifQaVisual(surface),path);
    private static void SaveGifQaVisual(RenderTargetBitmap bitmap,string path)
    {
        int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
        byte[] pixels=new byte[w*h*4];bitmap.CopyPixels(pixels,w*4,0);
        if(!pixels.Where((_,i)=>i%4!=3).Any(v=>v>128))throw new InvalidOperationException("Owned GIF surface did not render visible pixels.");
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=new FileStream(path,FileMode.CreateNew);encoder.Save(output);
    }

    private static byte[] BuildOwnedGif(bool delta)
    {
        using var output=new MemoryStream();using var w=new BinaryWriter(output,Encoding.ASCII,true);
        w.Write("GIF89a"u8);w.Write((ushort)16);w.Write((ushort)16);w.Write((byte)0x81);w.Write((byte)0);w.Write((byte)0);
        w.Write(new byte[]{0,0,0,255,0,0,0,255,0,0,0,255}); // black/red/green/blue
        w.Write(new byte[]{0x21,0xff,11});w.Write("NETSCAPE2.0"u8);w.Write(new byte[]{3,1,0,0,0});
        void Frame(int x,int y,int width,int height,int color,int disposal,int delay,bool transparent=false)
        {
            w.Write(new byte[]{0x21,0xf9,4,(byte)((disposal<<2)|(transparent?1:0))});w.Write((ushort)delay);w.Write((byte)0);w.Write((byte)0);
            w.Write((byte)0x2c);w.Write((ushort)x);w.Write((ushort)y);w.Write((ushort)width);w.Write((ushort)height);w.Write((byte)0);w.Write((byte)2);
            var data=new List<byte>();int bits=0,buffer=0;
            void Code(int code){buffer|=code<<bits;bits+=3;while(bits>=8){data.Add((byte)buffer);buffer>>=8;bits-=8;}}
            for(int i=0;i<width*height;i++){Code(4);Code(transparent&&i==0?0:color);}
            Code(5);if(bits>0)data.Add((byte)buffer);
            for(int offset=0;offset<data.Count;offset+=255){int length=Math.Min(255,data.Count-offset);w.Write((byte)length);w.Write(data.GetRange(offset,length).ToArray());}
            w.Write((byte)0);
        }
        Frame(0,0,16,16,1,1,12);
        if(delta)
        {
            Frame(0,0,8,8,2,2,20,transparent:true);
            Frame(8,0,8,8,3,3,16);
            Frame(0,8,8,8,2,1,12);
        }
        else {Frame(0,0,16,16,2,1,20);Frame(0,0,16,16,3,1,16);}
        w.Write((byte)0x3b);w.Flush();return output.ToArray();
    }
    private static byte[] BuildLargeOwnedGif()
    {
        const int width=1280,height=720;
        var encoder=new GifBitmapEncoder();
        for(int i=0;i<8;i++)
        {
            byte[] data=new byte[width*height*3];
            for(int p=0;p<data.Length;p+=3){data[p]=(byte)(20+i*13);data[p+1]=(byte)(40+i*20);data[p+2]=(byte)(160-i*10);}
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width,height,96,96,PixelFormats.Bgr24,null,data,width*3)));
        }
        using var output=new MemoryStream();encoder.Save(output);return output.ToArray();
    }

    [DllImport("user32.dll",EntryPoint="GetParent")] private static extern IntPtr GifQaParent(IntPtr hwnd);
    [DllImport("user32.dll",EntryPoint="IsWindow")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsGifQaWindow(IntPtr hwnd);
    [DllImport("user32.dll",EntryPoint="IsWindowVisible")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GifQaVisible(IntPtr hwnd);
    [DllImport("user32.dll",EntryPoint="SetWindowPos")] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GifQaSetPosition(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
}
