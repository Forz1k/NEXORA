using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Nexora.App;

public partial class MainWindow
{
    private const string SecondaryNoteFixture = "NEXORA synthetic acceptance note";
    private const string SecondaryQaProof = "PASS: Russian clock date, system CPU counters (single processor group), physical memory, system disk space, note save/reload, grid move/resize, layout templates/undo, local styles, privacy redaction/restore, independent clock and four persisted corners, timer start/pause/reset and overlap guard; secondary bounds and original foreground verified.";

    internal static bool IsPreparedWidgetRestartProfile(string supplied)
    {
        try
        {
            string target = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
            if (!string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(target).StartsWith("NEXORA-widget-qa-", StringComparison.Ordinal) ||
                !Directory.Exists(target) || new DriveInfo(Path.GetPathRoot(target)!).DriveType != DriveType.Fixed)
                return false;
            for (DirectoryInfo? part = new(target); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) return false;

            var rootEntries = new DirectoryInfo(target).EnumerateFileSystemInfos().Take(5).ToArray();
            if (rootEntries.Length != 4 ||
                !rootEntries.All(entry => (entry.Attributes & FileAttributes.ReparsePoint) == 0 &&
                    (entry is DirectoryInfo ? entry.Name == "widgets" :
                        entry.Name is "nexora.log" or "widget-layout.png" or "widget-secondary-result.txt")))
                return false;
            var widgetFiles = new DirectoryInfo(Path.Combine(target, "widgets")).EnumerateFileSystemInfos().Take(5).ToArray();
            if (widgetFiles.Length != 4 || !widgetFiles.All(entry => entry is FileInfo &&
                (entry.Attributes & FileAttributes.ReparsePoint) == 0 &&
                entry.Name is "widget-board.json" or "surface-v1.txt" or "note-visibility-v1.txt" or "clock-corner-v1.txt"))
                return false;
            var proof = new FileInfo(Path.Combine(target, "widget-secondary-result.txt"));
            return proof.Length == SecondaryQaProof.Length && File.ReadAllText(proof.FullName) == SecondaryQaProof;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException or SecurityException)
        { return false; }
    }

    internal void RunSecondaryWidgetRestartQa()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (!OnSecondaryWithoutFocus(handle)) throw new InvalidOperationException("Restart window changed foreground or monitor.");
        WidgetsNav.IsChecked = true;SelectWidgetPane(BoardTab,new RoutedEventArgs());
        UpdateLayout();

        var expected = DefaultTiles().Select(tile =>
            tile.Id == ClockTileId ? tile with { Column = 1, Width = 7 } :
            tile.Id == NoteTileId ? tile with { Note = SecondaryNoteFixture } : tile).ToArray();
        if (WidgetsPage.Visibility != Visibility.Visible || !board.Tiles.SequenceEqual(expected) ||
            board.Tiles.Any(tile => !IsRenderedAtSavedPosition(tile)) ||
            WidgetNote.Text != SecondaryNoteFixture || WidgetNote.Visibility != Visibility.Visible ||
            widgetSurface != "outline" || !Equals(FloatingClockCorner.SelectedValue, "BottomLeft") ||
            EditLayout.IsChecked == true || UndoTemplate.IsEnabled || !OnSecondaryWithoutFocus(handle))
            throw new InvalidOperationException("Actual view did not reload the saved layout and preferences.");

        string proof = Path.Combine(store.DirectoryPath, "widget-restart-result.txt");
        using var output = new StreamWriter(new FileStream(proof, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        output.Write("PASS: new process restored all five widget positions, saved note, style and clock corner; original foreground and secondary bounds verified.");
    }

    private bool IsRenderedAtSavedPosition(Nexora.Core.WidgetTile tile)
    {
        var card = CardFor(tile);
        return card.Visibility == Visibility.Visible && Grid.GetColumn(card) == tile.Column &&
            Grid.GetRow(card) == tile.Row && Grid.GetColumnSpan(card) == tile.Width && Grid.GetRowSpan(card) == tile.Height;
    }
}
