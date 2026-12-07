using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private ModeProfileUndo? modeUndo;
    private void ModesPreviewChanged(object sender, RoutedEventArgs e)
    {
        if (ready && ModesPage.IsVisible) RenderModesPreview();
    }

    private void RenderModesPreview()
    {
        string? selected = (ModePresetSelect.SelectedItem as ComboBoxItem)?.Tag as string;
        var preset = ModePresetCatalog.Find(selected);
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
        ModeApply.IsEnabled = !safeMode && !readOnly && next is not null && next != prefs;
        ModeUndo.IsEnabled = !safeMode && !readOnly && modeUndo is not null && modeUndo.Applied == prefs;
        ModeExampleReason.Text = fullscreen == true ? "Полноэкранный режим · приоритет 90" :
            hour is >= 22 or < 6 ? "Ночной интервал 22:00–06:00 · приоритет 50" :
            battery == true ? "Работа от батареи · приоритет 20" : "Ни одно из выбранных условий не сработало.";
    }

    private void ApplySelectedMode(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || !ModesPage.IsVisible ||
            ModePresetCatalog.Find((ModePresetSelect.SelectedItem as ComboBoxItem)?.Tag as string) is not { } profile)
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
        if (ModeApply.IsEnabled || ModeUndo.IsEnabled)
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
    }
}
