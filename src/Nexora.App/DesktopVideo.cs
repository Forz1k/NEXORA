using System;
using System.IO;
using System.Collections.Generic;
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
    private readonly WallpaperSessions<WallpaperSession> wallpaperSessions = new();

    private enum WallpaperStart { Started, MediaRejected, Interrupted }

    private sealed class WallpaperSession
    {
        public WallpaperTargetReader.LiveBackdrop? Backdrop;
        public IntPtr Shell;
        public bool Visible, Paused, UserPaused;
        public HwndSource? Host;
        public SilentVideo? Movie;
        public FileStream? VideoFile;
        public DispatcherTimer? Watch, Animation;
        public readonly System.Diagnostics.Stopwatch AnimationTime = new();
        public string? Key;
        public bool LayerPhase;
        public WallpaperPlaylistRun? Playlist;
        public readonly TaskCompletionSource<WallpaperStart> Startup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Status = "Подготовка обоев…";
    }

    private WallpaperSession? SelectedWallpaperSession => wallpaperSessions.Get(ScreenName);

    private bool CanStartWallpaper => CanStartWallpaperOn(ScreenName) && !playlistRuns.ContainsKey(ScreenName);

    private bool CanStartWallpaperOn(string display) => desktopAllowed && !gaming && !desktopSessionLocked && shellPreparation is null &&
        display.Length > 0 && wallpaperSessions.Get(display) is null && wallpaperSessions.HasCapacity;

    private void ToggleDesktopPause(object sender, RoutedEventArgs e)
    {
        var session = SelectedWallpaperSession;
        if (session is null || !session.Visible || (session.Movie is null && session.Animation is null)) return;
        session.UserPaused = !session.UserPaused;
        SetBackgroundPause(ScreenName, session, DesktopWallpaperHold(ScreenName, session));
        RefreshWallpaperSessionControls();
    }

    private (IntPtr Parent, System.Drawing.Rectangle Bounds) FindWallpaperLayer(string display, IntPtr owned = default) =>
        DesktopWidgetHost.WallpaperLayer(owned, display, wallpaperSessions.Snapshot()
            .Select(pair => pair.Value.Host is { IsDisposed: false } host ? host.Handle : IntPtr.Zero)
            .Where(handle => handle != IntPtr.Zero).ToHashSet());

    private void RefreshWallpaperBarVisibility()
    {
        if(WallpaperSessionBar is null || GalleryBody is null || StopDesktopVideo is null)return;
        WallpaperSessionBar.Visibility=StopDesktopVideo.IsEnabled || PauseDesktop.IsEnabled || wallpaperSessions.Snapshot().Length!=0 || playlistRuns.Count!=0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshWallpaperSessionControls()
    {
        UpdateWorkerWallpaperControls();
        var session = SelectedWallpaperSession;
        StopDesktopVideo.IsEnabled = session != null || playlistRuns.ContainsKey(ScreenName);
        PauseDesktop.IsEnabled = session is { Visible: true } && (session.Movie != null || session.Animation != null);
        RefreshWallpaperBarVisibility();
        PauseDesktop.Content = TranslateStudio(session?.UserPaused == true ? "Продолжить" : "Пауза");
        StopDesktopVideo.ToolTip = "Остановить обои на выбранном мониторе";
        StartDesktopVideo.IsEnabled = CanStartWallpaper && !videoOpening && ProjectVideos.SelectedItem != null;
    }

    private void SetWallpaperStatus(string display, WallpaperSession session, string status)
    {
        session.Status = status;
        if (ScreenName == display) BackgroundStatus.Text = status;
    }

    private async void StartBackground(object sender, RoutedEventArgs e)
    {
        if (!CanStartWallpaper || videoOpening || ProjectVideos.SelectedItem is not ImportedVideo video) return;
        var chosen = SelectedMedia is { } item && Equals(item.Video, video) ? item : catalogItems.FirstOrDefault(x => Equals(x.Video, video));
        await StartWallpaperVideo(video, chosen, ScreenName, MediaStretch, MediaSpeed.Value);
    }

    private async Task<WallpaperStart> StartWallpaperVideo(ImportedVideo video, StudioItem? item, string display,
        Stretch fit, double speed, WallpaperPlaylistRun? playlist = null)
    {
        if (!DecoderBudgetAvailable())
        {
            if (display == ScreenName) BackgroundStatus.Text = "Лимит дескрипторов NEXORA. Перезапусти приложение перед открытием видео.";
            return WallpaperStart.Interrupted;
        }
        if (!CanStartWallpaperOn(display)) return WallpaperStart.Interrupted;
        var expectedLayer = FindWallpaperLayer(display);
        if (!CheckWallpaperLayerBeforeDecode(display, expectedLayer.Parent)) return WallpaperStart.Interrupted;
        var limits = SelectedWallpaperLimits(item, display);
        long gameEpoch = ownedPlaylistGameEpoch;
        var session = new WallpaperSession { Playlist = playlist };
        if (!wallpaperSessions.TryAdd(display, session)) return WallpaperStart.Interrupted;
        UpdateMediaControls();
        if (display == ScreenName) PauseVideo();
        SetWallpaperStatus(display, session, "Проверяем видео и рабочий стол…");
        try
        {
            using var guard = WallpaperProjects.OpenLocalVideo(video.Path);
            string? hash = await Task.Run(() =>
            {
                if (!limits.AllowsVideo(Mp4PreviewProbe.Inspect(guard))) return null;
                return Convert.ToHexString(SHA256.HashData(guard));
            });
            if (!wallpaperSessions.IsCurrent(display, session)) return WallpaperStart.Interrupted;
            if (WallpaperStartCrossedGameBoundary(gameEpoch))
            {
                EndBackground(display, session, "Запуск видео прерван при смене игрового режима.");
                return WallpaperStart.Interrupted;
            }
            if (hash == null)
            {
                EndBackground(display, session, $"MP4 превышает предел профиля: {WallpaperVideoLimitText(limits)}. Выбери другой файл или профиль.", mediaRejected: true);
                return WallpaperStart.MediaRejected;
            }
            if (desktopSessionLocked || hash != Path.GetFileName(Path.GetDirectoryName(video.Path)))
            {
                EndBackground(display, session, "Выбор или файл изменился. Запусти видео заново.", mediaRejected: !desktopSessionLocked);
                return await session.Startup.Task;
            }
            var layer = FindWallpaperLayer(display);
            if (layer != expectedLayer)
            {
                EndBackground(display, session, "Нет свободного слоя за значками. Рабочий стол не изменён.");
                return WallpaperStart.Interrupted;
            }

            session.LayerPhase = true;
            if (!CaptureLiveBackdrop(display, session)) return WallpaperStart.Interrupted;
            session.VideoFile = WallpaperProjects.OpenLocalVideo(video.Path);
            var host = CreateLayer(session, layer);
            var media = session.Movie = new SilentVideo
            {
                Accelerated = UseGpuVideo.IsChecked == true, FrameLimit = LimitVideo.IsChecked == true ? 30 : 0,
                Focusable = false, IsHitTestVisible = false, Stretch = fit, SpeedRatio = speed
            };
            host.RootVisual = media;
            bool opened = false;
            media.MediaOpened += (_, _) =>
            {
                if (!wallpaperSessions.IsCurrent(display, session)) return;
                // Resume of previously visible, owned wallpaper retains its existing recovery path.
                if (!opened && WallpaperStartCrossedGameBoundary(gameEpoch))
                {
                    EndBackground(display, session, "Первое открытие видео прервано при смене игрового режима.");
                    return;
                }
                if (!limits.AllowsGeometry(media.NaturalVideoWidth, media.NaturalVideoHeight) ||
                    !media.NaturalDuration.HasTimeSpan || media.NaturalDuration.TimeSpan.TotalSeconds > 180.2)
                {
                    EndBackground(display, session, "Декодированное видео не соответствует ограничениям.", mediaRejected: true);
                    return;
                }
                if (desktopSessionLocked || host.IsDisposed || GetShellWindow() != session.Shell || FindWallpaperLayer(display, host.Handle) != layer ||
                    !ShowVideoLayer(host.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0053))
                {
                    EndBackground(display, session, "Не удалось показать видео за значками.");
                    return;
                }
                session.Visible = true;
                opened = true;
                session.Key = Path.GetFileName(Path.GetDirectoryName(video.Path));
                SetBackgroundPause(display, session, DesktopWallpaperHold(display, session));
                SetWallpaperStatus(display, session, session.Paused ? "Видео на паузе." : media.UsingGpu ? "D3D11 · без звука" : "Media Foundation RGB · без звука");
                session.Startup.TrySetResult(WallpaperStart.Started);
                if (WallpaperPage.IsVisible) FilterGallery();
            };
            media.MediaFailed += (_, _) => { if (wallpaperSessions.IsCurrent(display, session)) EndBackground(display, session, "Ошибка декодирования Windows.", mediaRejected: true); };
            media.MediaEnded += (_, _) =>
            {
                if (!wallpaperSessions.IsCurrent(display, session)) return;
                media.Stop();
                if (!session.Paused) media.Play();
            };
            var deadline = Environment.TickCount64 + 15000;
            session.Watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            session.Watch.Tick += (_, _) =>
            {
                if (!wallpaperSessions.IsCurrent(display, session)) return;
                if (host.IsDisposed || (!opened && Environment.TickCount64 > deadline) ||
                    GetShellWindow() != session.Shell || FindWallpaperLayer(display, host.Handle) != layer)
                {
                    EndBackground(display, session, "Видео остановлено. Проверь экран, Explorer и декодер.");
                    return;
                }
                SetBackgroundPause(display, session, DesktopWallpaperHold(display, session));
            };
            session.Watch.Start();
            media.Open(video.Path);
            media.Play();
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
        {
            EndBackground(display, session, "Не удалось открыть локальное видео на рабочем столе.", mediaRejected: !session.LayerPhase);
        }
        return await session.Startup.Task;
    }

    // Snapshot only: callers must still validate the shell layer after asynchronous media I/O.
    private bool CheckWallpaperLayerBeforeDecode(string display, IntPtr parent)
    {
        if (parent != IntPtr.Zero) return true;
        if (display == ScreenName) BackgroundStatus.Text = TranslateStudio("Нет слоя за ярлыками. Попробуй «Подготовить слой Windows».");
        return false;
    }

    private bool CaptureLiveBackdrop(string display, WallpaperSession session)
    {
        var screen = Forms.Screen.AllScreens.SingleOrDefault(x => x.DeviceName == display);
        session.Shell = GetShellWindow();
        session.Backdrop = screen is null || session.Shell == IntPtr.Zero
            ? null : liveBackdropReader.CaptureLiveBackdrop(screen.Bounds);
        if (session.Backdrop is not null && GetShellWindow() == session.Shell) return true;
        EndBackground(display, session, TranslateStudio("Обои не запущены: текущий фон нельзя безопасно восстановить."));
        return false;
    }

    private static HwndSource CreateLayer(WallpaperSession session, (IntPtr Parent, System.Drawing.Rectangle Bounds) layer)
    {
        var rect = layer.Bounds;
        return session.Host = new HwndSource(new HwndSourceParameters("NEXORA Video", rect.Width, rect.Height)
        {
            ParentWindow = layer.Parent, PositionX = rect.Left, PositionY = rect.Top,
            WindowStyle = 0x40000000, ExtendedWindowStyle = 0x08000020,
            RestoreFocusMode = System.Windows.Input.RestoreFocusMode.None, AcquireHwndFocusInMenuMode = false
        });
    }

    private async void StartPicture()
    {
        if (!CanStartWallpaper || SelectedMedia is not { } item || item.Video != null) return;
        await StartWallpaperPicture(item, ScreenName, MediaStretch);
    }

    private async Task<WallpaperStart> StartWallpaperPicture(StudioItem item, string display, Stretch fit,
        WallpaperPlaylistRun? playlist = null)
    {
        if (!CanStartWallpaperOn(display)) return WallpaperStart.Interrupted;
        if (item.Animation == null && item.Picture == null) return WallpaperStart.MediaRejected;
        var expectedLayer = FindWallpaperLayer(display);
        if (!CheckWallpaperLayerBeforeDecode(display, expectedLayer.Parent)) return WallpaperStart.Interrupted;
        int fps = Math.Min(GifFps, SelectedWallpaperLimits(item, display).GifFps);
        long gameEpoch = ownedPlaylistGameEpoch;
        var session = new WallpaperSession { Playlist = playlist };
        if (!wallpaperSessions.TryAdd(display, session)) return WallpaperStart.Interrupted;
        UpdateMediaControls();
        SetWallpaperStatus(display, session, "Подготовка обоев…");
        try
        {
            var library = WallLibrary;
            var clip = await Task.Run(() => item.Animation != null ?
                DecodeGif(StudioLibrary.ReadAnimation(item.Animation)) : null);
            if (!wallpaperSessions.IsCurrent(display, session)) return WallpaperStart.Interrupted;
            if (WallpaperStartCrossedGameBoundary(gameEpoch))
            {
                EndBackground(display, session, "Подготовка обоев прервана при смене игрового режима.");
                return WallpaperStart.Interrupted;
            }
            var picture = item.Picture == null ? null : await Task.Run(() =>
                DecodeWallpaper(library.Read(item.Picture), true));
            if (!wallpaperSessions.IsCurrent(display, session)) return WallpaperStart.Interrupted;
            var layer = FindWallpaperLayer(display);
            if (WallpaperStartCrossedGameBoundary(gameEpoch) || desktopSessionLocked || layer != expectedLayer)
            {
                EndBackground(display, session, "Нет доступного слоя за значками или выбор изменился.");
                return WallpaperStart.Interrupted;
            }
            session.LayerPhase = true;
            if (!CaptureLiveBackdrop(display, session)) return WallpaperStart.Interrupted;
            var host = CreateLayer(session, layer);
            var surface = new Image { Source = picture ?? clip!.Frames[0], Stretch = fit };
            host.RootVisual = new Grid { Background = Brushes.Black, Children = { surface } };
            if (GetShellWindow() != session.Shell || FindWallpaperLayer(display, host.Handle) != layer ||
                !ShowVideoLayer(host.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0053))
                throw new InvalidOperationException();
            session.Visible = true;
            if (clip != null && clip.Frames.Length > 1)
            {
                var clock = session.Animation = new DispatcherTimer(DispatcherPriority.Background);
                clock.Tick += (_, _) =>
                {
                    if (!wallpaperSessions.IsCurrent(display, session) || session.Paused) return;
                    var sample = clip.Timeline.Sample(session.AnimationTime.ElapsedMilliseconds, fps);
                    surface.Source = clip.Frames[sample.Frame];
                    clock.Interval = TimeSpan.FromMilliseconds(sample.WaitMilliseconds);
                };
                session.AnimationTime.Restart();
                clock.Start();
                SetBackgroundPause(display, session, DesktopWallpaperHold(display, session));
            }
            session.Key = item.Key;
            SetWallpaperStatus(display, session, session.Paused ? "GIF на паузе." : $"{item.Title}   ·   {display}");
            if (WallpaperPage.IsVisible) FilterGallery();
            session.Watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            session.Watch.Tick += (_, _) =>
            {
                if (!wallpaperSessions.IsCurrent(display, session)) return;
                if (host.IsDisposed || GetShellWindow() != session.Shell || FindWallpaperLayer(display, host.Handle) != layer)
                {
                    EndBackground(display, session, "Экран или рабочий стол изменился.");
                    return;
                }
                if (clip != null) SetBackgroundPause(display, session, DesktopWallpaperHold(display, session));
            };
            session.Watch.Start();
            session.Startup.TrySetResult(WallpaperStart.Started);
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
        {
            EndBackground(display, session, "Не удалось применить обои.", mediaRejected: session.Host is null);
        }
        return await session.Startup.Task;
    }

    internal static bool FullScreenForeground(string display)
    {
        var handle = GetPlaybackForegroundWindow();
        if (handle == IntPtr.Zero) return true;
        if (handle == GetShellWindow()) return false;
        if (!IsWindowVisible(handle) || !GetWindowRect(handle, out var window)) return true;
        GetWindowThreadProcessId(GetShellWindow(), out var shell);
        GetWindowThreadProcessId(handle, out var pid);
        if (pid == shell && Forms.Screen.PrimaryScreen != null && handle == DesktopWidgetHost.IconRoot()) return false;
        var screen = Forms.Screen.AllScreens.SingleOrDefault(x => x.DeviceName == display);
        if (screen is null) return true;
        var bounds = screen.Bounds;
        return PlaybackGuard.CoversMonitor(new(window.Left, window.Top, window.Right, window.Bottom),
            new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
    }

    private void SetBackgroundPause(string display, WallpaperSession session, bool hold)
    {
        hold |= session.UserPaused;
        if (hold && gaming && ReleaseOnGame.IsChecked == true && session.Visible)
            session.Movie?.ReleasePlayback();
        if (session.Paused == hold) return;
        if (session.Animation is { } clock)
        {
            session.Paused = hold;
            if (hold) { clock.Stop(); session.AnimationTime.Stop(); }
            else { clock.Start(); session.AnimationTime.Start(); }
            SetWallpaperStatus(display, session, hold ? "GIF на паузе." : "GIF на рабочем столе.");
        }
        else if (session.Movie is { } media)
        {
            session.Paused = hold;
            if (hold) media.Pause(); else media.Play();
            if (session.Visible)
                SetWallpaperStatus(display, session, hold ? "Видео на паузе." : media.UsingGpu ? "D3D11 · без звука" : "Media Foundation RGB · без звука");
        }
    }

    private void StopBackground(object sender, RoutedEventArgs e)
    {
        string display = ScreenName;
        if (playlistRuns.TryGetValue(display, out var run)) StopPlaylistRun(display, run, "Плейлист остановлен.");
        else if (wallpaperSessions.Get(display) is { } session) EndBackground(display, session, "Обои на выбранном мониторе остановлены.");
    }

    // Exercise the real Studio buttons against reservations only; never open a desktop layer in smoke.
    private void VerifyWallpaperSessionsSmoke()
    {
        VerifyGameOwnedPlaylistPollingSmoke();
        if (desktopAllowed || wallpaperSessions.Snapshot().Length != 0)
            throw new InvalidOperationException("Wallpaper session smoke requires isolated mode.");
        var previous = GalleryScreen.SelectedItem;
        var left = new ComboBoxItem { Tag = "SmokeLeft" };
        var right = new ComboBoxItem { Tag = "SmokeRight" };
        var a = new WallpaperSession { Status = "left-session" };
        var b = new WallpaperSession { Status = "right-session" };
        try
        {
            GalleryScreen.Items.Add(left);
            GalleryScreen.Items.Add(right);
            if (!wallpaperSessions.TryAdd("SmokeLeft", a) || !wallpaperSessions.TryAdd("SmokeRight", b))
                throw new InvalidOperationException("Independent wallpaper reservations are unavailable.");
            GalleryScreen.SelectedItem = left;
            if (!StopDesktopVideo.IsEnabled || PauseDesktop.IsEnabled || BackgroundStatus.Text != "left-session")
                throw new InvalidOperationException("Wallpaper selection did not bind to left session.");
            StopDesktopVideo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (wallpaperSessions.Get("SmokeLeft") != null || !wallpaperSessions.IsCurrent("SmokeRight", b) ||
                StopDesktopVideo.IsEnabled)
                throw new InvalidOperationException("Wallpaper Stop was not scoped to the selected display.");
            GalleryScreen.SelectedItem = right;
            if (!StopDesktopVideo.IsEnabled || BackgroundStatus.Text != "right-session")
                throw new InvalidOperationException("Other display did not retain its wallpaper status.");
            StopDesktopVideo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (wallpaperSessions.Snapshot().Length != 0 || StopDesktopVideo.IsEnabled)
                throw new InvalidOperationException("Wallpaper reservations leaked after Stop.");
        }
        finally
        {
            EndAllBackgrounds();
            GalleryScreen.Items.Remove(left);
            GalleryScreen.Items.Remove(right);
            GalleryScreen.SelectedItem = previous;
        }
    }

    private void EndAllBackgrounds()
    {
        foreach (var (display, session) in wallpaperSessions.Snapshot())
            EndBackground(display, session, "", closing: true);
    }

    private void EndBackground(string display, WallpaperSession session, string message, bool closing = false, bool mediaRejected = false)
    {
        if (!wallpaperSessions.Remove(display, session)) return;
        session.Startup.TrySetResult(mediaRejected ? WallpaperStart.MediaRejected : WallpaperStart.Interrupted);
        session.Animation?.Stop();
        session.AnimationTime.Reset();
        session.Watch?.Stop();
        try { session.Movie?.Close(); }
        catch (InvalidOperationException) { log.Write("live_wallpaper_media_close_failed"); }
        try { session.Host?.Dispose(); }
        finally { session.VideoFile?.Dispose(); }
        if (session is { Visible: true, Backdrop: { } snapshot })
        {
            try
            {
                if (!liveBackdropReader.RefreshLiveBackdrop(snapshot, () => session.Shell != IntPtr.Zero && session.Shell == GetShellWindow()))
                    message = TranslateStudio("Обои остановлены. Фон или экран изменился, Windows не перенастроена.");
            }
            catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
            {
                message = TranslateStudio("Обои остановлены, но Windows не обновила фон.");
                log.Write("live_wallpaper_refresh_failed");
            }
        }
        if (closing || Dispatcher.HasShutdownStarted) return;
        if (display == ScreenName) BackgroundStatus.Text = message;
        if (IsLoaded && WallpaperPage.IsVisible) FilterGallery(); else UpdateMediaControls();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    private static extern bool ShowVideoLayer(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
