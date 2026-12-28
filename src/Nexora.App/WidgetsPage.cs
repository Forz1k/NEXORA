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
    private bool widgetNoteOpened,widgetSurfaceOpened,desktopPositionFirstOpened;
    private WidgetBoardStore WidgetStore => new(Path.Combine(store.DirectoryPath, "widgets"));

    private void InitializeWidgets()
    {
        for (int i = 0; i < WidgetBoardStore.Columns; i++) TileGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
        RenderTiles();
        var index = new System.Windows.Controls.WrapPanel { Margin = new Thickness(0,8,0,10) };
        foreach (var (title, card) in new[] { ("Часы", ClockCard), ("Ресурсы", MemoryCard),
            ("Таймер", TimerCard), ("Заметка", NoteCard) })
        {
            var jump = new System.Windows.Controls.Button
            {
                Content = TranslateStudio(title), Margin = new Thickness(0,0,6,4)
            };
            jump.Click += (_, _) => card.BringIntoView();
            index.Children.Add(jump);
        }
        BoardContent.Children.Insert(0, index);
        InitializeChecklist();
        TimerControls.IsEnabled = !safeMode && !readOnly;
        widgetClockTimer.Tick += (_, _) =>
        {
            if(ToolsPage.IsVisible){if(toolRoute==59)RenderWidgetTimer();return;}
            if(WidgetCreatorPage.IsVisible)return;
            RenderClock();
            RenderSystemMemory();
            RenderSystemCpu();
            RenderSystemDisk();
            RenderSystemPower();
            RenderWidgetTimer();
        };
        IsVisibleChanged += (_, _) => UpdateClockTimer();
        StateChanged += (_, _) => UpdateClockTimer();
        Closed += (_, _) => widgetClockTimer.Stop();
    }

    private void OpenWidgets()
    {
        if(WidgetCreatorPage.IsVisible){RefreshWidgetCreatorProtection();UpdateClockTimer();return;}
        if(!desktopPositionFirstOpened){desktopPositionFirstOpened=true;SelectWidgetPane(DesktopPositionTab,new RoutedEventArgs());}
        RefreshDesktopPositionStudio();
        RenderClock();
        RenderSystemMemory(force: true);
        RenderSystemDisk(force: true);
        RenderSystemPower(force: true);
        if(!widgetSurfaceOpened){LoadWidgetSurface();InitializeFloatingClockCorner();widgetSurfaceOpened=true;}
        LoadWidgetBoardForEditing();
    }

    private void LoadWidgetBoardForEditing()
    {
        if (widgetNoteOpened) return;
        widgetNoteOpened = true;
        if (safeMode || readOnly)
        {
            WidgetStatus.Text = "Локальная заметка недоступна в режиме без записи.";
            return;
        }
        try
        {
            var saved = WidgetStore.Load();
            board = WidgetLayout.Complete(saved, saved.Tiles.Any(t=>t.Id==ChecklistTileId)?[.. DefaultTiles(),ChecklistDefault()]:DefaultTiles(), TimerTileId);
            loadedBoard = saved;
            RenderTiles();
            widgetNoteAvailable = EditLayout.IsEnabled = true;
            LoadWidgetNotePrivacy();
            RefreshChecklistProtection();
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
        (WidgetClock.Text, WidgetDate.Text) = WidgetClockLabel.Format(DateTime.Now);
    }

    private void UpdateClockTimer()
    {
        bool toolTimer=IsVisible && toolRoute==59 && ToolsPage.IsVisible && !desktopSessionLocked && !gaming && !safeMode && !readOnly;
        if(toolTimer && WindowState!=WindowState.Minimized){RenderWidgetTimer();widgetClockTimer.Start();return;}
        bool animate = IsVisible && WindowState != WindowState.Minimized && WidgetsPage.Visibility == Visibility.Visible && !WidgetCreatorPage.IsVisible;
        if (animate)
        {
            RenderClock();
            if (!widgetClockTimer.IsEnabled) RenderSystemCpu();
            RenderWidgetTimer();
            widgetClockTimer.Start();
        }
        else
        {
            widgetClockTimer.Stop();
            studioCpu.Reset();
        }
    }

    private void SaveWidgetNote(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || widgetNoteHidden || !WidgetSave.IsEnabled || (toolRoute==61&&(!MayUseTool||!WidgetSave.IsVisible))) return;
        var tiles = board.Tiles.Select(t => t.Id == NoteTileId ? t with { Note = WidgetNote.Text } : t).ToArray();
        if (SaveBoard(new(1, tiles), "Заметка сохранена на этом компьютере."))
        { DropDesktopNotePreview(); noteDraftDirty = false; RefreshDesktopNoteProtection(); }
        if(toolRoute==61&&MayUseTool)ToolNoteStatus.Text=TranslateStudio(WidgetStatus.Text);
    }

    private bool SaveBoard(WidgetBoard next, string success)
    {
        if (safeMode || readOnly || !EditLayout.IsEnabled) return false;
        try
        {
            var current = WidgetStore.Load();
            if (!current.Tiles.SequenceEqual(loadedBoard.Tiles))
            {
                EditLayout.IsChecked = false;
                EditLayout.IsEnabled = WidgetSave.IsEnabled = false;
                RefreshChecklistProtection();
                WidgetStatus.Text = "Файл изменился. Скопируй несохранённый текст и открой NEXORA заново.";
                return false;
            }
            WidgetStore.Save(next);
            loadedBoard = board = next;
            RenderTiles();
            WidgetStatus.Text = success;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            WidgetStatus.Text = "Не удалось записать изменения. Текст остался в поле ввода.";
            return false;
        }
    }
}
