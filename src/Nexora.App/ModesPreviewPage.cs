using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private ModeProfileUndo? modeUndo;
    private ModeProfile? importedMode;

    private ModeProfile? SelectedMode()
    {
        string? selected = (ModePresetSelect.SelectedItem as ComboBoxItem)?.Tag as string;
        return selected == "imported" ? importedMode : ModePresetCatalog.Find(selected);
    }
    private void ModesPreviewChanged(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender,ModePresetSelect)&&StudioModeCards!=null&&ModePresetSelect.SelectedIndex>=0&&StudioModeCards.SelectedIndex!=ModePresetSelect.SelectedIndex)
            StudioModeCards.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty,ModePresetSelect.SelectedIndex);
        if (ready && ModesPage.IsVisible) RenderModesPreview();
    }

    private void RenderModesPreview()
    {
        var preset = SelectedMode();
        var next = preset?.PreviewOn(prefs);
        if (next is not null && preset is not null)
            ModePreviewView.Render(preset,next,ModePreviewName,ModePreviewDetails,ModePreviewAccent);

        int hour = Math.Clamp((int)Math.Round(ModeExampleHour.Value), 0, 23);
        ModeExampleTime.Text = $"{hour:00}:00";
        bool? fullscreen = ModeExampleFullscreen.IsChecked, battery = ModeExampleBattery.IsChecked;
        var simulated = ModePresetCatalog.Simulate(new(fullscreen, battery, new(hour, 0)));
        ModeExampleResult.Text = simulated?.Name ?? "Нет активного правила";
        ModeImport.IsEnabled = !safeMode && !readOnly;
        ModeExport.IsEnabled = !safeMode && !readOnly && preset is not null;
        ModeApply.IsEnabled = !safeMode && !readOnly && next is not null && next != prefs;
        ModeUndo.IsEnabled = !safeMode && !readOnly && modeUndo is not null && modeUndo.Applied == prefs;
        RenderAppearanceSequence();
        ModeExampleReason.Text = fullscreen == true ? "Полноэкранный режим · приоритет 90" :
            hour is >= 22 or < 6 ? "Ночной интервал 22:00–06:00 · приоритет 50" :
            battery == true ? "Работа от батареи · приоритет 20" : "Ни одно из выбранных условий не сработало.";
    }

    private void ImportModeProfile(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !ModesPage.IsVisible) return;
        var path=PickModeImportPath();if(path==null||safeMode||readOnly||!ModesPage.IsVisible)return;
        if(ModeProfileFiles.Import(path) is not { } profile){ModeWriteStatusText.Text=TranslateStudio(ModeReadFailure);return;}
        LoadModePreview(profile);ModeWriteStatusText.Text=TranslateStudio(ModeReadSuccess);
    }
    private const string ModeReadFailure="Не удалось открыть профиль. Нужен локальный JSON NEXORA до 4 КБ.";
    private const string ModeReadSuccess="Профиль открыт в предпросмотре. Настройки не изменены.";
    private string? PickModeImportPath()
    {
        var dialog=new OpenFileDialog{Filter="Профили NEXORA (*.json)|*.json",CheckFileExists=true,CheckPathExists=true,
            Multiselect=false,AddToRecent=false,DereferenceLinks=false,Title=TranslateStudio("Открыть профиль в предпросмотре")};
        return dialog.ShowDialog(this)==true?dialog.FileName:null;
    }

    private void LoadModePreview(ModeProfile profile)
    {
        importedMode = profile;
        ModeImportedOption.Visibility = Visibility.Visible;
        ModePresetSelect.SelectedItem = ModeImportedOption;
        RenderModesPreview();
    }

    private void ExportModeProfile(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !ModesPage.IsVisible || SelectedMode() is not { } profile) return;
        var path=PickModeExportPath();
        if(path!=null && !safeMode && !readOnly && ModesPage.IsVisible && SelectedMode()==profile)ModeWriteStatusText.Text=WriteNewMode(path,profile);
    }
    private string? PickModeExportPath()
    {
        var dialog=new SaveFileDialog{Filter="Профили NEXORA (*.json)|*.json",DefaultExt=".json",AddExtension=true,
            CheckPathExists=true,OverwritePrompt=false,AddToRecent=false,DereferenceLinks=false,FileName="nexora-profile.json",Title=TranslateStudio("Сохранить новый файл профиля")};
        return dialog.ShowDialog(this)==true?dialog.FileName:null;
    }
    private string WriteNewMode(string path,ModeProfile profile)=>TranslateStudio(ModeProfileFiles.ExportNew(path,profile)?
        "Новый файл профиля сохранён.":"Файл не сохранён. Выбери новое имя в локальной папке.");

    private void ApplySelectedMode(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !ModesPage.IsVisible ||
            SelectedMode() is not { } profile)
            return;

        CancelWorkflowForManualChange();
        StopSmartModes("Автоматическое оформление остановлено ручным изменением.");
        var status = ModeProfileTransaction.Apply(profile, prefs, store.SaveIfUnchanged, out var undo);
        if (status == ModeWriteStatus.Saved && undo is not null)
        {
            InvalidateAppearanceSequenceState();
            modeUndo = undo;
            ShowModePreferences(undo.Applied);
        }
        ModeWriteStatusText.Text = FormatModeWrite(status, restoring: false);
    }

    private void RestorePreviousMode(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !ModesPage.IsVisible || modeUndo is not { } previous) return;
        CancelWorkflowForManualChange();
        StopSmartModes("Автоматическое оформление остановлено ручным изменением.");
        var status = ModeProfileTransaction.Undo(previous, prefs, store.SaveIfUnchanged);
        if (status == ModeWriteStatus.Saved)
        {
            modeUndo = null;
            InvalidateAppearanceSequenceState();
            ShowModePreferences(previous.Previous);
        }
        else if (status == ModeWriteStatus.Conflict)
        {
            modeUndo = null;
            RenderModesPreview();
        }
        ModeWriteStatusText.Text = FormatModeWrite(status, restoring: true);
    }

    private void ShowModePreferences(Preferences next)
    {
        CancelWorkflowForManualChange();
        StopSmartModes("Автоматическое оформление остановлено ручным изменением.");
        InvalidateAuroraProposal();
        prefs = next;
        SyncControls();
        ApplyTheme();
        RefreshMonitors();
        RenderModesPreview();
    }

    private static string FormatModeWrite(ModeWriteStatus status, bool restoring) => status switch
    {
        ModeWriteStatus.Saved when restoring => "Предыдущие настройки NEXORA восстановлены.",
        ModeWriteStatus.Saved => "Профиль применён в NEXORA. Можно отменить это изменение.",
        ModeWriteStatus.Unchanged => "Этот профиль уже применён.",
        ModeWriteStatus.Conflict => "Настройки изменились. Ничего не перезаписано.",
        _ => "Не удалось сохранить настройки. Ничего не изменилось в окне."
    };

    private void VerifyModesPreviewSmoke()
    {
        var before = prefs;
        if (ModeApply.IsEnabled || ModeUndo.IsEnabled || ModeImport.IsEnabled || ModeExport.IsEnabled || ProfileCreateDraft.IsEnabled || SequenceCard.IsEnabled || SequenceApply.IsEnabled || SequenceUndo.IsEnabled || SequenceCatalogPanel.IsEnabled || SequenceCatalogSave.IsEnabled || SequenceCatalogRemove.IsEnabled)
            throw new InvalidOperationException("Protected mode enabled profile writes.");
        ModePresetSelect.SelectedIndex = 3;
        ModeExampleFullscreen.IsChecked = false;
        ModeExampleBattery.IsChecked = true;
        ModeExampleHour.Value = 23;
        if (ModePreviewName.Text != "Ночь" || ModeExampleResult.Text != "Ночь" ||
            !ModeExampleReason.Text.Contains("50", StringComparison.Ordinal))
            throw new InvalidOperationException("The installed mode preview did not pick the overnight example.");
        ModeExampleFullscreen.IsChecked = true;
        if (ModeExampleResult.Text != "Игра" || prefs != before)
            throw new InvalidOperationException("The simulated fullscreen rule did not win or changed preferences.");
        ModeExampleFullscreen.IsChecked = false;
        ModeExampleHour.Value = 14;
        if (ModeExampleResult.Text != "Работа" || prefs != before)
            throw new InvalidOperationException("The battery example did not have its local effect only.");
        LoadModePreview(new ModeProfile { Name = "Тест импорта", Theme = "Light", Accent = "#002288" });
        if (ModePreviewName.Text != "Тест импорта" || prefs != before || ModeApply.IsEnabled || StudioModeCards.SelectedIndex!=ModePresetSelect.SelectedIndex || StudioModeCards.SelectedItem==ProfileCreateItem)
            throw new InvalidOperationException("The import preview changed preferences or bypassed protected mode.");
    }
}
