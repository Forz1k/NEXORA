using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private bool widgetNoteAvailable;
    private bool widgetNoteHidden = true;
    private string? hiddenWidgetDraft;
    private WidgetPrivacyStore NotePrivacyStore => new(Path.Combine(store.DirectoryPath, "widgets"));

    private void LoadWidgetNotePrivacy()
    {
        WidgetNotePrivacy.IsEnabled = true;
        try { ApplyWidgetNotePrivacy(NotePrivacyStore.LoadHidden()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ApplyWidgetNotePrivacy(true);
            WidgetStatus.Text = "Настройка показа недоступна. Текст скрыт.";
        }
    }

    private void ToggleWidgetNotePrivacy(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !widgetNoteAvailable || (toolRoute==61&&(!MayUseTool||!WidgetNotePrivacy.IsVisible))) return;
        bool hide = !widgetNoteHidden;
        // Never delay obscuring the text while writing a preference. A failed reveal stays hidden.
        if (hide) { RevokeDesktopNoteForPrivacy(); ApplyWidgetNotePrivacy(true); }
        try
        {
            NotePrivacyStore.SaveHidden(hide);
            if (!hide) ApplyWidgetNotePrivacy(false);
            WidgetStatus.Text = hide ? "Текст скрыт. Сохранённая заметка не изменилась." : "Текст заметки показан.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            WidgetStatus.Text = hide
                ? "Текст скрыт до закрытия NEXORA. Не удалось сохранить настройку."
                : "Не удалось изменить настройку. Текст остаётся скрытым.";
        }
    }

    private void ApplyWidgetNotePrivacy(bool hide)
    {
        if (hide)
        {
            WidgetNote.Visibility = WidgetSave.Visibility = Visibility.Collapsed;
            if (!widgetNoteHidden) hiddenWidgetDraft = WidgetNote.Text;
            // Do not leave text in the WPF control, selection, or undo buffer.
            WidgetNote.IsUndoEnabled = false;
            WidgetNote.Clear();
        }
        else
        {
            WidgetNote.Text = hiddenWidgetDraft ?? board.Tiles.Single(tile => tile.Id == NoteTileId).Note ?? "";
            hiddenWidgetDraft = null;
            WidgetNote.IsUndoEnabled = true;
            WidgetNote.Visibility = WidgetSave.Visibility = Visibility.Visible;
        }
        widgetNoteHidden = hide;
        WidgetNote.IsEnabled = !hide;
        WidgetSave.IsEnabled = !hide && EditLayout.IsEnabled;
        WidgetNoteHidden.Visibility = hide ? Visibility.Visible : Visibility.Collapsed;
        WidgetNotePrivacy.Content = hide ? "Показать текст" : "Скрыть текст";
        RefreshDesktopNoteProtection();
    }

    internal void RunWidgetNotePrivacyQa()
    {
        var before = WidgetStore.Load().Tiles.Single(tile => tile.Id == NoteTileId).Note;
        const string draft = "Unsaved synthetic privacy draft";
        WidgetNote.Text = draft;
        WidgetNotePrivacy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WidgetSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var peer = UIElementAutomationPeer.CreatePeerForElement(WidgetNote);
        if (!NotePrivacyStore.LoadHidden() || WidgetNote.Visibility != Visibility.Collapsed ||
            WidgetNote.Text.Length != 0 || WidgetNote.CanUndo || WidgetSave.IsEnabled ||
            WidgetNoteHidden.Visibility != Visibility.Visible ||
            (peer?.GetPattern(PatternInterface.Value) is IValueProvider value && value.Value.Length != 0) ||
            WidgetStore.Load().Tiles.Single(tile => tile.Id == NoteTileId).Note != before)
            throw new InvalidOperationException("Private note was not redacted or its stored text changed.");

        // Simulate fresh view initialization from the preference, with no draft in memory.
        hiddenWidgetDraft = null;
        LoadWidgetNotePrivacy();
        if (WidgetNote.Text.Length != 0 || WidgetNote.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Loading saved privacy displayed the note.");
        hiddenWidgetDraft = draft;

        WidgetNotePrivacy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (NotePrivacyStore.LoadHidden() || WidgetNote.Visibility != Visibility.Visible ||
            !WidgetSave.IsEnabled || WidgetNote.Text != draft ||
            WidgetStore.Load().Tiles.Single(tile => tile.Id == NoteTileId).Note != before)
            throw new InvalidOperationException("Showing the note lost or committed the draft.");
    }
}
