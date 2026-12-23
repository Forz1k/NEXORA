using System;
using System.Diagnostics;
using System.IO;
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

// One bounded decode buffer and at most one pending presentation per local video.
internal sealed class SilentVideo : Image
{
    private CancellationTokenSource lifetime = new();
    private readonly Stopwatch clock = new();
    private ImageSource? bitmap;
    private double baseTicks, rate = 1;
    internal IntPtr NativeTarget { get; init; }
    internal int PresentStatus { get; private set; }
    internal bool Accelerated { get; set; }
    internal bool TrackDecoderLifecycle { get; init; }
    internal enum DecodeStage { None, WaitingForPriorDecoder, OpeningSource, OpeningReader, WaitingForSample, WaitingForPresentation, Streaming, Failed }
    private int decoderGeneration;
    private long reportedStage;
    internal DecodeStage CurrentDecodeStage => (DecodeStage)(int)Volatile.Read(ref reportedStage);
    private int NextGeneration(DecodeStage begin)
    {
        int generation = Interlocked.Increment(ref decoderGeneration);
        if (TrackDecoderLifecycle) Volatile.Write(ref reportedStage, ((long)generation << 32) | (uint)begin);
        return generation;
    }

    private void Stage(int generation, DecodeStage stage)
    {
        if (!TrackDecoderLifecycle) return;
        long before = Volatile.Read(ref reportedStage);
        if ((int)(before >> 32) == generation)
            Interlocked.CompareExchange(ref reportedStage, ((long)generation << 32) | (uint)stage, before);
    }
    internal bool UsingGpu { get; private set; }
    internal int FrameLimit { get; init; }
    private bool opened;
    private long? lastBitmapCommit;
    private Task? worker;
    // Optional in-process QA observer; unset in normal playback.
    internal Action<long, long, long, long>? ObserveFrame { get; set; }
    internal Task Completion => worker ?? Task.CompletedTask;
    internal event EventHandler? MediaOpened, MediaFailed, MediaEnded;
    internal int NaturalVideoWidth { get; private set; }
    internal int NaturalVideoHeight { get; private set; }
    internal Duration NaturalDuration { get; private set; }
    internal TimeSpan Position => TimeSpan.FromTicks((long)(baseTicks + clock.Elapsed.Ticks * rate));
    internal double SpeedRatio
    {
        get => rate;
        set
        {
            if (!double.IsFinite(value) || value is < .5 or > 2) throw new ArgumentOutOfRangeException(nameof(value));
            bool running = clock.IsRunning;
            baseTicks = Position.Ticks;
            clock.Reset();
            rate = value;
            if (running) clock.Start();
        }
    }

    private string? localPath;
    private bool released, closed;
    internal long[] Counters { get; } = new long[7];

    internal void ReleasePlayback()
    {
        if (closed || released || !opened) return;
        released = true;
        lifetime.Cancel();
        Stop();
        DetachGpu();
        Source = bitmap = null;
        UsingGpu = false;
        worker = Completion.ContinueWith(_ => FrameReader.ScheduleTrim(), TaskScheduler.Default);
    }

    internal void Open(string path)
    {
        if (worker != null) throw new InvalidOperationException();
        localPath = path;
        var token = lifetime.Token;
        int generation = NextGeneration(DecodeStage.OpeningSource);
        worker = Task.Factory.StartNew(() => Decode(path, generation, token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal void Pause() => clock.Stop();
    internal void Play()
    {
        if (closed) return;
        if (released)
        {
            released = false;
            var prior = lifetime;
            lifetime = new();
            var token = lifetime.Token;
            int generation = NextGeneration(DecodeStage.WaitingForPriorDecoder);
            worker = Completion.ContinueWith(_ =>
            {
                prior.Dispose();
                if (!token.IsCancellationRequested) Decode(localPath!, generation, token);
            }, CancellationToken.None, TaskContinuationOptions.LongRunning, TaskScheduler.Default);
        }
        clock.Start();
    }
    internal void Stop() { clock.Reset(); baseTicks = 0; }
    private void DetachGpu()
    {
        if (bitmap is not System.Windows.Interop.D3DImage gpu) return;
        // D3DImage increments its lock count even on timeout. Only detach on success.
        bool locked = gpu.TryLock(new Duration(TimeSpan.FromMilliseconds(20)));
        try { if (locked) gpu.SetBackBuffer(System.Windows.Interop.D3DResourceType.IDirect3DSurface9, IntPtr.Zero); }
        finally { gpu.Unlock(); }
        Source = bitmap = null;
    }

    internal void Close()
    {
        if (closed) return;
        closed = true;
        lifetime.Cancel();
        _ = Completion.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
        Stop();
        DetachGpu();
        Source = bitmap = null;
        MediaOpened = MediaFailed = MediaEnded = null;
        ObserveFrame = null;
    }

    private void Decode(string path, int generation, CancellationToken token)
    {
        void Ui(Action action)
        {
            token.ThrowIfCancellationRequested();
            Dispatcher.Invoke(() => { if (!token.IsCancellationRequested) action(); },
                DispatcherPriority.Background, token);
        }
        try
        {
            token.ThrowIfCancellationRequested();
            Stage(generation, DecodeStage.OpeningSource);
            using var file = WallpaperProjects.OpenLocalVideo(path);
            var info = Mp4PreviewProbe.Inspect(file);
            bool accelerated = Accelerated, firstCommitted = false;
            byte[]? bytes = null;
            int delay = 0;
            void WaitUntil(long pts)
            {
                do
                {
                    Ui(() => delay = !clock.IsRunning ? 50 :
                        (int)Math.Clamp((pts - Position.Ticks) / (10000 * rate), 0, 40));
                    if (delay > 0) token.WaitHandle.WaitOne(delay);
                } while (delay > 0);
            }
            while (!token.IsCancellationRequested)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (!firstCommitted) Stage(generation, DecodeStage.OpeningReader);
                    using var reader = new FrameReader(path, accelerated) { Target = NativeTarget };
                    System.Windows.Interop.D3DImage? gpu = null;
                    if (accelerated) Ui(() => gpu = new());
                    else bytes ??= new byte[checked(info.Width * info.Height * 4)];
                    if (reader.Width != info.Width || reader.Height != info.Height) throw new InvalidDataException("Size mismatch");
                    long? origin = null;
                    long last = 0;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!firstCommitted) Stage(generation, DecodeStage.WaitingForSample);
                        var observer = ObserveFrame;
                        long decodeStart = observer is null ? 0 : Stopwatch.GetTimestamp();
                        if (!reader.Next(bytes)) break;
                        Counters[0]++;
                        if (!firstCommitted) Stage(generation, DecodeStage.WaitingForPresentation);
                        long decodeTicks = observer is null ? 0 : Stopwatch.GetTimestamp() - decodeStart;
                        origin ??= reader.Timestamp;
                        long pts = checked(reader.Timestamp - origin.Value);
                        if (pts < last || pts > TimeSpan.FromSeconds(info.Seconds + 1).Ticks) throw new InvalidDataException("Frame time");
                        if (pts != 0) WaitUntil(pts);
                        last = pts;
                        Counters[1]++;
                        Ui(() =>
                        {
                            long now = Stopwatch.GetTimestamp();
                            long committedAt = 0, writeTicks = 0;
                            bool due = pts == 0 || lastBitmapCommit is not long previous || FrameLimit <= 0 ||
                                Stopwatch.GetElapsedTime(previous, now).TotalSeconds >= .95 / FrameLimit;
                            if (due) Counters[2]++;
                            if (due && (NativeTarget != default ? reader.Submit() : gpu != null ? reader.Present(gpu) : VideoFrameAdmission.ShouldCommit(!opened || pts == 0, Position.Ticks - pts,
                                lastBitmapCommit is long tick ? Stopwatch.GetElapsedTime(tick, now) : null)))
                            {
                                if (gpu != null)
                                {
                                    if (NativeTarget == default && Source != gpu) Source = bitmap = gpu;
                                }
                                else
                                {
                                    if (bitmap is not WriteableBitmap cpu)
                                    {
                                        cpu = new WriteableBitmap(info.Width, info.Height, 96, 96, PixelFormats.Bgr32, null);
                                        Source = bitmap = cpu;
                                    }
                                    cpu.WritePixels(new Int32Rect(0, 0, info.Width, info.Height), bytes!, info.Width * 4, 0);
                                }
                                UsingGpu = gpu != null;
                                NaturalVideoWidth = info.Width;
                                NaturalVideoHeight = info.Height;
                                NaturalDuration = TimeSpan.FromSeconds(info.Seconds);
                                lastBitmapCommit = Stopwatch.GetTimestamp();
                                committedAt = lastBitmapCommit.Value;
                                writeTicks = committedAt - now;
                            }
                            if (committedAt != 0)
                            {
                                Counters[3]++;
                                if (!firstCommitted) { firstCommitted = true; Stage(generation, DecodeStage.Streaming); }
                            }
                            else
                            {
                                Counters[4]++;
                                if (due && gpu != null && NativeTarget == default) Counters[5]++;
                                if (due) Counters[6]++;
                            }
                            PresentStatus = reader.LastStatus;
                            observer?.Invoke(pts, decodeTicks, committedAt, writeTicks);
                            if (!opened && committedAt != 0)
                            {
                                opened = true;
                                if (clock.IsRunning) clock.Restart();
                                MediaOpened?.Invoke(this, EventArgs.Empty);
                            }
                        });
                    }
                    if (!origin.HasValue) throw new InvalidDataException("No video frames");
                    WaitUntil(TimeSpan.FromSeconds(info.Seconds).Ticks);
                    Ui(() =>
                    {
                        DetachGpu();
                        Stop();
                        MediaEnded?.Invoke(this, EventArgs.Empty);

                    });
                }
                catch (Exception ex) when (accelerated && NativeTarget == default && ex is COMException or InvalidOperationException or
                    InvalidDataException or DllNotFoundException or EntryPointNotFoundException or ArgumentException)
                {
                    accelerated = false;
                    Ui(() => { DetachGpu(); baseTicks = 0; if (clock.IsRunning) clock.Restart(); });
                    continue;
                }
                WaitUntil(0);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or COMException
            or UnauthorizedAccessException or ArgumentException or OverflowException or DllNotFoundException or EntryPointNotFoundException)
        {
            if (!token.IsCancellationRequested) Stage(generation, DecodeStage.Failed);
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(() => { if (!token.IsCancellationRequested) MediaFailed?.Invoke(this, EventArgs.Empty); });
        }
    }
}
