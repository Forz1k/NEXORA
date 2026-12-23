using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexora.App;

public partial class MainWindow
{
    // Frozen, shared native WPF paints. No animated blur, acrylic sampling, shader or compositor loop.
    private void PaintStudioMaterials(StudioScene s)
    {
        bool hc=SystemParameters.HighContrast;
        var r=Application.Current.Resources;
        Color Tone(string key)=>((SolidColorBrush)ResourceBrush(key)).Color;
        var bg=Tone("Ground"); var panel=Tone("Panel"); var upper=Tone("Elevated"); var accent=Tone("Accent");
        bool light=bg.R>145;
        static Color Mix(Color a,Color b,double n)=>Color.FromRgb((byte)(a.R+(b.R-a.R)*n),(byte)(a.G+(b.G-a.G)*n),(byte)(a.B+(b.B-a.B)*n));
        void Linear(string k,Color a,Color b,double angle,Brush fallback)
        {
            if(hc) {r[k]=fallback;return;}
            var brush=new LinearGradientBrush(a,b,angle);brush.Freeze();r[k]=brush;
        }
        void Solid(string k,Color c,Brush fb)
        {
            if(hc){r[k]=fb;return;}
            var brush=new SolidColorBrush(c);brush.Freeze();r[k]=brush;
        }
        Linear("StudioBackdrop",Mix(bg,panel,.09),Mix(bg,Colors.Black,light ? .005 : .18),72,SystemColors.WindowBrush);
        bool oled = !light && studioOptions.Oled && prefs.Theme == "Dark";
        // True black in OLED; outside Liquid Aurora the shell follows the chosen scene's hue.
        var headerStart=light ? panel : oled ? Colors.Black : s.Id=="aurora" ? C("#0B0A12") : Mix(bg,Colors.Black,.17);
        var headerEnd=oled ? Colors.Black : Mix(bg,accent,light ? .035 : .014);
        Linear("ShellHeader",headerStart,headerEnd,82,SystemColors.WindowBrush);
        Linear("ShellSide",Mix(bg,panel,.36),Mix(bg,panel,.09),89,SystemColors.WindowBrush);
        Linear("ShellGlass",Mix(panel,upper,light ? .24 : .43),Mix(panel,bg,.22),68,SystemColors.WindowBrush);
        Linear("ShellSoft",Mix(upper,accent,light ? .03 : .09),Mix(panel,upper,.22),41,SystemColors.ControlBrush);
        bool auroraDark=!hc && !light && !oled && s.Id=="aurora";
        var edgeStart=auroraDark?Mix(Tone("Divider"),accent,.11):Mix(Tone("Divider"),upper,.12);
        Linear("ShellEdge",edgeStart,Mix(panel,Tone("Divider"),auroraDark?.49:.39),72,SystemColors.WindowTextBrush);
        Linear("ShellNavSelected",Mix(panel,accent,light ? .19 : auroraDark ? .47 : .38),Mix(panel,accent,light ? .07 : auroraDark ? .17 : .12),16,SystemColors.HighlightBrush);
        Linear("ShellSelectedEdge",Mix(accent,panel,.26),Mix(panel,accent,.19),17,SystemColors.HighlightBrush);
        Color blue=light ? C("#25618C") : C("#8FB7F1");
        Color mint=light ? C("#0C665A") : C("#8CDEC8");
        Solid("MetricBlue",blue,SystemColors.WindowTextBrush); Solid("MetricMint",mint,SystemColors.WindowTextBrush);
        Linear("MetricBlueWell",Mix(panel,blue,.29),Mix(panel,blue,.08),40,SystemColors.ControlBrush);
        Linear("MetricMintWell",Mix(panel,mint,.27),Mix(panel,mint,.065),40,SystemColors.ControlBrush);
        Linear("MetricVioletWell",Mix(panel,accent,.33),Mix(panel,accent,.095),40,SystemColors.ControlBrush);
        Linear("SceneAction",Mix(C("#773DC2"),accent,.18),Mix(C("#57299A"),accent,.07),17,SystemColors.HighlightBrush);
        // Keep the readable CTA for every palette, including custom user accents.
        if(!hc && s.Id!="aurora")
        {
            Color baseHue=Mix(accent,Colors.Black,.37);
            while(StudioContrast(baseHue,Colors.White)<4.8) baseHue=Mix(baseHue,Colors.Black,.04);
            Linear("SceneAction",baseHue,Mix(baseHue,Colors.Black,.22),15,SystemColors.HighlightBrush);
        }
        r["SceneHeroCover"]=hc ? SystemColors.WindowBrush : s.Id=="aurora" ? Art("AuroraHeroBitmap") : SceneCover(s);
        r["ShellWaves"]=!hc && !light && !oled && s.Id=="aurora" ? Art("AuroraWavesBitmap") : Brushes.Transparent;
        r["ShellWavesOpacity"]=!hc && !light && !studioOptions.Oled ? 0.83 : 0d;
        var halo=new RadialGradientBrush(Color.FromArgb(78,accent.R,accent.G,accent.B),Color.FromArgb(0,accent.R,accent.G,accent.B));halo.Freeze();
        r["SceneHalo"]=hc?Brushes.Transparent:halo;
        r["SmallSceneAccent"]=hc ? SystemColors.WindowTextBrush : new SolidColorBrush(accent);
        if(hc) r["SceneVeil"]=SystemColors.WindowBrush;
        else
        {
            var veil=new LinearGradientBrush(new GradientStopCollection {
               new(C("#DB100F1B"),0),new(C("#BA171321"),.28),new(C("#731C1728"),.46),new(C("#171E1C28"),.63),new(C("#0014131D"),.84)},
               new Point(0,.5),new Point(1,.5));
            veil.Freeze();r["SceneVeil"]=veil;
        }

        PaintSignature(s,bg,panel,accent,light,oled,hc);

        ImageBrush Art(string resource)
        {
            var b=new ImageBrush((BitmapImage)FindResource(resource)) {Stretch=Stretch.UniformToFill,AlignmentX=AlignmentX.Center,AlignmentY=AlignmentY.Center};
            b.Freeze();return b;
        }
    }

    private readonly List<RadioButton> shellTrail=[];
    private int shellCursor=-1;
    private bool shellMoving;
    private void RecordShellRoute(RadioButton next)
    {
        // A routed command may move to another page while keyboard focus is still on the previous sidebar
        // radio. Keep an existing navigation focus on the active radio; never steal focus from an editor.
        if (studioCommands.Any(c=>c.Route!=next && c.Route.IsKeyboardFocused)) next.Focus();
        if(!shellMoving && (shellCursor<0 || shellTrail[shellCursor]!=next))
        {
            if(shellCursor+1<shellTrail.Count) shellTrail.RemoveRange(shellCursor+1,shellTrail.Count-shellCursor-1);
            shellTrail.Add(next); if(shellTrail.Count>24) shellTrail.RemoveAt(0); shellCursor=shellTrail.Count-1;
        }
        HeaderBack.IsEnabled=shellCursor>0; HeaderForward.IsEnabled=shellCursor+1<shellTrail.Count;
    }
    private void FollowShellHistory(object sender,RoutedEventArgs e)
    {
        int n=shellCursor+(ReferenceEquals(sender,HeaderBack) ? -1 : 1);
        if(n<0 || n>=shellTrail.Count) return;
        shellMoving=true;try { shellCursor=n;shellTrail[n].IsChecked=true; } finally{shellMoving=false;}
    }
    private void OpenShellSettings(object sender,RoutedEventArgs e)=>SettingsNav.IsChecked=true;

    private void LayoutStudioFidelity()
    {
        bool expanded=StudioClientWidth>=1120 && !StudioIconsOnly;
        bool spacious=expanded && StudioClientHeight>=820;
        foreach(var c in studioCommands)
        {
            c.Route.MinHeight=spacious?48:expanded?41:34;
            c.Route.FontSize=expanded?16:13;
            c.Route.Padding=StudioIconsOnly?new Thickness(2,7,2,7):new Thickness(expanded?12:8,expanded?8:6,7,expanded?8:6);
        }
        ShellStatusDetail.Visibility=StudioIconsOnly?Visibility.Collapsed:Visibility.Visible;
        ShellWavesLayer.Height=expanded?213:155;
        ShellWordmarkIcon.Width=ShellWordmarkIcon.Height=expanded?44:32;
        ShellBrandName.FontSize=expanded?23:17;
        HeaderBack.Visibility=HeaderForward.Visibility=StudioClientWidth>=850?Visibility.Visible:Visibility.Collapsed;
        HeaderCrumb.Visibility=StudioClientWidth>=1060?Visibility.Visible:Visibility.Collapsed;
        HeaderShortcut.Visibility=StudioClientWidth>=850?Visibility.Visible:Visibility.Collapsed;
        StudioSearchButton.MinHeight=expanded?40:32;
        HeroLead.FontSize=expanded?16:13; HeroKicker.FontSize=expanded?12:10;
        StudioHeroCopy.MaxWidth=expanded?650:510;
        WallpaperShortcut.MinHeight=StudioEffectsShortcut.MinHeight=expanded?46:37;
        WallpaperShortcut.FontSize=StudioEffectsShortcut.FontSize=expanded?15:13;
        HeroCtas.Margin=new Thickness(0,expanded?20:11,0,0);
        RailThemePreview.MinHeight=spacious?174:expanded?118:78;
        foreach(var metric in new[]{DashCpu,DashGpu,DashRam,DashDisk}) metric.FontSize=expanded?31:24;
        foreach(var tab in new[]{AllMedia,StarMedia,PlaylistTab,AddMedia}) tab.FontSize=expanded?15:13;
        ShellStatusLabel.Text=TranslateStudio("Локальная Studio"); // Not a claim that the optional Rust host is running.
        WidgetStrip.Visibility=StudioClientWidth>=960?Visibility.Visible:Visibility.Collapsed;
        WidgetMap.Height=StudioClientWidth>=1190?322:230;
    }
}
