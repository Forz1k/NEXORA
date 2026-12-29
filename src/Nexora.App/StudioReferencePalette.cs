using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexora.App;

// Colours sampled on Reference 02. They apply to the Liquid Aurora dark scene with its own accent;
// other scenes derive the same roles from their palette, and High Contrast always uses system brushes.
public partial class MainWindow
{
    private static LinearGradientBrush Diagonal(string from, string to) => new(C(from), C(to), 52);

    private static void PaintReferenceShell(Action<string, Brush, Brush> set)
    {
        set("StudioBackdrop", new LinearGradientBrush(new GradientStopCollection
        {
            new(C("#171429"), 0), new(C("#1A162B"), .55), new(C("#201835"), 1)
        }, new Point(0, 0), new Point(1, 1)), SystemColors.WindowBrush);
        set("ShellSide", new LinearGradientBrush(C("#1B1930"), C("#121423"), 90), SystemColors.WindowBrush);
        set("ShellHeader", new SolidColorBrush(C("#131325")), SystemColors.WindowBrush);
        set("ShellNavSelected", new LinearGradientBrush(C("#533B82"), C("#4A3278"), 0), SystemColors.HighlightBrush);
        set("ShellSelectedEdge", new SolidColorBrush(C("#7D62B5")), SystemColors.HighlightBrush);
    }

    private void PaintReferenceHome(bool target, Color bg, Color panel, Color accent, bool light, bool oled, bool hc,
        Action<string, Brush, Brush> set)
    {
        static Color Blend(Color a, Color b, double n) => Color.FromRgb((byte)(a.R + (b.R - a.R) * n),
            (byte)(a.G + (b.G - a.G) * n), (byte)(a.B + (b.B - a.B) * n));
        Brush Derived(double from, double to) => new LinearGradientBrush(Blend(panel, accent, from), Blend(panel, accent, to), 52);

        set("HomeCardPaint", target ? Diagonal("#29243F", "#1F1D35") : Derived(light ? .05 : .10, .02), SystemColors.WindowBrush);
        set("HomeTilePaint", target ? Diagonal("#342E54", "#1F1D35") : Derived(light ? .09 : .16, .03), SystemColors.ControlBrush);
        set("HomeWeatherPaint", target ? Diagonal("#53426A", "#3D3060") : Derived(light ? .14 : .26, .12), SystemColors.WindowBrush);
        set("HomeCardEdge", new SolidColorBrush(target ? C("#4A4468") : Blend(panel, accent, light ? .30 : .26)), SystemColors.WindowTextBrush);
        set("HomeGlyphInk", new SolidColorBrush(target ? C("#C5B4FF") : accent), SystemColors.WindowTextBrush);
        set("HomeAvatar", target ? Diagonal("#6E50AE", "#3B2C66") : Derived(.45, .25), SystemColors.ControlBrush);
        set("HomeGaugeTrack", new SolidColorBrush(target ? C("#343253") : Blend(panel, accent, .18)), SystemColors.GrayTextBrush);
        set("HomeGaugeFill", target ? new LinearGradientBrush(C("#8B6CFF"), C("#C28BFF"), 0) : new SolidColorBrush(accent),
            SystemColors.HighlightBrush);

        bool art = !light && !hc;
        set("HomeBannerBase", target ? Diagonal("#2B2447", "#1F1B35") : Derived(.18, .06), SystemColors.WindowBrush);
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
        Color shade = target ? C("#1F1B35") : Blend(panel, bg, .3);
        Color Veil(byte a) => Color.FromArgb(a, shade.R, shade.G, shade.B);
        set("HomeBannerVeil", art ? new LinearGradientBrush(new GradientStopCollection
        {
            new(Veil(0), .38), new(Veil(200), .66), new(Veil(242), .82), new(Veil(248), 1)
        }, new Point(0, .5), new Point(1, .5)) : Brushes.Transparent, Brushes.Transparent);
        set("HomeBannerInk", new SolidColorBrush(art ? C("#C9C4DC") : ((SolidColorBrush)ResourceBrush("Muted")).Color), SystemColors.WindowTextBrush);

        Color glow = target ? C("#7A45D0") : accent;
        byte strength = light ? (byte)26 : oled ? (byte)40 : (byte)92;
        set("HomeGlowPaint", new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(strength, glow.R, glow.G, glow.B), 0),
            new(Color.FromArgb((byte)(strength * .42), glow.R, glow.G, glow.B), .5),
            new(Color.FromArgb(0, glow.R, glow.G, glow.B), 1)
        }) { Center = new Point(.62, .42), GradientOrigin = new Point(.62, .42), RadiusX = .55, RadiusY = .58 }, Brushes.Transparent);
        // The character reaches the top edge; keep the caption buttons legible above her hair.
        Color cap = target ? C("#131325") : Blend(bg, panel, .5);
        set("HomeHeader", new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(150, cap.R, cap.G, cap.B), 0), new(Color.FromArgb(60, cap.R, cap.G, cap.B), .7),
            new(Color.FromArgb(150, cap.R, cap.G, cap.B), 1)
        }, new Point(0, .5), new Point(1, .5)), SystemColors.WindowBrush);
    }
}
