using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private static readonly Guid CalendarTileId = new("65af152a-f50b-4717-81bf-a66d1bc3c6ae");
    private static readonly Guid MemoryTileId = new("5e08f2dd-19a2-4c48-b83b-cf84330c8f19");
    private const double RowHeight = 84;
    private static readonly Guid TimerTileId = new("94739e79-8563-4543-8684-e0f1c080755f");
    private static WidgetTile[] DefaultTiles() =>
    [
        new(ClockTileId, "clock", 0, 0, 6, 2),
        new(NoteTileId, "note", 0, 2, 12, 4, ""),
        new(CalendarTileId, "calendar", 0, 6, 12, 4),
        new(MemoryTileId, "memory", 0, 10, 6, 2),
        new(TimerTileId, "timer", 6, 10, 6, 3)
    ];
    private WidgetBoard board = new(1, DefaultTiles());
    private WidgetBoard loadedBoard = new(1, []);
    private readonly Border placement = new() { IsHitTestVisible = false, Opacity = 0.35 };
    private Point dragOrigin;

    private Border CardFor(WidgetTile tile) => tile.Kind switch
    {
        "clock" => ClockCard,
        "memory" => MemoryCard,
        "timer" => TimerCard,
        "note" => NoteCard,
        "calendar" => CalendarCard,
        "checklist" => ChecklistCard,
        _ => throw new InvalidOperationException("Unknown widget.")
    };

    private static void Place(FrameworkElement element, WidgetTile tile)
    {
        Grid.SetRow(element, tile.Row);
        Grid.SetColumn(element, tile.Column);
        Grid.SetRowSpan(element, tile.Height);
        Grid.SetColumnSpan(element, tile.Width);
    }

    private void RenderTiles()
    {
        int rows = board.Tiles.Max(t => t.Row + t.Height);
        if (EditLayout.IsChecked == true) rows = Math.Min(WidgetBoardStore.Rows, rows + 4);
        while (TileGrid.RowDefinitions.Count < rows)
            TileGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowHeight) });
        while (TileGrid.RowDefinitions.Count > rows)
            TileGrid.RowDefinitions.RemoveAt(TileGrid.RowDefinitions.Count - 1);
        TimerCard.Visibility = board.Tiles.Any(tile => tile.Id == TimerTileId) ? Visibility.Visible : Visibility.Collapsed;
        if(ChecklistCard is not null) ChecklistCard.Visibility = ChecklistTile is not null?Visibility.Visible:Visibility.Collapsed;
        foreach (var tile in board.Tiles) Place(CardFor(tile), tile);
        RefreshChecklistProtection();
    }

    private void ToggleWidgetEditing(object sender, RoutedEventArgs e)
    {
        if (TileGrid is null) return;
        LayoutHelp.Visibility = EditLayout.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TileGrid.Children.Remove(placement);
        RenderTiles();
    }

    private WidgetTile TileFor(Thumb handle)
    {
        DependencyObject? parent = handle;
        while (parent != null && VisualTreeHelper.GetParent(parent) != TileGrid)
            parent = VisualTreeHelper.GetParent(parent);
        return board.Tiles.Single(t => CardFor(t) == parent);
    }

    private WidgetTile ChangedTile(Thumb handle, int dx, int dy)
    {
        var tile = TileFor(handle);
        return handle.Cursor == Cursors.SizeNWSE
            ? tile with { Width = tile.Width + dx, Height = tile.Height + dy }
            : tile with { Column = tile.Column + dx, Row = tile.Row + dy };
    }

    private WidgetTile DragTarget(Thumb handle)
    {
        var delta = Mouse.GetPosition(TileGrid) - dragOrigin;
        return ChangedTile(handle,
            (int)Math.Round(delta.X / Math.Max(1, TileGrid.ActualWidth / WidgetBoardStore.Columns)),
            (int)Math.Round(delta.Y / RowHeight));
    }

    private void StartTileDrag(object sender, DragStartedEventArgs e)
    {
        var handle = (Thumb)sender;
        handle.Focus();
        dragOrigin = Mouse.GetPosition(TileGrid);
        UpdateTileDrag(handle, null);
    }

    private void UpdateTileDrag(object sender, DragDeltaEventArgs? e)
    {
        var tile = DragTarget((Thumb)sender);
        if (!WidgetLayout.Fits(board.Tiles, tile))
        {
            TileGrid.Children.Remove(placement);
            return;
        }
        if (!TileGrid.Children.Contains(placement))
        {
            placement.SetResourceReference(Border.BackgroundProperty, "Accent");
            TileGrid.Children.Add(placement);
        }
        Place(placement, tile);
    }

    private void FinishTileDrag(object sender, DragCompletedEventArgs e)
    {
        TileGrid.Children.Remove(placement);
        if (!e.Canceled && EditLayout.IsChecked == true) CommitPlacement(DragTarget((Thumb)sender));
    }

    private void TileHandleKey(object sender, KeyEventArgs e)
    {
        var (dx, dy) = e.Key switch
        {
            Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0)
        };
        if (dx == 0 && dy == 0) return;
        e.Handled = true;
        CommitPlacement(ChangedTile((Thumb)sender, dx, dy));
    }

    internal void RunWidgetLayoutQa()
    {
        WidgetsNav.IsChecked = true;SelectWidgetPane(BoardTab,new RoutedEventArgs());
        EditLayout.IsChecked = true;
        UpdateLayout();
        var inputSource = PresentationSource.FromVisual(this) ?? throw new InvalidOperationException("Window handle missing.");
        void Press(Thumb thumb, Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, inputSource, Environment.TickCount, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            thumb.RaiseEvent(args);
            if (!args.Handled) throw new InvalidOperationException("Layout key was not handled.");
        }

        WidgetNote.Text = "Unsaved synthetic note";
        Press(ClockMoveHandle, Key.Right);
        Press(ClockSizeHandle, Key.Right);
        Press(ClockSizeHandle, Key.Down); // blocked by the note in row 2
        var saved = WidgetStore.Load();
        var clock = saved.Tiles.Single(t => t.Id == ClockTileId);
        if (clock is not { Column: 1, Width: 7, Height: 2 } ||
            Grid.GetColumn(ClockCard) != clock.Column || Grid.GetColumnSpan(ClockCard) != clock.Width ||
            saved.Tiles.Single(t => t.Id == NoteTileId).Note != "")
            throw new InvalidOperationException("Widget placement or draft note isolation failed.");
        WidgetSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (WidgetStore.Load().Tiles.Single(t => t.Id == NoteTileId).Note != WidgetNote.Text)
            throw new InvalidOperationException("Explicit note save failed after editing layout.");
        ClockMoveHandle.BringIntoView();
        CaptureWindow(System.IO.Path.Combine(store.DirectoryPath, "widget-layout.png"));
    }

    private WidgetTile[]? undoTemplatePositions;

    private WidgetTile[] BoardTemplateTiles()=>ChecklistTile is null?DefaultTiles():[..DefaultTiles(),ChecklistDefault()];

    private void UseDefaultTemplate(object sender, RoutedEventArgs e) => UseLayoutTemplate(BoardTemplateTiles());

    private void UseColumnsTemplate(object sender, RoutedEventArgs e)
    {
        var template = BoardTemplateTiles().Select(t => t.Kind switch
        {
            "clock" => t with { Column = 0, Row = 0, Width = 6, Height = 2 },
            "memory" => t with { Column = 6, Row = 0, Width = 6, Height = 2 },
            "note" => t with { Column = 0, Row = 2, Width = 6, Height = 5 },
            "calendar" => t with { Column = 6, Row = 2, Width = 6, Height = 5 },
            "timer" => t with { Column = 0, Row = 7, Width = 6, Height = 3 },
            _ => t
        }).ToArray();
        UseLayoutTemplate(template);
    }

    private void UseLayoutTemplate(WidgetTile[] template)
    {
        if (safeMode || readOnly || EditLayout.IsChecked != true || !EditLayout.IsEnabled) return;
        var before = board.Tiles.ToArray();
        var next = WidgetLayout.ApplyTemplate(board,
            template.Where(item => board.Tiles.Any(tile => tile.Id == item.Id)).ToArray());
        if (before.SequenceEqual(next.Tiles)) return;
        if (SaveBoard(next, "Шаблон применён. Текст заметки не изменён."))
        {
            undoTemplatePositions = before.Select(t => t with { Note = null, Checklist = null }).ToArray();
            UndoTemplate.IsEnabled = true;
        }
    }

    private void UndoLayoutTemplate(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || EditLayout.IsChecked != true || !EditLayout.IsEnabled ||
            undoTemplatePositions is not { } previous) return;
        if (SaveBoard(WidgetLayout.ApplyTemplate(board, previous), "Предыдущая раскладка возвращена."))
            ClearTemplateUndo();
    }

    private void ClearTemplateUndo()
    {
        undoTemplatePositions = null;
        UndoTemplate.IsEnabled = false;
    }

    internal void RunWidgetTemplateQa()
    {
        var previous = WidgetStore.Load();
        EditLayout.IsChecked = true;
        var persisted = previous.Tiles.Single(t => t.Id == NoteTileId).Note;
        var draft = WidgetNote.Text;
        ColumnsTemplate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var columns = WidgetStore.Load();
        if (columns.Tiles.Single(t => t.Id == CalendarTileId) is not { Column: 6, Width: 6 } ||
            columns.Tiles.Single(t => t.Id == NoteTileId).Note != persisted || WidgetNote.Text != draft)
            throw new InvalidOperationException("Widget template modified private note text or did not place the calendar.");
        UndoTemplate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!WidgetStore.Load().Tiles.SequenceEqual(previous.Tiles) || WidgetNote.Text != draft || UndoTemplate.IsEnabled)
            throw new InvalidOperationException("Widget template could not recover the preceding geometry.");
    }

    private void CommitPlacement(WidgetTile tile)
    {
        if (EditLayout.IsChecked != true || board.Tiles.Contains(tile)) return;
        if (!WidgetLayout.Fits(board.Tiles, tile))
        {
            WidgetStatus.Text = "Место занято или выходит за границы сетки.";
            return;
        }
        var tiles = board.Tiles.Select(t => t.Id == tile.Id ? tile : t).ToArray();
        if (SaveBoard(new(1, tiles), $"Сохранено. Столбец {tile.Column + 1}, строка {tile.Row + 1}, размер {tile.Width} × {tile.Height}."))
            ClearTemplateUndo();
    }
}
