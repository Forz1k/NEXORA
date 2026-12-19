using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Nexora.Core;
using Drawing = System.Drawing;
using Gdi = System.Drawing.Imaging;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed record GifClip(BitmapSource[] Frames, GifTimeline Timeline);
    private readonly DispatcherTimer gifClock = new(DispatcherPriority.Background);
    private GifClip? gifClip;
    private readonly Stopwatch gifElapsed = new();
    private int GifFps => GifRate.SelectedIndex switch { 0 => 15, 2 => 60, _ => 30 };
    private CancellationTokenSource? gifRequest;

    private void InitializeGifPreview()
    {
        GifChoose.IsEnabled = !safeMode;
        gifClock.Tick += (_, _) => AdvanceGif();
        Closed += (_, _) => ClearGif();
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) ClearGif(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClearGif(); };
    }

    private async void OpenGif(object sender, RoutedEventArgs e)
    {
        if (safeMode || gifRequest is not null) return;
        PauseGif();
        var dialog = new OpenFileDialog
        {
            Title = "Открыть GIF для предпросмотра",
            Filter = "Анимированные изображения GIF (*.gif)|*.gif",
            CheckFileExists = true,
            Multiselect = false,
            DereferenceLinks = false
        };
        if (dialog.ShowDialog(this) != true) return;
        await LoadGalleryGif(dialog.FileName);
    }

    private async Task LoadGalleryGif(string path)
    {
        using var request = new CancellationTokenSource();
        gifRequest = request;
        GifChoose.IsEnabled = false;
        GifPlay.IsEnabled = false;
        GifSurface.Source = null;
        gifClip = null;
        GifStatus.Text = "Проверка GIF…";
        try
        {
            var clip = await Task.Run(() =>
            {
                request.Token.ThrowIfCancellationRequested();
                return DecodeGif(GifPreviewProbe.Read(path), request.Token);
            }, request.Token);
            if (!IsGifRequestCurrent(request) || !IsVisible || WindowState == WindowState.Minimized ||
                WallpaperPage.Visibility != Visibility.Visible) return;
            gifClip = clip;
            gifElapsed.Reset();
            GifSurface.Source = clip.Frames[0];
            GifPlay.IsEnabled = clip.Frames.Length > 1;
            GifStatus.Text = clip.Frames.Length > 1 ? $"Кадров: {clip.Frames.Length} · готово к предпросмотру" : "GIF содержит один кадр.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // ClearGif owns the status and the visual reset.
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is OutOfMemoryException)
        {
            if (!IsGifRequestCurrent(request)) return;
            GifStatus.Text = "Этот GIF не удалось открыть. Возможно, файл повреждён или слишком велик для предпросмотра.";
            log.Write("gif_preview_rejected");
        }
        finally
        {
            gifRequest = null;
            GifChoose.IsEnabled = !safeMode;
        }
    }

    private bool IsGifRequestCurrent(CancellationTokenSource request) =>
        ReferenceEquals(gifRequest, request) && !request.IsCancellationRequested;

    private void PlayGif(object sender, RoutedEventArgs e)
    {
        if (gifClip is not { Frames.Length: > 1 } || !IsVisible || WindowState == WindowState.Minimized ||
            WallpaperPage.Visibility != Visibility.Visible) return;
        if (!CanStartMotion()) return;
        PauseVideo();
        motionPolicy.Start();
        gifElapsed.Start();
        AdvanceGif();
        gifClock.Start();
        GifPlay.IsEnabled = false;
        GifPause.IsEnabled = true;
    }

    private void PauseGifClick(object sender, RoutedEventArgs e) => PauseGif();

    private void PauseGif()
    {
        gifClock.Stop();
        gifElapsed.Stop();
        if (GifPlay is null || GifPause is null) return;
        GifPlay.IsEnabled = !safeMode && gifRequest is null && gifClip is { Frames.Length: > 1 };
        GifPause.IsEnabled = false;
    }

    private void ClearGif()
    {
        gifRequest?.Cancel();
        gifClip = null;
        PauseGif();
        if (GifSurface is null || GifStatus is null) return;
        GifSurface.Source = null;
        GifStatus.Text = "Открой локальный GIF. После выхода из раздела предпросмотр сбрасывается.";
    }

    private void AdvanceGif()
    {
        if (gifClip is not { } clip || !IsVisible || WindowState == WindowState.Minimized ||
            WallpaperPage.Visibility != Visibility.Visible)
        {
            PauseGif();
            return;
        }
        var sample = clip.Timeline.Sample(gifElapsed.ElapsedMilliseconds, GifFps);
        GifSurface.Source = clip.Frames[sample.Frame];
        gifClock.Interval = TimeSpan.FromMilliseconds(sample.WaitMilliseconds);
    }

    private static GifClip DecodeGif(GifPreviewSource source, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        using var bytes = new MemoryStream(source.Bytes, writable: false);
        using var decoder = Drawing.Image.FromStream(bytes, useEmbeddedColorManagement: false, validateImageData: true);
        int frameCount = decoder.GetFrameCount(Gdi.FrameDimension.Time);
        if (frameCount == 1 && source.FrameMilliseconds.Length > 1)
            return DecodeCompleteGifFrames(source, cancellation);
        if (frameCount != source.FrameMilliseconds.Length || decoder.Width != source.Width || decoder.Height != source.Height)
            throw new InvalidDataException("GIF metadata and decoder disagree.");
        var size = WallpaperPreviewLayout.FitFrame(source.Width, source.Height, 720, 480);
        int width = Math.Max(1, (int)Math.Min(source.Width, size.Width));
        int height = Math.Max(1, (int)Math.Min(source.Height, size.Height));
        var frames = new BitmapSource[frameCount];
        for (int i = 0; i < frames.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            decoder.SelectActiveFrame(Gdi.FrameDimension.Time, i);
            using var raster = new Drawing.Bitmap(width, height, Gdi.PixelFormat.Format32bppPArgb);
            using (var graphics = Drawing.Graphics.FromImage(raster))
            {
                graphics.CompositingMode = Drawing.Drawing2D.CompositingMode.SourceCopy;
                graphics.DrawImage(decoder, new Drawing.Rectangle(0, 0, width, height));
            }
            frames[i] = CopyGifRaster(raster);
        }
        cancellation.ThrowIfCancellationRequested();
        return new(frames, new GifTimeline(source.FrameMilliseconds));
    }

    // Some GIF encoders omit the loop extension. GDI+ may then expose only
    // the first frame. WIC may safely substitute only independent opaque frames.
    private static GifClip DecodeCompleteGifFrames(GifPreviewSource source, CancellationToken token)
    {
        using var stream = new MemoryStream(source.Bytes, writable: false);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count != source.FrameMilliseconds.Length)
            throw new InvalidDataException("Inconsistent GIF frame count.");
        var frames = new BitmapSource[decoder.Frames.Count];
        for (int i = 0; i < frames.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var frame = decoder.Frames[i];
            if (frame.PixelWidth != source.Width || frame.PixelHeight != source.Height)
                throw new InvalidDataException("GIF requires delta composition.");
            var pixels = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var buffer = new byte[checked(source.Width * source.Height * 4)];
            pixels.CopyPixels(buffer, source.Width * 4, 0);
            for (int a = 3; a < buffer.Length; a += 4)
                if (buffer[a] != 255) throw new InvalidDataException("GIF requires alpha composition.");
            var copy = BitmapSource.Create(source.Width, source.Height, 96, 96, PixelFormats.Bgra32,
                null, buffer, source.Width * 4);
            copy.Freeze();
            frames[i] = copy;
        }
        return new(frames, new GifTimeline(source.FrameMilliseconds));
    }

    private static BitmapSource CopyGifRaster(Drawing.Bitmap raster)
    {
        int width = raster.Width, height = raster.Height;
        int lineBytes = checked(width * 4);
        var bounds = new Drawing.Rectangle(0, 0, width, height);
        var bits = raster.LockBits(bounds, Gdi.ImageLockMode.ReadOnly, Gdi.PixelFormat.Format32bppPArgb);
        try
        {
            if (bits.Scan0 == IntPtr.Zero || Math.Abs((long)bits.Stride) < lineBytes)
                throw new InvalidDataException("GIF raster does not have a complete scanline.");
            var frame = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            var target = new Int32Rect(0, 0, width, height);
            // WritePixels synchronously copies the GDI raster into the WPF frame before we unlock it.
            if (bits.Stride > 0)
                frame.WritePixels(target, bits.Scan0, checked((height - 1) * bits.Stride + lineBytes), bits.Stride);
            else
            {
                var rows = new byte[checked(lineBytes * height)];
                for (int y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(bits.Scan0, checked(y * bits.Stride)), rows, y * lineBytes, lineBytes);
                frame.WritePixels(target, rows, lineBytes, 0);
            }
            frame.Freeze();
            return frame;
        }
        finally { raster.UnlockBits(bits); }
    }

    private void SmokeGif()
    {
        var independent = new GifBitmapEncoder();
        foreach (byte value in new byte[] { 20, 200 })
        {
            byte[] data = new byte[16 * 16 * 3];
            Array.Fill(data, value);
            independent.Frames.Add(BitmapFrame.Create(BitmapSource.Create(16, 16, 96, 96,
                PixelFormats.Bgr24, null, data, 48)));
        }
        using var encoded = new MemoryStream();
        independent.Save(encoded);
        var decoded = DecodeGif(GifPreviewProbe.Parse(encoded.ToArray()));
        if (decoded.Frames.Length != 2 || !decoded.Frames[1].IsFrozen)
            throw new InvalidOperationException("Independent GIF frames were lost.");

        BitmapSource copied;
        using (var raster = new Drawing.Bitmap(2, 2, Gdi.PixelFormat.Format32bppPArgb))
        {
            raster.SetPixel(0, 0, Drawing.Color.Red);
            raster.SetPixel(0, 1, Drawing.Color.FromArgb(128, 0, 0, 255));
            copied = CopyGifRaster(raster);
        }
        byte[] rgba = new byte[16];
        copied.CopyPixels(rgba, 8, 0);
        if (!copied.IsFrozen || copied.Format != PixelFormats.Pbgra32 ||
            rgba[0] != 0 || rgba[2] != 255 || rgba[3] != 255 ||
            rgba[8] != 128 || rgba[10] != 0 || rgba[11] != 128)
            throw new InvalidOperationException("GIF raster copy did not preserve row order and premultiplied alpha.");
        byte[] fixture = [
            71, 73, 70, 56, 57, 97, 1, 0, 1, 0, 128, 0, 0, 0, 0, 0, 255, 255, 255,
            33, 249, 4, 0, 0, 0, 0, 0, 44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 68, 1, 0,
            33, 249, 4, 0, 5, 0, 0, 0, 44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 76, 1, 0, 59
        ];
        var source = GifPreviewProbe.Parse(fixture);
        var clip = DecodeGif(source);
        using (var pending = new CancellationTokenSource())
        {
            gifRequest = pending;
            GifSurface.Source = clip.Frames[0];
            if (!IsGifRequestCurrent(pending))
                throw new InvalidOperationException("The selected GIF request was not current.");
            ClearGif();
            bool cancelled = false;
            try { _ = DecodeGif(source, pending.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            if (!cancelled || IsGifRequestCurrent(pending) || GifSurface.Source is not null)
                throw new InvalidOperationException("A discarded GIF request could still display or decode frames.");
            gifRequest = null;
        }
        GifRate.SelectedIndex = 0;
        if (clip.Timeline.Sample(0, GifFps) != (0, 67))
            throw new InvalidOperationException("GIF rate selector failed at 15 FPS.");
        GifRate.SelectedIndex = 2;
        if (GifFps != 60 || clip.Timeline.Sample(34, GifFps) != (1, 50))
            throw new InvalidOperationException("GIF rate selector failed at 60 FPS.");
        GifRate.SelectedIndex = 1;
        if (clip.Frames.Length != 2 ||
            Pixel(clip.Frames[0]) >= Pixel(clip.Frames[1]) || GifChoose.IsEnabled || gifClock.IsEnabled)
            throw new InvalidOperationException("The read-only GIF smoke did not decode two distinct bounded frames.");

        static byte Pixel(BitmapSource source)
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            byte[] pixel = new byte[4];
            converted.CopyPixels(pixel, 4, 0);
            return pixel[0];
        }
    }
}
