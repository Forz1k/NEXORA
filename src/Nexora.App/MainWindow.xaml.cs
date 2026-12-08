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

    internal MainWindow(SettingsStore store, LocalLog log, SettingsRead read, bool safeMode)
    {
        this.store = store;
        this.log = log;
        this.safeMode = safeMode;
        readOnly = read.Status is SettingsStatus.NewerVersion or SettingsStatus.Unavailable;
        prefs = safeMode ? new Preferences { Theme = "Dark", ReduceMotion = true } : read.Value;
        InitializeComponent();
        AppVersionLabel.Text = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        InitializeWidgets();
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
        DpiChanged += (_, _) => Dispatcher.BeginInvoke((Action)(() => FitToWorkArea(center: false)));
        SyncControls();
        ApplyTheme();
        RefreshMonitors();
        ReadDiagnostics();
        if (safeMode)
        {
            StartupHelp.Text = "В безопасном режиме настройки не записываются, автозапуск не изменяется.";
            OpenData.IsEnabled = false;
            FloatingClockToggle.IsEnabled = false;
            ShowNotice("Безопасный режим. Изменения оформления действуют только до закрытия.");
        }
        else
        {
            LoadStartup();
            if (read.Status is SettingsStatus.RestoredBackup) ShowNotice("Использована последняя исправная копия настроек.");
            if (read.Status is SettingsStatus.Invalid) ShowNotice("Настройки повреждены. Используются значения по умолчанию.");
            if (readOnly)
            {
                FloatingClockToggle.IsEnabled = false;
                ShowNotice("Сохранение недоступно. Исходные настройки не будут перезаписаны.");
            }
        }
        ready = true;
        HomeNav.IsChecked = true;
        SizeChanged += (_, _) => ResizeLayout();
        ResizeLayout();
        SystemEvents.DisplaySettingsChanged += SystemDisplaysChanged;
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
    }

    private void ResizeLayout()
    {
        Sidebar.Width = ActualWidth >= 900 ? 218 : ActualWidth >= 600 ? 166 : 136;
        Sidebar.Padding = new Thickness(ActualWidth >= 600 ? 18 : 10);
        double gutter = ActualWidth >= 900 ? 28 : ActualWidth >= 600 ? 16 : 10;
        MainContent.Margin = new Thickness(gutter, 25, gutter, 12);
    }

    internal void Open()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        FitToWorkArea(center: false);
        Activate();
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (Application.Current is App { Exiting: false } && TrayAvailable)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void WindowClosed(object? sender, EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= SystemDisplaysChanged;
        SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
        if (Application.Current is App { Exiting: false }) Application.Current.Shutdown();
    }

    private void SystemDisplaysChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke((Action)(() => { FitToWorkArea(center: false); RefreshMonitors(); RefreshFloatingClock(); }));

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
        Dispatcher.BeginInvoke((Action)(() => { ApplyTheme(); ApplyWidgetSurface(); RefreshMonitors(); }));

    private void Navigate(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        bool overview = ReferenceEquals(sender, HomeNav);
        bool looks = ReferenceEquals(sender, LooksNav);
        bool widgets = ReferenceEquals(sender, WidgetsNav);
        OverviewPage.Visibility = overview ? Visibility.Visible : Visibility.Collapsed;
        LooksPage.Visibility = looks ? Visibility.Visible : Visibility.Collapsed;
        WidgetsPage.Visibility = widgets ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsPage.Visibility = !overview && !looks && !widgets ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = overview ? "Рабочий стол" : looks ? "Оформление" : widgets ? "Виджеты" : "Диагностика";
        PageSubtitle.Text = overview ? "Экраны, локальные модули и быстрые действия." : looks ?
            "Выбери тему и акцент NEXORA." : widgets ? "Локальные виджеты и отдельное окно часов." :
            "Состояние и локальные данные приложения.";
        var active = overview ? OverviewPage : looks ? LooksPage : widgets ? WidgetsPage : DiagnosticsPage;
        if (!overview && !looks && !widgets) ReadDiagnostics();
        if (widgets) OpenWidgets();
        UpdateClockTimer();
        active.BeginAnimation(OpacityProperty, null);
        if (!prefs.ReduceMotion && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            active.BeginAnimation(OpacityProperty, new DoubleAnimation(0.82, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
    }

    private void OpenLooks(object sender, RoutedEventArgs e) => LooksNav.IsChecked = true;
    private void RefreshDisplays(object sender, RoutedEventArgs e) => RefreshMonitors();
    private void RefreshDiagnostics(object sender, RoutedEventArgs e) => ReadDiagnostics();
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
            Change(prefs with { Theme = value });
    }
    private void AccentChanged(object sender, RoutedEventArgs e)
    {
        if (ready && sender is Button { Tag: string value }) Change(prefs with { Accent = value });
    }
    private void MotionChanged(object sender, RoutedEventArgs e)
    {
        if (ready && !syncing) Change(prefs with { ReduceMotion = ReduceMotionCheck.IsChecked == true });
    }

    private void SyncControls()
    {
        syncing = true;
        (prefs.Theme == "Light" ? LightTheme : prefs.Theme == "Dark" ? DarkTheme : SystemTheme).IsChecked = true;
        ReduceMotionCheck.IsChecked = prefs.ReduceMotion;
        AccentName.Text = "Текущий акцент: " + prefs.Accent;
        syncing = false;
    }

    private void Change(Preferences next)
    {
        if (next == prefs) return;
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
        bool light = prefs.Theme != "Dark" && (prefs.Theme == "Light" || WindowsIntegration.IsLight());
        var raw = (Color)ColorConverter.ConvertFromString(prefs.Accent);
        static Color Mix(Color c, double f) => Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));
        Color accent = light ? Mix(raw, 0.54) : raw;
        Color[] colors = [
            C(light ? "#F2F4FF" : "#0C1020"), C(light ? "#FFFFFF" : "#151A2D"), C(light ? "#E9EDFC" : "#1D2440"),
            C(light ? "#C8D1EB" : "#303A58"), C(light ? "#171E34" : "#F3F5FF"), C(light ? "#4C5879" : "#A9B2CC"),
            accent, C(light ? "#FFFFFF" : "#120D26"), C(light ? "#146B58" : "#73E3C5")
        ];
        if (SystemParameters.HighContrast)
            colors = [SystemColors.WindowColor, SystemColors.WindowColor, SystemColors.ControlColor,
                SystemColors.WindowTextColor, SystemColors.WindowTextColor, SystemColors.WindowTextColor,
                SystemColors.HighlightColor, SystemColors.HighlightTextColor, SystemColors.WindowTextColor];
        for (int i = 0; i < BrushNames.Length; i++)
            Application.Current.Resources[BrushNames[i]] = new SolidColorBrush(colors[i]);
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
    }

    private void RefreshMonitors()
    {
        DisplayMap.Children.Clear();
        MonitorList.Children.Clear();
        var monitors = Forms.Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();
        if (monitors.Length == 0)
        {
            MonitorDetails.Text = "Windows не сообщила об активных экранах.";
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
            string label = $"Экран {number}" + (monitor.Primary ? " • основной" : "");
            var card = new Button
            {
                Content = label, Tag = monitor.DeviceName, Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(12, 6, 12, 6), FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                BorderBrush = ResourceBrush(selected ? "Accent" : "Divider")
            };
            card.Click += SelectMonitor;
            MonitorList.Children.Add(card);
            var diagram = new Border
            {
                Width = Math.Max(1, bounds.Width * scale - 4), Height = Math.Max(1, bounds.Height * scale - 4),
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = ResourceBrush(selected ? "Accent" : "Divider"), Background = ResourceBrush("Elevated"),
                Child = new TextBlock { Text = number.ToString(), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }
            };
            Canvas.SetLeft(diagram, (600 - width * scale) / 2 + (bounds.X - left) * scale + 2);
            Canvas.SetTop(diagram, (208 - height * scale) / 2 + (bounds.Y - top) * scale + 2);
            DisplayMap.Children.Add(diagram);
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

    private void ReadDiagnostics()
    {
        using var process = Process.GetCurrentProcess();
        DiagnosticsValue.Text = $"Рабочий набор: {process.WorkingSet64 / (1024d * 1024):F1} МБ · CPU с запуска: {process.TotalProcessorTime.TotalSeconds:F2} с";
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
        CaptureWindow(Path.Combine(store.DirectoryPath, "smoke-window.png"));
        LooksNav.IsChecked = true;
        if (LooksPage.Visibility != Visibility.Visible || StartupCheck.IsEnabled) throw new InvalidOperationException("Appearance failed.");
        LightTheme.IsChecked = true;
        if (prefs.Theme != "Light") throw new InvalidOperationException("Theme failed.");
        DiagnosticsNav.IsChecked = true;
        if (DiagnosticsPage.Visibility != Visibility.Visible || string.IsNullOrEmpty(DiagnosticsValue.Text))
            throw new InvalidOperationException("Diagnostics failed.");
        WidgetsNav.IsChecked = true;
        if (WidgetsPage.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(WidgetClock.Text) ||
            WidgetNote.IsEnabled || WidgetSave.IsEnabled || WidgetNote.Text.Length != 0)
            throw new InvalidOperationException("Safe smoke must never expose or save a private widget note.");
        if (WidgetNetwork.Text != "Недоступно в безопасном режиме" || networkObservationPending || lastNetworkObservation is not null)
            throw new InvalidOperationException("Network counters were not disabled in safe mode.");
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
        store.Save(prefs);
        if (store.Load().Value != prefs) throw new InvalidOperationException("Preferences round-trip failed.");
    }
}
