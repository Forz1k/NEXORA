using System;
using System.IO;
using System.Diagnostics;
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
    private bool gifOpening;

    private void InitializeGifPreview()
    {
        GifChoose.IsEnabled = !safeMode;
        gifClock.Tick += (_, _) => AdvanceGif();
        Closed += (_, _) => gifClock.Stop();
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) ClearGif(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClearGif(); };
    }

    private async void OpenGif(object sender, RoutedEventArgs e)
    {
        if (safeMode || gifOpening) return;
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
        gifOpening = true;
        GifChoose.IsEnabled = false;
        GifPlay.IsEnabled = false;
        GifSurface.Source = null;
        gifClip = null;
        GifStatus.Text = "Проверка GIF…";
        try
        {
            string path = dialog.FileName;
            var clip = await Task.Run(() => DecodeGif(GifPreviewProbe.Read(path)));
            if (!IsVisible || WindowState == WindowState.Minimized || WallpaperPage.Visibility != Visibility.Visible)
            {
                ClearGif();
                return;
            }
            gifClip = clip;
            gifElapsed.Reset();
            GifSurface.Source = clip.Frames[0];
            GifPlay.IsEnabled = clip.Frames.Length > 1;
            GifStatus.Text = clip.Frames.Length > 1 ? $"Кадров: {clip.Frames.Length} · готово к предпросмотру" : "GIF содержит один кадр.";
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is OutOfMemoryException)
        {
            GifStatus.Text = "Этот GIF не удалось открыть. Возможно, файл повреждён или слишком велик для предпросмотра.";
            log.Write("gif_preview_rejected");
        }
        finally
        {
            gifOpening = false;
            GifChoose.IsEnabled = !safeMode;
        }
    }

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
        GifPlay.IsEnabled = !safeMode && !gifOpening && gifClip is { Frames.Length: > 1 };
        GifPause.IsEnabled = false;
    }

    private void ClearGif()
    {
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

    private static GifClip DecodeGif(GifPreviewSource source)
    {
        using var bytes = new MemoryStream(source.Bytes, writable: false);
        using var decoder = Drawing.Image.FromStream(bytes, useEmbeddedColorManagement: false, validateImageData: true);
        int frameCount = decoder.GetFrameCount(Gdi.FrameDimension.Time);
        if (frameCount != source.FrameMilliseconds.Length || decoder.Width != source.Width || decoder.Height != source.Height)
            throw new InvalidDataException("GIF metadata and decoder disagree.");
        var size = WallpaperPreviewLayout.FitFrame(source.Width, source.Height, 720, 480);
        int width = Math.Max(1, (int)Math.Min(source.Width, size.Width));
        int height = Math.Max(1, (int)Math.Min(source.Height, size.Height));
        var frames = new BitmapSource[frameCount];
        for (int i = 0; i < frames.Length; i++)
        {
            decoder.SelectActiveFrame(Gdi.FrameDimension.Time, i);
            using var raster = new Drawing.Bitmap(width, height, Gdi.PixelFormat.Format32bppPArgb);
            using (var graphics = Drawing.Graphics.FromImage(raster))
            {
                graphics.CompositingMode = Drawing.Drawing2D.CompositingMode.SourceCopy;
                graphics.DrawImage(decoder, new Drawing.Rectangle(0, 0, width, height));
            }
            using var encoded = new MemoryStream();
            raster.Save(encoded, Gdi.ImageFormat.Png);
            encoded.Position = 0;
            var frame = new BitmapImage();
            frame.BeginInit();
            frame.StreamSource = encoded;
            frame.CacheOption = BitmapCacheOption.OnLoad;
            frame.EndInit();
            frame.Freeze();
            frames[i] = frame;
        }
        return new(frames, new GifTimeline(source.FrameMilliseconds));
    }

    private void SmokeGif()
    {
        byte[] fixture = [
            71, 73, 70, 56, 57, 97, 1, 0, 1, 0, 128, 0, 0, 0, 0, 0, 255, 255, 255,
            33, 249, 4, 0, 0, 0, 0, 0, 44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 68, 1, 0,
            33, 249, 4, 0, 5, 0, 0, 0, 44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 76, 1, 0, 59
        ];
        var clip = DecodeGif(GifPreviewProbe.Parse(fixture));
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
