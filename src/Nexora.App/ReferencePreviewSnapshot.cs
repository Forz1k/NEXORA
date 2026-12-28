using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Nexora.App;

public partial class MainWindow
{
    // An illustration of the product surface; never a desktop capture or a telemetry subscriber.
    private sealed record ReferenceMetric(string Text,double Width,Brush Foreground,Brush Track,Brush Accent);
    private sealed record ReferencePreview(string Clock,string Date,string Island,string Heading,
        ReferenceMetric[] Metrics,Brush Foreground,Brush Muted,Brush Panel,Brush Edge,Brush ClockSurface,Visibility WidgetVisibility);
    private ReferencePreview PreviewSnapshot(bool showWidgets=true)
    {
        bool high=SystemParameters.HighContrast;
        var culture=CultureInfo.GetCultureInfo(studioOptions.English?"en-US":"ru-RU");
        var now=DateTime.Now;
        string time=now.ToString("HH:mm",culture), date=now.ToString(studioOptions.English?"dddd, MMMM d":"dddd, d MMMM",culture);
        Brush FreezeColor(byte a,byte red,byte green,byte blue){var b=new SolidColorBrush(Color.FromArgb(a,red,green,blue));b.Freeze();return b;}
        Brush text=high?SystemColors.WindowTextBrush:Brushes.White;
        Brush muted=high?text:FreezeColor(255,199,210,232);
        Brush panel=high?SystemColors.WindowBrush:FreezeColor(235,19,25,44);
        Brush edge=high?SystemColors.WindowTextBrush:FreezeColor(255,100,119,150);
        Brush track=high?SystemColors.ControlBrush:FreezeColor(255,54,64,87);
        var bars=new[]{"cpu","gpu","ram"}.Select(id=>{
            string reading=RecentDraftReading(id);
            double fill=ReferencePreviewBarWidth(reading,CultureInfo.CurrentCulture);
            Brush accent=high?SystemColors.HighlightBrush:
                id=="gpu"?FreezeColor(255,101,223,210):id=="ram"?FreezeColor(255,157,135,255):FreezeColor(255,181,157,255);
            return new ReferenceMetric(id.ToUpperInvariant()+" "+reading,fill,text,track,accent);
        }).ToArray();
        return new(time,date,now.ToString(studioOptions.English?"ddd, MMM d":"ddd, d MMM",culture)+" · "+time,
            TranslateStudio("СИСТЕМА"),bars,text,muted,panel,edge,high?panel:Brushes.Transparent,showWidgets?Visibility.Visible:Visibility.Collapsed);
    }
    private static double ReferencePreviewBarWidth(string reading,CultureInfo culture)
    {
        if(!reading.EndsWith('%')||!double.TryParse(reading.TrimEnd('%').Trim(),NumberStyles.Float,culture,out double n)||n is <0 or >100||!double.IsFinite(n))return 0;
        return n*2.88;
    }
}
