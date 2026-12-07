using System;
using System.IO;
using System.Linq;
using System.Windows.Interop;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App
{
    private void StartDockPlacementQa(string supplied, bool singleDisplay)
    {
        string directory;
        try
        {
            directory = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
            if (!string.Equals(Path.GetDirectoryName(directory), temp, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(directory).StartsWith("NEXORA-dock-qa-", StringComparison.Ordinal) ||
                Directory.Exists(directory) || File.Exists(directory) ||
                new DriveInfo(Path.GetPathRoot(directory)!).DriveType != DriveType.Fixed)
            { Stop(2); return; }
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) { Stop(2); return; }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        { Stop(2); return; }

        if (Forms.SystemInformation.TerminalServerSession) { Stop(2); return; }
        var displays = Forms.Screen.AllScreens;
        var candidates = displays.Where(x => x.Primary == singleDisplay).ToArray();
        if (candidates.Length != 1 || (singleDisplay && displays.Length != 1)) { Stop(2); return; }
        var screen = candidates[0];
        string placement = singleDisplay ? "only local display (single-display subset)" : "secondary display";
        var foreground = DockPlacement.GetForegroundWindow();
        if (foreground == IntPtr.Zero) { Stop(2); return; }
        string? selected = null;
        var orderStore = new DockOrderStore(Path.Combine(directory, "dock"));
        var panel = new DockWindow(launch: id => { selected = id; return true; }, orderStore: orderStore)
            { IsHitTestVisible = false };
        var timeout = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(8) };
        timeout.Tick += (_, _) => { timeout.Stop(); Stop(1); };
        panel.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(() =>
        {
            timeout.Stop();
            try
            {
                var hwnd = new WindowInteropHelper(panel).Handle;
                var area = screen.WorkingArea;
                if (!DockPlacement.Fit(panel, screen.DeviceName) || !DockPlacement.GetWindowRect(hwnd, out var r) ||
                    Forms.Screen.FromHandle(hwnd).DeviceName != screen.DeviceName || r.Left < area.Left || r.Top < area.Top ||
                    r.Right > area.Right || Math.Abs(r.Bottom - (area.Bottom - 12)) > 1 || panel.IsActive ||
                    panel.Topmost || panel.ShowInTaskbar || DockPlacement.GetForegroundWindow() != foreground)
                    throw new InvalidOperationException("Second-screen placement or activation guard failed.");
                if (DockWindow.Resolve("note") is not { } localPath || !File.Exists(localPath) ||
                    DockWindow.Resolve("notepad.exe /bogus") is not null)
                    throw new InvalidOperationException("Expected fixed local app entry is unavailable.");
                panel.ExerciseSearch("note");
                WindowsSettingsLinks.VerifyButtonRouting();
                if (selected != "note" || DockPlacement.GetForegroundWindow() != foreground)
                    throw new InvalidOperationException("Dock click did not dispatch without activation.");
                panel.ExerciseOrder();
                if (!panel.IsFirstEntry("note") || orderStore.Load()[0] != "note")
                    throw new InvalidOperationException("Dock click did not reorder the displayed buttons.");
                panel.Close();
                var reopened = new DockWindow(launch: _ => false, orderStore: orderStore) { IsHitTestVisible = false };
                try
                {
                    if (!DockPlacement.Fit(reopened, screen.DeviceName))
                        throw new InvalidOperationException("The reopened dock did not fit.");
                    reopened.Show();
                    if (!reopened.IsFirstEntry("note") || DockPlacement.GetForegroundWindow() != foreground)
                        throw new InvalidOperationException("The saved order or activation guard failed on reopen.");
                    reopened.ExerciseOrder(reset: true);
                    if (!reopened.IsFirstEntry("files") || !orderStore.Load().SequenceEqual(DockCatalog.DefaultOrder()))
                        throw new InvalidOperationException("The default order was not restored.");
                }
                finally { reopened.Close(); }
                if (DockPlacement.GetForegroundWindow() != foreground)
                    throw new InvalidOperationException("Dock closure changed foreground.");
                Directory.CreateDirectory(directory);
                using (var proof = new StreamWriter(new FileStream(Path.Combine(directory, "dock-result.txt"), FileMode.CreateNew)))
                    proof.Write($"PASS: optional dock opened and closed on {placement}; local Notepad target, search and click routing verified; order changed, reopened and reset; Settings button routing verified without opening Windows Settings; foreground unchanged; external application not launched.");
                Stop(0);
            }
            catch (Exception) { Stop(1); }
        }), DispatcherPriority.ApplicationIdle);
        if (!DockPlacement.Fit(panel, screen.DeviceName)) { Stop(2); return; }
        timeout.Start();
        panel.Show();
    }
}
