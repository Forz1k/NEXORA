using System;
using System.Windows;
using System.Linq;
using System.Windows.Media;
using System.Windows.Controls;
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

        RenderReferenceRgbSwatches();

        void Set(RgbPreviewZone zone, System.Windows.Controls.Border sample, System.Windows.Controls.TextBlock label)
        {
            var swatch = RgbPalettePreview.Get(profile, group, zone, brightness);
            var brush = new SolidColorBrush(Color.FromRgb(swatch.Color.Red, swatch.Color.Green, swatch.Color.Blue));
            brush.Freeze();
            sample.Background = brush;
            label.Text = swatch.InGroup ? swatch.Color.Hex : "вне группы";
        }
    }

    private void RenderReferenceRgbSwatches()
    {
        if (RgbReferenceSwatches == null) return;
        if (RgbReferenceSwatches.Children.Count == 0) {
            for (int i=0;i<RgbPreviewPreset.Items.Count;i++) {
                if (RgbPreviewPreset.Items[i] is not ComboBoxItem item) continue;
                var profile=(RgbPreviewProfile)i;
                var name=TranslateStudio(item.Content?.ToString()??"");
                var gradient=new LinearGradientBrush {StartPoint=new Point(0,1),EndPoint=new Point(1,0)};
                foreach(var (zone,point) in new[]{(RgbPreviewZone.Keyboard,0d),(RgbPreviewZone.Mouse,.5),(RgbPreviewZone.Case,1d)}) {
                    var color=RgbPalettePreview.Get(profile,RgbPreviewGroup.All,zone,100).Color;
                    gradient.GradientStops.Add(new GradientStop(Color.FromRgb(color.Red,color.Green,color.Blue),point));
                }
                gradient.Freeze();
                var sample=new Border {Background=gradient,Height=42,CornerRadius=new CornerRadius(6),Margin=new Thickness(0,0,0,6)};
                var content=new StackPanel();content.Children.Add(sample);content.Children.Add(new TextBlock{Text=name,TextWrapping=TextWrapping.Wrap});
                var button=new Button {Tag=i,Content=content,Width=136,Padding=new Thickness(7),Margin=new Thickness(3),HorizontalContentAlignment=HorizontalAlignment.Stretch};
                System.Windows.Automation.AutomationProperties.SetName(button,name);
                button.Click+=(_,_)=>{if(!RgbPage.IsVisible||desktopSessionLocked||gaming)return;RgbPreviewPreset.SelectedIndex=(int)button.Tag;};
                RgbReferenceSwatches.Children.Add(button);
            }
        }
        foreach(var b in RgbReferenceSwatches.Children.OfType<Button>()){
            int index=(int)b.Tag;
            if(RgbPreviewPreset.Items[index] is ComboBoxItem item && b.Content is StackPanel content && content.Children[1] is TextBlock label) {
                label.Text=TranslateStudio(item.Content?.ToString()??"");
                System.Windows.Automation.AutomationProperties.SetName(b,label.Text);
            }
            bool selected=index==RgbPreviewPreset.SelectedIndex;
            b.SetResourceReference(BorderBrushProperty,selected?"Accent":"Divider");
            b.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
            System.Windows.Automation.AutomationProperties.SetItemStatus(b,selected?TranslateStudio("Выбрано"):"");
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
