using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App : Application
{
    private Mutex? mutex;
    private bool ownsMutex;
    private Tray? tray;
    internal bool Exiting { get; private set; }
    internal bool ExperimentalWallpaper => false; // Preview-only in this integration candidate.

    protected override void OnStartup(StartupEventArgs e)
    {
#if NEXORA_PM_WATCH_QA
        if(e.Args is ["--qa-bounded-present-live-v1"]){_=RunBoundedPresentHosted();return;}
#endif
        // The independent worker never creates Studio or consumes its style dictionary.
        // Leave the theme available before every legacy/App.Startup handler as before.
        if (e.Args is not (["--desktop-worker-v19"] or ["--desktop-worker-v19-qa"]))
            Resources.MergedDictionaries.Add(new ResourceDictionary
                { Source = new Uri("/Nexora;component/Themes/LiquidAurora.xaml", UriKind.Relative) });
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() is "--qa-v20-wallpaper-layer" or "--qa-v20-prepare-wallpaper-layer")
        {
            bool prepare = e.Args is ["--qa-v20-prepare-wallpaper-layer", "--confirm-explorer-layer-secondary"];
            if ((!prepare && e.Args is not ["--qa-v20-wallpaper-layer"]) || !DesktopQaProfileV19.TryBind()) { Stop(2); return; }
            Stop(DesktopWallpaperLayerQaV20.Run(prepare));
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-v19-prepare-wallpaper-secondary")
        {
            Stop(e.Args.Length == 1 && DesktopQaProfileV19.TryBind()
                ? DesktopWallpaperFixtureV19.Prepare(DesktopQaProfileV19.Profile!, DesktopWorkerWidgets.PrepareSecondaryQa) : 2);
            return;
        }
        if (e.Args.FirstOrDefault() is "--desktop-studio-v19-qa" or "--desktop-worker-v19-qa")
        {
            if (e.Args.Length != 1 || !DesktopQaProfileV19.TryBind()) { Stop(2); return; }
            if (e.Args[0] == "--desktop-studio-v19-qa") { DesktopQaProfileV19.OpenStudio(this); return; }
        }
        if (e.Args.FirstOrDefault() is "--desktop-worker-v19" or "--desktop-worker-v19-qa")
        {
            if (e.Args.Length != 1) { Stop(2); return; }
            _ = RunNamedRuntimeQa(DesktopWorkerV19.Run);
            return;
        }
        if (e.Args.Contains("--qa-v18-static-wallpaper-secondary"))
        {
            if (e.Args is not ["--qa-v18-static-wallpaper-secondary", "--data-dir", var qaRoot,
                "--confirm-second-monitor-static-change", "--capture-synthetic-sample"])
            { Stop(2); return; }
            RunV18StaticWallpaperSecondary(qaRoot);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--qa-v17-gpu-snapshot")
        { Stop(e.Args.Length == 1 ? ProcessLoad.WriteGpuSnapshot() : 2); return; }
        if (e.Args is ["--qa-v20-care-worker"]) { Stop(NamedRuntimePilot.CheckCareWorkerHostedV20()); return; }
        if (e.Args.FirstOrDefault()=="--qa-v19-owned-diagnostics")
        {Stop(e.Args is ["--qa-v19-owned-diagnostics","--confirm-two-generated-files"] ? NativePilot.CheckOwnedLabHosted() : 2); return;}
        if (e.Args is ["--qa-native-v10"]) { Stop(NativePilot.RunHostedFixture()); return; }
        if (e.Args is ["--qa-native-v11-portable"]) { Stop(NativePilot.RunPortableFixture()); return; }
        if (e.Args.FirstOrDefault() is "--qa-isolated-plan-v17" or "--qa-isolated-plan-worker-v17")
        { Stop(NativePilot.RunIsolatedPlanV17(e.Args)); return; }
        if (e.Args.FirstOrDefault() == "--qa-plan-frame-v18")
        { Stop(NativePilot.RunPlanFrameV18(e.Args)); return; }
        if (e.Args is ["--qa-native-v13-runtime"])
        {
            _ = RunNamedRuntimeQa(NamedRuntimePilot.Qa);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-native-v13-lifecycle")
        {
            _ = RunNamedRuntimeQa(() => NamedRuntimePilot.QaLifecycle(e.Args));
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-native-v14-runtime-phase")
        {
            _ = RunNamedRuntimeQa(() => NamedRuntimePilot.QaV14HeadlessPhase(e.Args));
            return;
        }
        if (e.Args.FirstOrDefault() is "--qa-native-v17-active-runtime" or "--qa-native-v17-active-runtime-hour")
        {
            bool hour = e.Args is ["--qa-native-v17-active-runtime-hour", "--confirm-active-hour"];
            if (!hour && e.Args is not ["--qa-native-v17-active-runtime"]) { Stop(2); return; }
            _ = RunNamedRuntimeQa(() => NamedRuntimePilot.QaV17ActiveRuntime(hour));
            return;
        }
        if (e.Args is ["--qa-native-v16-active-runtime"])
        {
            _ = RunNamedRuntimeQa(NamedRuntimePilot.QaV16ActiveRuntime);
            return;
        }
        if (e.Args is ["--qa-v18-app-local-reopen"])
        { _ = RunNamedRuntimeQa(NamedRuntimePilot.QaV18AppLocalReopen); return; }
        if (e.Args is ["--qa-v20-desktop-control-child"])
        { _ = RunNamedRuntimeQa(NamedRuntimePilot.QaV20DesktopControlChild); return; }
        if (e.Args is ["--qa-v18-app-local-child"])
        { Stop(NamedRuntimePilot.QaV18AppLocalChild()); return; }
        if (e.Args is ["--qa-native-v15-session-tray"])
        {
            _ = RunNamedRuntimeQa(NamedRuntimePilot.QaV15SessionTray);
            return;
        }
        if (e.Args is ["--qa-native-v14-tray"])
        {
            _ = RunNamedRuntimeQa(NamedRuntimePilot.QaV14NativeTray);
            return;
        }
        if (e.Args is ["--qa-native-v17-owned-host-crash"]) { _ = RunNamedRuntimeQa(NamedRuntimePilot.QaV17HostCrash); return; }
        if (e.Args is ["--qa-game-signatures"]) { Stop(ProcessLease.CheckInstalledSigners()); return; }
        if (e.Args is ["--priority-guard"]) { Stop(ProcessLease.Guard()); return; }
        if (e.Args is ["--qa-priority-owned"]) { Stop(ProcessLease.CheckOwnedPriorityLifecycle()); return; }
        if (e.Args is ["--qa-priority-fixture"] or ["--qa-priority-fixture-expiry"])
        { Stop(ProcessLease.RunPriorityFixture(e.Args[0]=="--qa-priority-fixture-expiry")); return; }
        bool smoke = e.Args.Contains("--smoke-test");
        bool initialSecondaryQa = e.Args.Contains("--qa-widgets-secondary");
        bool restartQa = e.Args.Contains("--qa-widgets-secondary-reopen");
        bool secondaryQa = initialSecondaryQa || restartQa;
        bool layoutQa = e.Args.Contains("--qa-widget-layout");
        bool widgetQa = layoutQa || secondaryQa;
        bool isolated = smoke || widgetQa;
        int dataIndex = Array.IndexOf(e.Args, "--data-dir");
        if (e.Args.Contains("--qa-profile-crash-hosted") || e.Args.Contains("--qa-profile-crash-secondary"))
        {
            if (e.Args.Length != 4 || dataIndex != 2 ||
                e.Args[0] is not ("--qa-profile-crash-hosted" or "--qa-profile-crash-secondary") ||
                e.Args[1] is not ("hold" or "reopen") || !Path.IsPathFullyQualified(e.Args[3]))
            { Stop(2); return; }
            StartProfileCrashQa(e.Args[3], e.Args[1] == "reopen", e.Args[0] == "--qa-profile-crash-hosted");
            return;
        }
        if (e.Args.Contains("--qa-profile-recovery-hosted") || e.Args.Contains("--qa-profile-recovery-secondary"))
        {
            if (e.Args.Length != 4 || dataIndex != 2 ||
                e.Args[0] is not ("--qa-profile-recovery-hosted" or "--qa-profile-recovery-secondary") ||
                e.Args[1] is not ("backup" or "future") || !Path.IsPathFullyQualified(e.Args[3]))
            { Stop(2); return; }
            StartProfileRecoveryQa(e.Args[3], e.Args[1] == "future", e.Args[0] == "--qa-profile-recovery-hosted");
            return;
        }
        if (e.Args.Contains("--qa-audio-secondary"))
        {
            if (e.Args.Length != 3 || dataIndex != 1 || e.Args[0] != "--qa-audio-secondary" ||
                !Path.IsPathFullyQualified(e.Args[2]))
            { Stop(2); return; }
            StartLocalFeaturesQa(e.Args[2], hosted: false, audioOnly: true);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-desktop-clock-position-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartDesktopPositionHostedQa(fixture);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-independent-pair-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture,hosted:true,pairWorkerOnly:true);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-independent-playlist-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture,hosted:true,playlistWorkerOnly:true);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-independent-gif-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture,hosted:true,gifWorkerOnly:true);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-connect-launch-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted:true, connectLaunchOnly:true);
            return;
        }
        if (e.Args.FirstOrDefault() is "--qa-local-workflow-hosted" or "--qa-local-workflow-reopen")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted:true, localWorkflowOnly:true,localWorkflowReopen:e.Args[0]=="--qa-local-workflow-reopen");
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-smart-modes-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted:true, smartModesOnly:true);
            return;
        }
        if (e.Args.FirstOrDefault() is "--qa-aurora-workflow-hosted" or "--qa-aurora-workflow-cross-hosted")
        {
            bool cross=e.Args[0]=="--qa-aurora-workflow-cross-hosted";
            if(e.Args is not [_,"--data-dir",var fixture]||!Path.IsPathFullyQualified(fixture)||cross&&(!Console.IsInputRedirected||!Console.IsOutputRedirected)) {Stop(2);return;}
            StartLocalFeaturesQa(fixture,hosted:true,auroraWorkflowOnly:true,auroraWorkflowCross:cross);return;
        }
        if (e.Args.FirstOrDefault() == "--qa-aurora-appearance-cross-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture) || !Console.IsInputRedirected || !Console.IsOutputRedirected) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted:true, auroraAppearanceOnly:true, auroraAppearanceCross:true);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-aurora-appearance-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted: true, auroraAppearanceOnly:true);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-aurora-proposal-studio-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted: true, auroraProposalOnly: true);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-note-widget-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted: true, noteWidgetOnly: true);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-month-widget-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted: true, monthWidgetOnly: true);
            return;
        }
        if (e.Args.FirstOrDefault() == "--qa-static-import-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted: true, staticImportOnly: true);
            return;
        }
        if (e.Args.FirstOrDefault()=="--qa-liquid-reference-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture,hosted:true,referenceOnly:true);
            return;
        }
        if (e.Args.FirstOrDefault()=="--qa-clipboard-island-package-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture,hosted:true,clipboardIslandOnly:true);
            return;
        }
        if (e.Args.FirstOrDefault()=="--qa-reference-home-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture,hosted:true,homeOnly:true);
            return;
        }
        if (e.Args.FirstOrDefault()=="--qa-studio-scenes-hosted")
        {
            if (e.Args is not [_, "--data-dir", var fixture] || !Path.IsPathFullyQualified(fixture)) { Stop(2); return; }
            StartLocalFeaturesQa(fixture, hosted:true, scenesOnly:true);
            return;
        }
        if (e.Args.Contains("--qa-local-features-secondary") || e.Args.Contains("--qa-local-features-hosted"))
        {
            if (e.Args.Length != 3 || dataIndex != 1 || !Path.IsPathFullyQualified(e.Args[2]) ||
                e.Args[0] is not ("--qa-local-features-secondary" or "--qa-local-features-hosted"))
            { Stop(2); return; }
            StartLocalFeaturesQa(e.Args[2], e.Args[0] == "--qa-local-features-hosted");
            return;
        }
        if (e.Args.Contains("--qa-effects-operator"))
        {
            if (smoke || widgetQa || e.Args.Length != 3 || e.Args[0] != "--qa-effects-operator" || dataIndex != 1 ||
                !Path.IsPathFullyQualified(e.Args[2])) { Stop(2); return; }
            StartEffectsOperatorQa(e.Args[2]);
            return;
        }
        if (e.Args.Contains("--qa-wallpaper-secondary-video") || e.Args.Contains("--qa-wallpaper-secondary"))
        {
            bool video = e.Args[0] == "--qa-wallpaper-secondary-video";
            if (smoke || widgetQa || e.Args.Length != 3 ||
                e.Args[0] != (video ? "--qa-wallpaper-secondary-video" : "--qa-wallpaper-secondary") ||
                dataIndex != 1 || !Path.IsPathFullyQualified(e.Args[2])) { Stop(2); return; }
            StartWallpaperSecondaryQa(e.Args[2], video);
            return;
        }
        bool loadProbe = e.Args.Contains("--qa-effects-secondary-load");
        if (loadProbe || e.Args.Contains("--qa-effects-secondary"))
        {
            string flag = loadProbe ? "--qa-effects-secondary-load" : "--qa-effects-secondary";
            if (smoke || e.Args.Length != 3 || e.Args[0] != flag || dataIndex != 1 ||
                !Path.IsPathFullyQualified(e.Args[2])) { Stop(2); return; }
            StartEffectsSecondaryQa(e.Args[2], loadProbe);
            return;
        }
        bool effectsMotionProbe = e.Args.Contains("--qa-effects-motion");
        if (effectsMotionProbe && (!smoke || e.Args.Length != 4 || dataIndex != 2 ||
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
                Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows"))
        { Stop(2); return; }
        if ((dataIndex >= 0 && (!isolated || dataIndex + 1 >= e.Args.Length || !Path.IsPathFullyQualified(e.Args[dataIndex + 1]))) ||
            (widgetQa && (smoke || effectsMotionProbe || (layoutQa && secondaryQa) || (initialSecondaryQa && restartQa) ||
                e.Args.Length != 3 || dataIndex != 1 || e.Args[0] != (layoutQa ? "--qa-widget-layout" :
                    restartQa ? "--qa-widgets-secondary-reopen" : "--qa-widgets-secondary") ||
                (layoutQa && (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
                    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
                    Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows")) ||
                !(restartQa ? global::Nexora.App.MainWindow.IsPreparedWidgetRestartProfile(e.Args[dataIndex + 1])
                    : IsNewSecondaryQaFolder(e.Args[dataIndex + 1])))))
        {
            Shutdown(2);
            return;
        }
        if (!isolated)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045))
            {
                MessageBox.Show("NEXORA требует Windows 10 22H2 (сборка 19045) или новее.", "NEXORA");
                Shutdown(2);
                return;
            }
            mutex = new Mutex(initiallyOwned: true, @"Local\NEXORA.Foundation.v1", out ownsMutex);
            if (!ownsMutex)
            {
                // A fixed tray reopen may race the existing singleton. It must not
                // create a modal duplicate window or imply that navigation succeeded.
                if (!e.Args.Contains("--tray") && e.Args is not ["--runtime-v15-reopened"])
                    MessageBox.Show("NEXORA уже открыта. Найди её значок в области уведомлений.", "NEXORA");
                Shutdown();
                return;
            }
        }

        string directory = isolated ? (dataIndex >= 0 ? e.Args[dataIndex + 1] :
            Path.Combine(Path.GetTempPath(), $"NEXORA-smoke-{Guid.NewGuid():N}")) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXORA");
        var store = new SettingsStore(directory);
        var log = new LocalLog(directory);
        var previous = store.Load();
        log.Write(layoutQa ? "layout_qa_started" : restartQa ? "secondary_widget_restart_qa_started" :
            secondaryQa ? "secondary_widget_qa_started" : smoke ? "smoke_started" : "app_started");
        log.Write($"settings_{previous.Status}");
        try
        {
            var window = new MainWindow(store, log, previous, (smoke && !effectsMotionProbe) || e.Args.Contains("--safe-mode"));
            MainWindow = window;
            if (widgetQa)
            {
                if (secondaryQa && !window.PrepareSecondaryWidgetQa())
                {
                    log.Write("secondary_widget_qa_no_safe_monitor");
                    Stop(2);
                    return;
                }
                var timeout = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(8) };
                timeout.Tick += (_, _) => { timeout.Stop(); log.Write("secondary_widget_qa_timed_out"); Stop(1); };
                window.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(async () =>
                {
                    timeout.Stop();
                    try
                    {
                        if (layoutQa)
                        {
                            window.RunWidgetLayoutQa();
                            window.RunWidgetNotePrivacyQa();
                            window.RunFloatingClockQa();
                            window.RunWidgetTimerQa();
                        }
                        else if (restartQa) window.RunSecondaryWidgetRestartQa();
                        else await window.RunSecondaryWidgetQa();
                        log.Write(layoutQa ? "layout_qa_passed" : restartQa ? "secondary_widget_restart_qa_passed" : "secondary_widget_qa_passed");
                        Stop(0);
                    }
                    catch (Exception ex)
                    {
                        if (initialSecondaryQa) log.Write("secondary_widget_qa_phase_" + window.WidgetSecondaryQaPhase);
                        log.Write((layoutQa ? "layout_qa_failed_" : restartQa ? "secondary_widget_restart_qa_failed_" :
                            "secondary_widget_qa_failed_") + ex.GetType().Name);
                        Stop(1);
                    }
                }), DispatcherPriority.ApplicationIdle);
                timeout.Start();
                window.Show();
                return;
            }
            if (smoke)
            {
                window.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(async () =>
                {
                    try
                    {
                        if (effectsMotionProbe)
                        {
                            await window.RunEffectsMotionSmokeAsync(directory);
                            log.Write("effects_motion_hosted_verified");
                            log.Write("effects_probe_phase_audio_endpoint");
                            log.Write(await RunHostedAudioEndpointQaAsync(directory));
                            log.Write("effects_probe_phase_benchmark");
                            await window.RunEffectsBenchmarkAsync(directory, "windows-server-ci", hosted: true);
                            log.Write("effects_benchmark_hosted_verified");
                        }
                        else {
#if NEXORA_GAMING_MACHINE_QA
                            if(Environment.GetEnvironmentVariable("NEXORA_GAMING_MACHINE_PROOF")=="1")await window.VerifyMachineSummaryForSmokeAsync(directory);
#endif
                            window.RunSmoke();
                        }
                        log.Write("smoke_passed");
                        Stop(0);
                    }
                    catch (Exception ex)
                    {
                        log.Write("smoke_failed_" + ex.GetType().Name);
                        Stop(1);
                    }
                }), DispatcherPriority.ApplicationIdle);
            }
            else
            {
                try { tray = new Tray(window.Open, () => Stop(0)); }
                catch (Exception ex) { log.Write("tray_unavailable_" + ex.GetType().Name); }
                window.TrayAvailable = tray is not null;
            }
            if (e.Args is ["--runtime-v15-reopened"])
            {
                _ = window.AdoptExistingTrayAfterExplicitReopen();
                _ = window.ObserveVerifiedTrayCloseV19();
            }
            if (smoke || !e.Args.Contains("--tray") || tray is null) window.Show();
        }
        catch (Exception ex)
        {
            log.Write("startup_failed_" + ex.GetType().Name);
            if (!isolated) MessageBox.Show("Не удалось запустить NEXORA. Повтори запуск с параметром --safe-mode.", "NEXORA");
            Stop(1);
        }
    }

    private static bool IsNewSecondaryQaFolder(string supplied)
    {
        try
        {
            string target = Path.GetFullPath(supplied);
            string parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (new DriveInfo(Path.GetPathRoot(parent)!).DriveType != DriveType.Fixed) return false;
            for (DirectoryInfo? part = new(parent); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            return string.Equals(Path.GetDirectoryName(target), parent, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(target).StartsWith("NEXORA-widget-qa-", StringComparison.Ordinal) &&
                !File.Exists(target) && !Directory.Exists(target);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        { return false; }
    }

    private async System.Threading.Tasks.Task RunNamedRuntimeQa(Func<System.Threading.Tasks.Task<int>> fixture)
    {
        int result = 1;
        try { result = await fixture(); }
        catch (Exception ex) { Console.Error.WriteLine("Named Rust Runtime fixture: " + ex.GetType().Name); }
        finally { Stop(result); }
    }

    private void Stop(int code)
    {
        Exiting = true;
        Shutdown(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Exiting = true;
        tray?.Dispose();
        if (ownsMutex) mutex?.ReleaseMutex();
        mutex?.Dispose();
        FrameReader.Shutdown();
        DesktopQaProfileV19.Release();
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Exiting = true;
        base.OnSessionEnding(e);
    }
}
