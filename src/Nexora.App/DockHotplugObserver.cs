using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App
{
    private async Task RunClientDockHotplugObserver(string supplied)
    {
        try
        {
            string target = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (!string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(target).StartsWith("NEXORA-dock-hotplug-", StringComparison.Ordinal) ||
                File.Exists(target) || Directory.Exists(target) ||
                Forms.SystemInformation.TerminalServerSession)
            { Stop(2); return; }
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) { Stop(2); return; }
            if (new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed)
            { Stop(2); return; }

            Directory.CreateDirectory(target);
            var store = new SettingsStore(target);
            var log = new LocalLog(target);
            var window = new MainWindow(store, log, store.Load(), false);
            MainWindow = window;
            try
            {
                await window.ObserveClientDockHotplug(target);
                Stop(0);
            }
            catch (Exception ex)
            {
                log.Write("dock_client_hotplug_unverified_" + ex.GetType().Name);
                Stop(1);
            }
        }
        catch (Exception) { Stop(2); }
    }
}

public partial class MainWindow
{
    internal async Task ObserveClientDockHotplug(string directory)
    {
        var before = Forms.Screen.AllScreens;
        var primary = before.Single(screen => screen.Primary);
        var secondary = before.Single(screen => !screen.Primary);
        var foreground = DockPlacement.GetForegroundWindow();
        if (foreground == IntPtr.Zero || secondary.WorkingArea.Width < 680 || secondary.WorkingArea.Height < 400)
            throw new InvalidOperationException("The secondary display is not suitable for observation.");

        ContentRendered -= CenterFirstRender;
        ShowActivated = false;
        ShowInTaskbar = false;
        var area = secondary.WorkingArea;
        // The dashboard stays hidden; its HWND only guides the real Dock button to the secondary monitor.
        var host = new WindowInteropHelper(this).EnsureHandle();
        if (!SetWindowPos(host, IntPtr.Zero, area.Left, area.Top, 640, 380, 0x0014) ||
            Forms.Screen.FromHandle(host).DeviceName != secondary.DeviceName)
            throw new InvalidOperationException("The observer could not select the secondary display.");

        ToggleDock(this, new RoutedEventArgs());
        var panel = dock ?? throw new InvalidOperationException("The real launcher did not open.");
        var hwnd = new WindowInteropHelper(panel).Handle;
        if (!panel.IsVisible || Forms.Screen.FromHandle(hwnd).DeviceName != secondary.DeviceName ||
            dockDisplay != secondary.DeviceName || DockPlacement.GetForegroundWindow() != foreground)
            throw new InvalidOperationException("The Dock was not safely opened on the secondary display.");

        WriteShellEvidence(Path.Combine(directory, "dock-hotplug-ready.txt"), "READY: Dock visible on secondary display; tester may unplug it.");
        var deadline = Stopwatch.StartNew();
        bool observedDisconnect = false;
        bool observedClose = false;
        long? removedAt = null;
        while (deadline.Elapsed < TimeSpan.FromSeconds(110))
        {
            await Task.Delay(150);
            var current = Forms.Screen.AllScreens;
            var currentPrimary = current.SingleOrDefault(screen => screen.Primary);
            if (currentPrimary is null || currentPrimary.DeviceName != primary.DeviceName ||
                currentPrimary.Bounds != primary.Bounds)
                throw new InvalidOperationException("The primary display identity or geometry changed.");

            bool secondaryPresent = current.Any(screen => !screen.Primary && screen.DeviceName == secondary.DeviceName);
            if (!observedDisconnect && current.Length == 1 && !secondaryPresent)
            {
                observedDisconnect = true;
                removedAt = deadline.ElapsedMilliseconds;
            }
            if (observedDisconnect && !observedClose && dock is null && !panel.IsVisible)
            {
                if (current.Length != 1 || removedAt is null || deadline.ElapsedMilliseconds - removedAt.Value > 4500)
                    throw new InvalidOperationException("No bounded Dock closure was observed before reconnection.");
                observedClose = true;
                WriteShellEvidence(Path.Combine(directory, "dock-hotplug-detached.txt"), "OBSERVED: secondary missing and Dock closed; tester may reconnect it.");
            }
            if (observedClose && current.Length == 2 && secondaryPresent)
            {
                await Task.Delay(1700);
                var restored = Forms.Screen.AllScreens;
                if (restored.Count(screen => screen.Primary && screen.DeviceName == primary.DeviceName && screen.Bounds == primary.Bounds) != 1 ||
                    restored.Count(screen => !screen.Primary && screen.DeviceName == secondary.DeviceName) != 1 ||
                    dock is not null || panel.IsVisible)
                    throw new InvalidOperationException("A reconnection moved the primary or reopened the old Dock.");
                WriteShellEvidence(Path.Combine(directory, "dock-hotplug-result.txt"),
                    "PASS: native secondary disconnected and reconnected; same primary geometry; Dock closed without reopening.");
                return;
            }
        }
        throw new TimeoutException("No confirmed native disconnect and reconnection sequence.");
    }
}
