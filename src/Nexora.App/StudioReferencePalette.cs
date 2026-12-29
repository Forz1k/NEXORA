using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexora.App;

// Colours sampled on Reference 02. They apply to the Liquid Aurora dark scene with its own accent;
// other scenes derive the same roles from their palette, and High Contrast always uses system brushes.
public partial class MainWindow
{
    private static LinearGradientBrush Diagonal(string from, string to) => new(C(from), C(to), 90);
    // Body gradients run straight down: a slanted relative gradient turns into stripes on a wide row.
    // The slanted reflection comes from GlassSheen, measured in pixels from the lit corner.
    private static LinearGradientBrush Glass(string top, string body, string foot) => new(new GradientStopCollection
    {
        new(C(top), 0), new(C(body), .42), new(C(foot), 1)
    }, new Point(.5, 0), new Point(.5, 1));

    private static void PaintReferenceShell(Action<string, Brush, Brush> set)
    {
        set("StudioBackdrop", new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#17112E"), 0), new(C("#1F1839"), .25), new(C("#261D47"), .46), new(C("#130F24"), .74), new(C("#0A0914"), 1)
        }, new Point(.42, 0), new Point(.58, 1)), SystemColors.WindowBrush);
        set("ShellSide", new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#1A1733"), 0), new(C("#18172D"), .3), new(C("#151426"), .65), new(C("#131423"), 1)
        }, new Point(.5, 0), new Point(.5, 1)), SystemColors.WindowBrush);
        // The rail ends in a faint lit edge that dissolves towards the top and the bottom.
        set("ShellSideEdge", new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#00453D70"), .02), new(C("#90453D70"), .22), new(C("#90453D70"), .75), new(C("#00453D70"), 1)
        }, new Point(.5, 0), new Point(.5, 1)), SystemColors.WindowTextBrush);
        set("ShellProfilePaint", new LinearGradientBrush(C("#401F1B38"), C("#6019172B"), 90), SystemColors.ControlBrush);
        set("ShellProfileEdge", new LinearGradientBrush(C("#4A4274"), C("#2C2848"), 90), SystemColors.WindowTextBrush);
        set("ShellHeader", new SolidColorBrush(C("#0F0E1E")), SystemColors.WindowBrush);
        set("ShellNavSelected", new LinearGradientBrush(C("#573D90"), C("#452F79"), 90), SystemColors.HighlightBrush);
        set("ShellSelectedEdge", new LinearGradientBrush(C("#A98FE4"), C("#8468C8"), 90), SystemColors.HighlightBrush);
        set("ShellIdleNavInk", new SolidColorBrush(C("#EFECFA")), SystemColors.WindowTextBrush);
        set("HeaderSearchFill", new LinearGradientBrush(C("#1E1A34"), C("#2A2445"), 90), SystemColors.ControlBrush);
        set("ShellSearchEdge", new SolidColorBrush(C("#7A70A8")), SystemColors.WindowTextBrush);
    }

    private bool referenceSurface;

    private void PaintReferenceHome(bool target, Color bg, Color panel, Color accent, bool light, bool oled, bool hc,
        Action<string, Brush, Brush> set)
    {
        static Color Blend(Color a, Color b, double n) => Color.FromRgb((byte)(a.R + (b.R - a.R) * n),
            (byte)(a.G + (b.G - a.G) * n), (byte)(a.B + (b.B - a.B) * n));
        Brush Derived(double from, double to) => new LinearGradientBrush(Blend(panel, accent, from), Blend(panel, accent, to), 52);

        referenceSurface = target;
        // Opaque counterpart for dense pages, so long text never depends on what lies behind it.
        set("ReferenceCardBody", target ? Diagonal("#231E3B", "#141226") : new SolidColorBrush(panel), SystemColors.WindowBrush);
        set("HomeCardPaint", target ? Glass("#E0282343", "#E01C1934", "#E6131125") : Derived(light ? .05 : .10, .02), SystemColors.WindowBrush);
        set("HomeTilePaint", target ? Glass("#D8373060", "#D8262143", "#E0181530") : Derived(light ? .09 : .16, .03), SystemColors.ControlBrush);
        set("HomeWeatherPaint", target ? Glass("#A83A3160", "#B0221E42", "#B82A2058") : Derived(light ? .14 : .26, .12), SystemColors.WindowBrush);
        set("HomeCardEdge", target ? new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#C3B6F5"), 0), new(C("#7F73B4"), .28), new(C("#5B5190"), .70), new(C("#A092DA"), 1)
        }, new Point(.5, 0), new Point(.5, 1)) : new SolidColorBrush(Blend(panel, accent, light ? .30 : .26)), SystemColors.WindowTextBrush);
        set("HomeBannerEdge", target ? new LinearGradientBrush(C("#A9AEEC"), C("#8E7DCB"), 90) : new SolidColorBrush(Blend(panel, accent, .3)), SystemColors.WindowTextBrush);
        bool lit = !light && !hc;
        set("GlassDepth", lit ? new SolidColorBrush(C("#B00B0820")) : Brushes.Transparent, Brushes.Transparent);
        set("GlassSheen", lit ? new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#1CE2DAFF"), 0), new(C("#0AE2DAFF"), .38), new(C("#00E2DAFF"), 1)
        }, new Point(0, 0), new Point(130, 165)) { MappingMode = BrushMappingMode.Absolute } : Brushes.Transparent, Brushes.Transparent);
        set("GlassSpecular", lit ? new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#00FFFFFF"), 0), new(C("#8CF6F2FF"), .14), new(C("#38F1ECFF"), .55), new(C("#00FFFFFF"), 1)
        }, new Point(0, .5), new Point(1, .5)) : Brushes.Transparent, Brushes.Transparent);
        // Reference 02, profile cards: one restrained hue per purpose.
        bool tinted = !light && !hc && !oled;
        foreach (var (id, top, foot) in new[] { ("Games", "#5C3190", "#2E1F55"), ("Work", "#2A5490", "#1C2B54"), ("Stream", "#7E4C35", "#3C2833"), ("Night", "#3A4070", "#20233F"), ("Music", "#23665F", "#18343E") })
            set("ProfileTint" + id, tinted ? Glass(top, foot, "#1B1930") : new SolidColorBrush(panel), SystemColors.WindowBrush);
        set("WindowRimPaint", target ? new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#CFC6F2"), 0), new(C("#7D74B0"), .35), new(C("#8D7FC6"), .75), new(C("#BBA9F2"), 1)
        }, new Point(.3, 0), new Point(.7, 1)) : new SolidColorBrush(Blend(panel, accent, .34)), SystemColors.WindowTextBrush);
        set("HomeCloudPaint", new LinearGradientBrush(target ? C("#FFFFFF") : Blend(accent, Colors.White, .6), target ? C("#BDB4EC") : accent, 90), SystemColors.WindowTextBrush);
        set("HomeGlyphInk", new SolidColorBrush(target ? C("#DDD0FF") : accent), SystemColors.WindowTextBrush);
        set("HomeAvatar", target ? Diagonal("#6E50AE", "#3B2C66") : Derived(.45, .25), SystemColors.ControlBrush);
        set("HomeGaugeTrack", new SolidColorBrush(target ? C("#3B3764") : Blend(panel, accent, .18)), SystemColors.GrayTextBrush);
        set("HomeGaugeFill", target ? new LinearGradientBrush(C("#9A7CFF"), C("#D79BFF"), 0) : new SolidColorBrush(accent),
            SystemColors.HighlightBrush);

        bool art = !hc;
        set("HomeBannerBase", target ? Diagonal("#251E40", "#17142A") : Derived(.18, .06), SystemColors.WindowBrush);
        if (art)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/Nexora;component/Assets/StudioScenes/aurora-studio-banner.jpg");
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            set("HomeBannerArt", new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Center },
                Brushes.Transparent);
        }
        else set("HomeBannerArt", Brushes.Transparent, Brushes.Transparent);
        // The dark right third carries the copy; the picture stays untouched on the left.
        Color shade = target ? C("#1A162E") : light ? Blend(panel, accent, .08) : Blend(panel, bg, .3);
        Color Veil(byte a) => Color.FromArgb(a, shade.R, shade.G, shade.B);
        set("HomeBannerVeil", art ? new LinearGradientBrush(new GradientStopCollection
        {
            new(Veil(0), .44), new(Veil(190), .68), new(Veil(236), .84), new(Veil(244), 1)
        }, new Point(0, .5), new Point(1, .5)) : Brushes.Transparent, Brushes.Transparent);
        set("HomeBannerInk", new SolidColorBrush(!light && !hc ? C("#D3CDE8") : ((SolidColorBrush)ResourceBrush("Muted")).Color), SystemColors.WindowTextBrush);

        Color glow = target ? C("#7A45D0") : accent;
        byte strength = light ? (byte)26 : oled ? (byte)40 : (byte)158;
        set("HomeGlowPaint", new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(strength, glow.R, glow.G, glow.B), 0),
            new(Color.FromArgb((byte)(strength * .42), glow.R, glow.G, glow.B), .5),
            new(Color.FromArgb(0, glow.R, glow.G, glow.B), 1)
        }) { Center = new Point(.62, .42), GradientOrigin = new Point(.62, .42), RadiusX = .55, RadiusY = .58 }, Brushes.Transparent);
        // The character reaches the top edge; keep the caption buttons legible above her hair.
        Color cap = target ? C("#0F0E1E") : Blend(bg, panel, .5);
        set("HomeHeader", new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0, cap.R, cap.G, cap.B), .2), new(Color.FromArgb(40, cap.R, cap.G, cap.B), .6),
            new(Color.FromArgb(24, cap.R, cap.G, cap.B), 1)
        }, new Point(0, .5), new Point(1, .5)), SystemColors.WindowBrush);
    }
}
