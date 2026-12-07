using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App
{
    private void StartDockShellWatch(string supplied, bool client)
    {
        if (!client && !DockProcessQa.IsHostedWindowsRunner ||
            client && (!Environment.UserInteractive || Forms.SystemInformation.TerminalServerSession ||
                !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045)))
        { Stop(2); return; }
        try
        {
            string target = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(client
                ? Path.GetTempPath()
                : Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? throw new InvalidOperationException()));
            string prefix = client ? "NEXORA-shell-client-" : "NEXORA-shell-watch-";
            if (!string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(target).StartsWith(prefix, StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed ||
                File.Exists(target) || Directory.Exists(target))
            { Stop(2); return; }
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) { Stop(2); return; }
            Directory.CreateDirectory(target);
            var store = new SettingsStore(target);
            var log = new LocalLog(target);
            log.Write("dock_shell_watch_started");
            var window = new MainWindow(store, log, store.Load(), false);
            MainWindow = window;
            window.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(async () =>
            {
                try
                {
                    await window.ObserveDockShellRestart(target, client);
                    Stop(0);
                }
                catch (Exception ex)
                {
                    log.Write("dock_shell_watch_failed_" + ex.GetType().Name);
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
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    private static uint CurrentShellOwner()
    {
        var shell = GetShellWindow();
        return shell != IntPtr.Zero && GetWindowThreadProcessId(shell, out uint pid) != 0 ? pid : 0;
    }

    private static void WriteShellEvidence(string path, string value)
    {
        using var output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        output.Write(value);
    }

    private static bool IsSameSessionExplorer(uint pid)
    {
        if (pid == 0 || pid > int.MaxValue) return false;
        try
        {
            using var self = Process.GetCurrentProcess();
            using var candidate = Process.GetProcessById((int)pid);
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            return candidate.SessionId == self.SessionId &&
                string.Equals(candidate.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return false; }
    }

    internal async Task ObserveDockShellRestart(string path, bool client)
    {
        uint original = CurrentShellOwner();
        if (!IsSameSessionExplorer(original)) throw new InvalidOperationException("No verified desktop Explorer is available.");
        CustomizerNav.IsChecked = true;
        DockToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var originalPanel = dock ?? throw new InvalidOperationException("Dock is not open.");
        string? display = dockDisplay;
        var originalWindow = new WindowInteropHelper(originalPanel).Handle;
        if (originalWindow == IntPtr.Zero || !IsWindowVisible(originalWindow) || !originalPanel.IsFirstEntry("files"))
            throw new InvalidOperationException("Dock is absent before restart.");

        WriteShellEvidence(Path.Combine(path, "ready.txt"), original.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var clock = Stopwatch.StartNew();
        uint replacement;
        do
        {
            await Task.Delay(150);
            replacement = CurrentShellOwner();
        } while ((replacement == original || !IsSameSessionExplorer(replacement)) &&
            clock.Elapsed < TimeSpan.FromSeconds(client ? 70 : 24));
        if (replacement == original || !IsSameSessionExplorer(replacement))
            throw new InvalidOperationException("A verified replacement Explorer was not observed.");

        await Task.Delay(550);
        if (CurrentShellOwner() != replacement || !ReferenceEquals(dock, originalPanel) ||
            new WindowInteropHelper(originalPanel).Handle != originalWindow ||
            !IsWindowVisible(originalWindow) || !originalPanel.IsVisible ||
            Forms.Screen.FromHandle(originalWindow).DeviceName != display ||
            !originalPanel.IsFirstEntry("files"))
            throw new InvalidOperationException("The same Dock did not survive the shell replacement.");
        DockToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (dock is not null || originalPanel.IsVisible)
            throw new InvalidOperationException("The launcher control stopped responding after Explorer restart.");
        if (client)
        {
            WriteShellEvidence(Path.Combine(path, "result.txt"),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    result = "observed-native-explorer-replacement",
                    previousShellPid = original, replacementShellPid = replacement,
                    sameDockWindow = true, sameDisplay = true, closedThroughDockButton = true
                }));
            return;
        }

        DockToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ExerciseDockTopologyReplay();
        if (!FocusDockSearch() || dock is not { } keyboardPanel)
            throw new InvalidOperationException("Dock keyboard entry did not activate search.");
        keyboardPanel.ExerciseKeyboardFocus();
        if (dock is not null || !DockToggle.IsKeyboardFocused)
            throw new InvalidOperationException("Closing the Dock with Escape did not return focus to its button.");
        WriteShellEvidence(Path.Combine(path, "result.txt"),
            "PASS: same Dock window survived the desktop shell PID replacement and closed through its real button; topology replay hid, recovered and closed the panel without a screen switch; explicit keyboard entry focused search, moved through available results, and restored launcher focus on Escape.");
    }
}
