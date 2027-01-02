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
    private void StartLocalFeaturesQa(string supplied, bool hosted, bool audioOnly = false, bool scenesOnly = false, bool staticImportOnly = false, bool monthWidgetOnly = false, bool auroraProposalOnly = false, bool noteWidgetOnly = false, bool auroraAppearanceOnly = false, bool auroraAppearanceCross = false, bool connectLaunchOnly = false, bool smartModesOnly = false, bool gifWorkerOnly = false, bool localWorkflowOnly = false, bool playlistWorkerOnly = false, bool localWorkflowReopen=false,bool pairWorkerOnly=false,bool auroraWorkflowOnly=false,bool auroraWorkflowCross=false,bool referenceOnly=false,bool homeOnly=false,bool clipboardIslandOnly=false)
    {
        if (hosted ? Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" :
            Environment.OSVersion.Version.Build != 19045 || Forms.SystemInformation.TerminalServerSession)
        { Stop(2); return; }

        if(pairWorkerOnly&&(!hosted||Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"||
            Environment.GetEnvironmentVariable("GITHUB_REF") is not ("refs/heads/feature/nexora-independent-pair" or "refs/heads/integration/intelligent-desktop-v60" or "refs/heads/integration/intelligent-desktop-rc")||
            Environment.GetEnvironmentVariable("GITHUB_SHA") is not {Length:40} sha||!sha.All(char.IsAsciiHexDigit)))
        {Stop(2);return;}

        if(auroraWorkflowOnly&&(!hosted||Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"||
            Environment.GetEnvironmentVariable("GITHUB_REF") is not ("refs/heads/feature/nexora-aurora-workflow" or "refs/heads/integration/intelligent-desktop-v62" or "refs/heads/integration/intelligent-desktop-rc" or "refs/heads/design/liquid-reference-rc")||
            Environment.GetEnvironmentVariable("GITHUB_SHA") is not {Length:40} workflowSha||!workflowSha.All(char.IsAsciiHexDigit)))
        {Stop(2);return;}

        if(referenceOnly && (!hosted || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push" ||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/design/liquid-reference-rc" ||
            Environment.GetEnvironmentVariable("GITHUB_SHA") is not {Length:40} refSha || !refSha.All(char.IsAsciiHexDigit)))
        {Stop(2);return;}

        // A separate push-only, authenticated Gaming Hub package fixture. No branch substitution,
        // legacy-unanchored/tamper variant or production launch permission is accepted here.
        bool gamingPairFixture=Environment.GetEnvironmentVariable("NEXORA_GAMING_ISLAND_LINK_QA")=="1" &&
            Environment.GetEnvironmentVariable("NEXORA_ISLAND_PACKAGE_EXPECT_AUTH")=="1" &&
            Environment.GetEnvironmentVariable("NEXORA_ISLAND_PACKAGE_EXPECT_REJECT")!= "1" &&
            Environment.GetEnvironmentVariable("GITHUB_REF") is "refs/heads/feature/gaming-hub-v1-island-snapshot" or "refs/heads/feature/gaming-hub-v3-measured-reports" or "refs/heads/feature/gaming-hub-v5-live-alerts" or "refs/heads/feature/gaming-hub-v8-lifecycle" or "refs/heads/feature/gaming-hub-v10-foreground-lease" or "refs/heads/feature/gaming-hub-v13-device-slots" or "refs/heads/feature/gaming-hub-v1-1-physical-visual";
        bool profileGuardFixture=clipboardIslandOnly && Environment.GetEnvironmentVariable("NEXORA_GAMING_PROFILE_LEASE_PROOF")=="1" &&
            (Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/gaming-hub-v10-foreground-lease" || (Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/gaming-hub-v11-hardware-and-reports" && Environment.GetEnvironmentVariable("NEXORA_GAMING_PROFILE_ARM")=="history") || ((Environment.GetEnvironmentVariable("GITHUB_REF") is "refs/heads/feature/gaming-hub-v12-clean-prefix" or "refs/heads/feature/gaming-hub-v1-1-physical-visual") && Environment.GetEnvironmentVariable("NEXORA_GAMING_PROFILE_ARM")=="race")) &&
            Environment.GetEnvironmentVariable("NEXORA_GAMING_ISLAND_LINK_QA")==null && Environment.GetEnvironmentVariable("NEXORA_GAMING_30S_PROOF")==null;
        bool shortGuardFixture=clipboardIslandOnly && Environment.GetEnvironmentVariable("NEXORA_GAMING_30S_PROOF")=="1" &&
            Environment.GetEnvironmentVariable("GITHUB_REF") is "refs/heads/feature/gaming-hub-v6-guarded-capture" or "refs/heads/feature/gaming-hub-v7-frame-chart" or "refs/heads/feature/gaming-hub-v9-profile-insights" &&
            Environment.GetEnvironmentVariable("NEXORA_GAMING_ISLAND_LINK_QA")==null;
        if(clipboardIslandOnly && (!hosted || Environment.GetEnvironmentVariable("NEXORA_ISOLATED_CLIPBOARD_QA")!="1" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push" ||
            Environment.GetEnvironmentVariable("GITHUB_SHA") is not {Length:40} clipboardSha || !clipboardSha.All(char.IsAsciiHexDigit) ||
            !gamingPairFixture && !shortGuardFixture && !profileGuardFixture && Environment.GetEnvironmentVariable("GITHUB_REF") is not ("refs/heads/feature/island-clipboard-foundation" or "refs/heads/feature/island-clipboard-ui-v1" or "refs/heads/feature/island-clipboard-copy-v1" or "refs/heads/integration/dynamic-island-2-p4-p5" or "refs/heads/integration/dynamic-island-2-p4-p5-toast-qa" or "refs/heads/design/island-3-1-2-clipboard-toast" or "refs/heads/design/island-3-1-2-living-glass" or "refs/heads/design/island-3-1-3-art-qa" or "refs/heads/design/island-3-1-4-premium-motion-living-glass" or "refs/heads/design/island-3-1-5-motion-composition-final-art" or "refs/heads/design/island-3-1-6-final-readiness" or "refs/heads/design/island-3-1-7-visual-perfection" or "refs/heads/design/island-3-1-8-visual-performance")))
        {Stop(2);return;}

        if(homeOnly && (!hosted || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") is not ("refs/heads/feature/liquid-aurora-reference-reconstruction" or "refs/heads/design/island-expressive-v1" or "refs/heads/design/island-glass-v2" or "refs/heads/design/dynamic-island-2" or "refs/heads/feature/island-media-ui-v2" or "refs/heads/feature/island-system-ui-v1" or "refs/heads/integration/dynamic-island-2-p4-p5" or "refs/heads/integration/dynamic-island-2-p4-p5-toast-qa")))
        {Stop(2);return;}

        LocalLog? log = null;
        string? hostedFixture = null;
        try
        {
            string target = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            string prefix = clipboardIslandOnly ? "NEXORA-clipboard-island-" : homeOnly ? "NEXORA-reference-home-" : referenceOnly ? "NEXORA-liquid-reference-" : auroraWorkflowOnly ? "NEXORA-aurora-workflow-" : pairWorkerOnly ? "NEXORA-independent-pair-" : playlistWorkerOnly ? "NEXORA-independent-playlist-" : localWorkflowOnly ? "NEXORA-local-workflow-" : gifWorkerOnly ? "NEXORA-independent-gif-" : connectLaunchOnly ? "NEXORA-connect-launch-" : smartModesOnly ? "NEXORA-smart-modes-" : auroraAppearanceOnly ? "NEXORA-aurora-appearance-" : noteWidgetOnly ? "NEXORA-note-widget-" : auroraProposalOnly ? "NEXORA-aurora-proposal-" : monthWidgetOnly ? "NEXORA-month-widget-" : staticImportOnly ? "NEXORA-static-import-" : scenesOnly ? "NEXORA-studio-scenes-" : audioOnly ? "NEXORA-audio-secondary-" : "NEXORA-local-features-";
            string name = Path.GetFileName(target);
            if (!string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                !name.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name[prefix.Length..], "N", out _) ||
                new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed ||
                File.Exists(target) || (localWorkflowReopen?!Directory.Exists(target):Directory.Exists(target)))
            { Stop(2); return; }
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) { Stop(2); return; }

            Forms.Screen? display = null;
            if (!hosted)
            {
                var secondary = Forms.Screen.AllScreens.Where(x => !x.Primary).ToArray();
                if (secondary.Length != 1 || secondary[0].WorkingArea.Width < 680 || secondary[0].WorkingArea.Height < 620)
                { Stop(2); return; }
                display = secondary[0];
            }
            if(localWorkflowReopen)
            {
                if(!hosted||!localWorkflowOnly||!Nexora.App.MainWindow.IsOwnedWorkflowReopen(new SettingsStore(target))){Stop(2);return;}
            }
            else Directory.CreateDirectory(target);
            if(hosted && (clipboardIslandOnly || homeOnly || referenceOnly || scenesOnly || staticImportOnly || monthWidgetOnly || auroraProposalOnly || noteWidgetOnly || auroraAppearanceOnly || connectLaunchOnly || smartModesOnly || gifWorkerOnly || localWorkflowOnly || playlistWorkerOnly || pairWorkerOnly || auroraWorkflowOnly)) hostedFixture=target;
            var store = new SettingsStore(target);
            log = new LocalLog(target);
            var proof = log;
            if(!localWorkflowReopen)store.Save(new Preferences { Theme = "Dark", Accent = "#7755AA", ReduceMotion = true });
            var window = new MainWindow(store, proof, store.Load(), false, isolatedQa: true)
            {
                Title = "NEXORA · тест профиля и Workshop",
                ShowActivated = false,
                ShowInTaskbar = false,
                IsHitTestVisible = false
            };
            MainWindow = window;
            Func<bool>? guard = display is null ? () => window.IsLoaded : window.PlaceWallpaperQaWindow(display);
            if (guard is null) { proof.Write("local_features_no_safe_window"); Stop(2); return; }
            // A WPF Window may raise ContentRendered again when the native reference-size
            // harness reparents the same client. Detach synchronously, before queuing any work.
            window.ContentRendered += StartAfterFirstRender;
            void StartAfterFirstRender(object? sender, EventArgs args)
            {
                window.ContentRendered -= StartAfterFirstRender;
                Dispatcher.BeginInvoke((Action)RunScenario, DispatcherPriority.ApplicationIdle);
            }
            async void RunScenario()
            {
                string phase = "window";
                try
                {
                    if (!guard()) throw new InvalidOperationException();
                    if(profileGuardFixture){
                        phase="owned-profile-lease";await window.VerifyProfileWindowHosted(target);
                        if(!guard())throw new InvalidOperationException("Synthetic fixture lost.");
                        proof.Write("profile_capture_fixture");Stop(0);return;
                    }
                    if(shortGuardFixture){
                        phase="owned-short-guard";
                        await window.VerifyHostedThirtySecondProvider(target);
                        if(!guard())throw new InvalidOperationException("Synthetic fixture lost.");
                        proof.Write("bounded_capture_fixture");Stop(0);return;
                    }
                    if(clipboardIslandOnly)
                    {
                        phase="clipboard-island-package-launch";
                        await window.VerifyClipboardIslandLaunchHostedAsync(target);
                        if(!guard())throw new InvalidOperationException("Owned Island package fixture changed.");
                        proof.Write("clipboard_island_package_hosted_verified");
                        Stop(0);return;
                    }
                    if(pairWorkerOnly)
                    {
                        phase="independent-pair-worker";
                        await window.VerifyIndependentWallpaperPairHostedAsync(target,guard);
                        if(!guard())throw new InvalidOperationException("Owned pair fixture changed.");
                        proof.Write("independent_pair_worker_hosted_verified");
                        Stop(0);return;
                    }
                    if(playlistWorkerOnly)
                    {
                        phase="independent-playlist-worker";
                        await window.VerifyIndependentPlaylistHostedAsync(target,guard);
                        if(!guard())throw new InvalidOperationException("Owned playlist fixture changed.");
                        proof.Write("independent_playlist_worker_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if(gifWorkerOnly)
                    {
                        phase="independent-gif-worker";
                        await window.VerifyIndependentGifHostedAsync(target,guard);
                        if(!guard())throw new InvalidOperationException("Owned GIF fixture changed.");
                        proof.Write("independent_gif_worker_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if(connectLaunchOnly)
                    {
                        phase="connect-launch-studio";
                        await window.VerifyConnectLaunchStudioAsync(target,guard);
                        if(!guard())throw new InvalidOperationException("Owned Connect fixture changed.");
                        proof.Write("connect_launch_studio_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if (localWorkflowOnly)
                    {
                        phase="local-workflow-studio";
                        if(localWorkflowReopen)window.VerifyLocalWorkflowReopenedHosted(target,guard);
                        else await window.VerifyLocalWorkflowHostedAsync(target,guard);
                        if(!guard())throw new InvalidOperationException("Owned workflow fixture changed.");
                        proof.Write(localWorkflowReopen?"local_workflow_reopen_hosted_verified":"local_workflow_studio_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if (smartModesOnly)
                    {
                        phase="smart-modes-studio";
                        await window.VerifySmartModesHostedAsync(target,guard);
                        if(!guard())throw new InvalidOperationException("Owned Smart Modes fixture changed.");
                        proof.Write("smart_modes_studio_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if (auroraWorkflowOnly)
                    {
                        phase="aurora-workflow-studio";
                        await window.VerifyAuroraWorkflowHostedAsync(target,guard,auroraWorkflowCross);
                        if(!guard())throw new InvalidOperationException("Owned workflow proposal fixture changed.");
                        proof.Write(auroraWorkflowCross?"aurora_workflow_cross_studio_verified":"aurora_workflow_studio_hosted_verified");
                        Stop(0);return;
                    }
                    if (auroraAppearanceOnly)
                    {
                        phase="aurora-appearance-studio";
                        if(auroraAppearanceCross)await window.VerifyAuroraAppearanceCrossAsync(target,guard);
                        else await window.VerifyAuroraAppearanceStudioAsync(target,guard);
                        if(!guard())throw new InvalidOperationException("Owned appearance fixture changed.");
                        proof.Write(auroraAppearanceCross?"aurora_appearance_cross_studio_verified":"aurora_appearance_studio_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if (auroraProposalOnly)
                    {
                        phase = "aurora-proposal-studio";
                        await window.VerifyAuroraProposalStudioAsync(target);
                        if (!guard()) throw new InvalidOperationException("Owned proposal fixture parent changed.");
                        proof.Write("aurora_proposal_studio_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if (noteWidgetOnly)
                    {
                        phase = "note-widget-studio";
                        window.VerifyDesktopNoteHosted(target,guard);
                        proof.Write("desktop_note_studio_hosted_verified");
                        phase = "note-widget-worker";
                        await DesktopNoteQa.VerifyWorker(window,target);
                        if(!guard())throw new InvalidOperationException("Owned note fixture changed.");
                        proof.Write("desktop_note_worker_owned_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if (monthWidgetOnly)
                    {
                        phase = "month-widget-editor";
                        window.VerifyMonthWidgetEditor();
                        phase = "month-widget-worker";
                        await DesktopMonthWidgetQa.VerifyWorker(window, target);
                        if (!guard()) throw new InvalidOperationException("Owned month fixture parent changed.");
                        proof.Write("month_widget_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if (staticImportOnly)
                    {
                        phase = "static-wallpaper-gallery-import";
                        await window.VerifyStaticWallpaperImportsAsync(target);
                        proof.Write("static_wallpaper_gallery_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if(homeOnly)
                    {
                        phase="reference-home";
                        await window.VerifyReferenceHomeAsync(target);
                        proof.Write("reference_home_hosted_verified");
                        Stop(0);return;
                    }
                    if(referenceOnly)
                    {
                        phase="liquid-reference";
                        await window.VerifyReferenceTabsAsync(target,guard);
                        if(!guard())throw new InvalidOperationException("Owned reference window no longer available.");
                        proof.Write("liquid_reference_hosted_verified");
                        Stop(0);return;
                    }
                    if (scenesOnly)
                    {
                        phase="design-and-scene-gallery";
                        await window.VerifyStudioScenesAsync(target);
                        proof.Write("studio_scenes_hosted_verified");
                        Stop(0);
                        return;
                    }
                    if (audioOnly)
                    {
                        phase = "quiet-native-playback";
                        proof.Write(await RunHostedAudioEndpointQaAsync(target, guard));
                        if (!guard()) throw new InvalidOperationException();
                        Stop(0);
                        return;
                    }
                    if (hosted)
                    {
                        phase = "gaming-profile-restrictions"; proof.Write("local_features_begin_" + phase);
                        window.VerifyHostedGameProfileRestrictions();
                        proof.Write("gaming_profile_restrictions_hosted_verified");
                        phase = "desktop-worker-gaming"; proof.Write("local_features_begin_" + phase);
                        await DesktopGameObserverV19Qa.Verify(target);
                        proof.Write("desktop_worker_game_watcher_and_manual_release_verified");
                        phase = "desktop-widget-position-keys"; proof.Write("local_features_begin_" + phase);
                        window.VerifyDesktopWidgetPositionCommands();
                        proof.Write("desktop_widget_position_commands_verified");
                        phase = "widget-canvas"; proof.Write("local_features_begin_" + phase);
                        try{window.VerifyDesktopCanvasHosted(target,guard);}
                        catch(Exception ex){File.WriteAllText(Path.Combine(target,"widget-canvas-error.txt"),ex.ToString());throw;}
                        proof.Write("studio_widget_canvas_hosted_verified");
                        phase = "wallpaper-and-widget-v9"; proof.Write("local_features_begin_" + phase);
                        await window.VerifyV9StudioWorkflows(target);
                        proof.Write("studio_v9_collections_editor_verified");
                        phase = "network-monitor-v9"; proof.Write("local_features_begin_" + phase);
                        await window.VerifyNetworkMonitorV9Async(target);
                        proof.Write(File.Exists(Path.Combine(target, "network-v9-monitor.png"))
                            ? "network_monitor_v9_hosted_verified" : "network_monitor_v9_hosted_unavailable");

                        proof.Write("studio_v10_rename_network_editor_verified");
                        phase = "desktop-widget-displays"; proof.Write("local_features_begin_" + phase);
                        window.VerifyDesktopWidgetDisplayChanges();
                        proof.Write("desktop_widget_display_choices_verified");
                        phase = "desktop-widget-layout"; proof.Write("local_features_begin_" + phase);
                        window.VerifyDesktopWidgetLayoutFiles();
                        proof.Write("desktop_widget_layout_verified");
                        phase = "desktop-widget-commit"; proof.Write("local_features_begin_" + phase);
                        window.VerifyDesktopWidgetCommit();
                        proof.Write("desktop_widget_commit_verified");
                        phase = "desktop-widget-child-windows"; proof.Write("local_features_begin_" + phase);
                        DesktopWidgetHost.VerifyHostedChildWindows(window);
                        proof.Write("desktop_widget_child_windows_verified");
                        phase = "v19-owned-widget-worker"; proof.Write("local_features_begin_" + phase);
                        DesktopWorkerWidgetQa.Verify(window, target);
                        proof.Write("v19_widget_worker_owned_surface_holds_and_config_verified");
                        phase = "studio-design"; proof.Write("local_features_begin_" + phase);
                        await window.VerifyStudioDesignAsync(target);
                        proof.Write("studio_design_hosted_verified");
                        phase = "appearance-sequence"; proof.Write("local_features_begin_" + phase);
                        window.VerifyAppearanceSequenceHosted(target,guard);
                        proof.Write("appearance_sequence_hosted_verified");
                        phase = "studio-checklist"; proof.Write("local_features_begin_" + phase);
                        window.VerifyChecklistHosted(target,guard);
                        proof.Write("studio_checklist_hosted_verified");
                        phase = "studio-task-progress"; proof.Write("local_features_begin_" + phase);
                        window.VerifyTaskProgressHosted(target,guard);
                        proof.Write("studio_task_progress_hosted_verified");
                        phase = "studio-photo"; proof.Write("local_features_begin_" + phase);
                        await window.VerifyDesktopPhotoHostedAsync(target,guard);
                        proof.Write("studio_photo_hosted_verified");
                    }
                    window.VerifyLocalFeaturesQa(guard, step => { phase = step; if (hosted) proof.Write("local_features_begin_" + phase); });
                    if (hosted)
                    {
                        proof.Write("browser_appearance_import_preview_hosted_verified");
                        phase = "rgb-loopback"; proof.Write("local_features_begin_" + phase);
                        await window.VerifyHostedRgbLoopbackAsync();
                        proof.Write("rgb_hosted_readonly_verified");
                    }
                    if (!guard()) throw new InvalidOperationException();
                    proof.Write(hosted ? "local_features_hosted_verified" : "local_features_secondary_verified");
                    Stop(0);
                }
                catch (Exception ex) { proof.Write("local_features_failed_" + phase + "_" + ex.GetType().Name);
                    if(hosted && phase=="studio-design"){string code=ex.Message.Split(':')[0];if(code is "ICON_RAIL_DISCLOSURE" or "ICON_RAIL_CONTENT" or "ICON_RAIL_ALIGNMENT" or "HERO_LAYOUT" or "HERO_ART" or "HERO_ACTIONS" or "HERO_ACTION_UNREACHABLE")proof.Write("studio_check_"+code);else {var frame=new System.Diagnostics.StackTrace(ex,true).GetFrame(0);proof.Write("studio_check_Line"+(frame?.GetFileLineNumber()??0));}} if(hosted && phase == "studio-photo") File.WriteAllText(Path.Combine(target,"photo-error.txt"),ex.ToString()); if (referenceOnly || scenesOnly || staticImportOnly || monthWidgetOnly || auroraProposalOnly || noteWidgetOnly || auroraAppearanceOnly || connectLaunchOnly || smartModesOnly || gifWorkerOnly || localWorkflowOnly || playlistWorkerOnly || pairWorkerOnly || auroraWorkflowOnly) File.WriteAllText(Path.Combine(target,auroraWorkflowOnly ? "aurora-workflow-error.txt" : pairWorkerOnly ? "independent-pair-error.txt" : playlistWorkerOnly ? "independent-playlist-error.txt" : localWorkflowOnly ? "local-workflow-error.txt" : gifWorkerOnly ? "independent-gif-error.txt" : connectLaunchOnly ? "connect-launch-error.txt" : smartModesOnly ? "smart-modes-error.txt" : auroraAppearanceOnly ? "aurora-appearance-error.txt" : noteWidgetOnly ? "note-widget-error.txt" : auroraProposalOnly ? "aurora-proposal-error.txt" : monthWidgetOnly ? "month-widget-error.txt" : staticImportOnly ? "static-import-error.txt" : "design-error.txt"),ex.ToString()); Stop(1); }
            }
            window.Show();
        }
        catch (Exception ex)
        {
            log?.Write("local_features_setup_failed_" + ex.GetType().Name);
            // Never write a report before all supplied-path/host restrictions are satisfied.
            if (hostedFixture is not null) File.WriteAllText(Path.Combine(hostedFixture,auroraWorkflowOnly ? "aurora-workflow-error.txt" : pairWorkerOnly ? "independent-pair-error.txt" : playlistWorkerOnly ? "independent-playlist-error.txt" : localWorkflowOnly ? "local-workflow-error.txt" : gifWorkerOnly ? "independent-gif-error.txt" : connectLaunchOnly ? "connect-launch-error.txt" : smartModesOnly ? "smart-modes-error.txt" : auroraAppearanceOnly ? "aurora-appearance-error.txt" : noteWidgetOnly ? "note-widget-error.txt" : auroraProposalOnly ? "aurora-proposal-error.txt" : monthWidgetOnly ? "month-widget-error.txt" : staticImportOnly ? "static-import-error.txt" : "design-error.txt"),ex.ToString());
            Stop(2);
        }
    }
}

public partial class MainWindow
{
    internal void VerifyDesktopWidgetPositionCommands()
    {
        if (desktopWidgetsReady || desktopWidgets is not null || File.Exists(DesktopWidgetFile))
            throw new InvalidOperationException("Widget keyboard QA requires an isolated, inactive layout.");
        var axes = new[] { DesktopClockX, DesktopClockY, DesktopCalendarX, DesktopCalendarY };
        var originalValues = axes.Select(axis => axis.Value).ToArray();
        bool wasEnabled = DesktopWidgetControls.IsEnabled;
        var previousPage = studioCommands.Single(command => command.Route.IsChecked == true).Route;
        try
        {
            WidgetsNav.IsChecked = true;SelectWidgetPane(EditorTab,new RoutedEventArgs());
            DesktopWidgetControls.IsEnabled = true;
            UpdateLayout();
            foreach (var axis in axes)
            {
                if (!axis.Focusable || !axis.IsTabStop || string.IsNullOrWhiteSpace(
                    System.Windows.Automation.AutomationProperties.GetName(axis)))
                    throw new InvalidOperationException("Widget axis is missing keyboard or accessibility metadata.");
                var before = axes.Select(other => other.Value).ToArray();
                axis.Value = 50;
                Check(System.Windows.Controls.Slider.IncreaseSmall, 51);
                Check(System.Windows.Controls.Slider.DecreaseSmall, 50);
                Check(System.Windows.Controls.Slider.IncreaseLarge, 60);
                Check(System.Windows.Controls.Slider.DecreaseLarge, 50);
                Check(System.Windows.Controls.Slider.MaximizeValue, 100);
                Check(System.Windows.Controls.Slider.IncreaseLarge, 100);
                Check(System.Windows.Controls.Slider.MinimizeValue, 0);
                Check(System.Windows.Controls.Slider.DecreaseSmall, 0);
                for (int i = 0; i < axes.Length; ++i)
                    if (axes[i] != axis && axes[i].Value != before[i])
                        throw new InvalidOperationException("Position command changed a different axis.");

                void Check(System.Windows.Input.RoutedCommand command, double expected)
                {
                    command.Execute(null, axis);
                    if (axis.Value != expected)
                        throw new InvalidOperationException($"Unexpected widget position after {command.Name} on {axis.Name}.");
                }
            }
            if (desktopWidgets is not null || File.Exists(DesktopWidgetFile))
                throw new InvalidOperationException("Editing a widget position applied the layout.");
        }
        finally
        {
            for (int i = 0; i < axes.Length; ++i) axes[i].Value = originalValues[i];
            DesktopWidgetControls.IsEnabled = wasEnabled;
            previousPage.IsChecked = true;
        }
    }

    internal void VerifyDesktopWidgetDisplayChanges()
    {
        string[] initial = ["screen-A", "screen-B"];
        RefreshDesktopWidgetMonitor(DesktopClockMonitor, initial);
        RefreshDesktopWidgetMonitor(DesktopCalendarMonitor, initial);
        DesktopClockMonitor.SelectedItem = "screen-B";
        DesktopCalendarMonitor.SelectedItem = "screen-A";
        string[] remaining = ["screen-A"];
        RefreshDesktopWidgetMonitor(DesktopClockMonitor, remaining);
        RefreshDesktopWidgetMonitor(DesktopCalendarMonitor, remaining);
        if (DesktopClockMonitor.SelectedItem is not null || !Equals(DesktopCalendarMonitor.SelectedItem, "screen-A"))
            throw new InvalidOperationException("Widget display selection moved on disconnect.");

        RefreshDesktopWidgetMonitor(DesktopClockMonitor, []);
        RefreshDesktopWidgetMonitor(DesktopCalendarMonitor, []);
        string[] reconnected = ["screen-B", "screen-C", "screen-A"];
        RefreshDesktopWidgetMonitor(DesktopClockMonitor, reconnected);
        RefreshDesktopWidgetMonitor(DesktopCalendarMonitor, reconnected);
        if (!Equals(DesktopClockMonitor.SelectedItem, "screen-B") || !Equals(DesktopCalendarMonitor.SelectedItem, "screen-A"))
            throw new InvalidOperationException("Widget display preferences were lost after reconnect.");
        DesktopClockMonitor.SelectedItem = "screen-C";
        RefreshDesktopWidgetMonitor(DesktopClockMonitor, ["screen-A", "screen-C"]);
        if (!Equals(DesktopClockMonitor.SelectedItem, "screen-C") || desktopWidgets is not null)
            throw new InvalidOperationException("New widget display choice was lost or a desktop window opened.");
        DesktopClockMonitor.ItemsSource = DesktopCalendarMonitor.ItemsSource = null;
        DesktopClockMonitor.Tag = DesktopCalendarMonitor.Tag = null;
    }

    internal void VerifyDesktopWidgetCommit()
    {
        if (desktopWidgets is not null || File.Exists(DesktopWidgetFile))
            throw new InvalidOperationException("Widget commit fixture needs a clean workspace.");

        // Stand in for disposable desktop windows without attaching to Explorer.
        using var active = new MemoryStream();
        using var rejected = new MemoryStream();
        using var replacement = new MemoryStream();
        DesktopWidgetPlacement[] original = [new("clock", "screen-A", 15, 20)];
        DesktopWidgetPlacement[] next = [new("calendar", "screen-B", 50, 80)];
        try
        {
            LoadDesktopWidgetLayout();
            CommitDesktopWidgetLayout(original, active);
            File.WriteAllText(DesktopWidgetFile, "[]");
            try
            {
                CommitDesktopWidgetLayout(next, rejected);
                throw new InvalidOperationException("A stale layout replaced an external edit.");
            }
            catch (IOException) { }
            if (!ReferenceEquals(desktopWidgets, active) || !active.CanWrite || rejected.CanWrite ||
                File.ReadAllText(DesktopWidgetFile) != "[]")
                throw new InvalidOperationException("Failed replacement lost the active widgets or external data.");

            LoadDesktopWidgetLayout();
            CommitDesktopWidgetLayout(next, replacement);
            if (active.CanWrite || !replacement.CanWrite || !ReferenceEquals(desktopWidgets, replacement) ||
                !LoadDesktopWidgetLayout().SequenceEqual(next))
                throw new InvalidOperationException("Successful replacement did not switch widget ownership.");

            DesktopHostRetired(active);
            if (!ReferenceEquals(desktopWidgets, replacement) || recoveryTimer.IsEnabled || !replacement.CanWrite)
                throw new InvalidOperationException("A stale host retirement replaced active widgets or queued recovery.");

            // Exercise the product lock/suspend handlers; no actual power/session event is issued.
            var beforeHold = File.ReadAllBytes(DesktopWidgetFile);
            SetDesktopSuspended(true);
            SetWallpaperSessionLocked(true);
            SetDesktopSuspended(false);
            if (desktopWidgets is not null || replacement.CanWrite || recoveryTimer.IsEnabled ||
                !desktopSessionLocked || !activeLayout.SequenceEqual(next))
                throw new InvalidOperationException("Widget activity survived a hold or lost the applied layout.");
            // Temporarily arm the existing recovery scheduler but never yield to its dispatcher.
            // No Explorer lookup or real desktop HWND creation in this fixture.
            var wasReady = desktopWidgetsReady;
            var wasGaming = gaming;
            try
            {
                desktopWidgetsReady = true;
                gaming = true;
                SetWallpaperSessionLocked(false);
                if (recoveryTimer.IsEnabled) throw new InvalidOperationException("Unlock overrode game mode.");
                gaming = false;
                SetDesktopSuspended(true);
                SetWallpaperSessionLocked(true);
                SetDesktopSuspended(false);
                if (recoveryTimer.IsEnabled) throw new InvalidOperationException("Partial resume scheduled work.");
                SetWallpaperSessionLocked(false);
                if (!recoveryTimer.IsEnabled) throw new InvalidOperationException("Last hold did not schedule recovery.");
                SetWallpaperSessionLocked(true);
                if (recoveryTimer.IsEnabled) throw new InvalidOperationException("Relock did not cancel pending recovery.");
            }
            finally
            {
                recoveryTimer.Stop();
                gaming = wasGaming;
                desktopWidgetsReady = wasReady;
            }
            // A user hide is final for this session, even when Resume arrives later.
            HideDesktopWidgets(this, new RoutedEventArgs());
            SetWallpaperSessionLocked(false);
            if (desktopSessionLocked || desktopWidgets is not null || recoveryTimer.IsEnabled ||
                activeLayout.Length != 0 || !File.ReadAllBytes(DesktopWidgetFile).SequenceEqual(beforeHold))
                throw new InvalidOperationException("Unlock undid a user hide or rewrote the saved layout.");

            CommitDesktopWidgetLayout([], null);
            DesktopHostRetired(replacement);
            if (replacement.CanWrite || desktopWidgets is not null || LoadDesktopWidgetLayout().Length != 0)
                throw new InvalidOperationException("Clearing the layout left active widgets.");
        }
        finally
        {
            desktopWidgets = null;
            File.Delete(DesktopWidgetFile);
        }
    }

    internal void VerifyDesktopWidgetLayoutFiles()
    {
        string legacyCopy = Path.Combine(store.DirectoryPath,DesktopWidgetRollback.SnapshotName);
        if (File.Exists(DesktopWidgetFile) || File.Exists(legacyCopy) || DesktopWorkerWidgetSettings.HasMarker(store.DirectoryPath))
            throw new IOException("Fixture layout already exists.");
        const string clock = """{"Kind":"clock","Display":"test-display","X":0,"Y":100}""";
        try
        {
            var empty = LoadDesktopWidgetLayout();
            if (empty.Length != 0) throw new InvalidOperationException("Unexpected initial layout.");
            File.WriteAllText(DesktopWidgetFile, "[" + clock + "]");
            if (LoadDesktopWidgetLayout().Single().Scale != 100) throw new InvalidOperationException("V8 size changed.");
            DesktopWidgetPlacement[] original = [new("summary", "test-display", 0, 100, 125), new("network", "test-display", 100, 50, 80)];
            SaveDesktopWidgetLayout(original);
            var valid = LoadDesktopWidgetLayout();
            if (!valid.SequenceEqual(original))
                throw new InvalidOperationException("Widget placement did not round-trip.");

            var prior = File.ReadAllBytes(DesktopWidgetFile);
            DesktopWidgetPlacement[] expanded = [.. original.Take(1), original[1] with { Panel=2, Font=1 },
                original[1] with { Slot=1, X=50 }];
            SaveDesktopWidgetLayout(expanded);
            var active = LoadDesktopWidgetLayout();
            var exported = DesktopWidgetRollback.ReadExportCopy(store.DirectoryPath);
            if (!active.SequenceEqual(expanded) || exported?.Source != DesktopWidgetRollback.CopySource.FrozenRollback ||
                !exported.Bytes.SequenceEqual(prior) || DesktopWorkerWidgetSettings.HasMarker(store.DirectoryPath))
                throw new InvalidOperationException("V19 rollback copy lost bytes or modified the V20 layout/runtime consent.");

            foreach (var invalid in new[] {
                clock.Replace("\"X\":0,", ""), clock.Replace(",\"Y\":100", ""),
                clock.Replace("\"X\":0", "\"X\":70,\"X\":0"),
                clock.Replace("\"X\":0", "\"X\":0,\"Z\":3")
            })
            {
                string external = "[" + invalid + "]";
                File.WriteAllText(DesktopWidgetFile, external);
                try
                {
                    LoadDesktopWidgetLayout();
                    throw new InvalidOperationException("Invalid widget layout accepted.");
                }
                catch (System.Text.Json.JsonException) { }
                try
                {
                    SaveDesktopWidgetLayout(original);
                    throw new InvalidOperationException("External layout was overwritten.");
                }
                catch (IOException) { }
                if (File.ReadAllText(DesktopWidgetFile) != external)
                    throw new InvalidOperationException("External widget data changed.");
            }
        }
        finally { File.Delete(DesktopWidgetFile); File.Delete(legacyCopy); LoadDesktopWidgetLayout(); }
    }

    internal void VerifyLocalFeaturesQa(Func<bool> guard, Action<string> phase)
    {
        void Require(bool condition)
        {
            if (!condition || !guard()) throw new InvalidOperationException();
        }

        phase("preview");
        ModesNav.IsChecked = true;
        var before = prefs;
        var initialBytes = File.ReadAllBytes(store.FilePath);
        // Exact bytes produced by Browser's existing typed V51 exporter;
        // base64 avoids a Windows checkout/source-newline change in this
        // guarded synthetic UI fixture. No new import behavior or apply path.
        phase("browser-appearance-import-preview");
        var browserBytes = Convert.FromBase64String("ewogICJzY2hlbWEiOiAxLAogICJuYW1lIjogIk5FWE9SQSBCcm93c2VyIiwKICAidGhlbWUiOiAiTGlnaHQiLAogICJhY2NlbnQiOiAiIzgxOENGOCIsCiAgInJlZHVjZU1vdGlvbiI6IHRydWUKfQ==");
        Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(browserBytes)) == "04C4F16721820861ED0477BBF0CBA923E68D12136B6D1DA09657A5D669859B74");
        string browserPath = Path.Combine(store.DirectoryPath, "synthetic-browser-appearance-v51.json");
        using (var stream = new FileStream(browserPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(browserBytes);
        var browserProfile = ModeProfileFiles.Import(browserPath);
        Require(browserProfile == new ModeProfile { Name = "NEXORA Browser", Theme = "Light", Accent = "#818CF8", ReduceMotion = true });
        LoadModePreview(browserProfile!);
        Require(ModesPage.IsVisible && ModePreviewName.Text == "NEXORA Browser" &&
            ModePreviewDetails.Text.Contains("Светлая · акцент #818CF8", StringComparison.Ordinal) &&
            ModePreviewDetails.Text.Contains("Меньше движения: да", StringComparison.Ordinal) &&
            prefs == before && File.ReadAllBytes(store.FilePath).SequenceEqual(initialBytes) &&
            File.ReadAllBytes(browserPath).SequenceEqual(browserBytes) && ModeApply.IsEnabled && !ModeUndo.IsEnabled);
        File.Delete(browserPath);
        phase("preview");
        var fixture = new ModeProfile { Name = "Тестовый профиль", Theme = "Light", Accent = "#002288" };
        string path = Path.Combine(store.DirectoryPath, "synthetic-mode.json");
        Require(ModeProfileFiles.ExportNew(path, fixture));
        Require(!ModeProfileFiles.ExportNew(path, fixture with { Name = "Нельзя перезаписать" }));
        var imported = ModeProfileFiles.Import(path);
        Require(imported == fixture);
        LoadModePreview(imported!);
        Require(ModesPage.IsVisible && ModePreviewName.Text == fixture.Name && prefs == before &&
            File.ReadAllBytes(store.FilePath).SequenceEqual(initialBytes) && ModeApply.IsEnabled && !ModeUndo.IsEnabled);

        phase("apply");
        var expected = fixture.PreviewOn(before);
        ModeApply.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Require(expected is not null && prefs == expected && store.Load().Value == expected &&
            LightTheme.IsChecked == true && ReduceMotionCheck.IsChecked == false &&
            !ModeApply.IsEnabled && ModeUndo.IsEnabled);

        phase("undo");
        ModeUndo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Require(prefs == before && store.Load().Value == before && DarkTheme.IsChecked == true &&
            ModeApply.IsEnabled && !ModeUndo.IsEnabled);

        phase("conflict");
        ModeApply.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var external = before with { Accent = "#228844" };
        store.Save(external);
        var externalBytes = File.ReadAllBytes(store.FilePath);
        ModeUndo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Require(prefs == expected && store.Load().Value == external && !ModeUndo.IsEnabled &&
            File.ReadAllBytes(store.FilePath).SequenceEqual(externalBytes));

        phase("workshop");
        WorkshopNav.IsChecked = true;
        Require(WorkshopPage.IsVisible);
        VerifyWorkshopOfflineSmoke();
        Require(File.ReadAllBytes(store.FilePath).SequenceEqual(externalBytes));
    }
}
