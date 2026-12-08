using System;
using System.IO;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private WidgetClockCorner clockCorner = WidgetClockCorner.TopRight;
    private bool syncingClockCorner;
    private WidgetClockCornerStore ClockCornerStore => new(Path.Combine(store.DirectoryPath, "widgets"));

    private void InitializeFloatingClockCorner()
    {
        if (safeMode || readOnly) return;
        try
        {
            clockCorner = ClockCornerStore.Load();
            FloatingClockCorner.IsEnabled = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            FloatingClockCorner.ToolTip = "Настройка угла недоступна. Сохранённый файл не изменён.";
        }
        SyncFloatingClockCorner();
    }

    private void SyncFloatingClockCorner()
    {
        syncingClockCorner = true;
        try { FloatingClockCorner.SelectedValue = clockCorner.ToString(); }
        finally { syncingClockCorner = false; }
    }

    private void SelectFloatingClockCorner(object sender, SelectionChangedEventArgs e)
    {
        if (syncingClockCorner || safeMode || readOnly ||
            sender is not ComboBox { IsEnabled: true, SelectedValue: string name } ||
            !Enum.TryParse<WidgetClockCorner>(name, out var selected) || selected == clockCorner) return;

        try
        {
            ClockCornerStore.Save(selected);
            clockCorner = selected;
            RefreshFloatingClock();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SyncFloatingClockCorner();
            WidgetStatus.Text = "Не удалось сохранить угол часов. Прежняя настройка оставлена.";
        }
    }
}
