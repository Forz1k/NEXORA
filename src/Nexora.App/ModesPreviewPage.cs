using System;
using System.Runtime.InteropServices;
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
        if (ready && ModesPage.IsVisible) RenderModesPreview();
    }

    private void RenderModesPreview()
    {
        var preset = SelectedMode();
        var next = preset?.PreviewOn(prefs);
        if (next is not null && preset is not null)
        {
            string theme = next.Theme switch { "Dark" => "Тёмная", "Light" => "Светлая", _ => "Как в Windows" };
            ModePreviewName.Text = preset.Name;
            ModePreviewDetails.Text = $"{theme} · акцент {next.Accent}\nМеньше движения: {(next.ReduceMotion ? "да" : "нет")}";
            object? swatch = ColorConverter.ConvertFromString(next.Accent);
            if (swatch is Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                ModePreviewAccent.Background = brush;
            }
        }

        int hour = Math.Clamp((int)Math.Round(ModeExampleHour.Value), 0, 23);
        ModeExampleTime.Text = $"{hour:00}:00";
        bool? fullscreen = ModeExampleFullscreen.IsChecked, battery = ModeExampleBattery.IsChecked;
        var simulated = ModePresetCatalog.Simulate(new(fullscreen, battery, new(hour, 0)));
        ModeExampleResult.Text = simulated?.Name ?? "Нет активного правила";
        ModeImport.IsEnabled = !safeMode && !readOnly;
        ModeExport.IsEnabled = !safeMode && !readOnly && preset is not null;
        ModeApply.IsEnabled = !safeMode && !readOnly && next is not null && next != prefs;
        ModeUndo.IsEnabled = !safeMode && !readOnly && modeUndo is not null && modeUndo.Applied == prefs;
        ModeNowRefresh.IsEnabled = !safeMode && !readOnly;
        ModeExampleReason.Text = fullscreen == true ? "Полноэкранный режим · приоритет 90" :
            hour is >= 22 or < 6 ? "Ночной интервал 22:00–06:00 · приоритет 50" :
            battery == true ? "Работа от батареи · приоритет 20" : "Ни одно из выбранных условий не сработало.";
    }

    private void ReadModeConditions(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !ModesPage.IsVisible || !ModeNowRefresh.IsEnabled) return;
        bool success = GetSystemPowerStatus(out var power);
        ShowModeConditionSnapshot(ModeConditionSnapshot.FromWindowsPower(
            TimeOnly.FromDateTime(DateTime.Now), success, power.AcStatus, power.BatteryFlags));
    }

    private void ShowModeConditionSnapshot(ModeConditionSnapshot snapshot)
    {
        string power = snapshot.OnBattery switch
        {
            true => "от батареи",
            false => "от сети",
            null => "неизвестно"
        };
        ModeNowResult.Text = $"Снимок {snapshot.LocalTime:HH\\:mm} · питание: {power}.";
        ModeNowSuggestion.Text = snapshot.SuggestedMode is { } mode
            ? $"По этим условиям: {mode.Name}. Настройки не изменены."
            : "По этим условиям ни одно правило не сработало. Настройки не изменены.";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModeNativePower
    {
        public byte AcStatus, BatteryFlags, BatteryLifePercent, SystemStatus;
        public uint BatteryLifeSeconds, BatteryFullLifetimeSeconds;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out ModeNativePower status);

    private void ImportModeProfile(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !ModesPage.IsVisible) return;
        var dialog = new OpenFileDialog
        {
            Filter = "Профили NEXORA (*.json)|*.json", CheckFileExists = true, CheckPathExists = true,
            Multiselect = false, Title = "Открыть профиль в предпросмотре"
        };
        if (dialog.ShowDialog(this) != true) return;
        if (ModeProfileFiles.Import(dialog.FileName) is not { } profile)
        {
            ModeWriteStatusText.Text = "Не удалось открыть профиль. Нужен локальный JSON NEXORA до 4 КБ.";
            return;
        }
        LoadModePreview(profile);
        ModeWriteStatusText.Text = "Профиль открыт в предпросмотре. Настройки не изменены.";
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
        var dialog = new SaveFileDialog
        {
            Filter = "Профили NEXORA (*.json)|*.json", DefaultExt = ".json",
            AddExtension = true, CheckPathExists = true, OverwritePrompt = false,
            FileName = "nexora-profile.json", Title = "Сохранить новый файл профиля"
        };
        if (dialog.ShowDialog(this) != true) return;
        ModeWriteStatusText.Text = ModeProfileFiles.ExportNew(dialog.FileName, profile)
            ? "Новый файл профиля сохранён."
            : "Файл не сохранён. Выбери новое имя в локальной папке.";
    }

    private void ApplySelectedMode(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !ModesPage.IsVisible ||
            SelectedMode() is not { } profile)
            return;

        var status = ModeProfileTransaction.Apply(profile, prefs, store.SaveIfUnchanged, out var undo);
        if (status == ModeWriteStatus.Saved && undo is not null)
        {
            modeUndo = undo;
            ShowModePreferences(undo.Applied);
        }
        ModeWriteStatusText.Text = FormatModeWrite(status, restoring: false);
    }

    private void RestorePreviousMode(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !ModesPage.IsVisible || modeUndo is not { } previous) return;
        var status = ModeProfileTransaction.Undo(previous, prefs, store.SaveIfUnchanged);
        if (status == ModeWriteStatus.Saved)
        {
            modeUndo = null;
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
        if (ModeApply.IsEnabled || ModeUndo.IsEnabled || ModeImport.IsEnabled || ModeExport.IsEnabled || ModeNowRefresh.IsEnabled)
            throw new InvalidOperationException("Protected mode enabled profile writes or power sampling.");
        ModeNowRefresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (ModeNowResult.Text != "Снимок ещё не сделан.")
            throw new InvalidOperationException("Protected mode accepted a live observation.");
        ShowModeConditionSnapshot(ModeConditionSnapshot.FromWindowsPower(new(23, 45), true, 0, 1));
        if (!ModeNowResult.Text.Contains("23:45", StringComparison.Ordinal) ||
            !ModeNowSuggestion.Text.Contains("Ночь", StringComparison.Ordinal) || prefs != before)
            throw new InvalidOperationException("The read-only snapshot preview lost local time, rule priority, or preference isolation.");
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
        if (ModePreviewName.Text != "Тест импорта" || prefs != before || ModeApply.IsEnabled)
            throw new InvalidOperationException("The import preview changed preferences or bypassed protected mode.");
    }
}
