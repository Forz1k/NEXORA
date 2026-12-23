using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App
{
    private void StartProfileRecoveryQa(string supplied, bool future, bool hosted)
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
        string scenario = future ? "future" : "backup";
        string phase = "prepare";
        try
        {
            string target = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            string name = Path.GetFileName(target);
            const string prefix = "NEXORA-profile-recovery-";
            if (!string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                !name.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name[prefix.Length..], "N", out _) ||
                File.Exists(target) || Directory.Exists(target) ||
                new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed)
            { Stop(2); return; }
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) { Stop(2); return; }

            Directory.CreateDirectory(target);
            var store = new SettingsStore(target);
            log = new LocalLog(target);
            var seeded = new Preferences { Theme = "Dark", Accent = "#7755AA", ReduceMotion = true };
            store.Save(seeded);
            string backup = store.FilePath + ".bak";
            byte[] baseline = File.ReadAllBytes(store.FilePath);
            File.Move(store.FilePath, backup);
            byte[] primary = future ? """{"schema":999,"unknown":{"value":true}}"""u8.ToArray() : """{"schema":1,"theme":"""u8.ToArray();
            using (var stream = new FileStream(store.FilePath, FileMode.CreateNew)) stream.Write(primary);

            phase = "startup";
            var read = store.Load();
            if (read.Status != (future ? SettingsStatus.NewerVersion : SettingsStatus.RestoredBackup) ||
                read.Value != (future ? new Preferences() : seeded))
                throw new InvalidOperationException();
            var proof = log;
            var window = new MainWindow(store, proof, read, false, isolatedQa: true)
            {
                Title = "NEXORA · тест восстановления профиля",
                ShowActivated = false,
                ShowInTaskbar = false,
                IsHitTestVisible = false
            };
            MainWindow = window;
            Func<bool>? guard = display is null ? () => window.IsLoaded : window.PlaceWallpaperQaWindow(display);
            if (guard is null) { proof.Write("profile_recovery_no_safe_window"); Stop(2); return; }
            window.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(() =>
            {
                try
                {
                    if (!guard()) throw new InvalidOperationException();
                    window.VerifyHostedProfileRecovery(future, seeded, primary, baseline, step => phase = step);
                    if (!guard()) throw new InvalidOperationException();
                    proof.Write("profile_recovery_" + scenario + "_verified");
                    Stop(0);
                }
                catch (Exception ex) { proof.Write("profile_recovery_" + scenario + "_failed_" + phase + "_" + ex.GetType().Name); Stop(1); }
            }), DispatcherPriority.ApplicationIdle);
            window.Show();
        }
        catch (Exception ex) { log?.Write("profile_recovery_" + scenario + "_failed_" + phase + "_" + ex.GetType().Name); Stop(2); }
    }
}

public partial class MainWindow
{
    internal void VerifyHostedProfileRecovery(bool future, Preferences seeded, byte[] original,
        byte[] backup, Action<string> phase)
    {
        string damaged = store.FilePath + ".damaged";
        bool FilesUnchanged() => File.ReadAllBytes(store.FilePath).SequenceEqual(original) &&
            File.ReadAllBytes(store.FilePath + ".bak").SequenceEqual(backup) && !File.Exists(damaged);
        phase("startup");
        if (!IsLoaded || !FilesUnchanged() || Notice.Visibility != Visibility.Visible || readOnly != future ||
            (future ? !Notice.Text.Contains("Сохранение недоступно", StringComparison.Ordinal) :
                prefs != seeded || DarkTheme.IsChecked != true || ReduceMotionCheck.IsChecked != true ||
                !Notice.Text.Contains("копия настроек", StringComparison.Ordinal)))
            throw new InvalidOperationException();

        phase("explicit_change");
        LooksNav.IsChecked = true;
        LightTheme.IsChecked = true;
        if (prefs.Theme != "Light") throw new InvalidOperationException();
        var result = store.Load();
        if (future)
        {
            if (result.Status != SettingsStatus.NewerVersion || !FilesUnchanged()) throw new InvalidOperationException();
            ModesNav.IsChecked = true;
            if (!ModesPage.IsVisible || ModeApply.IsEnabled || ModeUndo.IsEnabled || ModeImport.IsEnabled || ModeExport.IsEnabled)
                throw new InvalidOperationException();
        }
        else if (result.Status != SettingsStatus.Loaded ||
            result.Value != (seeded with { Theme = "Light" }) ||
            !File.ReadAllBytes(damaged).SequenceEqual(original) ||
            !File.ReadAllBytes(store.FilePath + ".bak").SequenceEqual(backup))
            throw new InvalidOperationException();
    }
}
