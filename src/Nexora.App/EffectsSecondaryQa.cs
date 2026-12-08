using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App
{
    private void StartEffectsSecondaryQa(string supplied, bool loadProbe)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045) || Forms.SystemInformation.TerminalServerSession)
        { Stop(2); return; }
        try
        {
            string target = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (!string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(target).StartsWith("NEXORA-effects-secondary-", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed ||
                File.Exists(target) || Directory.Exists(target))
            { Stop(2); return; }
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) { Stop(2); return; }

            var display = Forms.Screen.AllScreens.Where(x => !x.Primary).ToArray();
            if (display.Length != 1) { Stop(2); return; }
            Directory.CreateDirectory(target);
            var store = new SettingsStore(target);
            var log = new LocalLog(target);
            var window = new MainWindow(store, log, store.Load(), false)
                { ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false };
            MainWindow = window;
            if (!window.PlaceEffectsSecondaryProbe(display[0])) { Stop(2); return; }
            window.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(async () =>
            {
                try
                {
                    await window.RunEffectsBenchmarkAsync(target, "windows-client-secondary-monitor", hosted: false, longSample: loadProbe);
                    Stop(0);
                }
                catch (Exception ex)
                {
                    log.Write("secondary_effects_qa_phase_" + window.EffectsSecondaryQaPhase);
                    log.Write("secondary_effects_qa_guard_" + window.EffectsSecondaryQaGuard);
                    log.Write("secondary_effects_failed_" + ex.GetType().Name);
                    Stop(1);
                }
            }), DispatcherPriority.ApplicationIdle);
            window.Show();
        }
        catch (Exception) { Stop(2); }
    }
}

public partial class MainWindow
{
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();

    internal string EffectsSecondaryQaGuard { get; private set; } = "not-checked";
    internal string EffectsSecondaryQaPhase { get; private set; } = "startup";

    internal bool PlaceEffectsSecondaryProbe(Forms.Screen display)
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || display.Primary) return false;
        var area = display.WorkingArea;
        if (area.Width < 680 || area.Height < 620) return false;
        IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
        int width = Math.Min(1120, area.Width);
        int height = Math.Min(730, area.Height);
        int left = area.Left + (area.Width - width) / 2;
        int top = area.Top + (area.Height - height) / 2;
        if (!SetWindowPos(hwnd, IntPtr.Zero, left, top, width, height, 0x0014) ||
            Forms.Screen.FromHandle(hwnd).DeviceName != display.DeviceName || GetForegroundWindow() != foreground)
            return false;
        effectsNonactivatingGuard = () =>
        {
            EffectsSecondaryQaGuard = IsActive || ShowInTaskbar || GetForegroundWindow() != foreground ? "foreground-guard" :
                Forms.Screen.FromHandle(hwnd).DeviceName != display.DeviceName ? "display-guard" :
                !IsWithinWorkArea() ? "work-area-guard" : "window-ok";
            return EffectsSecondaryQaGuard == "window-ok";
        };
        return true;
    }
}
