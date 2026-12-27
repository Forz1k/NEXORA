using System.Windows;

namespace Nexora.App;

// A selected subpage can share its native WPF navigation owner. Keep its radio route selected
// for lifecycle and accessibility; suppress only the second decorative selection beacon.
public static class StudioNavSelection
{
    public static readonly DependencyProperty OwnsSubrouteProperty=DependencyProperty.RegisterAttached("OwnsSubroute",typeof(bool),typeof(StudioNavSelection),new PropertyMetadata(false));
    public static bool GetOwnsSubroute(DependencyObject target)=>(bool)target.GetValue(OwnsSubrouteProperty);
    public static void SetOwnsSubroute(DependencyObject target,bool value)=>target.SetValue(OwnsSubrouteProperty,value);
    // A dynamic system resource drives template choice, including changes made while Studio is open.
    public static readonly DependencyProperty SystemContrastProperty=DependencyProperty.RegisterAttached("SystemContrast",typeof(bool),typeof(StudioNavSelection),new PropertyMetadata(false));
    public static bool GetSystemContrast(DependencyObject target)=>(bool)target.GetValue(SystemContrastProperty);
    public static void SetSystemContrast(DependencyObject target,bool value)=>target.SetValue(SystemContrastProperty,value);
}
