using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Nexora.App;

internal static class DesktopLayerPreparation
{
    internal enum Result { Ready, ShellChanged, RequestFailed, NoLayer }

    internal static IntPtr ConfirmableShell()
    {
        if (!Environment.UserInteractive || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045) ||
            Environment.OSVersion.Version.Build != 19045 || Forms.SystemInformation.TerminalServerSession)
            return IntPtr.Zero;
        IntPtr shell = GetShellWindow();
        var name = new StringBuilder(32);
        if (shell == IntPtr.Zero || DesktopWidgetHost.IconRoot() != shell || !IsWindowVisible(shell) ||
            GetClassName(shell, name, name.Capacity) == 0 || name.ToString() != "Progman" ||
            GetWindowThreadProcessId(shell, out uint pid) == 0)
            return IntPtr.Zero;
        try
        {
            using var explorer = Process.GetProcessById((int)pid);
            using var current = Process.GetCurrentProcess();
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            return explorer.SessionId == current.SessionId &&
                string.Equals(explorer.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase) &&
                GetShellWindow() == shell ? shell : IntPtr.Zero;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return IntPtr.Zero;
        }
    }

    internal static Result RequestOnce(IntPtr expected, string display, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected == IntPtr.Zero || expected != ConfirmableShell() ||
            !Forms.Screen.AllScreens.Any(x => x.DeviceName == display))
            return Result.ShellChanged;
        if (DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, display).Parent != IntPtr.Zero) return Result.Ready;
        token.ThrowIfCancellationRequested();

        // Classic Explorer's undocumented WorkerW request, observed on Windows 10 19045.
        // Never broadcast it, retry it automatically, hide a foreign window, or restart Explorer.
        if (GetShellWindow() != expected) return Result.ShellChanged;
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return Result.ShellChanged;
        if (SendMessageTimeout(expected, 0x052C, (UIntPtr)0xD, (IntPtr)1, 0x22, 1000, out _) == IntPtr.Zero)
            return Result.RequestFailed;
        var last = DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, display);
        int stable = 0;
        for (int i = 0; i < 15; i++)
        {
            token.ThrowIfCancellationRequested();
            if (GetShellWindow() != expected) return Result.ShellChanged;
            if (GetForegroundWindow() != foreground) return Result.ShellChanged;
            var current = DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, display);
            stable = current.Parent != IntPtr.Zero && current == last ? stable + 1 : 0;
            if (stable >= 6) return Result.Ready;
            last = current;
            if (token.WaitHandle.WaitOne(100)) token.ThrowIfCancellationRequested();
        }
        return Result.NoLayer;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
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
        if (DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, display).Parent != IntPtr.Zero)
        {
            BackgroundStatus.Text = ReadyMessage();
            return;
        }
        if (shellPreparationAttempted)
        {
            BackgroundStatus.Text = TranslateStudio("Запрос к Windows уже выполнялся. Автоматического повтора нет.");
            return;
        }
        var expected = DesktopLayerPreparation.ConfirmableShell();
        if (expected == IntPtr.Zero)
        {
            BackgroundStatus.Text = TranslateStudio("Не удалось подтвердить подходящий рабочий стол Explorer. Доступен предпросмотр.");
            return;
        }
        try
        {
            if (liveBackdropReader.CaptureLiveBackdrop(screen.Bounds) is null)
            {
                BackgroundStatus.Text = TranslateStudio("Живые обои не запущены: текущий фон нельзя безопасно восстановить.");
                return;
            }
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is ExternalException)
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
            var result = await Task.Run(() => DesktopLayerPreparation.RequestOnce(expected, display, request.Token));
            if (!IsLoaded || display != ScreenName) return;
            BackgroundStatus.Text = result == DesktopLayerPreparation.Result.Ready ? ReadyMessage() :
                TranslateStudio("Windows не предоставила свободный слой. Доступен предпросмотр.");
            log.Write(result == DesktopLayerPreparation.Result.Ready ? "live_wallpaper_shell_layer_ready" : "live_wallpaper_shell_layer_unavailable");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            shellPreparation = null;
            if (!Dispatcher.HasShutdownStarted) UpdateMediaControls();
        }
    }
}
