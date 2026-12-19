using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private bool desktopAllowed;
    private readonly WallpaperTargetReader liveBackdropReader = new(allowMultiple: true);
    private WallpaperTargetReader.LiveBackdrop? liveBackdrop;
    private IntPtr backdropShell;
    private bool layerWasVisible;
    private HwndSource? background;
    private MediaElement? movie;
    private FileStream? heldVideo;
    private DispatcherTimer? watch;
    private bool paused;
    private bool userPaused;

    private void ToggleDesktopPause(object sender, RoutedEventArgs e)
    {
        if (movie == null && animationClock == null) return;
        userPaused = !userPaused;
        PauseDesktop.Content = TranslateStudio(userPaused ? "Продолжить" : "Пауза");
        SetBackgroundPause(gaming || FullScreenForeground());
    }
    private int backgroundRevision;

    private async void StartBackground(object sender, RoutedEventArgs e)
    {
        if (!desktopAllowed || gaming || shellPreparation != null || StopDesktopVideo.IsEnabled || videoOpening ||
            ProjectVideos.SelectedItem is not ImportedVideo video) return;
        string display = ScreenName;
        if (display.Length == 0 || !CheckWallpaperLayerBeforeDecode(display)) return;
        var fit = MediaStretch;
        double speed = MediaSpeed.Value;
        int revision = ++backgroundRevision;
        ApplyMedia.IsEnabled = false;
        StartDesktopVideo.IsEnabled = false;
        StopDesktopVideo.IsEnabled = true;
        PauseVideo();
        BackgroundStatus.Text = "Проверяем видео и рабочий стол…";
        try
        {
            using var guard = WallpaperProjects.OpenLocalVideo(video.Path);
            string hash = await Task.Run(() =>
            {
                Mp4PreviewProbe.Inspect(guard);
                return Convert.ToHexString(SHA256.HashData(guard));
            });
            if (revision != backgroundRevision) return;
            if (gaming || display != ScreenName || !Equals(video, ProjectVideos.SelectedItem) ||
                hash != Path.GetFileName(Path.GetDirectoryName(video.Path)))
            {
                EndBackground("Выбор или файл изменился. Запусти видео заново.");
                return;
            }
            var layer = DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, display);
            if (layer.Parent == IntPtr.Zero)
            {
                EndBackground("Нет свободного слоя за значками. Рабочий стол не изменён.");
                return;
            }

            if (!CaptureLiveBackdrop(display)) return;
            heldVideo = WallpaperProjects.OpenLocalVideo(video.Path);
            var host = CreateLayer(layer);
            var media = movie = new MediaElement
            {
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
                IsMuted = true, Volume = 0, Stretch = fit, SpeedRatio = speed
            };
            paused = false;
            host.RootVisual = media;
            bool opened = false;
            media.MediaOpened += (_, _) =>
            {
                if (host != background) return;
                if (media.NaturalVideoWidth <= 0 || media.NaturalVideoHeight <= 0 ||
                    (long)media.NaturalVideoWidth * media.NaturalVideoHeight > 8294400 ||
                    !media.NaturalDuration.HasTimeSpan || media.NaturalDuration.TimeSpan.TotalSeconds > 180.2 ||
                    host.IsDisposed || DesktopWidgetHost.WallpaperLayer(host.Handle, display) != layer ||
                    !ShowVideoLayer(host.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0053))
                {
                    EndBackground("Не удалось показать видео за значками.");
                    return;
                }
                layerWasVisible = true;
                opened = true;
                PauseDesktop.IsEnabled = true;
                playingKey = Path.GetFileName(Path.GetDirectoryName(video.Path));
                FilterGallery();
                BackgroundStatus.Text = paused ? "Видео на паузе." : "Видео на рабочем столе · без звука.";
            };
            media.MediaFailed += (_, _) => { if (host == background) EndBackground("Ошибка декодирования Windows."); };
            media.MediaEnded += (_, _) =>
            {
                if (host != background) return;
                media.Position = TimeSpan.Zero;
                if (!paused) media.Play();
            };
            var deadline = Environment.TickCount64 + 15000;
            watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            watch.Tick += (_, _) =>
            {
                if (host != background) return;
                if (host.IsDisposed || (!opened && Environment.TickCount64 > deadline) ||
                    DesktopWidgetHost.WallpaperLayer(host.Handle, display) != layer)
                {
                    EndBackground("Видео остановлено. Проверь экран, Explorer и декодер.");
                    return;
                }
                SetBackgroundPause(gaming || FullScreenForeground());
            };
            watch.Start();
            media.Source = new Uri(video.Path);
            media.Play();
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
        {
            if (revision == backgroundRevision) EndBackground("Не удалось открыть локальное видео на рабочем столе.");
        }
    }

    // Snapshot only: callers must still validate the shell layer after asynchronous media I/O.
    private bool CheckWallpaperLayerBeforeDecode(string display)
    {
        if (DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, display).Parent != IntPtr.Zero) return true;
        BackgroundStatus.Text = TranslateStudio("Нет слоя за ярлыками. Попробуй «Подготовить слой Windows».");
        return false;
    }

    private bool CaptureLiveBackdrop(string display)
    {
        var screen = Forms.Screen.AllScreens.SingleOrDefault(x => x.DeviceName == display);
        backdropShell = GetShellWindow();
        liveBackdrop = screen is null || backdropShell == IntPtr.Zero
            ? null : liveBackdropReader.CaptureLiveBackdrop(screen.Bounds);
        if (liveBackdrop is not null && GetShellWindow() == backdropShell) return true;
        EndBackground(TranslateStudio("Живые обои не запущены: текущий фон нельзя безопасно восстановить."));
        return false;
    }

    private DispatcherTimer? animationClock;
    private readonly System.Diagnostics.Stopwatch animationTime = new();

    private HwndSource CreateLayer((IntPtr Parent, System.Drawing.Rectangle Bounds) layer)
    {
        var rect = layer.Bounds;
        background = new HwndSource(new HwndSourceParameters("NEXORA Video", rect.Width, rect.Height)
        {
            ParentWindow = layer.Parent, PositionX = rect.Left, PositionY = rect.Top,
            WindowStyle = 0x40000000, ExtendedWindowStyle = 0x08000020,
            AcquireHwndFocusInMenuMode = false
        });
        return background;
    }

    private async void StartPicture()
    {
        if (!desktopAllowed || gaming || shellPreparation != null || StopDesktopVideo.IsEnabled || SelectedMedia is not { } item ||
            ScreenName.Length == 0 || item.Video != null) return;
        string display = ScreenName;
        if (!CheckWallpaperLayerBeforeDecode(display)) return;
        int revision = ++backgroundRevision;
        ApplyMedia.IsEnabled = false;
        StopDesktopVideo.IsEnabled = true;
        try
        {
            var library = WallLibrary;
            var clip = await Task.Run(() => item.Animation != null ?
                DecodeGif(StudioLibrary.ReadAnimation(item.Animation)) : null);
            var picture = item.Picture == null ? null : await Task.Run(() =>
                DecodeWallpaper(library.Read(item.Picture), true));
            if (revision != backgroundRevision) return;
            var layer = DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, display);
            if (gaming || item != SelectedMedia || ScreenName != display || layer.Parent == IntPtr.Zero)
            {
                EndBackground("Нет доступного слоя за значками или выбор изменился.");
                return;
            }
            if (!CaptureLiveBackdrop(display)) return;
            var host = CreateLayer(layer);
            var surface = new Image { Source = picture ?? clip!.Frames[0], Stretch = MediaStretch };
            host.RootVisual = new Grid { Background = Brushes.Black, Children = { surface } };
            if (DesktopWidgetHost.WallpaperLayer(host.Handle, display) != layer ||
                !ShowVideoLayer(host.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0053))
                throw new InvalidOperationException();
            paused = false;
            layerWasVisible = true;
            if (clip != null && clip.Frames.Length > 1)
            {
                int fps = GifFps;
                var clock = animationClock = new DispatcherTimer(DispatcherPriority.Background);
                clock.Tick += (_, _) =>
                {
                    if (host != background || paused) return;
                    var sample = clip.Timeline.Sample(animationTime.ElapsedMilliseconds, fps);
                    surface.Source = clip.Frames[sample.Frame];
                    clock.Interval = TimeSpan.FromMilliseconds(sample.WaitMilliseconds);
                };
                PauseDesktop.IsEnabled = true;
                animationTime.Restart();
                clock.Start();
            }
            playingKey = item.Key;
            BackgroundStatus.Text = $"{item.Title}   ·   {display}";
            FilterGallery();
            watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            watch.Tick += (_, _) =>
            {
                if (host != background) return;
                if (host.IsDisposed || DesktopWidgetHost.WallpaperLayer(host.Handle, display) != layer)
                {
                    EndBackground("Экран или рабочий стол изменился.");
                    return;
                }
                if (clip != null) SetBackgroundPause(gaming || FullScreenForeground());
            };
            watch.Start();
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
        {
            if (revision == backgroundRevision) EndBackground("Не удалось применить обои.");
        }
    }

    private static bool FullScreenForeground()
    {
        var handle = GetPlaybackForegroundWindow();
        if (handle == IntPtr.Zero) return true;
        if (handle == GetShellWindow()) return false;
        if (!IsWindowVisible(handle) || !GetWindowRect(handle, out var window)) return true;
        GetWindowThreadProcessId(GetShellWindow(), out var shell);
        GetWindowThreadProcessId(handle, out var pid);
        if (pid == shell && Forms.Screen.PrimaryScreen != null && handle == DesktopWidgetHost.IconRoot()) return false;
        var bounds = Forms.Screen.FromHandle(handle).Bounds;
        return PlaybackGuard.CoversMonitor(new(window.Left, window.Top, window.Right, window.Bottom),
            new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
    }

    private void SetBackgroundPause(bool hold)
    {
        hold |= userPaused;
        if (animationClock != null)
        {
            if (paused == hold) return;
            paused = hold;
            if (hold) { animationClock.Stop(); animationTime.Stop(); }
            else { animationClock.Start(); animationTime.Start(); }
            BackgroundStatus.Text = hold ? "GIF на паузе." : "GIF на рабочем столе.";
            return;
        }
        if (movie == null || paused == hold) return;
        paused = hold;
        if (hold) movie.Pause(); else movie.Play();
        BackgroundStatus.Text = hold ? "Видео на паузе." : "Видео на рабочем столе · без звука.";
    }

    private void StopBackground(object sender, RoutedEventArgs e) => EndBackground("Видео остановлено.");

    private void EndBackground(string message)
    {
        ++backgroundRevision;
        PauseDesktop.IsEnabled = userPaused = false;
        PauseDesktop.Content = TranslateStudio("Пауза");
        animationClock?.Stop();
        animationClock = null;
        animationTime.Reset();
        playingKey = null;
        watch?.Stop();
        watch = null;
        var snapshot = layerWasVisible ? liveBackdrop : null;
        var shell = backdropShell;
        liveBackdrop = null;
        backdropShell = IntPtr.Zero;
        layerWasVisible = false;
        var host = background;
        background = null;
        movie?.Close();
        movie = null;
        host?.Dispose();
        heldVideo?.Dispose();
        heldVideo = null;
        if (snapshot != null)
        {
            try
            {
                if (!liveBackdropReader.RefreshLiveBackdrop(snapshot, () => shell != IntPtr.Zero && shell == GetShellWindow()))
                    message = TranslateStudio("Обои остановлены. Фон или экран изменился, Windows не перенастроена.");
            }
            catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
            {
                message = TranslateStudio("Обои остановлены, но Windows не обновила фон.");
                log.Write("live_wallpaper_refresh_failed");
            }
        }
        BackgroundStatus.Text = message;
        StopDesktopVideo.IsEnabled = false;
        if (IsLoaded && WallpaperPage.IsVisible && !Dispatcher.HasShutdownStarted) FilterGallery();
        StartDesktopVideo.IsEnabled = desktopAllowed && !gaming && ProjectVideos.SelectedItem != null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    private static extern bool ShowVideoLayer(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
