using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private string widgetSurface = "standard";
    private WidgetSurfaceStore SurfaceStore => new(Path.Combine(store.DirectoryPath, "widgets"));

    private void LoadWidgetSurface()
    {
        if (safeMode || readOnly) return;
        WidgetSurfaceControls.IsEnabled = true;
        try { widgetSurface = SurfaceStore.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { widgetSurface = "standard"; }
        ApplyWidgetSurface();
    }

    private void SelectWidgetSurface(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || sender is not Button { Tag: string value }) return;
        try
        {
            SurfaceStore.Save(value);
            widgetSurface = value;
            ApplyWidgetSurface();
            WidgetStatus.Text = SystemParameters.HighContrast
                ? "Оформление сохранено. Пока используется высокая контрастность Windows."
                : "Оформление сохранено.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { WidgetStatus.Text = "Не удалось изменить оформление. Исходный файл не изменён."; }
    }

    private void ApplyWidgetSurface()
    {
        string mode = SystemParameters.HighContrast ? "standard" : widgetSurface;
        foreach (var card in new[] { ClockCard, NoteCard, CalendarCard, MemoryCard, TimerCard, ChecklistCard })
        {
            card.ClearValue(Border.BackgroundProperty);
            card.ClearValue(Border.BorderBrushProperty);
            card.ClearValue(Border.BorderThicknessProperty);
            if (mode == "standard") continue;
            card.SetResourceReference(Border.BackgroundProperty, "Ground");
            if (mode == "outline")
            {
                card.SetResourceReference(Border.BorderBrushProperty, "Divider");
                card.BorderThickness = new Thickness(2);
            }
            else card.BorderThickness = new Thickness(0);
        }
    }

    internal void RunWidgetSurfaceQa()
    {
        OutlinedSurface.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool visual = SystemParameters.HighContrast
            ? ClockCard.ReadLocalValue(Border.BorderThicknessProperty) == DependencyProperty.UnsetValue
            : ClockCard.BorderThickness == new Thickness(2);
        if (SurfaceStore.Load() != "outline" || !visual)
            throw new InvalidOperationException("Widget style did not persist or render as expected.");
    }
}
