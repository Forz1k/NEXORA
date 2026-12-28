using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed record PreparedDesktopNote(string Saved, string Text, byte[] Layout);
    private PreparedDesktopNote? notePreview;
    private long notePreviewGeneration;
    private bool noteDraftDirty;
    private bool noteConfirmationOpen;
    private bool noteHostedQa;
    private Func<bool>? noteHostedConsent;
    private StudioNoteConsentWindow? noteConsentWindow;

    private bool NotePageAvailable => ready && !safeMode && !readOnly && IsVisible &&
        WindowState != WindowState.Minimized && WidgetsPage.IsVisible;
    private bool NotePublishAvailable => NotePageAvailable && PrivacyContent.IsVisible && !gaming && !desktopSessionLocked &&
        desktopNotificationsActive && (desktopWidgetsReady || noteHostedQa) && DesktopWidgetControls.IsEnabled && widgetNoteAvailable && !widgetNoteHidden && EditLayout.IsEnabled;
    private DesktopNoteStore NoteSnapshotStore => new(store.DirectoryPath);
    private static string CanonicalNote(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private void DropDesktopNotePreview()
    {
        notePreviewGeneration++;
        if(noteConsentWindow?.IsVisible==true)noteConsentWindow.Close();
        notePreview = null;
        if (DesktopNotePreview is null) return;
        DesktopNotePreview.Text = "";
        studioTranslationStates.Remove(DesktopNotePreview);
        DesktopNotePreviewFrame.Visibility = Visibility.Collapsed;
        DesktopNotePublish.IsEnabled = DesktopNoteCancel.IsEnabled = false;
    }

    private void RefreshDesktopNoteProtection()
    {
        if (DesktopNotePreview is null) return;
        if (!NotePublishAvailable) DropDesktopNotePreview();
        DesktopNotePrepare.IsEnabled = NotePublishAvailable && !noteConfirmationOpen;
        DesktopNotePublish.IsEnabled = DesktopNoteCancel.IsEnabled = NotePublishAvailable && notePreview is not null && !noteConfirmationOpen;
        DesktopNoteRevoke.IsEnabled = NotePageAvailable;
    }

    // Editing (not just Save) invalidates an already-shared snapshot. Programmatic
    // redaction/reveal occurs while the editor is collapsed, and does not publish.
    private void DesktopNoteEdited()
    {
        DropDesktopNotePreview();
        if (!ready || safeMode || readOnly || !widgetNoteAvailable || widgetNoteHidden || !WidgetNote.IsVisible) return;
        bool dirty = !string.Equals(CanonicalNote(WidgetNote.Text), CanonicalNote(board.Tiles.Single(t => t.Id == NoteTileId).Note ?? ""), StringComparison.Ordinal);
        if (dirty && !noteDraftDirty) RevokeDesktopNoteForPrivacy();
        noteDraftDirty = dirty;
        RefreshDesktopNoteProtection();
    }

    private void RevokeDesktopNoteForPrivacy()
    {
        DropDesktopNotePreview();
        if (ready && !safeMode && !readOnly)
        {
            try { NoteSnapshotStore.Revoke(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { DesktopNoteStatus.Text = TranslateStudio("Не удалось отозвать локальный снимок. Скрытие произойдёт при остановке карточки или истечении срока."); }
        }
        (desktopWidgets as DesktopWidgetHost)?.ReloadNote(revokeDisplay: true);
    }

    private PreparedDesktopNote? ReadDesktopNoteSelection()
    {
        if (!NotePublishAvailable || desktopWidgetSnapshot is not { } exactLayout ||
            ReadDesktopWidgetFile()?.SequenceEqual(exactLayout) != true ||
            JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(exactLayout, DesktopWidgetLayout.Json)?.Any(p => p.Kind == "note") != true)
            return null;
        string? saved = WidgetStore.Load().Tiles.SingleOrDefault(t => t.Id == NoteTileId && t.Kind == "note")?.Note;
        if (saved is null || saved != board.Tiles.Single(t => t.Id == NoteTileId).Note ||
            CanonicalNote(WidgetNote.Text) != CanonicalNote(saved)) return null;
        string text = CanonicalNote(saved);
        return DesktopNoteStore.ValidText(text) ? new(saved, text, exactLayout.ToArray()) : null;
    }

    private void PrepareDesktopNoteClicked(object sender, RoutedEventArgs e)
    {
        if (!NotePublishAvailable || noteConfirmationOpen) return;
        DropDesktopNotePreview();
        try
        {
            if (ReadDesktopNoteSelection() is not { } selection)
            {
                DesktopNoteStatus.Text = TranslateStudio("Нужна применённая раскладка с карточкой и открытая сохранённая заметка до 120 символов и 4 строк. Несохранённый текст не передаётся.");
                return;
            }
            notePreview = selection;
            DesktopNotePreview.Text = selection.Text;
            DesktopNotePreviewFrame.Visibility = Visibility.Visible;
            DesktopNoteStatus.Text = TranslateStudio("Это только предпросмотр. На рабочем столе ничего не изменено.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        { DesktopNoteStatus.Text = TranslateStudio("Предпросмотр заметки недоступен. Исходная заметка не изменена."); }
        finally { RefreshDesktopNoteProtection(); }
    }

    private void PublishDesktopNoteClicked(object sender, RoutedEventArgs e)
    {
        if (!NotePublishAvailable || noteConfirmationOpen || notePreview is not { } selection) return;
        long generation = notePreviewGeneration;
        noteConfirmationOpen = true;
        RefreshDesktopNoteProtection();
        try
        {
            // The preview stays visible; the modal contains no private text. One explicit
            // local confirmation authorizes exactly that preview on exactly that layout.
            bool confirmed;
            if(noteHostedConsent!=null)confirmed=noteHostedConsent();
            else
            {
                // No private text or file identity is passed to the owned dialog. It cannot publish anything itself.
                var modal=new StudioNoteConsentWindow(this,()=>IsVisible&&WindowState!=WindowState.Minimized&&!desktopSessionLocked&&!gaming&&generation==notePreviewGeneration&&ReferenceEquals(selection,notePreview),TranslateStudio);
                noteConsentWindow=modal;try{confirmed=modal.ShowDialog()==true;}finally{noteConsentWindow=null;}
            }
            if (!confirmed) { DesktopNoteStatus.Text = TranslateStudio("Публикация отменена."); return; }
            if (!NotePublishAvailable || generation != notePreviewGeneration || !ReferenceEquals(selection, notePreview) ||
                ReadDesktopNoteSelection() is not { } current || current.Saved != selection.Saved ||
                current.Text != selection.Text || !current.Layout.SequenceEqual(selection.Layout))
            { DesktopNoteStatus.Text = TranslateStudio("Состояние изменилось. Заметка не передана."); return; }
            NoteSnapshotStore.Publish(selection.Layout, selection.Text, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Environment.TickCount64);
            (desktopWidgets as DesktopWidgetHost)?.ReloadNote();
            DesktopNoteStatus.Text = TranslateStudio("Снимок передан локально. Карточка должна уже работать; после новой генерации виджета опубликуй заново.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            (desktopWidgets as DesktopWidgetHost)?.ReloadNote(revokeDisplay:true);
            DesktopNoteStatus.Text = TranslateStudio("Не удалось подтвердить публикацию заметки. Исходный текст не изменён.");
        }
        finally
        {
            noteConfirmationOpen = false;
            DropDesktopNotePreview();
            RefreshDesktopNoteProtection();
        }
    }

    private void CancelDesktopNoteClicked(object sender,RoutedEventArgs e)
    {
        if(!NotePageAvailable || noteConfirmationOpen || notePreview is null)return;
        DropDesktopNotePreview();
        DesktopNoteStatus.Text=TranslateStudio("Предпросмотр отменён. Опубликованный снимок не изменён.");
        RefreshDesktopNoteProtection();
    }

    private void RevokeDesktopNoteClicked(object sender, RoutedEventArgs e)
    {
        if (!NotePageAvailable) return;
        DropDesktopNotePreview();
        (desktopWidgets as DesktopWidgetHost)?.ReloadNote(revokeDisplay: true);
        try
        {
            NoteSnapshotStore.Revoke();
            DesktopNoteStatus.Text = TranslateStudio("Снимок отозван. Фоновая карточка скроет текст при ближайшей проверке.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { DesktopNoteStatus.Text = TranslateStudio("Не удалось отозвать локальный снимок. Скрытие произойдёт при остановке карточки или истечении срока."); }
        RefreshDesktopNoteProtection();
    }
}
