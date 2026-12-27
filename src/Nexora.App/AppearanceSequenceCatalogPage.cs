using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private SequenceCatalogSnapshot? sequenceCatalogSnapshot;
    private bool sequenceCatalogRead, syncingSequenceCatalog;
    private sealed record CatalogChoice(Guid Id, string Label);
    private CatalogChoice? SelectedCatalogChoice => SequenceCatalogList.SelectedItem as CatalogChoice;

    private void InitializeAppearanceCatalog()
    {
        // No startup catalog read, background polling, or auto-apply.
        InitializeAppearanceReminder();
        SequenceCatalogPanel.Expanded += (_, _) => { if (CanEditSequence) RefreshSequenceCatalog(); };
        ModesPage.IsVisibleChanged += (_, _) => RefreshSequenceAvailability();
        StateChanged += (_, _) => RefreshSequenceAvailability();
        IsVisibleChanged += (_, _) => RefreshSequenceAvailability();
    }

    private void RefreshSequenceAvailability()
    {
        if (!ready) return;
        CancelReminderForUnavailableWindow();
        if (!CanEditSequence) ClearSequenceOffer();
        const string unavailable = "Недоступно: нет уведомлений Windows о блокировке и сне.";
        if (!desktopNotificationsActive && !safeMode && !readOnly)
            SequenceStatus.Text = TranslateStudio(unavailable);
        else if (SequenceStatus.Text == TranslateStudio(unavailable))
            SequenceStatus.Text = TranslateStudio("Черновик изменён; открой новый предпросмотр.");
        RenderAppearanceSequence();
    }

    private void RenderSequenceCatalog()
    {
        if (SequenceCatalogPanel is null) return;
        bool edit = CanEditSequence && SequenceCatalogPanel.IsExpanded;
        if (edit && !sequenceCatalogRead) RefreshSequenceCatalog();
        bool available = edit && sequenceCatalogSnapshot is not null;
        bool selected = available && SelectedCatalogChoice is not null;
        SequenceCatalogList.IsEnabled = available;
        SequenceCatalogSave.IsEnabled = available && DraftSequence() is not null;
        SequenceCatalogOpen.IsEnabled = SequenceCatalogRemove.IsEnabled = SequenceCatalogRenameName.IsEnabled = selected;
        SequenceCatalogRename.IsEnabled = selected && !string.IsNullOrEmpty(SequenceCatalogRenameName.Text);
        SequenceCatalogRefresh.IsEnabled = edit;
        RenderReminder();
    }

    private void RefreshSequenceCatalog()
    {
        if (!CanEditSequence || !SequenceCatalogPanel.IsExpanded) return;
        var read = new AppearanceSequenceCatalog(store).Inspect();
        var current = read.Snapshot;
        SetSequenceCatalog(current, SelectedCatalogChoice?.Id);
        SequenceCatalogStatus.Text = TranslateStudio(read.Outcome == CatalogOutcome.RecoveryRequired
            ? CatalogRecoveryRequired : current is null
                ? "Каталог недоступен. Исходный файл сохранён без изменений."
                : current.Entries.Count == 0 ? "Каталог пуст." : "Каталог открыт. Настройки не изменены.");
    }

    private void SetSequenceCatalog(SequenceCatalogSnapshot? current, Guid? selectedId)
    {
        sequenceCatalogRead = true;
        sequenceCatalogSnapshot = current;
        if(appearanceReminder is {Live:true} r && (current is null || current.Stamp!=r.Snapshot.Stamp || current.Scope!=r.Snapshot.Scope))
        {
            r.InvalidateCatalog();reminderWake.Stop();
            if(ReferenceEquals(r,reminderPreviewOrigin))ClearSequenceOffer();
            UpdateReminderStatus();
        }
        var choices = current?.Entries.Select(e => new CatalogChoice(e.Id, e.Sequence.Name)).ToArray() ?? [];
        syncingSequenceCatalog = true;
        try
        {
            SequenceCatalogList.ItemsSource = choices;
            SequenceCatalogList.SelectedItem = choices.FirstOrDefault(e => e.Id == selectedId);
            SequenceCatalogRenameName.Text = SelectedCatalogChoice?.Label ?? "";
            SequenceCatalogCount.Text = current is null ? "—" : $"{current.Entries.Count} / {AppearanceSequenceCatalog.MaximumEntries}";
        }
        finally { syncingSequenceCatalog = false; }
        RenderSequenceCatalog();
    }

    private void SequenceCatalogSelected(object sender, RoutedEventArgs e)
    {
        if (!ready || syncingSequenceCatalog) return;
        syncingSequenceCatalog = true;
        try { SequenceCatalogRenameName.Text = SelectedCatalogChoice?.Label ?? ""; }
        finally { syncingSequenceCatalog = false; }
        RenderSequenceCatalog();
    }

    private void SequenceCatalogRenameChanged(object sender, RoutedEventArgs e)
    {
        if (ready && !syncingSequenceCatalog) RenderSequenceCatalog();
    }

    private void SequenceCatalogRefreshClicked(object sender, RoutedEventArgs e) => RefreshSequenceCatalog();

    private const string CatalogRecoveryRequired = "Каталог требует проверки восстановления. Запись заблокирована; не удаляй оставшиеся файлы.";
    private bool CanUseCatalog => CanEditSequence && SequenceCatalogPanel.IsExpanded && sequenceCatalogSnapshot is not null;

    private void SequenceCatalogSaveClicked(object sender, RoutedEventArgs e)
    {
        if (!CanUseCatalog || DraftSequence() is not { } draft || sequenceCatalogSnapshot is not { } snapshot) return;
        var result = new AppearanceSequenceCatalog(store).SaveNew(snapshot, draft);
        ShowCatalogResult(result, "Новая запись сохранена локально. Настройки не изменены.");
    }

    private void SequenceCatalogOpenClicked(object sender, RoutedEventArgs e)
    {
        if (!CanUseCatalog || SelectedCatalogChoice is not { } selected || sequenceCatalogSnapshot is not { } snapshot) return;
        // Loading a named entry never changes applied preferences; do not silently
        // discard an existing unsaved editor draft.
        if (snapshot.Entries.SingleOrDefault(x => x.Id == selected.Id) is not { } target) return;
        var draft = DraftSequence();
        bool replacesDraft = (sequenceDraft.Count > 0 || !string.IsNullOrEmpty(SequenceName.Text)) &&
            (draft is null || !draft.Export().SequenceEqual(target.Sequence.Export()));
        if (replacesDraft && !ConfirmAppearanceSequence(TranslateStudio("Заменить текущий черновик выбранным сохранённым сценарием?"))) return;
        if (!CanUseCatalog || !ReferenceEquals(snapshot, sequenceCatalogSnapshot) || SelectedCatalogChoice?.Id != selected.Id) return;
        var result = new AppearanceSequenceCatalog(store).Open(snapshot, selected.Id);
        if (result.Outcome == CatalogOutcome.Opened && result.Snapshot?.Entries.SingleOrDefault(x => x.Id == selected.Id) is { } entry)
        {
            syncingSequence = true;
            try { SequenceName.Text = entry.Sequence.Name; sequenceDraft.Clear(); sequenceDraft.AddRange(entry.Sequence.Steps); }
            finally { syncingSequence = false; }
            SetSequenceSteps(0); // discard any previous preview; never apply from the library
        }
        ShowCatalogResult(result, "Сценарий открыт в черновике. Настройки не изменены.");
    }

    private void SequenceCatalogRenameClicked(object sender, RoutedEventArgs e)
    {
        if (!CanUseCatalog || SelectedCatalogChoice is not { } selected || sequenceCatalogSnapshot is not { } snapshot) return;
        var result = new AppearanceSequenceCatalog(store).Rename(snapshot, selected.Id, SequenceCatalogRenameName.Text);
        ShowCatalogResult(result, "Запись переименована. Черновик и оформление не изменены.");
    }

    private void SequenceCatalogRemoveClicked(object sender, RoutedEventArgs e)
    {
        if (!CanUseCatalog || SelectedCatalogChoice is not { } selected || sequenceCatalogSnapshot is not { } snapshot) return;
        if (!ConfirmAppearanceSequence(TranslateStudio("Удалить выбранную запись только из локального каталога?")+"\n\n"+selected.Label)) return;
        if (!CanUseCatalog || !ReferenceEquals(snapshot, sequenceCatalogSnapshot) || SelectedCatalogChoice?.Id != selected.Id) return;
        var result = new AppearanceSequenceCatalog(store).Remove(snapshot, selected.Id);
        ShowCatalogResult(result, "Запись удалена из каталога. Черновик и оформление не изменены.");
    }

    private void ShowCatalogResult(SequenceCatalogResult result, string success)
    {
        // A conflict may refresh the list, but never retries a write. Preserve
        // draft and appearance, and require a new explicit gesture.
        SetSequenceCatalog(result.Snapshot, result.Outcome is CatalogOutcome.Opened or CatalogOutcome.Saved
            ? result.EntryId : SelectedCatalogChoice?.Id);
        SequenceCatalogStatus.Text = TranslateStudio(result.Outcome switch
        {
            CatalogOutcome.Saved or CatalogOutcome.Opened => success,
            CatalogOutcome.Unchanged => "Запись уже имеет это название.",
            CatalogOutcome.Conflict => "Каталог изменился. Операция не выполнена; проверь список.",
            CatalogOutcome.DuplicateName => "Это название уже занято. Выбери другое.",
            CatalogOutcome.Full => "Каталог заполнен: максимум 32 сценария.",
            CatalogOutcome.Invalid => "Недопустимое название или запись.",
            CatalogOutcome.RecoveryRequired => CatalogRecoveryRequired,
            _ => "Каталог недоступен. Исходный файл сохранён без изменений."
        });
    }
}
