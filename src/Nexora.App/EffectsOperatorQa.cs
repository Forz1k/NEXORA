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
    private void StartEffectsOperatorQa(string supplied)
    {
        if (Environment.OSVersion.Version.Build != 19045 || Forms.SystemInformation.TerminalServerSession)
        { Stop(2); return; }
        try
        {
            string target = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (!string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(target).StartsWith("NEXORA-effects-operator-", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed ||
                File.Exists(target) || Directory.Exists(target))
            { Stop(2); return; }
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) { Stop(2); return; }

            var displays = Forms.Screen.AllScreens.Where(x => !x.Primary).ToArray();
            if (displays.Length != 1 || displays[0].WorkingArea.Width < 680 || displays[0].WorkingArea.Height < 620)
            { Stop(2); return; }
            Directory.CreateDirectory(target);
            var store = new SettingsStore(target);
            var log = new LocalLog(target);
            var window = new MainWindow(store, log, store.Load(), false)
                { Title = "NEXORA · тест полноэкранного режима", ShowActivated = false };
            MainWindow = window;
            if (!window.PlaceOperatorEffectsWindow(displays[0])) { Stop(2); return; }
            window.ContentRendered += (_, _) => window.ObserveOperatorEffects(displays[0], log, Stop);
            window.Show();
        }
        catch (Exception) { Stop(2); }
    }
}

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct OperatorPoint { public int X, Y; }
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out WindowRect bounds);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr window, ref OperatorPoint point);

    internal bool PlaceOperatorEffectsWindow(Forms.Screen display)
    {
        ContentRendered -= CenterFirstRender;
        var foreground = GetForegroundWindow();
        var area = display.WorkingArea;
        int width = Math.Min(1040, area.Width - 16), height = Math.Min(740, area.Height - 16);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        return foreground != IntPtr.Zero && SetWindowPos(handle, IntPtr.Zero,
            area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2,
            width, height, 0x0014) && GetForegroundWindow() == foreground && IsWithinWorkArea() &&
            Forms.Screen.FromHandle(handle).DeviceName == display.DeviceName;
    }

    private bool OtherFullscreenClient()
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero || handle == GetShellWindow() || !IsWindowVisible(handle) ||
            GetWindowThreadProcessId(handle, out uint pid) == 0 || pid == (uint)Environment.ProcessId ||
            !GetClientRect(handle, out var client))
            return false;
        OperatorPoint start = new() { X = client.Left, Y = client.Top };
        OperatorPoint end = new() { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(handle, ref start) || !ClientToScreen(handle, ref end)) return false;
        var screen = Forms.Screen.FromHandle(handle).Bounds;
        return PlaybackGuard.CoversMonitor(new(start.X, start.Y, end.X, end.Y),
            new(screen.Left, screen.Top, screen.Right, screen.Bottom));
    }

    internal void ObserveOperatorEffects(Forms.Screen display, LocalLog log, Action<int> finish)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var area = display.WorkingArea;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var evidence = new EffectsOperatorWitness();
        var observer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        string? announced = null;
        EffectsNav.IsChecked = true;
        EffectPreset.SelectedIndex = 3;
        PageSubtitle.Text = "На втором экране запусти анимацию. Затем открой полноэкранное окно, подожди 2 секунды и вернись сюда.";
        observer.Tick += (_, _) =>
        {
            if (clock.Elapsed.TotalSeconds > 100)
            {
                End(1, "timed-out-" + evidence.Stage.ToString().ToLowerInvariant());
                return;
            }
            var current = Forms.Screen.FromHandle(handle);
            if (!EffectsPage.IsVisible || current.Primary || current.DeviceName != display.DeviceName ||
                current.WorkingArea != area || !IsWithinWorkArea())
            {
                End(1, "display-or-route-changed");
                return;
            }
            evidence.Observe(IsActive, EffectRunning, OtherFullscreenClient());
            string stage = evidence.Stage.ToString().ToLowerInvariant();
            if (stage != announced)
            {
                announced = stage;
                log.Write("effects_operator_stage_" + stage);
            }
            if (evidence.Stage == EffectsOperatorStage.Passed) End(0, "verified");
            else if (evidence.Stage == EffectsOperatorStage.Failed) End(1, "unexpected-motion-state");
        };
        Closed += (_, _) => observer.Stop();
        observer.Start();

        void End(int code, string reason)
        {
            observer.Stop();
            StopEffects();
            log.Write("effects_operator_outcome_" + reason);
            finish(code);
        }
    }
}
