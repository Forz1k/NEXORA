using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private static readonly int[] QualitySizes = [720, 1080, 1440, 2160];
    private static readonly int[] QualityRates = [15, 24, 30, 60];
    private readonly DesktopActivityHolds desktopActivity = new();
    private bool desktopSessionLocked => desktopActivity.Held;
    private bool desktopNotificationsActive;

    private WallpaperPlaybackLimits SelectedWallpaperLimits(StudioItem? item, string display)
    {
        var choice = item == null ? new StudioChoice() : Choice(item.Key + "|" + display);
        return WallpaperPlaybackLimits.For(choice.Quality, choice.CustomSize, choice.CustomRate);
    }

    private static string WallpaperVideoLimitText(WallpaperPlaybackLimits caps) =>
        caps.Original4kBudget ? $"сторона до {caps.LongSide}, до 8,29 Мп и {caps.VideoFps} кадр/с" :
        $"до {caps.LongSide}×{caps.ShortSide}, {caps.VideoFps} кадр/с";

    private void RefreshQualityControls(StudioItem? item, StudioChoice choice)
    {
        if (QualityPanel == null || MediaQualityInfo == null || MediaCustomQuality == null) return;
        bool animated = item?.Video != null || item?.Animation != null;
        QualityPanel.Visibility = animated ? Visibility.Visible : Visibility.Collapsed;
        MediaQuality.IsEnabled = MediaMaxSize.IsEnabled = MediaMaxRate.IsEnabled =
            animated && !safeMode && !readOnly && !preferencesLocked && ScreenName.Length > 0;
        MediaQuality.SelectedIndex = (int)choice.Quality;
        MediaMaxSize.SelectedIndex = Array.IndexOf(QualitySizes, choice.CustomSize);
        MediaMaxRate.SelectedIndex = Array.IndexOf(QualityRates, choice.CustomRate);
        MediaCustomQuality.Visibility = choice.Quality == WallpaperQuality.Custom ? Visibility.Visible : Visibility.Collapsed;
        var caps = WallpaperPlaybackLimits.For(choice.Quality, choice.CustomSize, choice.CustomRate);
        MediaQualityInfo.Text = item?.Video != null
            ? $"Источник MP4: {WallpaperVideoLimitText(caps)}. Без перекодирования."
            : $"Лимит профиля для GIF: до {caps.GifFps} кадр/с.";
        MediaQualityInfo.Text += " Для следующего запуска на этом мониторе.";
    }

    private void EditMediaQuality(object sender, SelectionChangedEventArgs e)
    {
        if (editingMedia || MediaQualityInfo == null || GalleryScreen == null || safeMode || readOnly ||
            !MediaQuality.IsEnabled || SelectedMedia is not { } item || ScreenName.Length == 0 ||
            MediaQuality.SelectedIndex is < 0 or > 4 || MediaMaxSize.SelectedIndex < 0 || MediaMaxRate.SelectedIndex < 0) return;
        string key = FitKey(item);
        SaveChoice(key, Choice(key) with
        {
            Quality = (WallpaperQuality)MediaQuality.SelectedIndex,
            CustomSize = QualitySizes[MediaMaxSize.SelectedIndex],
            CustomRate = QualityRates[MediaMaxRate.SelectedIndex]
        });
        UpdateMediaControls();
    }

    private bool DesktopWallpaperHold(string display, WallpaperSession session) =>
        WallpaperPlaybackLimits.ShouldPause(session.UserPaused || session.Playlist?.Paused == true, gaming, desktopSessionLocked, FullScreenForeground(display));

    private void RegisterWallpaperSessionNotifications(Action? hostedBeforePowerRegistration = null)
    {
        // The same SessionSwitch/PowerModeChanged registration also protects
        // ephemeral local proposals on normal Studio, including Windows 11
        // where applying desktop wallpaper/widgets is intentionally disabled.
        if (safeMode || readOnly || desktopNotificationsActive) return;
        try
        {
            SystemEvents.SessionSwitch += SystemWallpaperSessionChanged;
            try
            {
                hostedBeforePowerRegistration?.Invoke();
                SystemEvents.PowerModeChanged += SystemDesktopPowerChanged;
            }
            catch { SystemEvents.SessionSwitch -= SystemWallpaperSessionChanged; throw; }
            desktopNotificationsActive = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {
            desktopNotificationsActive = false;
            desktopAllowed = desktopWidgetsReady = false;
            DesktopWidgetApply.IsEnabled = DesktopWidgetHide.IsEnabled = false;
            InvalidateAuroraProposal();
            UpdateMediaControls();
            log.Write("live_wallpaper_session_notifications_unavailable");
        }
        RefreshAuroraProposalControls();
        RefreshSequenceAvailability(); RefreshChecklistProtection(); RefreshMapGestureAvailability();
    }

    private void RemoveDesktopNotifications()
    {
        if (!desktopNotificationsActive) return;
        desktopNotificationsActive = false;
        StandbyBoundary();
        try
        {
            SystemEvents.SessionSwitch -= SystemWallpaperSessionChanged;
            SystemEvents.PowerModeChanged -= SystemDesktopPowerChanged;
        }
        finally { InvalidateAuroraProposal(); RefreshSequenceAvailability(); RefreshChecklistProtection(); RefreshMapGestureAvailability(); }
    }

    private void SystemDesktopPowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted) return;
        if (e.Mode == PowerModes.StatusChange)
        {
            _ = Dispatcher.BeginInvoke((Action)(() => { if (desktopNotificationsActive) { RefreshSmartModesPower(); RefreshWorkflowPower(); } }));
            return;
        }
        if (e.Mode is not (PowerModes.Suspend or PowerModes.Resume)) return;
        _ = Dispatcher.BeginInvoke((Action)(() =>
        {
            if (desktopNotificationsActive) SetDesktopSuspended(e.Mode == PowerModes.Suspend);
        }));
    }

    private void SystemWallpaperSessionChanged(object sender, SessionSwitchEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted) return;
        if(e.Reason is SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.SessionLogoff or SessionSwitchReason.RemoteConnect)
            _=Dispatcher.BeginInvoke((Action)StandbyBoundary);
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)) return;
        _ = Dispatcher.BeginInvoke((Action)(() =>
        {
            if (desktopNotificationsActive) SetWallpaperSessionLocked(e.Reason == SessionSwitchReason.SessionLock);
        }));
    }

    private void VerifyWallpaperQualitySmoke()
    {
        if (!safeMode || desktopAllowed) throw new InvalidOperationException("Quality smoke must be isolated.");
        var previousScreen = GalleryScreen.SelectedItem;
        var previousItems = MediaGrid.ItemsSource;
        var previousChoices = choices;
        var ecoScreen = new ComboBoxItem { Tag = "SmokeEco" };
        var customScreen = new ComboBoxItem { Tag = "SmokeCustom" };
        const string key = "smoke-quality";
        var eco = new WallpaperSession { UserPaused = true, Animation = new DispatcherTimer() };
        var custom = new WallpaperSession { Animation = new DispatcherTimer() };
        try
        {
            galleryLoading = true;
            GalleryScreen.Items.Add(ecoScreen);
            GalleryScreen.Items.Add(customScreen);
            choices = new()
            {
                [$"{key}|SmokeEco"] = new(Quality: WallpaperQuality.Eco),
                [$"{key}|SmokeCustom"] = new(Quality: WallpaperQuality.Custom, CustomSize: 1440, CustomRate: 24)
            };
            MediaGrid.ItemsSource = new[] { new GalleryCard(new StudioItem(key, "QA", "GIF", 1, Animation: "synthetic"), "") };
            MediaGrid.SelectedIndex = 0;
            GalleryScreen.SelectedItem = ecoScreen;
            if (MediaQuality.SelectedIndex != (int)WallpaperQuality.Eco || MediaCustomQuality.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Eco was not shown on its display.");
            GalleryScreen.SelectedItem = customScreen;
            if (MediaQuality.SelectedIndex != (int)WallpaperQuality.Custom || MediaCustomQuality.Visibility != Visibility.Visible ||
                MediaMaxSize.SelectedIndex != 2 || MediaMaxRate.SelectedIndex != 1)
                throw new InvalidOperationException("Custom limit controls did not follow the display.");
            if (!wallpaperSessions.TryAdd("SmokeEco", eco) || !wallpaperSessions.TryAdd("SmokeCustom", custom))
                throw new InvalidOperationException("Quality smoke could not reserve independent displays.");
            eco.Animation!.Start();
            custom.Animation!.Start();
            SetWallpaperSessionLocked(true);
            if (!eco.Paused || !custom.Paused || eco.Animation.IsEnabled || custom.Animation.IsEnabled)
                throw new InvalidOperationException("Lock did not pause all animation clocks.");
            SetWallpaperSessionLocked(false);
            SetBackgroundPause("SmokeEco", eco, false);
            SetBackgroundPause("SmokeCustom", custom, false);
            if (!eco.Paused || !custom.Animation.IsEnabled)
                throw new InvalidOperationException("Automatic hold release overrode the manual pause.");
            log.Write("wallpaper_quality_displays_and_lock_passed");
        }
        finally
        {
            EndAllBackgrounds();
            desktopActivity.SetLocked(false);
            choices = previousChoices;
            MediaGrid.ItemsSource = previousItems;
            GalleryScreen.Items.Remove(ecoScreen);
            GalleryScreen.Items.Remove(customScreen);
            GalleryScreen.SelectedItem = previousScreen;
            galleryLoading = false;
        }
    }

    private void SetWallpaperSessionLocked(bool locked)
    {
        if (desktopActivity.SetLocked(locked)) ApplyDesktopActivityHold();
    }

    private void SetDesktopSuspended(bool suspended)
    {
        if (desktopActivity.SetSuspended(suspended)) ApplyDesktopActivityHold();
    }

    private void ApplyDesktopActivityHold()
    {
        StandbyBoundary();
        var locked = desktopSessionLocked;if(locked){RevokeReferenceOperation();if(EffectRunning)RefreshEffects();}if(locked && SystemCarePage.IsVisible){DiscardCacheCarePlan();CancelDiskScan();}else if(SystemCarePage.IsVisible)SetDiskScanControls();
        RefreshSystemReferenceAccess();RefreshReferenceHubPrivacy();if(OverviewPage.IsVisible)SyncDashboardSubscription();
        UpdatePerformanceSampling();UpdateNetworkControls();if(locked)LeaveMonitorProcesses();
        if(CustomizerPage.IsVisible)ReloadStudioDockOrder(null,null);
        RefreshSequenceAvailability(); RefreshChecklistProtection(); RefreshMapGestureAvailability();
        // Reuse the already registered aggregate session lock/suspend hold.
        // On release the proposal stays cleared; never resume a private send.
        InvalidateAuroraProposal();
        if (locked)
        {
            RevokeStagedImport(); RevokeAppearanceDraft();
            RevokeDesktopNoteForPrivacy();
            recoveryTimer.Stop();
            var host = desktopWidgets;
            desktopWidgets = null;
            host?.Dispose(); // Stops the dispatcher timer and releases network demand.
        }
        else
        {
            ScheduleRecovery(); // Only a previously applied, still-current layout; never while gaming.
        }
        foreach (var (display, session) in wallpaperSessions.Snapshot())
            SetBackgroundPause(display, session, DesktopWallpaperHold(display, session));
        if (locked)
        {
            PauseVideo();
            PauseGif();
        }
        UpdateMediaControls();
        if (WallpaperPage.IsVisible) UpdateWallpaperActionButtons();
    }
}
