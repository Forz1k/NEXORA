using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private HwndSource? widgetShellEvents;
    private uint widgetTaskbarCreated;
    private DispatcherTimer? widgetShellTimer;
    private readonly DesktopWidgetShellPulse widgetShellPolicy = new();

    private bool MayRefreshAppliedWidgetShell =>
        desktopAllowed && desktopWidgetsReady && !safeMode && !readOnly &&
        !gaming && !desktopSessionLocked && activeLayout.Length > 0;

    private void InitializeDesktopWidgetShellNotifications()
    {
        if (!desktopAllowed || !desktopWidgetsReady) return;
        SourceInitialized += AttachDesktopWidgetShellNotifications;
        Closed += (_, _) =>
        {
            SourceInitialized -= AttachDesktopWidgetShellNotifications;
            widgetShellTimer?.Stop();
            widgetShellTimer = null;
            if (widgetShellEvents is { IsDisposed: false } source)
                source.RemoveHook(DesktopWidgetShellMessage);
            widgetShellEvents = null;
            widgetTaskbarCreated = 0;
        };
    }

    private void AttachDesktopWidgetShellNotifications(object? sender, EventArgs e)
    {
        if (widgetShellEvents is not null || !desktopAllowed || !desktopWidgetsReady) return;
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (source is null) return;
        uint message = RegisterDesktopWidgetWindowMessage("TaskbarCreated");
        if (message is < 0xC000 or > 0xFFFF) return;
        // Best effort: existing display subscription and bounded recovery continue if
        // the native broadcast cannot be registered. No Explorer launch or settings.
        try
        {
            source.AddHook(DesktopWidgetShellMessage);
            widgetShellEvents = source;
            widgetTaskbarCreated = message;
        }
        catch (InvalidOperationException) { }
    }

    private IntPtr DesktopWidgetShellMessage(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam, ref bool handled)
    {
        if (!widgetShellPolicy.TryQueue(message, widgetTaskbarCreated, Environment.TickCount64,
            MayRefreshAppliedWidgetShell, widgetShellTimer?.IsEnabled == true))
            return IntPtr.Zero;
        if (widgetShellTimer is null)
        {
            widgetShellTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(DesktopWidgetShellPulse.DelayMilliseconds)
            };
            widgetShellTimer.Tick += (_, _) =>
            {
                widgetShellTimer?.Stop();
                if (!MayRefreshAppliedWidgetShell) return;
                // The old rendering host must prove the same parent and bounds;
                // if it fails, its ordinary retirement/recovery path owns reattachment.
                if (desktopWidgets is DesktopWidgetHost host) host.RequestGeometryRefresh();
                else ScheduleRecovery();
            };
        }
        widgetShellTimer.Start();
        return IntPtr.Zero; // Do not swallow a shell message other handlers might use.
    }

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint RegisterDesktopWidgetWindowMessage(string message);
}
