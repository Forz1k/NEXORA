using System;
using System.IO;
using Nexora.Core;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private DockWindow? dock;
    private string? dockDisplay;
    private readonly DockDisplayRecovery dockRecovery = new();
    private DispatcherTimer? dockRetry;

    private void DockToggleKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || Keyboard.Modifiers != ModifierKeys.None || !DockToggle.IsKeyboardFocused) return;
        e.Handled = true;
        FocusDockSearch();
    }

    private bool FocusDockSearch()
    {
        if (safeMode || readOnly) return false;
        if (dock is null) ToggleDock(DockToggle, new RoutedEventArgs());
        return dock is { IsVisible: true } panel && panel.Activate() && panel.FocusSearch();
    }

    private void ToggleDock(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly) return;
        if (dock is { } current)
        {
            current.Close();
            return;
        }
        var host = new WindowInteropHelper(this).Handle;
        if (host == IntPtr.Zero) return;
        var screen = Forms.Screen.FromHandle(host);
        var panel = new DockWindow(orderStore: new DockOrderStore(Path.Combine(store.DirectoryPath, "dock")),
            allowsStudioMotion: () => StudioMotionAvailable);
        dock = panel;
        dockDisplay = screen.DeviceName;
        dockRecovery.Reset();
        panel.Closed += (_, _) =>
        {
            if (!ReferenceEquals(dock, panel)) return;
            dockRetry?.Stop();
            dockRecovery.Reset();
            dock = null;
            dockDisplay = null;
            DockToggle.Content = "Открыть панель запуска"; if(CustomizerPage.IsVisible)ReloadStudioDockOrder(null,null);
        };
        panel.ClosedWithEscape += (_, _) =>
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            if (Activate()) DockToggle.Focus();
        };
        panel.DpiChanged += (_, _) => Dispatcher.BeginInvoke((Action)(() =>
        {
            if (ReferenceEquals(dock, panel) && panel.IsVisible) RefreshDock();
        }));
        try
        {
            if (DockPlacement.Fit(panel, screen.DeviceName))
            {
                panel.Show();
                if (DockPlacement.Fit(panel, screen.DeviceName))
                {
                    DockToggle.Content = "Закрыть панель запуска"; ReferenceDockSelection(null,null);
                    DockStatus.Text = "";
                    return;
                }
            }
        }
        catch (InvalidOperationException) { }
        if (ReferenceEquals(dock, panel)) panel.Close();
        DockStatus.Text = "Не удалось разместить панель на выбранном экране.";
    }

    private void RefreshDock()
    {
        if (dock is { } panel && dockDisplay is { } display)
            ApplyDockTopology(panel, () => DockPlacement.Fit(panel, display), Environment.TickCount64);
    }

    private void ApplyDockTopology(DockWindow panel, Func<bool> fitChosenDisplay, long now)
    {
        if (!ReferenceEquals(dock, panel)) return;
        bool fit = fitChosenDisplay();
        if (fit && !panel.IsVisible)
        {
            panel.Show();
            fit = fitChosenDisplay();
        }
        switch (dockRecovery.Observe(fit, now))
        {
            case DockDisplayAction.Keep:
                dockRetry?.Stop();
                return;
            case DockDisplayAction.WaitHidden:
                if (panel.IsVisible) panel.Hide();
                RetryDockDisplay();
                return;
            default:
                panel.Close();
                DockStatus.Text = "Экран панели недоступен. Открой панель заново на нужном экране.";
                return;
        }
    }

    private void RetryDockDisplay()
    {
        if (dockRetry?.IsEnabled == true) return;
        if (dockRetry is null)
        {
            dockRetry = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            dockRetry.Tick += (_, _) => RefreshDock();
        }
        dockRetry.Start();
    }

    internal void ExerciseDockTopologyReplay()
    {
        var panel = dock ?? throw new InvalidOperationException("The Dock was not open for topology replay.");
        string display = dockDisplay ?? throw new InvalidOperationException("No chosen display.");
        var hwnd = new WindowInteropHelper(panel).Handle;
        var foreground = DockPlacement.GetForegroundWindow();
        const int time = 10_000;

        // A small synthetic work area inside the real screen: move only this test Dock.
        var screenArea = Forms.Screen.FromHandle(hwnd).WorkingArea;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(panel);
        int compactWidth = (int)Math.Ceiling(340 * dpi.DpiScaleX) + 24;
        int compactHeight = (int)Math.Ceiling(168 * dpi.DpiScaleY) + 24;
        if (screenArea.Width < compactWidth || screenArea.Height < compactHeight)
            throw new InvalidOperationException("The hosted display is too small for Dock work-area replay.");
        var compactArea = new System.Drawing.Rectangle(screenArea.Left, screenArea.Top, compactWidth, compactHeight);
        if (!DockPlacement.FitInWorkArea(panel, compactArea) ||
            !DockPlacement.GetWindowRect(hwnd, out var compactBounds) ||
            Math.Abs(compactBounds.Left - compactArea.Left - 12) > 1 ||
            Math.Abs(compactBounds.Right - compactArea.Right + 12) > 1 ||
            Math.Abs(compactBounds.Top - compactArea.Top - 12) > 1 ||
            Math.Abs(compactBounds.Bottom - compactArea.Bottom + 12) > 1 ||
            DockPlacement.GetForegroundWindow() != foreground ||
            !DockPlacement.Fit(panel, display))
            throw new InvalidOperationException("The compact Dock did not fit or changed foreground.");
        ApplyDockTopology(panel, () => false, time);
        ApplyDockTopology(panel, () => false, time + 350);
        if (!ReferenceEquals(dock, panel) || panel.IsVisible)
            throw new InvalidOperationException("A short display outage was not hidden safely.");

        ApplyDockTopology(panel, () => DockPlacement.Fit(panel, display), time + 600);
        if (!ReferenceEquals(dock, panel) || !panel.IsVisible || new WindowInteropHelper(panel).Handle != hwnd ||
            Forms.Screen.FromHandle(hwnd).DeviceName != display)
            throw new InvalidOperationException("The same Dock did not recover on the original display.");

        ApplyDockTopology(panel, () => false, time + 800);
        ApplyDockTopology(panel, () => false, time + 1_500);
        if (!ReferenceEquals(dock, panel) || panel.IsVisible)
            throw new InvalidOperationException("An earlier outage incorrectly shortened the later grace period.");
        ApplyDockTopology(panel, () => false, time + 2_000);
        if (dock is not null || panel.IsVisible || dockRetry?.IsEnabled == true || DockPlacement.GetForegroundWindow() != foreground)
            throw new InvalidOperationException("An unavailable display did not close the panel safely.");
        ApplyDockTopology(panel, () => true, time + 2_100);
        if (dock is not null || panel.IsVisible)
            throw new InvalidOperationException("Reconnection reopened the closed panel unexpectedly.");
    }

    internal void RunDockControlSmoke()
    {
        CustomizerNav.IsChecked = true;
        if (CustomizerPage.Visibility != Visibility.Visible || DockToggle.IsEnabled || WindowsSettingsLinksHost.IsEnabled ||
            WindowsSettingsLinksHost.Content is not WindowsSettingsLinks)
            throw new InvalidOperationException("The safe mode customizer exposed live controls or misplaced Settings.");
        WindowsSettingsLinks.VerifyButtonRouting();
        string? selected = null;
        int launchRequests = 0;
        var panel = new DockWindow(id => id == "note", id => { selected = id; launchRequests++; return true; });
        try
        {
            panel.ExerciseSearch("note");
            if (selected != "note" || launchRequests != 1)
                throw new InvalidOperationException("Dock click did not route to the selected catalog entry.");
            panel.ExerciseEnterRepeat();
            if (selected != "note" || launchRequests != 2)
                throw new InvalidOperationException("Holding Enter requested more than one launch.");
        }
        finally { panel.Close(); }
    }
}

