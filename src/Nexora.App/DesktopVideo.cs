using System;
using System.IO;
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
    private HwndSource? background;
    private MediaElement? movie;
    private FileStream? heldVideo;
    private DispatcherTimer? watch;
    private bool paused;
    private int backgroundRevision;

    private async void StartBackground(object sender, RoutedEventArgs e)
    {
        if (!desktopAllowed || gaming || StopDesktopVideo.IsEnabled || videoOpening ||
            ProjectVideos.SelectedItem is not ImportedVideo video) return;
        int revision = ++backgroundRevision;
        StartDesktopVideo.IsEnabled = false;
        StopDesktopVideo.IsEnabled = true;
        PauseVideo();
        BackgroundStatus.Text = "Проверяем видео и рабочий стол…";
        try
        {
            using var guard = WallpaperProjects.OpenLocalVideo(video.Path);
            string hash = await Task.Run(() =>
            {
                if (guard.Length is < 64 or > 67108864) throw new InvalidDataException();
                byte[] bytes = new byte[guard.Length];
                guard.ReadExactly(bytes);
                Mp4PreviewProbe.Parse(bytes);
                return Convert.ToHexString(SHA256.HashData(bytes));
            });
            if (revision != backgroundRevision) return;
            if (gaming || !Equals(video, ProjectVideos.SelectedItem) ||
                hash != Path.GetFileName(Path.GetDirectoryName(video.Path)))
            {
                EndBackground("Выбор или файл изменился. Запусти видео заново.");
                return;
            }
            var layer = DesktopWidgetHost.WallpaperLayer(IntPtr.Zero);
            if (layer.Parent == IntPtr.Zero)
            {
                EndBackground("Нет свободного слоя за значками. Рабочий стол не изменён.");
                return;
            }

            heldVideo = WallpaperProjects.OpenLocalVideo(video.Path);
            var rect = layer.Bounds;
            background = new HwndSource(new HwndSourceParameters("NEXORA Video", rect.Width, rect.Height)
            {
                ParentWindow = layer.Parent, PositionX = rect.Left, PositionY = rect.Top,
                WindowStyle = 0x40000000, ExtendedWindowStyle = 0x08000020,
                AcquireHwndFocusInMenuMode = false
            });
            var host = background;
            var media = movie = new MediaElement
            {
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
                IsMuted = true, Volume = 0, Stretch = Stretch.UniformToFill
            };
            paused = false;
            host.RootVisual = media;
            bool opened = false;
            media.MediaOpened += (_, _) =>
            {
                if (host != background) return;
                if (media.NaturalVideoWidth <= 0 || media.NaturalVideoHeight <= 0 ||
                    (long)media.NaturalVideoWidth * media.NaturalVideoHeight > 2073600 ||
                    !media.NaturalDuration.HasTimeSpan || media.NaturalDuration.TimeSpan.TotalSeconds > 60.2 ||
                    host.IsDisposed || DesktopWidgetHost.WallpaperLayer(host.Handle) != layer ||
                    !ShowVideoLayer(host.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0053))
                {
                    EndBackground("Не удалось показать видео за значками.");
                    return;
                }
                opened = true;
                BackgroundStatus.Text = paused ? "Видео на паузе." : "Видео на основном экране · без звука.";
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
                    DesktopWidgetHost.WallpaperLayer(host.Handle) != layer)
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
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.ComponentModel.Win32Exception)
        {
            if (revision == backgroundRevision) EndBackground("Не удалось открыть локальное видео на рабочем столе.");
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
        if (movie == null || paused == hold) return;
        paused = hold;
        if (hold) movie.Pause(); else movie.Play();
        BackgroundStatus.Text = hold ? "Видео на паузе." : "Видео на основном экране · без звука.";
    }

    private void StopBackground(object sender, RoutedEventArgs e) => EndBackground("Видео остановлено.");

    private void EndBackground(string message)
    {
        ++backgroundRevision;
        watch?.Stop();
        watch = null;
        var host = background;
        background = null;
        movie?.Close();
        movie = null;
        host?.Dispose();
        heldVideo?.Dispose();
        heldVideo = null;
        BackgroundStatus.Text = message;
        StopDesktopVideo.IsEnabled = false;
        StartDesktopVideo.IsEnabled = desktopAllowed && !gaming && ProjectVideos.SelectedItem != null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    private static extern bool ShowVideoLayer(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
