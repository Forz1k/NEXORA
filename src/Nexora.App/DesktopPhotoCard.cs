using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

internal sealed class DesktopPhotoCard : Border
{
    internal Image Photo {get;}=new(){Stretch=Stretch.Uniform};
    internal TextBlock Status {get;}=new(){Text="Нет фото · Studio",HorizontalAlignment=HorizontalAlignment.Center,
        VerticalAlignment=VerticalAlignment.Center,Foreground=DesktopWidgetPalette.Muted};
    internal DesktopPhotoCard(DesktopWidgetPlacement placement)
    {
        CornerRadius=new CornerRadius(14);BorderThickness=new Thickness(1);Padding=new Thickness(10,8,10,8);
        Background=DesktopWidgetPalette.Panel(placement.Panel);BorderBrush=DesktopWidgetPalette.Divider;IsHitTestVisible=false;
        var panel=new DockPanel();
        var title=new TextBlock{Text="ФОТО",Foreground=DesktopWidgetPalette.Accent,
            FontSize=placement.Font switch{1=>10,2=>13,_=>11.5},Margin=new Thickness(0,0,0,5)};
        DockPanel.SetDock(title,Dock.Top);panel.Children.Add(title);
        var view=new Grid(){ClipToBounds=true};
        view.Children.Add(Photo);view.Children.Add(Status);panel.Children.Add(view);Child=panel;
    }
    internal void Show(BitmapSource? source)
    {
        Photo.Source=source;
        Status.Visibility=source is null?Visibility.Visible:Visibility.Collapsed;
    }
}

// One explicit load per attachment or reload. The only ongoing check is an
// already-loaded image's tiny authorization header, not its PNG or user source.
internal sealed class DesktopPhotoBinding(DesktopPhotoStore store,byte[] layout)
{
    internal DesktopPhoto? Load()=>store.Load(layout);
    internal bool IsCurrent(string stamp)=>store.IsCurrent(layout,stamp);
    internal static DesktopPhotoBinding? Create(string? profile,DesktopWidgetPlacement[] items)=>
        profile is not null&&items.Any(p=>p.Kind=="photo")?new(new DesktopPhotoStore(profile),DesktopTaskProgressStore.LayoutBytes(items)):null;
}
