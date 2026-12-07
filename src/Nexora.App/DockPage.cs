using System;
using System.IO;
using Nexora.Core;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private DockWindow? dock;
    private string? dockDisplay;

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
        var panel = new DockWindow(orderStore: new DockOrderStore(Path.Combine(store.DirectoryPath, "dock")));
        dock = panel;
        dockDisplay = screen.DeviceName;
        panel.Closed += (_, _) =>
        {
            if (!ReferenceEquals(dock, panel)) return;
            dock = null;
            dockDisplay = null;
            DockToggle.Content = "Открыть панель запуска";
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
                    DockToggle.Content = "Закрыть панель запуска";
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
        if (dock is { } panel && (dockDisplay is not { } display || !DockPlacement.Fit(panel, display)))
            panel.Close();
    }

    internal void RunDockControlSmoke()
    {
        CustomizerNav.IsChecked = true;
        if (CustomizerPage.Visibility != Visibility.Visible || DockToggle.IsEnabled)
            throw new InvalidOperationException("The safe mode customizer exposed live controls.");
        string? selected = null;
        var panel = new DockWindow(id => id == "note", id => { selected = id; return true; });
        try
        {
            panel.ExerciseSearch("note");
            if (selected != "note") throw new InvalidOperationException("Dock click did not route to the selected catalog entry.");
        }
        finally { panel.Close(); }
    }
}
