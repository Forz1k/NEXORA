using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

internal static class DesktopLayerPreparation
{
    internal sealed record Target(IntPtr Shell, uint Pid, uint Thread, long StartedUtc, string Display, string DisplayToken, Rectangle Bounds);
    internal sealed record Outcome(string Result, bool RequestSent, int Win32Error, DesktopWallpaperLayer.Observation Before,
        DesktopWallpaperLayer.Observation After)
    {
        internal bool Ready => Result is "ready_existing" or "ready_after_request";
    }

    internal static Target? ConfirmableShell(string display, DesktopWallpaperLayer.Observation before)
    {
        if (!WallpaperLayerPolicy.MayRequest(before.State, before.IconRootKind) ||
            before.Shell == IntPtr.Zero || before.IconRoot != before.Shell ||
            Forms.SystemInformation.HighContrast || !DesktopWorkerWallpaper.InputDesktopIsDefault())
            return null;
        var thread = DesktopWallpaperLayer.GetWindowThreadProcessId(before.Shell, out var pid);
        if (thread == 0 || pid == 0 || pid != before.ShellPid || pid == (uint)Environment.ProcessId) return null;
        var token = DesktopWorkerWallpaper.DisplayToken(display);
        if (token is null) return null;
        try
        {
            using var explorer = Process.GetProcessById((int)pid);
            // Handle stays live during this verification. Start time + HWND/PID/thread
            // are revalidated immediately before the bounded request and during observation.
            _ = explorer.Handle;
            using var current = Process.GetCurrentProcess();
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            return explorer.SessionId == current.SessionId &&
                string.Equals(explorer.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase) && !explorer.HasExited &&
                DesktopWallpaperLayer.GetShellWindow() == before.Shell &&
                DesktopWallpaperLayer.GetWindowThreadProcessId(before.Shell, out uint again) == thread && again == pid
                ? new(before.Shell, pid, thread, explorer.StartTime.ToUniversalTime().Ticks, display, token, before.Target) : null;
        }
        catch (Exception ex) when (Expected(ex)) { return null; }
    }

    internal static Outcome RequestOnce(Target expected, CancellationToken token, Func<bool>? stillPermitted = null)
    {
        token.ThrowIfCancellationRequested();
        var before = DesktopWallpaperLayer.Observe(IntPtr.Zero, expected.Display);
        var after = before;
        bool sent = false;
        int win32Error = 0;
        Outcome Finish(string name) => new(name, sent, win32Error, before, after);
        if (!ScreenMatches(expected) || stillPermitted?.Invoke() == false) return Finish("context_changed");
        if (before.State == WallpaperLayerState.Ready && SameGeneration(expected)) return Finish("ready_existing");
        if (ConfirmableShell(expected.Display, before) != expected) return Finish("request_refused");
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return Finish("foreground_unavailable");

        using var requestLease = new Mutex(false, @"Local\NEXORA.ClassicDesktopLayer.Request.V20");
        bool acquired;
        try { acquired = requestLease.WaitOne(0); }
        catch (AbandonedMutexException) { requestLease.ReleaseMutex(); return Finish("previous_request_abandoned"); }
        if (!acquired) return Finish("another_request_in_progress");
        try
        {
            token.ThrowIfCancellationRequested();
            // Last check: no stale consent, changed generation, foreground switch, or
            // newly appeared/occupied candidate. No request on any other topology.
            after = DesktopWallpaperLayer.Observe(IntPtr.Zero, expected.Display);
            if (ConfirmableShell(expected.Display, after) != expected || GetForegroundWindow() != foreground ||
                !ScreenMatches(expected) || stillPermitted?.Invoke() == false)
                return Finish("context_changed");
            if (!SameGeneration(expected)) return Finish("shell_changed");
            token.ThrowIfCancellationRequested();

            // Existing NEXORA classic Explorer request; this shell protocol is NOT a
            // public Microsoft API. Never broadcast, resend, hide a foreign window,
            // query arbitrary HWNDs, restart Explorer or modify Windows wallpaper settings.
            sent = true;
            if (SendMessageTimeout(expected.Shell, 0x052C, (UIntPtr)0xD, (IntPtr)1, 0x22, 1000, out _) == IntPtr.Zero)
            {
                win32Error = Marshal.GetLastPInvokeError();
                after = DesktopWallpaperLayer.Observe(IntPtr.Zero, expected.Display);
                return Finish(win32Error == 1460 ? "request_timeout" : "request_failed");
            }

            var previous = default(DesktopWallpaperLayer.Observation);
            int stable = 0;
            for (int i = 0; i < 16; i++)
            {
                if (token.IsCancellationRequested) return Finish("cancelled_after_request");
                if (!SameGeneration(expected)) return Finish("shell_changed");
                if (GetForegroundWindow() != foreground || !ScreenMatches(expected) || stillPermitted?.Invoke() == false)
                    return Finish("context_changed");
                after = DesktopWallpaperLayer.Observe(IntPtr.Zero, expected.Display);
                if (after.State == WallpaperLayerState.Ready)
                {
                    bool unchanged = previous.State == WallpaperLayerState.Ready && previous.IconRoot == after.IconRoot &&
                        previous.Parent == after.Parent && previous.Bounds == after.Bounds && previous.Target == after.Target;
                    stable = unchanged ? stable + 1 : 1;
                    if (stable >= 6) return Finish("ready_after_request");
                }
                else stable = 0;
                previous = after;
                if (token.WaitHandle.WaitOne(100)) return Finish("cancelled_after_request");
            }
            return Finish("no_verified_layer");
        }
        catch (Exception ex) when (Expected(ex)) { return Finish(sent ? "observation_failed_after_request" : "preflight_unavailable"); }
        finally { requestLease.ReleaseMutex(); }
    }

    private static bool ScreenMatches(Target target) => DesktopWorkerWallpaper.InputDesktopIsDefault() &&
        Forms.Screen.AllScreens.SingleOrDefault(x => x.DeviceName == target.Display)?.Bounds == target.Bounds &&
        DesktopWorkerWallpaper.DisplayToken(target.Display) == target.DisplayToken;

    private static bool SameGeneration(Target target)
    {
        if (DesktopWallpaperLayer.GetShellWindow() != target.Shell ||
            DesktopWallpaperLayer.GetWindowThreadProcessId(target.Shell, out var pid) != target.Thread || pid != target.Pid)
            return false;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.StartTime.ToUniversalTime().Ticks == target.StartedUtc && !p.HasExited;
        }
        catch (Exception ex) when (Expected(ex)) { return false; }
    }

    internal static bool Expected(Exception ex) => ex is Win32Exception or InvalidOperationException or
        ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException or ExternalException or
        System.Security.SecurityException;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr receiver, uint message, UIntPtr w, IntPtr l, uint flags,
        uint timeout, out UIntPtr result);
}

public partial class MainWindow
{
    private bool shellPreparationAttempted;
    private CancellationTokenSource? shellPreparation;

    private async void PrepareDesktopWindowsLayer(object sender, RoutedEventArgs e)
    {
        if (!desktopAllowed || gaming || desktopSessionLocked || wallpaperSessions.Snapshot().Length > 0 || shellPreparation != null) return;
        var display = ScreenName;
        var screen = Forms.Screen.AllScreens.SingleOrDefault(x => x.DeviceName == display);
        if (screen is null)
        {
            BackgroundStatus.Text = TranslateStudio("Сначала выбери монитор.");
            return;
        }

        string ReadyMessage() => TranslateStudio("Слой Windows готов. Теперь можно установить обои.");
        string Unavailable() => TranslateStudio("Windows не предоставила свободный слой. Доступен предпросмотр.");
        try
        {
            var before = DesktopWallpaperLayer.Observe(IntPtr.Zero, display);
            if (before.State == WallpaperLayerState.Ready)
            { BackgroundStatus.Text = ReadyMessage(); return; }
            if (shellPreparationAttempted)
            {
                BackgroundStatus.Text = TranslateStudio("Запрос к Windows уже выполнялся. Автоматического повтора нет.");
                return;
            }
            var expected = DesktopLayerPreparation.ConfirmableShell(display, before);
            if (expected is null)
            {
                BackgroundStatus.Text = Unavailable() + " (" + before.State + ")";
                return;
            }
            if (liveBackdropReader.CaptureLiveBackdrop(screen.Bounds) is null)
            {
                BackgroundStatus.Text = TranslateStudio("Живые обои не запущены: текущий фон нельзя безопасно восстановить.");
                return;
            }
            if (MessageBox.Show(this, TranslateStudio("NEXORA один раз попросит Explorer подготовить слой за ярлыками. Windows может перестроить слои рабочего стола. Explorer не будет перезапущен, видео не запустится само. Продолжить?"),
                    "NEXORA", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (!IsVisible || gaming || desktopSessionLocked || wallpaperSessions.Snapshot().Length > 0 ||
                display != ScreenName || Forms.Screen.AllScreens.SingleOrDefault(x => x.DeviceName == display)?.Bounds != screen.Bounds)
                return;

            shellPreparationAttempted = true;
            using var request = new CancellationTokenSource();
            shellPreparation = request;
            PrepareWindowsLayer.IsEnabled = ApplyMedia.IsEnabled = false;
            BackgroundStatus.Text = TranslateStudio("Проверяем слой рабочего стола Windows…");
            try
            {
                var result = await Task.Run(() => DesktopLayerPreparation.RequestOnce(expected, request.Token));
                if (!IsLoaded || display != ScreenName) return;
                BackgroundStatus.Text = result.Ready ? ReadyMessage() : Unavailable() + " (" + result.Result + ")";
                log.Write("live_wallpaper_shell_layer_" + result.Result);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally
            {
                shellPreparation = null;
                if (!Dispatcher.HasShutdownStarted) UpdateMediaControls();
            }
        }
        catch (Exception ex) when (DesktopLayerPreparation.Expected(ex))
        { if (IsLoaded) BackgroundStatus.Text = Unavailable(); }
    }
}
