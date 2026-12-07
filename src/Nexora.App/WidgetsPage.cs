using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private static readonly Guid ClockTileId = new("830e7dc6-7ff8-4fc7-a2af-18696c446ad0");
    private static readonly Guid NoteTileId = new("35b843f6-f6e1-4120-ba1b-409700cb81f4");
    private readonly DispatcherTimer widgetClockTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private bool widgetNoteOpened;
    private WidgetBoardStore WidgetStore => new(Path.Combine(store.DirectoryPath, "widgets"));

    private void InitializeWidgets()
    {
        widgetClockTimer.Tick += (_, _) => RenderClock();
        IsVisibleChanged += (_, _) => UpdateClockTimer();
        StateChanged += (_, _) => UpdateClockTimer();
        Closed += (_, _) => widgetClockTimer.Stop();
    }

    private void OpenWidgets()
    {
        RenderClock();
        if (widgetNoteOpened) return;
        widgetNoteOpened = true;
        if (safeMode || readOnly)
        {
            WidgetStatus.Text = "Локальная заметка недоступна в режиме без записи.";
            return;
        }
        try
        {
            var board = WidgetStore.Load();
            if (!Editable(board))
            {
                WidgetStatus.Text = "Эта раскладка не поддерживается простым редактором. Файл не изменён.";
                return;
            }
            WidgetNote.Text = board.Tiles.FirstOrDefault(tile => tile.Id == NoteTileId)?.Note ?? "";
            WidgetNote.IsEnabled = WidgetSave.IsEnabled = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            WidgetStatus.Text = "Не удалось открыть заметку. Исходный файл не изменён.";
        }
    }

    private void ShowCalendarToday(object sender, RoutedEventArgs e)
    {
        var today = DateTime.Today;
        WidgetCalendar.DisplayMode = System.Windows.Controls.CalendarMode.Month;
        WidgetCalendar.DisplayDate = today;
        WidgetCalendar.SelectedDate = today;
    }

    private void RenderClock()
    {
        var now = DateTime.Now;
        WidgetClock.Text = now.ToString("HH:mm");
        WidgetDate.Text = now.ToString("dddd, d MMMM");
    }

    private void UpdateClockTimer()
    {
        bool animate = IsVisible && WindowState != WindowState.Minimized && WidgetsPage.Visibility == Visibility.Visible;
        if (animate)
        {
            RenderClock();
            widgetClockTimer.Start();
        }
        else widgetClockTimer.Stop();
    }

    private void SaveWidgetNote(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !WidgetSave.IsEnabled) return;
        try
        {
            var current = WidgetStore.Load();
            if (!Editable(current))
            {
                WidgetNote.IsEnabled = WidgetSave.IsEnabled = false;
                WidgetStatus.Text = "Раскладка изменилась. Сохранение отменено.";
                return;
            }
            var clock = new WidgetTile(ClockTileId, "clock", 0, 0, 6, 2);
            var note = new WidgetTile(NoteTileId, "note", 0, 2, 12, 4, WidgetNote.Text);
            WidgetStore.Save(new(1, [clock, note]));
            WidgetStatus.Text = "Заметка сохранена на этом компьютере.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            WidgetStatus.Text = "Не удалось сохранить заметку. Текст остался в поле ввода.";
        }
    }

    private static bool Editable(WidgetBoard board) => board.Tiles.All(t =>
        (t.Id == ClockTileId && t.Kind == "clock" && t is { Column: 0, Row: 0, Width: 6, Height: 2 }) ||
        (t.Id == NoteTileId && t.Kind == "note" && t is { Column: 0, Row: 2, Width: 12, Height: 4 }));
}
