using System.Windows;

namespace Nexora.App;

// A selected subpage can share its native WPF navigation owner. Keep its radio route selected
// for lifecycle and accessibility; suppress only the second decorative selection beacon.
public static class StudioNavSelection
{
    public static readonly DependencyProperty OwnsSubrouteProperty=DependencyProperty.RegisterAttached("OwnsSubroute",typeof(bool),typeof(StudioNavSelection),new PropertyMetadata(false));
    public static bool GetOwnsSubroute(DependencyObject target)=>(bool)target.GetValue(OwnsSubrouteProperty);
    public static void SetOwnsSubroute(DependencyObject target,bool value)=>target.SetValue(OwnsSubrouteProperty,value);
    // Rail metrics follow the reference at every rail width; templates read them from the item itself.
    public static readonly DependencyProperty GlyphSizeProperty=DependencyProperty.RegisterAttached("GlyphSize",typeof(double),typeof(StudioNavSelection),new PropertyMetadata(18d));
    public static double GetGlyphSize(DependencyObject target)=>(double)target.GetValue(GlyphSizeProperty);
    public static void SetGlyphSize(DependencyObject target,double value)=>target.SetValue(GlyphSizeProperty,value);
    public static readonly DependencyProperty GlyphGapProperty=DependencyProperty.RegisterAttached("GlyphGap",typeof(Thickness),typeof(StudioNavSelection),new PropertyMetadata(new Thickness(0,0,10,0)));
    public static Thickness GetGlyphGap(DependencyObject target)=>(Thickness)target.GetValue(GlyphGapProperty);
    public static void SetGlyphGap(DependencyObject target,Thickness value)=>target.SetValue(GlyphGapProperty,value);
    // Home is drawn solid while it is the open page, as in the reference.
    public static readonly DependencyProperty SolidGlyphProperty=DependencyProperty.RegisterAttached("SolidGlyph",typeof(bool),typeof(StudioNavSelection),new PropertyMetadata(false));
    public static bool GetSolidGlyph(DependencyObject target)=>(bool)target.GetValue(SolidGlyphProperty);
    public static void SetSolidGlyph(DependencyObject target,bool value)=>target.SetValue(SolidGlyphProperty,value);
    // Shortcut entries are plain buttons, so the page that owns them marks the open one.
    public static readonly DependencyProperty IsCurrentProperty=DependencyProperty.RegisterAttached("IsCurrent",typeof(bool),typeof(StudioNavSelection),new PropertyMetadata(false));
    public static bool GetIsCurrent(DependencyObject target)=>(bool)target.GetValue(IsCurrentProperty);
    public static void SetIsCurrent(DependencyObject target,bool value)=>target.SetValue(IsCurrentProperty,value);
    // A dynamic system resource drives template choice, including changes made while Studio is open.
    public static readonly DependencyProperty SystemContrastProperty=DependencyProperty.RegisterAttached("SystemContrast",typeof(bool),typeof(StudioNavSelection),new PropertyMetadata(false));
    public static bool GetSystemContrast(DependencyObject target)=>(bool)target.GetValue(SystemContrastProperty);
    public static void SetSystemContrast(DependencyObject target,bool value)=>target.SetValue(SystemContrastProperty,value);
}
