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
    private SilentVideo? videoPreview;
    private string? videoTemporary;
    private int videoGeneration;
    private bool videoOpening;

    private System.Threading.CancellationTokenSource? importCancellation;
    private WallpaperProjects Projects => new(store.DirectoryPath);

    private void RefreshVideos()
    {
        try { ProjectVideos.ItemsSource = Projects.List(); }
        catch (Exception ex) when (IsWallpaperError(ex)) { ProjectReport.Text = "Библиотека недоступна."; }
    }

    private void CancelVideos(object sender, RoutedEventArgs e) => importCancellation?.Cancel();

    private async void ImportVideos(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || gaming || importCancellation != null) return;
        var dialog = new OpenFolderDialog { Title = "Папка локальных проектов Wallpaper Engine", DereferenceLinks = false };
        if (dialog.ShowDialog(this) != true) return;
        using var cancel = new System.Threading.CancellationTokenSource();
        importCancellation = cancel;
        GalleryAdd.IsEnabled = ImportProjects.IsEnabled = false;
        CancelProjects.IsEnabled = true;
        ProjectReport.Text = "Проверяем проекты…";
        try
        {
            string folder = dialog.FolderName;
            var library = Projects;
            var report = await Task.Run(() => library.Import(folder, cancel.Token));
            ProjectReport.Text = report.Length == 0 ? "Проекты не найдены." : string.Join(Environment.NewLine, report);
        }
        catch (OperationCanceledException) { ProjectReport.Text = "Импорт остановлен. Уже добавленные ролики сохранены."; }
        catch (Exception ex) when (IsWallpaperError(ex)) { ProjectReport.Text = "Не удалось открыть выбранную папку."; }
        finally
        {
            importCancellation = null;
            CancelProjects.IsEnabled = false;
            GalleryAdd.IsEnabled = ImportProjects.IsEnabled = !gaming;
            RefreshVideos();
            LoadGallery();
        }
    }

    private async void SelectVideo(object sender, SelectionChangedEventArgs e)
    {
        if (galleryLoading) return;
        StartDesktopVideo.IsEnabled = false;
        if (ProjectVideos.SelectedItem is not ImportedVideo item || safeMode || gaming || videoOpening) return;
        StartDesktopVideo.IsEnabled = CanStartWallpaper;
        ProjectReport.Text = item.Info.Description;
        await LoadVideo(item.Path);
    }

    private void InitializeVideoPreview()
    {
        SetCacheCareBusy(false);
        CacheAnalysis.IsEnabled = !safeMode;
        ImportProjects.IsEnabled = !safeMode && !readOnly;
        if (ImportProjects.IsEnabled) RefreshVideos();
        Closed += (_, _) => importCancellation?.Cancel();
        VideoChoose.IsEnabled = !safeMode;
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) ClearVideo(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClearVideo(); };
        Closed += (_, _) => ClearVideo();
    }

    private async void OpenVideo(object sender, RoutedEventArgs e)
    {
        if (safeMode || gaming || videoOpening) return;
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
        ProjectVideos.SelectedIndex = -1;
        await LoadVideo(dialog.FileName);
    }

    // Bound repeated native opens if decoder resources accumulate. Never kill a process to recover.
    private bool DecoderBudgetAvailable()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        if (process.HandleCount < 5000) return true;
        log.Write("native_video_handle_budget_exceeded");
        return false;
    }

    private async Task LoadVideo(string path)
    {
        if (!DecoderBudgetAvailable())
        {
            VideoStatus.Text = "Открытие видео приостановлено из-за числа дескрипторов. Перезапусти NEXORA.";
            return;
        }
        ProjectVideos.IsEnabled = false;
        videoOpening = true;
        ClearVideo();
        int revision = videoGeneration;
        VideoChoose.IsEnabled = false;
        VideoStatus.Text = "Проверка MP4…";
        string? temp = null;
        try
        {
            string directory = store.DirectoryPath;
            temp = await Task.Run(() =>
            {
                return Mp4PreviewCache.Create(directory, path);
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
                VideoStatus.Text = "MP4 не подходит. Нужен локальный H.264 без звуковой дорожки, до 180 секунд, 4K и 60 кадров/с.";
            log.Write("mp4_preview_rejected");
        }
        finally
        {
            if (temp is not null) RemoveVideoCopy(temp);
            videoOpening = false;
            if (videoPreview == null && !StopDesktopVideo.IsEnabled) ProjectVideos.SelectedIndex = -1;
            ProjectVideos.IsEnabled = !gaming;
            VideoChoose.IsEnabled = !safeMode && !gaming;
        }
    }

    private void AttachVideo(string path)
    {
        var element = new SilentVideo
        {
                Accelerated = UseGpuVideo.IsChecked == true, FrameLimit = LimitVideo.IsChecked == true ? 30 : 0,
            Focusable = false, IsHitTestVisible = false,
            MaxHeight = 250, Stretch = System.Windows.Media.Stretch.Uniform
        };
        element.MediaOpened += (_, _) =>
        {
            if (!ReferenceEquals(videoPreview, element)) return;
            if (element.NaturalVideoWidth <= 0 || element.NaturalVideoHeight <= 0 ||
                (long)element.NaturalVideoWidth * element.NaturalVideoHeight > 8_294_400 ||
                !element.NaturalDuration.HasTimeSpan || element.NaturalDuration.TimeSpan.TotalSeconds > 180.2)
            {
                ClearVideo();
                VideoStatus.Text = "Windows сообщила неподдерживаемые параметры видео.";
                return;
            }
            VideoStatus.Text = $"{element.NaturalVideoWidth} × {element.NaturalVideoHeight} · {(element.UsingGpu ? "D3D11" : "MF RGB")} · без звука";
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
            AnimateMedia.Content = TranslateStudio("Просмотр");
            VideoPlay.IsEnabled = true;
            VideoPause.IsEnabled = false;
            VideoStatus.Text = "Предпросмотр завершён.";
        };
        videoPreview = element;
        VideoSurface.Content = element;
        element.Open(path);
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
        AnimateMedia.Content = TranslateStudio("Просмотр");
        VideoPlay.IsEnabled = true;
        VideoPause.IsEnabled = false;
    }

    private void ClearVideo()
    {
        ++videoGeneration;
        if (ProjectVideos != null && !videoOpening && !galleryLoading) ProjectVideos.SelectedIndex = -1;
        var old = videoPreview;
        videoPreview = null;
        if (old is not null)
        {
            old.Close();

        }
        if (VideoSurface is null || VideoPlay is null || VideoPause is null || VideoStatus is null) return;
        VideoSurface.Content = null;
        VideoPlay.IsEnabled = VideoPause.IsEnabled = false;
        VideoStatus.Text = "Локальный MP4 без звука. После выхода из раздела предпросмотр сбрасывается.";
        if (videoTemporary is { } path)
        {
            videoTemporary = null;
            if (old == null || old.Completion.IsCompleted) RemoveVideoCopy(path);
            else RemoveAfterDecode(old, path);
        }
    }

    private async void RemoveAfterDecode(SilentVideo video, string path)
    {
        try { await video.Completion; }
        catch (OperationCanceledException) { }
        RemoveVideoCopy(path);
    }

    private void RemoveVideoCopy(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (IsWallpaperError(ex)) { log.Write("mp4_preview_cleanup_delayed"); }
    }
}
