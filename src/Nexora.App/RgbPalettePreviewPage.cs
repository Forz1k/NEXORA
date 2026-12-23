using System;
using System.Windows;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private void RgbPaletteChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        RenderRgbPalette();
    }

    private void RenderRgbPalette()
    {
        var profile = (RgbPreviewProfile)RgbPreviewPreset.SelectedIndex;
        var group = (RgbPreviewGroup)RgbPreviewGroupSelect.SelectedIndex;
        int brightness = (int)Math.Round(RgbPreviewBrightness.Value);
        RgbBrightnessLabel.Text = $"{brightness}%";
        Set(RgbPreviewZone.Keyboard, RgbKeyboardSample, RgbKeyboardText);
        Set(RgbPreviewZone.Mouse, RgbMouseSample, RgbMouseText);
        Set(RgbPreviewZone.Case, RgbCaseSample, RgbCaseText);

        void Set(RgbPreviewZone zone, System.Windows.Controls.Border sample, System.Windows.Controls.TextBlock label)
        {
            var swatch = RgbPalettePreview.Get(profile, group, zone, brightness);
            var brush = new SolidColorBrush(Color.FromRgb(swatch.Color.Red, swatch.Color.Green, swatch.Color.Blue));
            brush.Freeze();
            sample.Background = brush;
            label.Text = swatch.InGroup ? swatch.Color.Hex : "вне группы";
        }
    }

    private void VerifyRgbPaletteSmoke()
    {
        RgbPreviewPreset.SelectedIndex = 0;
        RgbPreviewGroupSelect.SelectedIndex = 1;
        RgbPreviewBrightness.Value = 50;
        if (RgbKeyboardText.Text != "#397370" || RgbCaseText.Text != "вне группы" ||
            RgbBrightnessLabel.Text != "50%" || rgbRequest is not null)
            throw new InvalidOperationException("The offline palette controls did not yield the expected local group colors.");
        RgbPreviewGroupSelect.SelectedIndex = 0;
        RgbPreviewPreset.SelectedIndex = 4;
        if (RgbMouseText.Text != "#000000" || rgbRequest is not null)
            throw new InvalidOperationException("The offline blackout swatch contacted the RGB adapter.");
    }
}
