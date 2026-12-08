using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private MediaElement? videoPreview;
    private string? videoTemporary;
    private int videoGeneration;
    private bool videoOpening;

    private void InitializeVideoPreview()
    {
        VideoChoose.IsEnabled = !safeMode;
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) ClearVideo(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClearVideo(); };
        Closed += (_, _) => ClearVideo();
    }

    private async void OpenVideo(object sender, RoutedEventArgs e)
    {
        if (safeMode || videoOpening) return;
        PauseVideo();
        var dialog = new OpenFileDialog
        {
            Title = "Открыть MP4 для предпросмотра",
            Filter = "Видео MP4 (*.mp4)|*.mp4",
            CheckFileExists = true,
            Multiselect = false,
            DereferenceLinks = false
        };
        if (dialog.ShowDialog(this) != true) return;
        ClearVideo();
        int revision = videoGeneration;
        videoOpening = true;
        VideoChoose.IsEnabled = false;
        VideoStatus.Text = "Проверка MP4…";
        string? temp = null;
        try
        {
            string path = dialog.FileName;
            string directory = store.DirectoryPath;
            temp = await Task.Run(() =>
            {
                var clip = Mp4PreviewProbe.Read(path);
                return Mp4PreviewCache.Create(directory, clip);
            });
            if (revision != videoGeneration || !IsVisible || WindowState == WindowState.Minimized ||
                WallpaperPage.Visibility != Visibility.Visible) return;
            AttachVideo(temp);
            videoTemporary = temp;
            temp = null;
            VideoStatus.Text = "Файл проверен. Нажми «Воспроизвести», чтобы проверить декодирование Windows.";
        }
        catch (Exception ex) when (IsWallpaperError(ex))
        {
            if (revision == videoGeneration)
                VideoStatus.Text = "MP4 не подходит. Нужен локальный H.264 без звуковой дорожки, до 60 секунд, 1080p и 30 кадров/с.";
            log.Write("mp4_preview_rejected");
        }
        finally
        {
            if (temp is not null) RemoveVideoCopy(temp);
            videoOpening = false;
            VideoChoose.IsEnabled = !safeMode;
        }
    }

    private void AttachVideo(string path)
    {
        var element = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            IsMuted = true,
            Volume = 0,
            MaxHeight = 250,
            Stretch = System.Windows.Media.Stretch.Uniform,
            Source = new Uri(path, UriKind.Absolute)
        };
        element.MediaOpened += (_, _) =>
        {
            if (!ReferenceEquals(videoPreview, element)) return;
            if (element.NaturalVideoWidth <= 0 || element.NaturalVideoHeight <= 0 ||
                (long)element.NaturalVideoWidth * element.NaturalVideoHeight > 2_073_600 ||
                !element.NaturalDuration.HasTimeSpan || element.NaturalDuration.TimeSpan.TotalSeconds > 60.2)
            {
                ClearVideo();
                VideoStatus.Text = "Windows сообщила неподдерживаемые параметры видео.";
                return;
            }
            VideoStatus.Text = $"{element.NaturalVideoWidth} × {element.NaturalVideoHeight} · без звука";
        };
        element.MediaFailed += (_, _) =>
        {
            if (!ReferenceEquals(videoPreview, element)) return;
            ClearVideo();
            VideoStatus.Text = "Windows не смогла декодировать этот MP4.";
            log.Write("mp4_native_decoder_failed");
        };
        element.MediaEnded += (_, _) =>
        {
            if (!ReferenceEquals(videoPreview, element)) return;
            element.Stop();
            VideoPlay.IsEnabled = true;
            VideoPause.IsEnabled = false;
            VideoStatus.Text = "Предпросмотр завершён.";
        };
        videoPreview = element;
        VideoSurface.Content = element;
        VideoPlay.IsEnabled = true;
    }

    private void PlayVideo(object sender, RoutedEventArgs e)
    {
        if (videoPreview is not { } element || !IsVisible || WindowState == WindowState.Minimized ||
            WallpaperPage.Visibility != Visibility.Visible) return;
        if (!CanStartMotion()) return;
        PauseGif();
        motionPolicy.Start();
        element.Play();
        VideoPlay.IsEnabled = false;
        VideoPause.IsEnabled = true;
    }

    private void PauseVideoClick(object sender, RoutedEventArgs e) => PauseVideo();

    private void PauseVideo()
    {
        if (videoPreview is not { } element || !VideoPause.IsEnabled) return;
        element.Pause();
        VideoPlay.IsEnabled = true;
        VideoPause.IsEnabled = false;
    }

    private void ClearVideo()
    {
        ++videoGeneration;
        var old = videoPreview;
        videoPreview = null;
        if (old is not null)
        {
            old.Close();
            old.Source = null;
        }
        if (VideoSurface is null || VideoPlay is null || VideoPause is null || VideoStatus is null) return;
        VideoSurface.Content = null;
        VideoPlay.IsEnabled = VideoPause.IsEnabled = false;
        VideoStatus.Text = "Локальный MP4 без звука. После выхода из раздела предпросмотр сбрасывается.";
        if (videoTemporary is { } path)
        {
            videoTemporary = null;
            RemoveVideoCopy(path);
        }
    }

    private void RemoveVideoCopy(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (IsWallpaperError(ex)) { log.Write("mp4_preview_cleanup_delayed"); }
    }
}
