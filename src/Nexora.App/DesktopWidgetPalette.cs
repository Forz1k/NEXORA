using System.Windows;
using System.Windows.Media;

namespace Nexora.App;

// One immutable palette for every desktop card. No Studio resources, markup/style
// lookup, or independent gradients; high contrast uses the Windows system colors.
internal static class DesktopWidgetPalette
{
    private static readonly SolidColorBrush DefaultInk = Brush(243, 245, 255);
    private static readonly SolidColorBrush DefaultMuted = Brush(169, 178, 204);
    private static readonly SolidColorBrush DefaultAccent = Brush(176, 157, 255);
    private static readonly SolidColorBrush DefaultPanel = Brush(21, 26, 45);
    private static readonly SolidColorBrush DefaultDivider = Brush(48, 58, 88);
    internal static Brush Ink => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : DefaultInk;
    internal static Brush Muted => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : DefaultMuted;
    internal static Brush Accent => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : DefaultAccent;
    private static readonly SolidColorBrush Glass = Brush(13, 17, 33, 224);
    private static readonly SolidColorBrush Midnight = Brush(8, 11, 24);
    internal static Brush Panel(int style) => SystemParameters.HighContrast ? SystemColors.WindowBrush :
        style switch { 1 => Glass, 2 => Midnight, _ => DefaultPanel };
    internal static Brush Divider => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : DefaultDivider;

    private static SolidColorBrush Brush(byte r, byte g, byte b, byte alpha = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha,r,g,b)); brush.Freeze(); return brush;
    }
}
