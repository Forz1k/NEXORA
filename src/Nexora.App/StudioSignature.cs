using System;
using System.Windows;
using System.Windows.Media;

namespace Nexora.App;

public partial class MainWindow
{
    // Bounded vector ornament made once when the scene changes, never an animated wallpaper/sampler.
    // The paths explicitly depict petals, currents, geological seams or auroral ribbons.
    private static DrawingBrush DrawSignature(string scene, Color color)
    {
        var g=new DrawingGroup();
        using(var dc=g.Open())
        {
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,320,125));
            Brush Ink(byte a)=>new SolidColorBrush(Color.FromArgb(a,color.R,color.G,color.B));
            void Line(string d,byte a,double w)=>dc.DrawGeometry(null,new Pen(Ink(a),w),Geometry.Parse(d));
            switch(scene)
            {
                case "sakura":
                    Line("M-12,121 Q79,73 131,86 T247,43 Q277,26 326,20 M93,85 Q96,60 77,46 M159,81 Q177,65 182,47 M211,63 Q237,70 260,58",138,1.8);
                    foreach(var (x,y,r) in new[]{(80,48,8),(74,45,5),(100,70,6),(126,87,7),(180,49,9),(189,47,5),(242,63,8),(263,57,6),(282,29,9),(292,25,5),(222,18,4),(150,32,4)})
                    {
                        for(int i=0;i<5;i++){dc.PushTransform(new RotateTransform(i*72,x,y));dc.DrawEllipse(Ink(143),null,new Point(x,y-r*.56),r*.37,r*.66);dc.Pop();}
                        dc.DrawEllipse(Ink(223),null,new Point(x,y),r*.18,r*.18);
                    }
                    break;
                case "abyss":
                    for(int i=0;i<6;i++) {dc.PushTransform(new TranslateTransform(0,i*6));Line("M-18,77 C37,113 87,25 155,52 S240,115 338,16",(byte)(139-i*13),1.5);dc.Pop();}
                    foreach(var (x,y,r) in new[]{(28,78,2),(75,54,4),(133,32,2),(203,83,3),(247,58,5),(290,33,3),(303,26,2)})
                        dc.DrawEllipse(Ink(31),new Pen(Ink(130),1),new Point(x,y),r,r);
                    break;
                case "ember":
                    for(int i=0;i<4;i++){dc.PushTransform(new TranslateTransform(-i*3,i*9));Line("M-8,113 L44,93 66,95 113,60 142,71 196,40 223,52 249,29 280,38 325,8",(byte)(185-i*28),i==0?2.3:1.2);dc.Pop();}
                    foreach(var (x,y) in new[]{(63,75),(91,61),(153,40),(172,52),(209,28),(244,14),(277,24),(300,14)})
                        dc.DrawEllipse(Ink(180),null,new Point(x,y),1.3,2.4);
                    break;
                default:
                    for(int i=0;i<5;i++){dc.PushTransform(new TranslateTransform(0,i*5));Line("M-12,92 C35,68 68,101 109,79 S184,12 222,39 S269,83 334,16",(byte)(140-i*15),i==0?2.1:1.2);dc.Pop();}
                    break;
            }
        }
        var brush=new DrawingBrush(g){ Viewbox=new Rect(0,0,320,125),ViewboxUnits=BrushMappingMode.Absolute,Stretch=Stretch.Fill };
        brush.Freeze(); return brush;
    }

    private void PaintSignature(StudioScene s,Color bg,Color panel,Color accent,bool light,bool oled,bool hc)
    {
        var r=StudioThemeResources;
        static Color Mix(Color a,Color b,double n)=>Color.FromRgb((byte)(a.R+(b.R-a.R)*n),(byte)(a.G+(b.G-a.G)*n),(byte)(a.B+(b.B-a.B)*n));
        void Set(string key,Brush b,Brush fallback){ if(hc){r[key]=fallback;return;} if(b.CanFreeze)b.Freeze();r[key]=b; }
        Color secondary=C(s.Id switch {"sakura"=>"#F98EAD","abyss"=>"#35E4F6","ember"=>"#FF833F",_=>"#9770FF"});
        var core=Mix(secondary,accent,.19);
        var aura=new RadialGradientBrush(new GradientStopCollection{
            new(Color.FromArgb(86,core.R,core.G,core.B),0),
            new(Color.FromArgb(26,core.R,core.G,core.B),.55),
            new(Color.FromArgb(0,core.R,core.G,core.B),1)})
            {Center=new Point(.38,.57),GradientOrigin=new Point(.38,.57),RadiusX=.56,RadiusY=.85};
        Set("SceneBloom",light||oled?Brushes.Transparent:aura,Brushes.Transparent);
        // Keep the text edge luminous even with the owner's explicit custom accent.
        if(!hc && !light && !oled)
        {
            var titleGrade=new LinearGradientBrush(new GradientStopCollection{
                new(Mix(core,Colors.White,.56),0),new(Mix(core,Colors.White,.36),.59),
                new(Mix(C(s.Id switch {"sakura"=>"#F8D1C9","abyss"=>"#A3FFF0","ember"=>"#FFD7A1",_=>"#E6B8FF"}),Colors.White,.10),1)
            },new Point(0,.3),new Point(1,.7));titleGrade.Freeze();r["SceneBrand"]=titleGrade;
        }
        void Slant(string key,Color a,Color mid,Color b,double t=.52)
        {
            var grad=new LinearGradientBrush(new GradientStopCollection{new(a,0),new(mid,t),new(b,1)},new Point(0,.1),new Point(1,.86));
            Set(key,grad,SystemColors.ControlBrush);
        }
        Slant("SceneRailSurface",Mix(panel,core,light?.065:oled?.035:.205),Mix(panel,bg,.17),Mix(panel,core,light?.03:.067),.37);
        Slant("StudioFeatureSurface",Mix(panel,core,light?.12:oled?.09:.29),Mix(panel,core,light?.03:.073),Mix(panel,bg,.5),.59);
        void Role(string k,string dark,string pale)
        {
            Color c=C(light?pale:dark);
            Set(k+"Ink",new SolidColorBrush(c),SystemColors.WindowTextBrush);
            Slant(k+"Surface",Mix(panel,c,light?.12:oled?.10:.23),Mix(panel,c,light?.018:.059),Mix(panel,bg,.5),.60);
            r[k+"ModuleSurface"]=r[k+"Surface"]; // Profiles and monitoring use functional channel tints; Overview remains neutral.
            Slant(k+"Badge",Mix(panel,c,light?.16:.40),Mix(panel,c,light?.08:.22),Mix(panel,c,.07));
        }
        Role("RoleCpu","#CBB0FF","#582B87");Role("RoleGpu","#66E6D1","#006557");
        Role("RoleRam","#75B9FF","#145D92");Role("RoleDisk","#E39BF9","#742C85");
        Role("RoleWarm","#FFBD87","#804414");
        Set("SceneSignature",hc||oled?Brushes.Transparent:DrawSignature(s.Id,core),Brushes.Transparent);
        // High-contrast and OLED preserve unadorned surfaces; the dark foreground of a Light theme never sits on hero artwork.
        if(!hc && !light && !oled)
        {
            Slant("ShellEdge",Mix(panel,core,.30),Mix(panel,core,.094),Mix(panel,core,.14),.45);

        }
        Color top=Mix(core,Colors.Black,light?.41:.28);
        while(StudioContrast(top,Colors.White)<4.8) top=Mix(top,Colors.Black,.035);
        if(!hc && !oled) Slant("SceneAction",top,Mix(top,core,.025),Mix(top,Colors.Black,.26));
        // A neutral cabinet with localised violet accents, sampled from the 1672px Liquid Aurora brief.
        // Do not impose reference colours on a user accent, light / OLED, or system High Contrast.
        bool target=!hc && !light && !oled && s.Id=="aurora" && RenderedStudioAccentChoice.Equals(s.Accent,StringComparison.OrdinalIgnoreCase);
        Set("RecommendedSelectionEdge",new SolidColorBrush(target?C("#B66BF5"):accent),SystemColors.HighlightBrush);
        Set("SecondaryCtaFill",new SolidColorBrush(target?C("#1D1C2F"):panel),SystemColors.ControlBrush);
        Set("SecondaryCtaEdge",new SolidColorBrush(target?C("#756C85"):((SolidColorBrush)ResourceBrush("Divider")).Color),SystemColors.ControlTextBrush);
        Slant("QuickTileSurface",target?C("#221F2D"):Mix(panel,core,.08),target?C("#1E1C28"):panel,target?C("#201E29"):Mix(panel,bg,.1));
        Slant("PersonalizationCard",target?C("#362147"):Mix(panel,core,.29),target?C("#251C33"):panel,target?C("#4D2B77"):Mix(panel,core,.35));
        if(target)
        {
            Slant("SceneRailSurface",C("#1D1A33"),C("#19172C"),C("#1C1930"));
            Slant("ShellEdge",C("#6A6390"),C("#454067"),C("#544E78"));
            foreach(string role in new[]{"RoleCpu","RoleGpu","RoleRam","RoleDisk","RoleWarm"})
                Slant(role+"Surface",C("#2B2743"),C("#221F39"),C("#1C1A30"));
            // Bright outer stop remains visible next to the icon. Lower luminance at the label
            // provides readable white type without turning the entire button into muted grey.
            var action=new LinearGradientBrush(new GradientStopCollection {new(C("#A46BF4"),0),
                new(C("#8650DA"),.42),new(C("#7343D5"),1)}, new Point(0,.5),new Point(1,.5));
            action.Freeze();r["SceneAction"]=action;
            var brand=new LinearGradientBrush(C("#9574E9"),C("#D481C4"),0);brand.Freeze();r["SceneBrand"]=brand;
        }
        PaintReferenceHome(target,bg,panel,accent,light,oled,hc,Set);
        // The shell surrounds the artwork. Use opaque neutral surfaces in every mode.
        var side = oled ? C("#08090B") : light ? C("#E7EDF7") : s.Id == "aurora" ? C("#10131D") : Mix(bg,panel,.45);
        Set("StudioBackdrop",new SolidColorBrush(bg),SystemColors.WindowBrush);
        Set("ShellSide",new SolidColorBrush(side),SystemColors.WindowBrush);
        Set("ShellHeader",new SolidColorBrush(side),SystemColors.WindowBrush);
        Set("ShellNavSelected",new SolidColorBrush(Mix(side,accent,light ? .13 : .18)),SystemColors.HighlightBrush);
        Set("ShellSelectedEdge",new SolidColorBrush(Mix(side,accent,.54)),SystemColors.HighlightBrush);
        Set("ShellSideEdge",new SolidColorBrush(Mix(side,((SolidColorBrush)ResourceBrush("Divider")).Color,.6)),SystemColors.WindowTextBrush);
        Set("ShellProfilePaint",new SolidColorBrush(Mix(side,panel,.6)),SystemColors.ControlBrush);
        Set("ShellProfileEdge",new SolidColorBrush(Mix(side,accent,.22)),SystemColors.WindowTextBrush);
        if(target) PaintReferenceShell(Set);
        if(!target) Set("ShellIdleNavInk",new SolidColorBrush(((SolidColorBrush)r["Muted"]).Color),SystemColors.WindowTextBrush);
        if(!target) Set("HeaderSearchFill",new SolidColorBrush(panel),SystemColors.ControlBrush);
        Set("ControlBorder",new SolidColorBrush(C(light ? "#6A7892" : "#7D89A6")),SystemColors.WindowTextBrush);
        r["HeaderSearchEdge"]=target&&!hc?r["ShellSearchEdge"]:r["ControlBorder"];
        Set("FeatureVeil",new LinearGradientBrush(new GradientStopCollection{
            new(C("#F2090913"),0),new(C("#E210101F"),.29),new(C("#A3131121"),.52),new(C("#00100F1E"),.79)
        },new Point(0,.5),new Point(1,.5)),SystemColors.WindowBrush);
        bool gamePhoto=!hc && !light && !oled && s.Id=="aurora";
        r["GamePhotoVisible"]=gamePhoto?Visibility.Visible:Visibility.Collapsed;
        r["GameVectorVisible"]=gamePhoto?Visibility.Collapsed:Visibility.Visible;
        r["GameTitleInk"]=gamePhoto?Brushes.White:r["Ink"];
        Set("GameKeyArt",gamePhoto?new ImageBrush((ImageSource)FindResource("StudioGameKeyArt")){
            Stretch=Stretch.UniformToFill,AlignmentX=AlignmentX.Right}:Brushes.Transparent,Brushes.Transparent);
    }
}
