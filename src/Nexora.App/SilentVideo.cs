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
    private readonly CancellationTokenSource lifetime = new();
    private readonly Stopwatch clock = new();
    private WriteableBitmap? bitmap;
    private double baseTicks, rate = 1;
    private bool opened;
    private Task? worker;
    internal Task Completion => worker ?? Task.CompletedTask;
    internal event EventHandler? MediaOpened, MediaFailed, MediaEnded;
    internal int NaturalVideoWidth => bitmap?.PixelWidth ?? 0;
    internal int NaturalVideoHeight => bitmap?.PixelHeight ?? 0;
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

    internal void Open(string path)
    {
        if (worker != null) throw new InvalidOperationException();
        var token = lifetime.Token;
        worker = Task.Factory.StartNew(() => Decode(path, token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal void Pause() => clock.Stop();
    internal void Play() { if (!lifetime.IsCancellationRequested) clock.Start(); }
    internal void Stop() { clock.Reset(); baseTicks = 0; }
    internal void Close()
    {
        if (lifetime.IsCancellationRequested) return;
        lifetime.Cancel();
        _ = Completion.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
        Stop();
        Source = bitmap = null;
        MediaOpened = MediaFailed = MediaEnded = null;
    }

    private void Decode(string path, CancellationToken token)
    {
        void Ui(Action action)
        {
            token.ThrowIfCancellationRequested();
            Dispatcher.Invoke(() => { if (!token.IsCancellationRequested) action(); },
                DispatcherPriority.Background, token);
        }
        try
        {
            using var file = WallpaperProjects.OpenLocalVideo(path);
            var info = Mp4PreviewProbe.Inspect(file);
            var bytes = new byte[checked(info.Width * info.Height * 4)];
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
                using var reader = new FrameReader(path);
                if (reader.Width != info.Width || reader.Height != info.Height) throw new InvalidDataException("Size mismatch");
                long? origin = null;
                long last = 0;
                while (reader.Next(bytes))
                {
                    origin ??= reader.Timestamp;
                    long pts = checked(reader.Timestamp - origin.Value);
                    if (pts < last || pts > TimeSpan.FromSeconds(info.Seconds + 1).Ticks) throw new InvalidDataException("Frame time");
                    if (pts != 0) WaitUntil(pts);
                    last = pts;
                    Ui(() =>
                    {
                        if (bitmap == null)
                        {
                            bitmap = new WriteableBitmap(info.Width, info.Height, 96, 96, PixelFormats.Bgr32, null);
                            Source = bitmap;
                            NaturalDuration = TimeSpan.FromSeconds(info.Seconds);
                        }
                        if (!opened || pts == 0 || Position.Ticks - pts < 1000000)
                            bitmap.WritePixels(new Int32Rect(0, 0, info.Width, info.Height), bytes, info.Width * 4, 0);
                        if (!opened)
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
                    Stop();
                    MediaEnded?.Invoke(this, EventArgs.Empty);

                });
                WaitUntil(0);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or COMException
            or UnauthorizedAccessException or ArgumentException or OverflowException or DllNotFoundException or EntryPointNotFoundException)
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(() => { if (!token.IsCancellationRequested) MediaFailed?.Invoke(this, EventArgs.Empty); });
        }
    }
}
