using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private PlaybackWindow? motionWindow;
    private PlaybackWindowStore MotionStore => new(System.IO.Path.Combine(store.DirectoryPath, "media-preferences"));
    private bool motionRuleUnavailable;
    private readonly DispatcherTimer motionPolicy = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };

    private void InitializePlaybackGuard()
    {
        MotionUseWindow.IsEnabled = MotionSaveWindow.IsEnabled = !safeMode;
        if (!safeMode)
        {
            try
            {
                motionWindow = MotionStore.Load();
                if (motionWindow is { } saved)
                {
                    MotionUseWindow.IsChecked = true;
                    MotionFrom.Text = saved.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
                    MotionUntil.Text = saved.End.ToString("HH:mm", CultureInfo.InvariantCulture);
                    MotionPolicyStatus.Text = $"Загруженное окно: {MotionFrom.Text}–{MotionUntil.Text}. Автозапуска нет.";
                }
            }
            catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
            {
                motionRuleUnavailable = true;
                MotionUseWindow.IsEnabled = MotionSaveWindow.IsEnabled = false;
                MotionPolicyStatus.Text = "Расписание не читается. Анимация заблокирована, сохранённый файл не изменён.";
                log.Write("preview_schedule_unavailable");
            }
        }
        motionPolicy.Tick += (_, _) => CheckPlaybackPolicy();
        Deactivated += (_, _) =>
        {
            if (motionPolicy.IsEnabled) Dispatcher.BeginInvoke((Action)CheckPlaybackPolicy);
        };
        Closed += (_, _) => motionPolicy.Stop();
    }

    private void SavePlaybackWindow(object sender, RoutedEventArgs e)
    {
        if (safeMode || motionRuleUnavailable) return;
        PlaybackWindow? window = null;
        if (MotionUseWindow.IsChecked == true && !PlaybackWindow.TryParse(MotionFrom.Text, MotionUntil.Text, out window))
        {
            MotionPolicyStatus.Text = "Укажи два разных времени в формате ЧЧ:ММ. Прошлое правило не изменилось.";
            return;
        }
        try
        {
            MotionStore.Save(window);
            motionWindow = window;
            MotionPolicyStatus.Text = window is null ? "Ограничение по часам отключено." :
                $"Сохранено: предпросмотр с {MotionFrom.Text} до {MotionUntil.Text} по времени Windows.";
            CheckPlaybackPolicy();
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            MotionPolicyStatus.Text = "Не удалось сохранить расписание. Продолжает действовать прежнее правило.";
            log.Write("preview_schedule_save_failed");
        }
    }

    private bool CanStartMotion()
    {
        if (desktopSessionLocked) return false;
        if (gaming) { MotionPolicyStatus.Text = "Игровой режим приостановил анимацию."; return false; }
        if (motionRuleUnavailable)
        {
            MotionPolicyStatus.Text = "Расписание не читается. Предпросмотр анимации заблокирован.";
            return false;
        }
        var reason = CurrentPlaybackHold();
        if (reason == PlaybackHold.None) return true;
        MotionPolicyStatus.Text = HoldText(reason);
        return false;
    }

    private void CheckPlaybackPolicy()
    {
        if (!GifPause.IsEnabled && !VideoPause.IsEnabled)
        {
            motionPolicy.Stop();
            return;
        }
        var reason = CurrentPlaybackHold();
        if (reason == PlaybackHold.None) return;
        PauseGif();
        PauseVideo();
        motionPolicy.Stop();
        MotionPolicyStatus.Text = HoldText(reason);
    }

    private PlaybackHold CurrentPlaybackHold()
    {
        bool shown = !safeMode && !desktopSessionLocked && IsVisible && WindowState != WindowState.Minimized &&
            WallpaperPage.Visibility == Visibility.Visible;
        if (!shown) return PlaybackHold.Hidden;
        bool foreground = IsActive;
        bool full = false;
        if (!foreground)
        {
            IntPtr hwnd = GetPlaybackForegroundWindow();
            if (hwnd != IntPtr.Zero && hwnd != GetShellWindow() && IsWindowVisible(hwnd) &&
                GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid != (uint)Environment.ProcessId &&
                GetWindowRect(hwnd, out var window))
            {
                var bounds = Forms.Screen.FromHandle(hwnd).Bounds;
                full = PlaybackGuard.CoversMonitor(new(window.Left, window.Top, window.Right, window.Bottom),
                    new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
            }
        }
        return PlaybackGuard.Evaluate(shown, foreground, full, motionWindow, TimeOnly.FromDateTime(DateTime.Now));
    }

    private static string HoldText(PlaybackHold hold) => hold switch
    {
        PlaybackHold.OutsideWindow => "Вне заданного времени. Предпросмотр не запустится сам, когда окно откроется.",
        PlaybackHold.FullScreen => "Полноэкранное окно на переднем плане. Анимация приостановлена.",
        PlaybackHold.NotForeground => "NEXORA не на переднем плане. Анимация приостановлена.",
        _ => "Предпросмотр сейчас скрыт."
    };

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow", ExactSpelling = true)]
    private static extern IntPtr GetPlaybackForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}
