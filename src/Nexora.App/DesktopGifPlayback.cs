using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

// One bounded independent GIF surface on the worker STA. No global setting,
// background frame polling, new codec or overlapping decoder generations.
internal sealed class DesktopGifPlayback : IDisposable
{
    private readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer timer;
    private readonly Stopwatch motion=new();
    private readonly Image image;
    private readonly int fps;
    private readonly double speed;
    private readonly long frameBudget;
    private GifPreviewSource? source;
    private GifClip? clip;
    private CancellationTokenSource? decoding;
    private Task tail=Task.CompletedTask;
    private int generation, displayed=-1;
    private bool held=true, disposed;
    internal Grid Surface { get; }
    internal BitmapSource? Frame => image.Source as BitmapSource;
    internal Task Completion => tail;
    internal bool Held => held;
    internal bool TimerRunning => timer.IsEnabled;
    internal bool DecoderReleased => held && clip is null && Frame is null && ActiveDecoders==0 && tail.IsCompletedSuccessfully;
    internal long CommittedFrames { get; private set; }
    internal long Loops { get; private set; }
    internal int DecodeStarts { get; private set; }
    internal int ActiveDecoders { get; private set; }
    internal int PeakActiveDecoders { get; private set; }
    // Logical owned frozen pixel bytes, not total process RAM / WPF cache proof.
    internal long RetainedPixelBytes => clip?.Frames.Sum(f=>(long)f.PixelWidth*f.PixelHeight*4) ?? 0;
    internal event Action? FreshFrame;
    internal event Action? Failed;

    internal DesktopGifPlayback(GifPreviewSource verified,DesktopWallpaperSelection choice,long frameBudget=96_000_000)
    {
        if(frameBudget is <1 or >96_000_000 ||
            (long)verified.Width*verified.Height*verified.FrameMilliseconds.Length*4>frameBudget ||
            !choice.Valid || choice.SourceKind!=DesktopWallpaperSource.Gif ||
            !WallpaperPlaybackLimits.For(choice.Quality,choice.CustomSize,choice.CustomRate).AllowsGeometry(verified.Width,verified.Height))
            throw new InvalidDataException("Invalid GIF playback settings.");
        source=verified;this.frameBudget=frameBudget;
        fps=Math.Min(choice.Fps,WallpaperPlaybackLimits.For(choice.Quality,choice.CustomSize,choice.CustomRate).GifFps);
        speed=choice.Speed;
        image=new Image
        {
            Focusable=false,IsHitTestVisible=false,
            Stretch=choice.Fit switch{1=>Stretch.Uniform,2=>Stretch.Fill,_=>Stretch.UniformToFill}
        };
        Surface=new Grid { Background=Brushes.Black,Focusable=false,IsHitTestVisible=false,Children={image} };
        timer=new DispatcherTimer(DispatcherPriority.Background,dispatcher);
        timer.Tick+=OnTick;
    }

    private bool Current(int epoch)=>!disposed&&!held&&generation==epoch;
    internal void SetHeld(bool value)
    {
        dispatcher.VerifyAccess();
        if(disposed||value==held)return;
        held=value;int epoch=++generation;
        if(value)
        {
            StopFrames();decoding?.Cancel();
            return;
        }
        // An older native decoder may be returning from a non-interruptible
        // codec call. Serialize all work; no second concurrent decoding.
        Task previous=tail;
        tail=DecodeAfter(previous,epoch);
    }

    private async Task DecodeAfter(Task previous,int epoch)
    {
        try
        {
            // Always queue onto the owning dispatcher so tail already
            // represents this generation before any callback can stop it.
            await Task.Yield();
            await previous;
            if(!Current(epoch)||source is not {} bytes)return;
            using var cancel=new CancellationTokenSource();
            decoding=cancel;
            try
            {
                DecodeStarts++;ActiveDecoders++;PeakActiveDecoders=Math.Max(PeakActiveDecoders,ActiveDecoders);
                GifClip decoded;
                try{decoded=await Task.Run(()=>GifFrameDecoder.Decode(bytes,cancel.Token,nativeSize:true),cancel.Token);}
                finally{ActiveDecoders--;}
                if(!Current(epoch)||cancel.IsCancellationRequested)return;
                // Exact decoder frame count/canvas/budget checked before
                // accepting a new generation (all frames are frozen).
                if(decoded.Frames.Length!=bytes.FrameMilliseconds.Length ||
                    decoded.Frames.Any(f=>!f.IsFrozen||f.PixelWidth!=bytes.Width||f.PixelHeight!=bytes.Height) ||
                    decoded.Frames.Sum(f=>(long)f.PixelWidth*f.PixelHeight*4)>frameBudget)
                    throw new InvalidDataException("GIF retained pixel budget exceeded.");
                clip=decoded;displayed=-1;
                motion.Start();
                CommitFrame();
                FreshFrame?.Invoke(); // owner independently verifies/shows its HWND
                if(Current(epoch)&&clip is {Frames.Length:>1})timer.Start();
            }
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){ }
            finally{if(ReferenceEquals(decoding,cancel))decoding=null;}
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or
            ExternalException or NotSupportedException or OverflowException or OutOfMemoryException)
        {
            if(Current(epoch))
            {
                held=true;generation++;StopFrames();
                Failed?.Invoke();
            }
        }
    }

    private void OnTick(object? sender,EventArgs e)
    {
        if(disposed||held||clip is null){timer.Stop();return;}
        try{CommitFrame();}
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or OverflowException or ExternalException)
        {held=true;generation++;StopFrames();Failed?.Invoke();}
    }

    private void CommitFrame()
    {
        if(clip is not {} frames)return;
        var sample=frames.Timeline.SamplePlayback(motion.ElapsedMilliseconds,fps,speed);
        Loops=sample.Loops;
        if(displayed!=sample.Frame)
        {
            displayed=sample.Frame;image.Source=frames.Frames[displayed];CommittedFrames++;
        }
        // The dynamic cadence observes elapsed monotonic time, not timer ticks.
        // No frame timer for single-frame GIFs or any held surface.
        timer.Interval=TimeSpan.FromMilliseconds(sample.WaitMilliseconds);
    }

    private void StopFrames()
    {
        timer.Stop();motion.Stop();image.Source=null;clip=null;displayed=-1;
    }

    public void Dispose()
    {
        dispatcher.VerifyAccess();
        if(disposed)return;
        disposed=true;held=true;generation++;
        decoding?.Cancel();StopFrames();source=null;
        timer.Tick-=OnTick;
        FreshFrame=null;Failed=null;
        // The worker must await Completion before releasing exact input pins.
    }
}
