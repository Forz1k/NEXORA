using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow : Window
{
    private readonly SettingsStore store;
    private readonly LocalLog log;
    private readonly bool safeMode;
    private readonly bool readOnly;
    private bool ready;
    private bool syncing;
    private Preferences prefs;
    private string? selectedMonitor;
    internal bool TrayAvailable { get; set; }
    private static readonly string[] BrushNames = ["Ground", "Panel", "Elevated", "Divider", "Ink", "Muted", "Accent", "OnAccent", "Positive"];

    internal MainWindow(SettingsStore store, LocalLog log, SettingsRead read, bool safeMode, bool isolatedQa = false)
    {
        this.store = store;
        this.log = log;
        this.safeMode = safeMode;
        readOnly = read.Status is SettingsStatus.NewerVersion or SettingsStatus.Unavailable;
        prefs = safeMode ? new Preferences { Theme = "Dark", ReduceMotion = true } : read.Value;
        studioOptions = ReadStudioOptions(store.DirectoryPath, safeMode || readOnly);
        systemReferencesIsolated=isolatedQa;
        InitializeComponent();
        IsVisibleChanged+=(_,_)=>{RefreshReferenceHubPrivacy();RefreshStudioMaterialAccess();};
        StateChanged+=(_,_)=>{RefreshCaptionAction();RefreshSystemReferenceAccess();RefreshReferenceHubPrivacy();};
        InitializeStudioUi();
        InitializeStudioMaterial();
        SettingsNav.Click+=(_,_)=>EnterSettingsCategory(65);
        ToolsNav.Click+=(_,_)=>{if(toolRoute==59||toolRoute==61)SelectToolRoute(53);};
        ModesNav.Click+=(_,_)=>{if(automationRoute!=0||profileReferenceRoute is >=44 and <=46)Navigate(ModesNav,new RoutedEventArgs());};
        InitializeDashboard();
        InitializeReferenceHome();
        InitializeHomeSources();
        InitializeReferencePages();
        AppearancePreview.IsVisibleChanged+=(_,_)=>{if(AppearancePreview.IsVisible) AppearanceGuides.Content=PreviewSnapshot(compactArtwork:true);};
        AppVersionLabel.Text = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "—";
        MinWidth = 440;
        MinHeight = 300;
        var wrapped = new Style(typeof(TextBlock));
        wrapped.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        MainContent.Resources[typeof(TextBlock)] = wrapped;
        StartupCheck.Content = new TextBlock { Text = (string)StartupCheck.Content, TextWrapping = TextWrapping.Wrap };
        WindowStartupLocation = WindowStartupLocation.Manual;
        // Set the initial WPF size before Show; Windows may still adjust the HWND on creation.
        var initialArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, initialArea.Width);
        Height = Math.Min(Height, initialArea.Height);
        ContentRendered += CenterFirstRender;
        ContentRendered += RevealStudioOnFirstRender;
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) StopStudioMotion(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopStudioMotion(); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke((Action)(() => FitToWorkArea(center: false)));
        InitializeGifPreview();
        InitializeVideoPreview();
        InitializeWorkerPairControls();
        StudioRoot.SizeChanged += (_, _) => FitGallery();
        GalleryAdd.IsEnabled = ShowHidden.IsEnabled = AddArtCollection.IsEnabled = WallSceneChoices.IsEnabled = !safeMode && !readOnly;
        desktopAllowed = !safeMode && !readOnly && !isolatedQa && Environment.OSVersion.Version is { Major: 10, Build: 19045 };
        PrepareWindowsLayer.IsEnabled = desktopAllowed;
        Closed += (_, _) => shellPreparation?.Cancel();
        playlistTimer.Tick += PollWallpaperPlaylists;
        Closed += (_, _) => StopAllPlaylists();
        Closed += (_, _) => EndAllBackgrounds();
        Closed += (_, _) => { DiscardCacheCarePlan(); CancelDiskScan(); };
        InitializePlaybackGuard();
        InitializeWidgets();
        InitializeDesktopWidgetPage(isolatedQa);
        InitializeGamingBoost();
        InitializeEffects();
        SyncControls();
        ApplyTheme();
        RefreshMonitors();
        InitializeCareCategories();
        InitializeAdaptive();
        InitializePerformanceCenter();
        AddNativePilotDiagnostics();
        AddNamedRuntimePilotControls();
        InitializeNetworkDiagnostics();
        if (safeMode)
        {
            StartupHelp.Text = "В безопасном режиме настройки не записываются, автозапуск не изменяется.";
            OpenData.IsEnabled = false;
            ShowNotice("Безопасный режим. Изменения оформления действуют только до закрытия.");
        }
        else
        {
            if (!isolatedQa) LoadStartup();
            else StartupCheck.IsEnabled = false;
            if (read.Status is SettingsStatus.RestoredBackup) ShowNotice("Использована последняя исправная копия настроек.");
            if (read.Status is SettingsStatus.Invalid) ShowNotice("Настройки повреждены. Используются значения по умолчанию.");
            if (readOnly) ShowNotice("Сохранение недоступно. Исходные настройки не будут перезаписаны.");
        }
        ready = true;
        InitializeAppearanceCatalog();
        InitializeSmartModes();
        InitializeLocalWorkflow();
        InitializeAuroraProposal();
        InitializeConnectLaunch();
        IsVisibleChanged += (_, _) => { if (!IsVisible) LeaveRgbPage(); };
        LeaveRgbPage();
        HomeNav.IsChecked = true;
        StudioRoot.SizeChanged += (_, _) => ResizeLayout();
        ResizeLayout();
        SystemEvents.DisplaySettingsChanged += SystemDisplaysChanged;
        RegisterWallpaperSessionNotifications();
        InitializeDesktopWidgetShellNotifications();
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
    }

    // Use the real WPF client viewport, not outer chrome or the dimensions of the physical monitor.
    private double StudioClientWidth => StudioRoot.ActualWidth > 0 ? StudioRoot.ActualWidth : ActualWidth;
    private double StudioClientHeight => StudioRoot.ActualHeight > 0 ? StudioRoot.ActualHeight : ActualHeight;

    private void ResizeLayout()
    {
        // A temporary collapse at the minimum width must not rewrite the saved preference.
        bool narrow = StudioClientWidth < 700;
        SetValue(StudioIconsOnlyProperty, narrow || studioOptions.Compact);
        StudioNavCompact.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        StudioWordmark.Visibility = StudioIconsOnly ? Visibility.Collapsed : Visibility.Visible;
        ShellWordmarkIcon.Visibility = SystemParameters.HighContrast ? Visibility.Collapsed : Visibility.Visible;
        Sidebar.Width = StudioIconsOnly ? 62 : StudioClientWidth >= 1400 ? 276 : StudioClientWidth >= 1240 ? 252 : StudioClientWidth >= 900 ? 224 : 192;
        // One dark surface from the top edge down: the mark sits on it, no strip or rule above the list.
        double top = Math.Max(62, SceneHeader.ActualHeight);
        Sidebar.Padding = StudioIconsOnly ? new Thickness(5, top, 3, 8) : new Thickness(14, top + 12, 14, 14);
        LayoutSettingsCategory();
        ArrangeStudioBento();
        LayoutSceneDashboard();
        LayoutReferenceHome();
        LayoutModuleCards();
        LayoutStudioFidelity();
        LayoutStudioElements();LayoutToolCatalog();
        LayoutPrimaryNavigation();
        double gutter = StudioClientWidth >= 900 ? 28 : StudioClientWidth >= 630 ? 19 : 12;
        MainContent.Margin = new Thickness(gutter,26,StudioClientWidth >= 900 && PageScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible ? 11 : gutter,16);
        UpdateStudioLayout();
    }

    internal void Open()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        FitToWorkArea(center: false);
        Activate();
    }

    private void HandleCaptionAction(object sender,RoutedEventArgs e)
    {
        if(sender==CaptionMinimize)SystemCommands.MinimizeWindow(this);
        else if(sender==CaptionMaximize)
        {
            if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);else SystemCommands.MaximizeWindow(this);
        }
        else if(sender==CaptionClose)SystemCommands.CloseWindow(this); // existing managed/native tray closing policy
    }
    private void RefreshCaptionAction()
    {
        if(CaptionMaximize==null)return;
        bool max=WindowState==WindowState.Maximized;
        WindowRim.Visibility=max?Visibility.Collapsed:Visibility.Visible;
        string label=TranslateStudio(max?"Восстановить размер":"Развернуть");
        System.Windows.Automation.AutomationProperties.SetName(CaptionMaximize,label);CaptionMaximize.ToolTip=label;
        CaptionSizeGlyph.Data=Geometry.Parse(max?"M8 5h11v11 M5 8h11v11H5z":"M5 5h14v14H5z");
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (Application.Current is App { Exiting: false } && TrayAvailable && !UseNativeClose)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void WindowClosed(object? sender, EventArgs e)
    {
        StopStudioMotion();
        desktopWidgetsReady = false;
        recoveryTimer.Stop();
        var widgets = desktopWidgets;
        desktopWidgets = null;
        widgets?.Dispose();
        wallpaperTopologyRetry?.Stop();
        dockRetry?.Stop();
        dock?.Close();
        LeaveRgbPage();
        SystemEvents.DisplaySettingsChanged -= SystemDisplaysChanged;
        RemoveDesktopNotifications();
        SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
        if (Application.Current is App { Exiting: false }) Application.Current.Shutdown();
    }

    private void SystemDisplaysChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke((Action)(() =>
        {
            if(mapDrag is not null){InvalidateMapDrag();RenderWidgetMap();}
            FitToWorkArea(center: false);
            RefreshMonitors();
            (desktopWidgets as DesktopWidgetHost)?.RequestGeometryRefresh();
            ScheduleRecovery();
            if (WallpaperPage.IsVisible) RefreshWallpaperTargets();
            RefreshDock();
        }));

    private void CenterFirstRender(object? sender, EventArgs e)
    {
        ContentRendered -= CenterFirstRender;
        FitToWorkArea(center: true);
    }

    private void FitToWorkArea(bool center)
    {
        if (WindowState != WindowState.Normal) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var current)) return;
        // The native HWND rectangle and the per-monitor work area both use pixels.
        // Mixing WPF logical coordinates with the OS work area misplaces scaled windows.
        var area = Forms.Screen.FromHandle(handle).WorkingArea;
        if (area.Width <= 0 || area.Height <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        MinWidth = Math.Min(440, Math.Floor(area.Width / dpi.DpiScaleX));
        MinHeight = Math.Min(300, Math.Floor(area.Height / dpi.DpiScaleY));
        int width = Math.Clamp(current.Right - current.Left, 1, area.Width);
        int height = Math.Clamp(current.Bottom - current.Top, 1, area.Height);
        int left = center ? area.Left + (area.Width - width) / 2 : Math.Clamp(current.Left, area.Left, area.Right - width);
        int top = center ? area.Top + (area.Height - height) / 2 : Math.Clamp(current.Top, area.Top, area.Bottom - height);
        if (left != current.Left || top != current.Top || width != current.Right - current.Left || height != current.Bottom - current.Top)
        {
            const uint noZOrderOrActivation = 0x0004 | 0x0010 | 0x0200;
            if (!SetWindowPos(handle, IntPtr.Zero, left, top, width, height, noZOrderOrActivation))
                log.Write("window_work_area_fit_failed");
        }
    }

    private bool IsWithinWorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var current)) return false;
        var area = Forms.Screen.FromHandle(handle).WorkingArea;
        return current.Left >= area.Left && current.Top >= area.Top &&
            current.Right <= area.Right && current.Bottom <= area.Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out WindowRect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    private void SystemPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke((Action)(() => { CancelWorkflowForManualChange(); StopSmartModes("Настройки среды изменились. Включи автоматическое оформление заново."); ApplyTheme(); ApplyWidgetSurface(); RefreshMonitors(); }));

    private static readonly ShellComposition FoundationShell = new(
        [new("overview", "foundation", true), new("appearance", "foundation", true), new("wallpaper", "wallpaper", true), new("widgets", "widgets", true), new("effects", "effects", true), new("modes", "profiles", true), new("gaming", "gaming", true), new("rgb", "rgb", true), new("workshop", "workshop", true), new("tools", "widgets", true), new("dock", "customizer", true), new("system-care", "foundation", true), new("settings", "foundation", true), new("diagnostics", "foundation", true)],
        []);

    private void Navigate(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        string? routeId = ReferenceEquals(sender, HomeNav) ? "overview" :
            ReferenceEquals(sender, LooksNav) ? "appearance" :
            ReferenceEquals(sender, WallpaperNav) ? "wallpaper" :
            ReferenceEquals(sender, WidgetsNav) ? "widgets" :
            ReferenceEquals(sender, EffectsNav) ? "effects" :
            ReferenceEquals(sender, ModesNav) ? "modes" :
            ReferenceEquals(sender, GamingNav) ? "gaming" :
            ReferenceEquals(sender, RgbNav) ? "rgb" :
            ReferenceEquals(sender, WorkshopNav) ? "workshop" :
            ReferenceEquals(sender, ToolsNav) ? "tools" :
            ReferenceEquals(sender, CustomizerNav) ? "dock" :
            ReferenceEquals(sender, SystemCareNav) ? "system-care" :
            ReferenceEquals(sender, SettingsNav) ? "settings" :
            ReferenceEquals(sender, DiagnosticsNav) ? "diagnostics" : null;
        if (routeId is null || FoundationShell.FindVisible(routeId) is null) return;
        if(toolRoute!=0)LeaveToolReference();
        if(noteReferenceOpen)LeaveNoteReference();
        LeaveSettingsCategory();
        if(hubRoute!=0)LeaveReferenceHub();
        LeaveIslandReference();LeaveReferenceMenus();
        if(automationRoute!=0)LeaveAutomationHub();
        LeaveProfileReference();
        ObserveWorkflowNavigation();
        if(sender is System.Windows.Controls.RadioButton nav) RecordShellRoute(nav);
        if (routeId != "rgb") LeaveRgbPage();

        var entries = new (string Id, FrameworkElement Page, string Title, string Subtitle)[]
        {
            ("overview", OverviewPage, "Рабочее пространство", "Твоя персонализация и управление компьютером."),
            ("appearance", LooksPage, "Оформление", "Выбери тему и акцент NEXORA."),
            ("wallpaper", WallpaperPage, "Обои", "Локальная библиотека и назначение по мониторам."),
            ("widgets", WidgetsPage, "Виджеты", "Прямое редактирование холста и сохранение размещения."),
            ("effects", EffectsPage, "Эффекты", "Локальный предпросмотр. Рабочий стол не меняется."),
            ("modes", ModesPage, "Профили", "Локальные профили внешнего вида."),
            ("gaming", GamingPage, "Игровой режим", "Управление нагрузкой NEXORA во время игры."),
            ("rgb", RgbPage, "Подсветка", "Предпросмотр палитр и проверка локальных контроллеров."),
            ("tools", ToolsPage, "Инструменты", "Быстрые утилиты Studio."),
            ("workshop", WorkshopPage, "Мастерская", "Встроенные примеры без подключения к сети."),
            ("dock", CustomizerPage, "Панель запуска", "Отдельный Dock без изменения панели задач Windows."),
            ("system-care", SystemCarePage, "Очистка", "Хранилище NEXORA: анализ и безопасная очистка."),
            ("settings", SettingsPage, "Настройки", "Язык, плавность интерфейса и запуск приложения."),
            ("diagnostics", DiagnosticsPage, "Мониторинг", "Состояние и локальные данные приложения.")
        };
        var active = entries.Single(x => x.Id == routeId);
        if (routeId == "system-care") { ReadCapacity(); SetCacheCareBusy(cacheCareBusy); RefreshCleanupHistory(); }
        else if (SystemCarePage.Visibility == Visibility.Visible) { DiscardCacheCarePlan(); CancelDiskScan(); }
        foreach (var entry in entries) entry.Page.Visibility = entry.Id == routeId ? Visibility.Visible : Visibility.Collapsed;
        SyncHomeHeading(routeId == "overview");
        if (StillReview.Visibility == Visibility.Visible)
        {
            StillReview.Visibility = Visibility.Collapsed;
            GalleryWorkspace.Visibility = Visibility.Visible;
        }
        PageTitle.Text = active.Title;
        ResizeLayout();
        PageSubtitle.Text = active.Subtitle;
        stagedTheme=null;appearancePickerScope=new();
        if(routeId=="system-care")SelectCareRoute(cacheCareBusy || diskScan!=null || binActive?careRoute:29);
        if(routeId=="diagnostics")SelectMonitorReference(MonitorRouteOverview,new RoutedEventArgs());
        else LeaveMonitorProcesses();
        if(routeId=="appearance") SelectAppearancePane(AppearanceThemesTab,new RoutedEventArgs());
        if (routeId == "overview") RefreshStudioFacts();
        if (routeId == "workshop") RenderWorkshopOffline();
        if (routeId == "tools") SelectToolRoute(53);
        if (routeId == "modes") { RenderModesPreview();SetProfileReference(43); }
        if (routeId == "gaming") { SyncGameBoost(); ShowGameRoute(false); }
        if (routeId == "rgb") RenderRgbPalette();
        if (routeId == "widgets") OpenWidgets();
        UpdateClockTimer();
        if (routeId == "dock")
        {
            DockToggle.IsEnabled = !safeMode && !readOnly;
            SetupWindowsSettingsLinks();ReloadStudioDockOrder(null,null);
        }
        PageScroll.ScrollToTop();
        if(routeId!="wallpaper") { LeaveStagedImport(); CloseCollectionEdit(); }
        if (routeId == "wallpaper")
        {
            SetWallpaperPageHeading(ImportPanel.Visibility==Visibility.Visible?AddMedia:PlaylistPanel.Visibility==Visibility.Visible?PlaylistTab:CollectionTools.Visibility==Visibility.Visible?CollectionsTab:starsOnly?StarMedia:AllMedia);
            ReloadWallpapers();
            LoadGallery();
            RefreshWallpaperTargets();
        }
        else
        {
            ++mediaVersion;
            ClearGif();
            ClearVideo();
        }
        RefreshEffects();
        ApplyStudioLanguage();
        PlayStudioTransition(active.Page);
        if (sender is RadioButton navigation)
        {
            AnimateStudioSelection(navigation);
            if (navigation.IsVisible) navigation.BringIntoView();
        }
    }

    private void OpenStudioEffects(object sender, RoutedEventArgs e) => EffectsNav.IsChecked = true;
    private void OpenLooks(object sender, RoutedEventArgs e) => LooksNav.IsChecked = true;
    private void RefreshDisplays(object sender, RoutedEventArgs e)
    {
        RefreshMonitors();
        (desktopWidgets as DesktopWidgetHost)?.RequestGeometryRefresh();
        ScheduleRecovery();
    }
    private void RefreshDiagnostics(object sender, RoutedEventArgs e) => RefreshPerformanceCounters();
    private void OpenDataFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(store.DirectoryPath);
            Process.Start(new ProcessStartInfo(store.DirectoryPath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            ShowNotice("Не удалось открыть папку данных.");
        }
    }

    private void ThemeChanged(object sender, RoutedEventArgs e)
    {
        if (ready && !syncing && sender is RadioButton { Tag: string value })
        {
            if (studioOptions.Oled) UpdateStudioOptions(studioOptions with { Oled = false });
            Change(prefs with { Theme = value });
            ApplyTheme();
            PlayStudioThemeChange();
        }
    }
    private void AccentChanged(object sender, RoutedEventArgs e)
    {
        if (ready && sender is Button { Tag: string value }) SelectCustomStudioAccent(value);
    }
    private void MotionChanged(object sender, RoutedEventArgs e)
    {
        if (ready && !syncing) Change(prefs with { ReduceMotion = ReduceMotionCheck.IsChecked == true });
    }

    private void SyncControls()
    {
        syncing = true;
        (studioOptions.Oled && prefs.Theme == "Dark" ? OledTheme :
            prefs.Theme == "Light" ? LightTheme : prefs.Theme == "Dark" ? DarkTheme : SystemTheme).IsChecked = true;
        ReduceMotionCheck.IsChecked = prefs.ReduceMotion;
        foreach(var swatch in ReferenceAccentSwatches.Children.OfType<Button>())
        {
            bool picked=Equals(swatch.Tag,StudioAccentChoice);
            swatch.SetResourceReference(BorderBrushProperty,picked?"Ink":"Divider");swatch.BorderThickness=new Thickness(picked?2:1);
            swatch.IsEnabled=!safeMode&&!readOnly;
        }
        StudioAccentInput.IsReadOnly=safeMode||readOnly;
        StudioApplyAccent.IsEnabled=StudioUseSceneAccent.IsEnabled=!safeMode&&!readOnly;
        AccentName.Text = TranslateStudio("Текущий акцент: ") + StudioAccentChoice;
        if (!StudioAccentInput.IsKeyboardFocusWithin) StudioAccentInput.Text = StudioAccentChoice;
        syncing = false;
    }

    private void Change(Preferences next)
    {
        CancelWorkflowForManualChange();
        StopSmartModes("Автоматическое оформление остановлено ручным изменением.");
        if (next == prefs) return;
        InvalidateAuroraProposal();
        modeUndo = null;
        InvalidateAppearanceSequenceState();
        ModeWriteStatusText.Text = string.Empty;
        prefs = next;
        SyncControls();
        ApplyTheme();
        RefreshMonitors();
        if (safeMode || readOnly) return;
        try { store.Save(prefs); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            log.Write("settings_save_failed_" + ex.GetType().Name);
            ShowNotice("Не удалось сохранить настройки. Изменения действуют до закрытия приложения.");
        }
    }

    private void ApplyTheme()
    {
        StudioThemeResources["StudioTextFamily"] = StudioTypography.Current;
        var scene = CurrentScene;
        var rendered = RenderedStudioAppearance;
        bool light = rendered.Theme != "Dark" && (rendered.Theme == "Light" || WindowsIntegration.IsLight());
        var raw = (Color)ColorConverter.ConvertFromString(RenderedStudioAccentChoice);
        static Color Mix(Color c, double f) => Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));
        bool oled = !light && studioOptions.Oled && rendered.Theme == "Dark";
        Color ground = C(light ? scene.LightSurface : oled ? "#000000" : scene.Ground);
        Color panel = C(light ? "#FFFFFF" : oled ? "#0E1016" : scene.Panel);
        Color accent = !light ? raw : raw == C("#9D87FF") ? C("#6346C6") : Mix(raw, 0.57);
        Color elevated = C(light ? "#E8EDF7" : oled ? "#151923" : scene.Elevated);
        if (StudioContrast(accent, panel) < 4.5 || StudioContrast(accent, ground) < 4.5 || StudioContrast(accent, elevated) < 3)
            accent = C(light ? "#5140A9" : "#A99AFF");
        Color accentInk = StudioContrast(accent, Colors.White) >= StudioContrast(accent, Colors.Black)
            ? Colors.White : Colors.Black;
        Color[] colors = [
            ground, panel, elevated,
            C(light ? "#C4CEDE" : scene.Divider), C(light ? "#192238" : "#F3F5FF"), C(light ? "#4E5E77" : "#9EA7BF"),
            accent, accentInk, C(light ? "#126B62" : "#65DFD2")
        ];
        if (SystemParameters.HighContrast)
            colors = [SystemColors.WindowColor, SystemColors.WindowColor, SystemColors.ControlColor,
                SystemColors.WindowTextColor, SystemColors.WindowTextColor, SystemColors.WindowTextColor,
                SystemColors.HighlightColor, SystemColors.HighlightTextColor, SystemColors.WindowTextColor];
        for (int i = 0; i < BrushNames.Length; i++)
            StudioThemeResources[BrushNames[i]] = new SolidColorBrush(colors[i]);
        PaintStudioScene(scene);
        bool high = SystemParameters.HighContrast;
        // Removing a temporary window dictionary also restores the wordmark.
        StudioThemeResources["ActiveStudioBrand"] = FindResource(light ? "StudioBrandLight" : "StudioBrandDark");
        RenderedThemeLabel.Text = StudioThemeLabel();
        // Reference 02: the approved ribbon mark and the name beside it, set apart.
        ShellBrandName.Visibility = Visibility.Collapsed;
        BrandAccessible.Visibility = Visibility.Visible;
        ShellWordmarkIcon.Visibility = high ? Visibility.Collapsed : Visibility.Visible;
        PaintStudioMaterials(scene);
        UpdateStudioLayout();
        if (!StudioMotionAvailable) StopStudioMotion();
        ApplyStudioLanguage();
        RefreshEffects();
    }

    private static Color C(string value) => (Color)ColorConverter.ConvertFromString(value);
    private Brush ResourceBrush(string name) => (Brush)FindResource(name);

    private void LoadStartup()
    {
        syncing = true;
        try
        {
            var state = WindowsIntegration.GetStartup();
            StartupCheck.IsChecked = state.Enabled;
            StartupCheck.IsEnabled = !state.Conflicting;
            StartupHelp.Text = state.Conflicting ? "Другая установка уже зарегистрировала автозапуск. Её запись не будет изменена." :
                "NEXORA управляет только своей записью. Windows может отдельно отключить её в настройках автозагрузки.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            log.Write("startup_unavailable_" + ex.GetType().Name);
            StartupCheck.IsEnabled = false;
            StartupHelp.Text = "Не удалось прочитать параметры автозагрузки Windows.";
        }
        finally { syncing = false; }
    }

    private void StartupChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || syncing || safeMode) return;
        try { WindowsIntegration.SetStartup(StartupCheck.IsChecked == true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
        {
            log.Write("startup_change_failed_" + ex.GetType().Name);
            ShowNotice("Запись автозагрузки не изменена.");
        }
        LoadStartup();
    }

    private void ShowNotice(string message)
    {
        Notice.Visibility = Visibility.Visible;
        Notice.Text = message;
        RememberStudioNotice(message);
    }

    private void RefreshMonitors()
    {
        DisplayMap.Children.Clear();
        PreviewMonitors.Children.Clear();
        MonitorList.Children.Clear();
        var monitors = Forms.Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();
        if(WidgetCreatorPage?.IsVisible==true)RefreshCreatorDisplays(monitors.Select(screen=>screen.DeviceName).ToArray());
        if (WallpaperPage.IsVisible && !safeMode) { RefreshGalleryScreens(); RefreshPlaylistDisplays(); }
        if (desktopWidgetsReady)
        {
            var displays = monitors.Select(screen => screen.DeviceName).ToArray();
            // Every initialized base row and copy, including newer widget kinds.
            foreach (var row in mapRows) RefreshDesktopWidgetMonitor(row.Monitor, displays);
        }
        primaryDisplayKnown = monitors.FirstOrDefault()?.Primary == true;
        if (monitors.Length == 0)
        {
            MonitorDetails.Text = TranslateStudio("Windows не сообщила об активных экранах.");
            return;
        }
        if (!monitors.Any(s => s.DeviceName == selectedMonitor)) selectedMonitor = monitors[0].DeviceName;
        double left = monitors.Min(s => s.Bounds.Left), top = monitors.Min(s => s.Bounds.Top);
        double width = monitors.Max(s => s.Bounds.Right) - left, height = monitors.Max(s => s.Bounds.Bottom) - top;
        double scale = Math.Min(558 / Math.Max(1, width), 166 / Math.Max(1, height));
        for (int i = 0; i < monitors.Length; i++)
        {
            var monitor = monitors[i];
            int number = i + 1;
            var bounds = monitor.Bounds;
            bool selected = monitor.DeviceName == selectedMonitor;
            string label = TranslateStudio("Экран") + $" {number}" + (monitor.Primary ? TranslateStudio(" • основной") : "");
            var card = new Button
            {
                Content = label, Tag = monitor.DeviceName, Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(12, 6, 12, 6), FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal
            };
            card.SetResourceReference(BorderBrushProperty, selected ? "Accent" : "Divider");
            card.Click += SelectMonitor;
            MonitorList.Children.Add(card);
            var diagram = new Border
            {
                Width = Math.Max(1, bounds.Width * scale - 4), Height = Math.Max(1, bounds.Height * scale - 4),
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(selected ? 4 : 2),
                Child = new TextBlock { Text = number.ToString(), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }
            };
            diagram.SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "ControlBorder");
            diagram.SetResourceReference(Border.BackgroundProperty, "Elevated");
            Canvas.SetLeft(diagram, (600 - width * scale) / 2 + (bounds.X - left) * scale + 2);
            Canvas.SetTop(diagram, (208 - height * scale) / 2 + (bounds.Y - top) * scale + 2);
            DisplayMap.Children.Add(diagram);
            // Geometry only. Neither display names nor pixels are part of the preview.
            var screen = new Border
            {
                Width = diagram.Width, Height = diagram.Height, CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(5),
                Child = new TextBlock { Text = number.ToString(), FontSize = 34,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            screen.SetResourceReference(Border.BorderBrushProperty, monitor.Primary ? "Accent" : "ControlBorder");
            screen.SetResourceReference(Border.BackgroundProperty, "Ground");
            Canvas.SetLeft(screen, Canvas.GetLeft(diagram));
            Canvas.SetTop(screen, Canvas.GetTop(diagram));
            PreviewMonitors.Children.Add(screen);
            if (selected) MonitorDetails.Text = $"{label} · {bounds.Width} × {bounds.Height} · позиция {bounds.X}, {bounds.Y}";
        }
    }

    private void SelectMonitor(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string selected }) return;
        selectedMonitor = selected;
        RefreshMonitors();
        MonitorList.Children.OfType<Button>().FirstOrDefault(button => (string?)button.Tag == selected)?.Focus();
    }

    private void CaptureWindow(string path)
    {
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var rendering = new RenderTargetBitmap(
            (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rendering.Render(this);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rendering));
        using (var png = File.Create(path)) encoder.Save(png);
    }

    private void VerifyIsland3ConstructorWindow()
    {
        if (!SystemParameters.HighContrast &&
            (!StudioTypography.PackagedFacesSelected || !FontFamily.Source.Contains("#Inter",StringComparison.Ordinal)))
            throw new InvalidOperationException("Studio packaged typography is not selected.");
        // Actual Studio window render in the safe synthetic smoke profile.
        // No native Host activation, preference changes or device queries.
        var original=islandFrame;var theme=islandLook;
        OpenModuleShortcut(IslandLink,new RoutedEventArgs());
        UpdateLayout();PageScroll.ScrollToTop();UpdateLayout();
        if(!IslandReferencePage.IsVisible||islandPreview is null||islandPreviewNote is null)
            throw new InvalidOperationException("Island 3 settings route not visible.");
        void CheckChip(Button? button)
        {
            if(button is null)throw new InvalidOperationException("Island chip missing.");
            if(SystemParameters.HighContrast)return;
            TextBlock? FindCaption(DependencyObject root)
            {
                if(root is TextBlock text)return text;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                    if(FindCaption(VisualTreeHelper.GetChild(root,i)) is TextBlock child)return child;
                return null;
            }
            var caption=FindCaption(button);
            if(caption?.Foreground is not SolidColorBrush rendered||button.Foreground is not SolidColorBrush expected||
               rendered.Color!=expected.Color||rendered.Color.R<230||rendered.Color.G<230||rendered.Color.B<230)
                throw new InvalidOperationException("Selected Island chip caption does not use readable action foreground.");
        }
        var dir=Path.Combine(store.DirectoryPath,"island3-settings-qa");
        Directory.CreateDirectory(dir);
        try{
            islandFrame="multi-demo";ShowIslandLook();UpdateLayout();
            if(islandPreview.Source is not DrawingImage)throw new InvalidOperationException("Compact constructor not a real drawing.");
            CheckChip(islandCompactCategory);
            CheckChip(islandFramePills.FirstOrDefault(x=>Equals(x.Tag,"multi-demo")));
            CaptureWindow(Path.Combine(dir,"settings-multi-demo.png"));
            islandFrame="home";ShowIslandLook();UpdateLayout();
            if(islandPreview.Source is not BitmapImage home||!home.UriSource.ToString().EndsWith("Island3/home-0.png",StringComparison.Ordinal))
                throw new InvalidOperationException("Expanded native sample not visible.");
            CheckChip(islandExpandedCategory);
            CheckChip(islandFramePills.FirstOrDefault(x=>Equals(x.Tag,"home")));
            CaptureWindow(Path.Combine(dir,"settings-home.png"));
            var fullPreview=CreateIslandPreviewWindow()??throw new InvalidOperationException("Original size preview unavailable.");
            try{
                fullPreview.Show();fullPreview.UpdateLayout();
                var dpi=VisualTreeHelper.GetDpi(fullPreview);
                var frame=new RenderTargetBitmap((int)Math.Ceiling(fullPreview.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(fullPreview.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                frame.Render(fullPreview);
                var output=new PngBitmapEncoder();output.Frames.Add(BitmapFrame.Create(frame));
                using var file=File.Create(Path.Combine(dir,"settings-original-size.png"));output.Save(file);
            }finally{fullPreview.Close();}
            islandFrame="privacy";ShowIslandLook();UpdateLayout();
            if(islandPreview.Source is not BitmapImage privacy||!privacy.UriSource.ToString().EndsWith("Island3/privacy.png",StringComparison.Ordinal))
                throw new InvalidOperationException("Privacy sample not visible.");
            CaptureWindow(Path.Combine(dir,"settings-privacy-demo.png"));
            islandFrame="clipboard";ShowIslandLook();UpdateLayout();
            if(islandPreview.Source is not BitmapImage clipboard||!clipboard.UriSource.ToString().EndsWith("Island3/clipboard.png",StringComparison.Ordinal))
                throw new InvalidOperationException("Safe clipboard sample not visible.");
            CaptureWindow(Path.Combine(dir,"settings-clipboard.png"));
            if(islandColumns is null||islandColumns.Children.Count<2)throw new InvalidOperationException("Appearance controls missing.");
            var settings=(FrameworkElement)islandColumns.Children[1];
            var offset=PageScroll.VerticalOffset+settings.TranslatePoint(new Point(0,0),PageScroll).Y;
            PageScroll.ScrollToVerticalOffset(Math.Max(0,offset-12));UpdateLayout();
            CaptureWindow(Path.Combine(dir,"settings-appearance.png"));
        }finally{
            islandFrame=original;islandLook=theme;ShowIslandLook();LeaveIslandReference();ModesNav.IsChecked=true;UpdateLayout();
        }
    }

    internal void RunSmoke()
    {
        if (!IsLoaded || ActualWidth < MinWidth || string.IsNullOrEmpty(PageSubtitle.Text) ||
            MonitorList.Children.Count != Forms.Screen.AllScreens.Length)
            throw new InvalidOperationException("Dashboard did not initialize.");
        if (!IsWithinWorkArea())
        {
            log.Write("startup_window_exceeds_work_area");
            throw new InvalidOperationException("The startup window exceeded the monitor work area.");
        }
        if (AppVersionLabel.Text != typeof(MainWindow).Assembly.GetName().Version?.ToString(3))
            throw new InvalidOperationException("The displayed build version disagreed with the installed assembly.");
        CaptureWindow(Path.Combine(store.DirectoryPath, "smoke-window.png"));
        LooksNav.IsChecked = true;
        if (LooksPage.Visibility != Visibility.Visible || StartupCheck.IsEnabled) throw new InvalidOperationException("Appearance failed.");
        LightTheme.IsChecked = true;
        if (prefs.Theme != "Light") throw new InvalidOperationException("Theme failed.");
        GamingNav.IsChecked=true;hubSection.IsExpanded=true;UpdateLayout();
        if(!hubSection.IsVisible || !hubLive.IsVisible || !hubLive.Text.Contains("Нет подтверждённых") ||
            recordHub.IsEnabled || hubRecoveryChoice.IsEnabled || endpointWriter!=null || hubSensors.IsEnabled || frameMeasure.IsEnabled || frameTarget.Items.Count!=0 ||
            hubActions.Any(x=>x.IsEnabled) || hubPast.Visibility!=Visibility.Collapsed || gameProbeTimer.IsEnabled || hubDevice.Text.Length!=0 || hubSystem.Text.Length!=0)
            throw new InvalidOperationException("Gaming Hub exposed capture or hardware in safe mode.");
        hubSection.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(store.DirectoryPath,"smoke-gaming-hub.png"));
        DarkTheme.IsChecked=true;UpdateLayout();
        PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset+hubSection.TranslatePoint(new Point(),PageScroll).Y-8);
        UpdateLayout();CaptureWindow(Path.Combine(store.DirectoryPath,"smoke-gaming-hub-dark.png"));
        LightTheme.IsChecked=true;UpdateLayout();
        log.Write("gaming_hub_empty_and_safe_controls_verified");
        VerifyFrameMeterRevocationSmoke();
        VerifyGamingV11ScenesForSmoke(store.DirectoryPath);
        VerifyMeasuredReportForSmoke(store.DirectoryPath);
        hubSection.IsExpanded=false;
        VerifyCompactGamingProfileForSmoke(store.DirectoryPath);
        SmokeWallpaper(store.DirectoryPath);
        VerifyWallpaperGifQa();
        var fixture = VerifiedWallpaperVideoFixture();
        if (StartDesktopVideo.IsEnabled || PrepareWindowsLayer.IsEnabled || ImportProjects.IsEnabled ||
            GamingButton.IsEnabled || GameAuto.IsEnabled || GameChoose.IsEnabled || LauncherScan.IsEnabled || LauncherUse.IsEnabled || desktopAllowed)
            throw new InvalidOperationException("Safe mode allowed desktop changes.");
        var project = Directory.CreateDirectory(Path.Combine(store.DirectoryPath, "qa-project-" + Guid.NewGuid().ToString("N")));
        File.WriteAllBytes(Path.Combine(project.FullName, "sample.mp4"), fixture.Bytes);
        File.WriteAllText(Path.Combine(project.FullName, "project.json"),
            """{"type":"video","title":"Тестовый клип","file":"sample.mp4"}""");
        var qaLibrary = new WallpaperProjects(project.FullName);
        ProjectReport.Text = qaLibrary.Import(project.FullName, default).Single();
        ProjectVideos.ItemsSource = qaLibrary.List();
        if (GalleryAdd.IsEnabled || MediaGrid.Items.Count != 0)
            throw new InvalidOperationException("Safe mode exposed gallery writes or local media.");
        if (ProjectVideos.Items.Count != 1) throw new InvalidOperationException("Test project missing.");
        ProjectVideos.SelectedIndex = 0;
        UpdateLayout();
        PageScroll.ScrollToTop();
        UpdateLayout();
        CaptureWindow(Path.Combine(store.DirectoryPath, "smoke-video.png"));
        ProjectVideos.ItemsSource = null;
        ProjectReport.Text = "";
        WidgetsNav.IsChecked = true;SelectWidgetPane(BoardTab,new RoutedEventArgs());
        if (!widgetClockTimer.IsEnabled) throw new InvalidOperationException("Widget sampling did not start upon navigation.");
        if (WallpaperPage.IsVisible || WidgetsPage.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(WidgetClock.Text) ||
            WidgetNote.IsEnabled || WidgetSave.IsEnabled || WidgetNote.Text.Length != 0)
            throw new InvalidOperationException("Safe smoke must never expose or save a private widget note.");
        if (WidgetPower.Text != "Недоступно в безопасном режиме")
            throw new InvalidOperationException("Widget power telemetry ignored safe mode.");
        var movedClock = board.Tiles[0] with { Column = 2, Width = 8 };
        board = board with { Tiles = [movedClock, board.Tiles[1], board.Tiles[2]] };
        RenderTiles();
        if (Grid.GetColumn(ClockCard) != 2 || Grid.GetColumnSpan(ClockCard) != 8 ||
            Grid.GetRow(CalendarCard) != 6 || EditLayout.IsEnabled)
            throw new InvalidOperationException("Widget grid rendering or safe-mode editing guard failed.");
        WidgetCalendar.DisplayMode = System.Windows.Controls.CalendarMode.Year;
        WidgetCalendar.DisplayDate = new DateTime(2001, 2, 1);
        CalendarToday.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (WidgetCalendar.DisplayMode != System.Windows.Controls.CalendarMode.Month ||
            WidgetCalendar.DisplayDate.Date != DateTime.Today || WidgetCalendar.SelectedDate != DateTime.Today)
            throw new InvalidOperationException("Calendar failed to return to today.");
        EffectsNav.IsChecked = true;
        if (widgetClockTimer.IsEnabled) throw new InvalidOperationException("Widget sampling continued after navigation away.");
        if (WidgetsPage.IsVisible || !EffectsPage.IsVisible || EffectRunning || EffectToggle.IsEnabled || EffectSurface.Background is null)
            throw new InvalidOperationException("The private integrated Effects page was not static in protected mode.");
        EffectToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (EffectRunning) throw new InvalidOperationException("Effects started in safe mode.");
        ModesNav.IsChecked = true;
        if (!ModesPage.IsVisible || EffectsPage.IsVisible || EffectRunning || WorkshopPage.IsVisible || OverviewPage.IsVisible || LooksPage.IsVisible || DiagnosticsPage.IsVisible)
            throw new InvalidOperationException("Modes did not occupy the registered integration route.");
        VerifyModesPreviewSmoke();
        Island3CompactPreview.VerifyAndCapture(store.DirectoryPath);
        VerifyIsland3ConstructorWindow();
        log.Write("island3_constructor_synthetic_preview_passed");
        RgbNav.IsChecked = true;
        if (!RgbPage.IsVisible || ModesPage.IsVisible || RgbRefresh.IsEnabled || rgbRequest is not null)
            throw new InvalidOperationException("The private RGB route did not stay offline in protected mode.");
        VerifyRgbPaletteSmoke();
        WorkshopNav.IsChecked = true;
        if (!WorkshopPage.IsVisible || RgbPage.IsVisible || ModesPage.IsVisible || OverviewPage.IsVisible || LooksPage.IsVisible || DiagnosticsPage.IsVisible)
            throw new InvalidOperationException("Workshop did not occupy the registered integration route.");
        VerifyWorkshopOfflineSmoke();
        RunDockControlSmoke();
        VerifyWallpaperSessionsSmoke();
        VerifyGalleryVirtualizationSmoke();
        VerifyWallpaperQualitySmoke();
        VerifyPlaylistEditorSmoke();
        SystemCareNav.IsChecked = true;
        if (!SystemCarePage.IsVisible || DiskScanStart.IsEnabled || DiskScanCancel.IsEnabled ||
            CacheAnalysis.IsEnabled || QuickClean.IsEnabled || DeepAudit.IsEnabled || GameAudit.IsEnabled)
            throw new InvalidOperationException("System Care analyzer exposed background operations in safe mode.");
        if (WorkshopPage.IsVisible) throw new InvalidOperationException("Workshop remained open on the Dock route.");
        DiagnosticsNav.IsChecked = true;
        if (WorkshopPage.IsVisible) throw new InvalidOperationException("Workshop did not release its route.");
        if (DiagnosticsPage.Visibility != Visibility.Visible || string.IsNullOrEmpty(DiagnosticsValue.Text) ||
            string.IsNullOrEmpty(DiagnosticsCpu.Text) || string.IsNullOrEmpty(DiagnosticsDisk.Text) ||
            performanceTimer is not { IsEnabled: false } || NetworkMeasure.IsEnabled || NetworkCancel.IsEnabled)
            throw new InvalidOperationException("Diagnostics failed.");
        store.Save(prefs);
        if (store.Load().Value != prefs) throw new InvalidOperationException("Preferences round-trip failed.");
    }
}
