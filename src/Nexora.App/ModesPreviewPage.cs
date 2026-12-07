using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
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
        ModeExampleReason.Text = fullscreen == true ? "Полноэкранный режим · приоритет 90" :
            hour is >= 22 or < 6 ? "Ночной интервал 22:00–06:00 · приоритет 50" :
            battery == true ? "Работа от батареи · приоритет 20" : "Ни одно из выбранных условий не сработало.";
    }

    private void VerifyModesPreviewSmoke()
    {
        var before = prefs;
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
