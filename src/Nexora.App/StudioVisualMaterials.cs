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
        var r=StudioThemeResources;
        r["ReferenceArtVisibility"]=hc?Visibility.Collapsed:Visibility.Visible;
        if(ready)RenderGameCards();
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
        bool oled = !light && studioOptions.Oled && RenderedStudioAppearance.Theme == "Dark";
        Linear("ShellGlass",Mix(panel,upper,light ? .24 : .43),Mix(panel,bg,.22),68,SystemColors.WindowBrush);
        Linear("ShellSoft",Mix(upper,accent,light ? .03 : .09),Mix(panel,upper,.22),41,SystemColors.ControlBrush);
        bool auroraDark=!hc && !light && !oled && s.Id=="aurora";
        var edgeStart=auroraDark?Mix(Tone("Divider"),accent,.11):Mix(Tone("Divider"),upper,.12);
        Linear("ShellEdge",edgeStart,Mix(panel,Tone("Divider"),auroraDark?.49:.39),72,SystemColors.WindowTextBrush);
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
        r["BannerPhoto"]=hc ? SystemColors.WindowBrush : s.Id=="aurora" ? Art("ReferenceHeroBitmap") : SceneCover(s);
        r["SceneHeroCover"]=hc ? SystemColors.WindowBrush : ReferenceSceneCover(s.Id);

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
        PaintWorkspaceMaterial(hc);

        ImageBrush Art(string resource)
        {
            var b=new ImageBrush((BitmapImage)FindResource(resource)) {Stretch=Stretch.UniformToFill,AlignmentX=AlignmentX.Center,AlignmentY=AlignmentY.Center};
            b.Freeze();return b;
        }
    }

    private readonly List<RadioButton> shellTrail=[];
    private int shellCursor=-1, auroraHistoryIndex=-1;
    private bool shellMoving;
    private void RecordShellRoute(RadioButton next)
    {
        // A routed command may move to another page while keyboard focus is still on the previous sidebar
        // radio. Keep an existing navigation focus on the active radio; never steal focus from an editor.
        if (studioCommands.Any(c=>c.Route!=next && c.Route.IsKeyboardFocused)) next.Focus();
        if(!shellMoving && (shellCursor<0 || shellTrail[shellCursor]!=next))
        {
            if(auroraHistoryIndex > shellCursor) auroraHistoryIndex = -1;
            if(shellCursor+1<shellTrail.Count) shellTrail.RemoveRange(shellCursor+1,shellTrail.Count-shellCursor-1);
            if(next.Parent==NavMore)ShowMoreNavigation(true);
            shellTrail.Add(next); if(shellTrail.Count>24)
            {
                shellTrail.RemoveAt(0);
                if (auroraHistoryIndex >= 0) auroraHistoryIndex--;
            }
            shellCursor=shellTrail.Count-1;
        }
        HeaderBack.IsEnabled=shellCursor>0; HeaderForward.IsEnabled=shellCursor+1<shellTrail.Count;
    }
    private void FollowShellHistory(object sender,RoutedEventArgs e)
    {
        int n=shellCursor+(ReferenceEquals(sender,HeaderBack) ? -1 : 1);
        if(n<0 || n>=shellTrail.Count) return;
        shellMoving=true;try { shellCursor=n;shellTrail[n].IsChecked=true; } finally{shellMoving=false;}
        if (n == auroraHistoryIndex && shellTrail[n] == SettingsNav) FocusAuroraSettings();
    }
    private void OpenShellSettings(object sender,RoutedEventArgs e)=>EnterSettingsCategory(sender==HeaderSettings?65:66);

    private void LayoutStudioFidelity()
    {
        bool expanded = StudioClientWidth >= 1120 && !StudioIconsOnly;
        foreach (var command in studioCommands)
        {
            command.Route.MinHeight = 36;
            command.Route.FontSize = Sidebar.Width >= 250 ? 14 : 13;
            command.Route.Padding = StudioIconsOnly ? new Thickness(2, 6, 2, 6) : new Thickness(10, 6, 6, 6);
        }
        ShellStatusDetail.Visibility = StudioIconsOnly || StudioClientHeight < 540 ? Visibility.Collapsed : Visibility.Visible;
        HeaderBack.Visibility = HeaderForward.Visibility = StudioClientWidth >= 800 ? Visibility.Visible : Visibility.Collapsed;
        HeaderCrumb.Visibility = StudioClientWidth >= 1060 ? Visibility.Visible : Visibility.Collapsed;
        HeaderShortcut.Visibility = StudioClientWidth >= 850 ? Visibility.Visible : Visibility.Collapsed;
        BrandStudio.Visibility = StudioClientWidth >= 800 ? Visibility.Visible : Visibility.Collapsed;
        StudioSearchButton.Width = Math.Clamp(StudioClientWidth - (StudioClientWidth >= 800 ? 570 : 350), 70, 400);
        if(StudioClientWidth<600){HeaderShortcut.Visibility=Visibility.Collapsed;StudioSearchButton.Width=75;}
        SceneHeader.Padding = new Thickness(StudioClientWidth >= 900 ? 24 : 8, 5, StudioClientWidth >= 900 ? 13 : 8, 5);
        ShellStatusLabel.Text=TranslateStudio("Локальная Studio"); // Not a claim that the optional Rust host is running.

        WidgetMap.Height=StudioClientWidth>=1190?Math.Clamp((StudioClientWidth-343)*3/5.37/1.8,235,570):260;
    }
}
