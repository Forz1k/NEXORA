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
            new(C("#17132F"), 0), new(C("#161330"), .3), new(C("#121029"), .62), new(C("#0C0B1F"), 1)
        }, new Point(.42, 0), new Point(.58, 1)), SystemColors.WindowBrush);
        set("ShellSide", new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#1A1638"), 0), new(C("#15132F"), .3), new(C("#111027"), .65), new(C("#15102E"), 1)
        }, new Point(.5, 0), new Point(.5, 1)), SystemColors.WindowBrush);
        // The rail ends in a faint lit edge that dissolves towards the top and the bottom.
        set("ShellSideEdge", new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#006B3FD0"), .02), new(C("#A06B3FD0"), .22), new(C("#C08444E0"), .75), new(C("#008444E0"), 1)
        }, new Point(.5, 0), new Point(.5, 1)), SystemColors.WindowTextBrush);
        set("ShellProfilePaint", new LinearGradientBrush(C("#70291F55"), C("#701C173E"), 90), SystemColors.ControlBrush);
        set("ShellProfileEdge", new LinearGradientBrush(C("#7A55CC"), C("#4A3590"), 90), SystemColors.WindowTextBrush);
        set("ShellHeader", new SolidColorBrush(C("#0F0E1E")), SystemColors.WindowBrush);
        set("ShellNavSelected", new LinearGradientBrush(C("#7434D6"), C("#4C2FA6"), 0), SystemColors.HighlightBrush);
        set("ShellSelectedEdge", new LinearGradientBrush(C("#C98CFF"), C("#8A55F0"), 90), SystemColors.HighlightBrush);
        set("ShellIdleNavInk", new SolidColorBrush(C("#EFECFA")), SystemColors.WindowTextBrush);
        set("HeaderSearchFill", new LinearGradientBrush(C("#1B1636"), C("#272049"), 90), SystemColors.ControlBrush);
        set("ShellSearchEdge", new SolidColorBrush(C("#8A63E0")), SystemColors.WindowTextBrush);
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
        set("ReferenceCardBody", target ? Diagonal("#231D45", "#14122B") : new SolidColorBrush(panel), SystemColors.WindowBrush);
        set("HomeCardPaint", target ? Glass("#E02A2250", "#E01C1838", "#E613112A") : Derived(light ? .05 : .10, .02), SystemColors.WindowBrush);
        set("HomeTilePaint", target ? Glass("#D83C2E6E", "#D8282149", "#E0191635") : Derived(light ? .09 : .16, .03), SystemColors.ControlBrush);
        set("HomeWeatherPaint", target ? Glass("#B03F3070", "#B0241E48", "#C0382264") : Derived(light ? .14 : .26, .12), SystemColors.WindowBrush);
        set("HomeCardEdge", target ? new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#CFA6FF"), 0), new(C("#8F5CEB"), .28), new(C("#6D43C6"), .70), new(C("#B273FF"), 1)
        }, new Point(.5, 0), new Point(.5, 1)) : new SolidColorBrush(Blend(panel, accent, light ? .30 : .26)), SystemColors.WindowTextBrush);
        set("HomeBannerEdge", target ? new LinearGradientBrush(C("#9FA6FF"), C("#A862F5"), 90) : new SolidColorBrush(Blend(panel, accent, .3)), SystemColors.WindowTextBrush);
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
        foreach (var (id, top, foot) in new[] { ("Games", "#8A2FA8", "#45207C"), ("Work", "#2C5FC0", "#1D3680"), ("Stream", "#A9562A", "#57302E"), ("Night", "#4A50B0", "#272A66"), ("Music", "#1C7A60", "#154450") })
            set("ProfileTint" + id, tinted ? Glass(top, foot, "#1C1644") : new SolidColorBrush(panel), SystemColors.WindowBrush);
        set("WindowRimPaint", target ? new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#D9B4FF"), 0), new(C("#8F57EE"), .35), new(C("#9A55F2"), .75), new(C("#D07CFF"), 1)
        }, new Point(.3, 0), new Point(.7, 1)) : new SolidColorBrush(Blend(panel, accent, .34)), SystemColors.WindowTextBrush);
        set("HomeCloudPaint", new LinearGradientBrush(target ? C("#FFFFFF") : Blend(accent, Colors.White, .6), target ? C("#B49CFF") : accent, 90), SystemColors.WindowTextBrush);
        set("HomeGlyphInk", target ? new LinearGradientBrush(C("#E0B8FF"), C("#A468FF"), 90) : new SolidColorBrush(accent), SystemColors.WindowTextBrush);
        set("ShellNavGlyph", target ? new SolidColorBrush(C("#C6A2FF")) : ResourceBrush("Muted"), SystemColors.WindowTextBrush);
        // Light of the reference room: violet from the upper right, magenta along the foot. Two still gradients.
        Brush Room(string color, byte alpha, Point centre, double rx, double ry)
        {
            Color c = C(color);
            return new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(alpha, c.R, c.G, c.B), 0), new(Color.FromArgb((byte)(alpha * .4), c.R, c.G, c.B), .5),
                new(Color.FromArgb(0, c.R, c.G, c.B), 1)
            }) { Center = centre, GradientOrigin = centre, RadiusX = rx, RadiusY = ry };
        }
        set("PageGlowTop", target ? Room("#7A35F0", 58, new Point(.86, .02), .62, .7) : Brushes.Transparent, Brushes.Transparent);
        set("PageGlowFoot", target ? Room("#A02CE0", 52, new Point(.55, 1.06), .7, .46) : Brushes.Transparent, Brushes.Transparent);
        if (target)
        {
            // Shared roles of the same scene, so ordinary controls carry the reference violet too.
            set("Ground", new SolidColorBrush(C("#151130")), SystemColors.WindowBrush);
            set("Accent", new SolidColorBrush(C("#AE78FF")), SystemColors.HighlightBrush);
            set("Elevated", new SolidColorBrush(C("#2A2352")), SystemColors.ControlBrush);
            set("Divider", new SolidColorBrush(C("#403570")), SystemColors.WindowTextBrush);
            set("Muted", new SolidColorBrush(C("#B9AEE2")), SystemColors.WindowTextBrush);
            set("Positive", new SolidColorBrush(C("#4FE6A2")), SystemColors.WindowTextBrush);
        }
        set("HomeAvatar", target ? Diagonal("#9040E8", "#4A2A9A") : Derived(.45, .25), SystemColors.ControlBrush);
        set("HomeGaugeTrack", new SolidColorBrush(target ? C("#352A68") : Blend(panel, accent, .18)), SystemColors.GrayTextBrush);
        set("HomeGaugeFill", target ? new LinearGradientBrush(C("#8A5CFF"), C("#E77BFF"), 0) : new SolidColorBrush(accent),
            SystemColors.HighlightBrush);

        bool art = !hc;
        set("HomeBannerBase", target ? Diagonal("#251C48", "#15112C") : Derived(.18, .06), SystemColors.WindowBrush);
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
        Color shade = target ? C("#181232") : light ? Blend(panel, accent, .08) : Blend(panel, bg, .3);
        Color Veil(byte a) => Color.FromArgb(a, shade.R, shade.G, shade.B);
        set("HomeBannerVeil", art ? new LinearGradientBrush(new GradientStopCollection
        {
            new(Veil(0), target ? .46 : .40), new(Veil(target ? (byte)168 : (byte)214), target ? .70 : .60), new(Veil(target ? (byte)206 : (byte)244), .86), new(Veil(target ? (byte)214 : (byte)248), 1)
        }, new Point(0, .5), new Point(1, .5)) : Brushes.Transparent, Brushes.Transparent);
        set("HomeBannerInk", new SolidColorBrush(!light && !hc ? C("#D3CDE8") : ((SolidColorBrush)ResourceBrush("Muted")).Color), SystemColors.WindowTextBrush);

        Color glow = target ? C("#8A35F2") : accent;
        byte strength = light ? (byte)26 : oled ? (byte)40 : (byte)172;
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
