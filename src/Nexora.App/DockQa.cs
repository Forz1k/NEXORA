using System;
using System.IO;
using System.Linq;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App
{
    private void StartDockSecondaryQa(string supplied)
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

        var others = Forms.Screen.AllScreens.Where(x => !x.Primary).ToArray();
        if (Forms.SystemInformation.TerminalServerSession || others.Length != 1) { Stop(2); return; }
        var screen = others[0];
        var foreground = DockPlacement.GetForegroundWindow();
        if (foreground == IntPtr.Zero) { Stop(2); return; }
        string? selected = null;
        var panel = new DockWindow(launch: id => { selected = id; return true; }) { IsHitTestVisible = false };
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
                if (selected != "note" || DockPlacement.GetForegroundWindow() != foreground)
                    throw new InvalidOperationException("Dock click did not dispatch without activation.");
                panel.Close();
                if (DockPlacement.GetForegroundWindow() != foreground)
                    throw new InvalidOperationException("Dock closure changed foreground.");
                Directory.CreateDirectory(directory);
                using (var proof = new StreamWriter(new FileStream(Path.Combine(directory, "dock-result.txt"), FileMode.CreateNew)))
                    proof.Write("PASS: optional dock opened and closed on secondary display; local Notepad target, search and click routing verified; foreground unchanged; external application not launched.");
                Stop(0);
            }
            catch (Exception) { Stop(1); }
        }), DispatcherPriority.ApplicationIdle);
        if (!DockPlacement.Fit(panel, screen.DeviceName)) { Stop(2); return; }
        timeout.Start();
        panel.Show();
    }
}
