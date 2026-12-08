using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App
{
    private void StartProfileCrashQa(string supplied, bool reopen, bool hosted)
    {
        if (hosted ? Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" :
            Environment.OSVersion.Version.Build != 19045 || Forms.SystemInformation.TerminalServerSession)
        { Stop(2); return; }
        Forms.Screen? display = null;
        if (!hosted)
        {
            var screens = Forms.Screen.AllScreens.Where(x => !x.Primary).ToArray();
            if (screens.Length != 1 || screens[0].WorkingArea.Width < 680 || screens[0].WorkingArea.Height < 620)
            { Stop(2); return; }
            display = screens[0];
        }

        LocalLog? log = null;
        string phase = reopen ? "reopen" : "hold";
        try
        {
            string target = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            string name = Path.GetFileName(target);
            const string prefix = "NEXORA-owned-crash-";
            if (!string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                !name.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name[prefix.Length..], "N", out _) ||
                new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed)
            { Stop(2); return; }
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) { Stop(2); return; }
            string proofPath = Path.Combine(target, "committed.ready");
            if (reopen)
            {
                if (!Directory.Exists(target) || (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0 ||
                    !File.Exists(proofPath)) { Stop(2); return; }
                var present = Directory.EnumerateFileSystemEntries(target)
                    .Select(x => new FileInfo(x)).ToArray();
                string[] expected = ["committed.ready", "nexora.log", "settings.json", "settings.json.bak"];
                if (!present.Select(x => x.Name).Order(StringComparer.Ordinal).SequenceEqual(expected) ||
                    present.Any(x => (x.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0))
                { Stop(2); return; }
            }
            else
            {
                if (File.Exists(target) || Directory.Exists(target)) { Stop(2); return; }
                Directory.CreateDirectory(target);
            }
            var store = new SettingsStore(target);
            log = new LocalLog(target);
            var prior = new Preferences { Theme = "Dark", Accent = "#7755AA", ReduceMotion = true };
            var committed = prior with { Theme = "Light" };
            if (!reopen) store.Save(prior);
            var read = store.Load();
            if (read.Status != SettingsStatus.Loaded || read.Value != (reopen ? committed : prior))
                throw new InvalidOperationException();
            var proof = log;
            var window = new MainWindow(store, proof, read, false, isolatedQa: true)
            {
                Title = "NEXORA · тест прерывания процесса",
                ShowActivated = false,
                ShowInTaskbar = false,
                IsHitTestVisible = false
            };
            MainWindow = window;
            Func<bool>? guard = display is null ? () => window.IsLoaded : window.PlaceWallpaperQaWindow(display);
            if (guard is null) { proof.Write("profile_crash_no_safe_window"); Stop(2); return; }
            window.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(() =>
            {
                try
                {
                    if (!guard()) throw new InvalidOperationException();
                    if (!reopen)
                    {
                        window.CommitHostedCrashFixture();
                        if (store.Load() != new SettingsRead(committed, SettingsStatus.Loaded))
                            throw new InvalidOperationException();
                        if (!guard()) throw new InvalidOperationException();
                        proof.Write("profile_crash_committed");
                        string pending = proofPath + ".tmp";
                        using (var stream = new FileStream(pending, FileMode.CreateNew))
                        {
                            using var writer = new StreamWriter(stream);
                            writer.Write(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                        }
                        File.Move(pending, proofPath);
                        // No graceful close: wait for the hosted driver to end only this owned process.
                        return;
                    }
                    if (!window.HasHostedCrashFixture(committed) || !guard()) throw new InvalidOperationException();
                    proof.Write("profile_crash_reopened_verified");
                    Stop(0);
                }
                catch (Exception ex) { proof.Write("profile_crash_" + phase + "_failed_" + ex.GetType().Name); Stop(1); }
            }), DispatcherPriority.ApplicationIdle);
            window.Show();
        }
        catch (Exception ex) { log?.Write("profile_crash_" + phase + "_failed_" + ex.GetType().Name); Stop(2); }
    }
}

public partial class MainWindow
{
    internal void CommitHostedCrashFixture()
    {
        LooksNav.IsChecked = true;
        LightTheme.IsChecked = true;
        if (prefs.Theme != "Light" || readOnly) throw new InvalidOperationException();
    }

    internal bool HasHostedCrashFixture(Preferences expected) =>
        IsLoaded && !safeMode && !readOnly && prefs == expected && LightTheme.IsChecked == true;
}
