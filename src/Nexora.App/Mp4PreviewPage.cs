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

    private System.Threading.CancellationTokenSource? importCancellation;
    private WallpaperProjects Projects => new(store.DirectoryPath);

    private async void QuickCleanClick(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || gaming || PermitCache.IsChecked != true || !PermitCache.IsEnabled) return;
        PermitCache.IsEnabled = false;
        QuickClean.IsHitTestVisible = false;
        try
        {
            string profile = store.DirectoryPath;
            var report = await Task.Run(() => new PreviewCleanup(profile).Run(default));
            ProjectReport.Text = $"Удалено копий: {report.Removed}. Пропущено после проверки: {report.Skipped}. Размер файлов: {report.LogicalBytes:N0} байт.";
            log.Write("preview_cache_clean_completed");
        }
        catch (Exception ex) when (IsWallpaperError(ex))
        {
            ProjectReport.Text = "Не удалось проверить кэш.";
            log.Write("preview_cache_clean_failed");
        }
        finally { PermitCache.IsEnabled = QuickClean.IsHitTestVisible = true; }
    }

    private async void AnalyzeCache(object sender, RoutedEventArgs e)
    {
        CacheAnalysis.IsEnabled = false;
        try
        {
            string profile = store.DirectoryPath;
            var result = await Task.Run(() => SystemCare.AnalyzePreviewCache(profile, default));
            ProjectReport.Text = $"Копии старше 7 дней: {result.Candidates}, {result.LogicalBytes:N0} байт. " +
                $"Пропущено: {result.Skipped}. Ничего не удалено." + (result.Truncated ? " Проверены первые 512 файлов." : "");
        }
        catch (Exception ex) when (IsWallpaperError(ex)) { ProjectReport.Text = "Кэш недоступен."; }
        finally { CacheAnalysis.IsEnabled = true; }
    }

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
        StartDesktopVideo.IsEnabled = desktopAllowed && !StopDesktopVideo.IsEnabled;
        ProjectReport.Text = item.Info.Description;
        await LoadVideo(item.Path);
    }

    private void InitializeVideoPreview()
    {
        PermitCache.IsEnabled = !safeMode && !readOnly;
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

    private async Task LoadVideo(string path)
    {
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
                VideoStatus.Text = "MP4 не подходит. Нужен локальный H.264 без звуковой дорожки, до 180 секунд, 1080p и 30 кадров/с.";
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
        var element = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            ScrubbingEnabled = true,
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
                !element.NaturalDuration.HasTimeSpan || element.NaturalDuration.TimeSpan.TotalSeconds > 180.2)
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
            AnimateMedia.Content = TranslateStudio("Просмотр");
            VideoPlay.IsEnabled = true;
            VideoPause.IsEnabled = false;
            VideoStatus.Text = "Предпросмотр завершён.";
        };
        videoPreview = element;
        VideoSurface.Content = element;
        element.Pause();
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
