using System;
using System.Linq;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private void WorkshopFilterChanged(object sender, RoutedEventArgs e)
    {
        if (ready && WorkshopPage.IsVisible) RenderWorkshopOffline();
    }

    private static Version WorkshopRunningVersion()
    {
        var runningVersion = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0, 0);
        return new Version(runningVersion.Major, runningVersion.Minor, Math.Max(0, runningVersion.Build));
    }

    private void RenderWorkshopOffline()
    {
        var app = WorkshopRunningVersion();
        var entries = WorkshopOfflineCatalog.Search(WorkshopQuery.Text,
            (WorkshopSampleKind)WorkshopCategory.SelectedIndex, WorkshopCompatibleOnly.IsChecked == true, app);
        WorkshopItems.ItemsSource = entries.Select(x => new
        {
            x.Sample.Title, x.Sample.Description,
            Category = x.Sample.Kind switch
            {
                WorkshopSampleKind.Effects => "Эффекты", WorkshopSampleKind.Appearance => "Оформление", _ => "Виджеты"
            },
            Availability = x.Compatible ? "Подходит для этой версии · пример" :
                $"Требуется NEXORA {x.Sample.MinimumApp}"
        }).ToArray();
        WorkshopCount.Text = entries.Count == 0 ? "Ничего не найдено." : $"Найдено примеров: {entries.Count}";
    }

    private void VerifyWorkshopOfflineSmoke()
    {
        WorkshopExamplesExpand.IsExpanded=true;UpdateLayout();
        if (!WorkshopQuery.IsVisible || !WorkshopItems.IsVisible)throw new InvalidOperationException("Workshop examples not reachable.");
        if (WorkshopItems.Items.Count != 3) throw new InvalidOperationException("Workshop samples were not loaded offline.");
        WorkshopCompatibleOnly.IsChecked = true;
        int compatible = WorkshopOfflineCatalog.Search(null, WorkshopSampleKind.All, true, WorkshopRunningVersion()).Count;
        if (WorkshopItems.Items.Count != compatible) throw new InvalidOperationException("Workshop compatibility filter was not applied.");
        WorkshopCompatibleOnly.IsChecked = false;
        WorkshopQuery.Text = "МОРОЗ";
        if (WorkshopItems.Items.Count != 1) throw new InvalidOperationException("Workshop search did not ignore case.");
        WorkshopCategory.SelectedIndex = 1;
        if (WorkshopItems.Items.Count != 0 || WorkshopCount.Text != "Ничего не найдено.")
            throw new InvalidOperationException("Workshop did not report empty filters.");
    }
}
