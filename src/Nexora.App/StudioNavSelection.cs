using System.Windows;

namespace Nexora.App;

// A selected subpage can share its native WPF navigation owner. Keep its radio route selected
// for lifecycle and accessibility; suppress only the second decorative selection beacon.
public static class StudioNavSelection
{
    public static readonly DependencyProperty OwnsSubrouteProperty=DependencyProperty.RegisterAttached("OwnsSubroute",typeof(bool),typeof(StudioNavSelection),new PropertyMetadata(false));
    public static bool GetOwnsSubroute(DependencyObject target)=>(bool)target.GetValue(OwnsSubrouteProperty);
    public static void SetOwnsSubroute(DependencyObject target,bool value)=>target.SetValue(OwnsSubrouteProperty,value);
}
