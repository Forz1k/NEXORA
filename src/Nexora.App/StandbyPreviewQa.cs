using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Existing isolated --smoke-test startup only. No HWND overlay, native
    // notifications, user profile, or non-test inputs are read or written.
    private void VerifyStandbyPreviewSmoke()
    {
        if(!safeMode)throw new InvalidOperationException("StandBy smoke requires isolated safe mode.");
        StandbyTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
        if(!StandbyPane.IsVisible||StandbyPreviewBox.Child is not StandbySurface||
            StandbyManualButton.IsEnabled||StandbyArm.IsEnabled||StandbySave.IsEnabled||standbyWindows.Count!=0)
            throw new InvalidOperationException("StandBy safe preview gate failed.");
        // Render and interact with a synthetic editable surface in the actual
        // Studio preview host. No authority is added to the safe mode page.
        var synthetic=StandbyLayout.Default(@"\\.\DISPLAY1");
        var editable=new StandbySurface(synthetic,true,true,(basis,kind,x,y)=>{
            var next=StandbyLayout.Move(basis,kind,x,y);if(next is not null)synthetic=next;return next;
        });
        StandbyPreviewBox.Child=editable;UpdateLayout();
        var toggle=editable.PreviewNotificationsToggle??throw new InvalidOperationException("Preview notification button missing.");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!editable.PreviewNotificationsExpanded)throw new InvalidOperationException("Preview stack did not expand.");
        editable.PreviewNotificationsToggle!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(editable.PreviewNotificationsExpanded)throw new InvalidOperationException("Preview stack did not collapse.");
        var clock=editable.PreviewDragTarget("clock")??throw new InvalidOperationException("Preview clock missing.");
        var source=PresentationSource.FromVisual(clock)??throw new InvalidOperationException("Preview owner HWND missing.");
        int originalX=synthetic.Tiles.Single(t=>t.Kind=="clock").X;
        clock.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Left){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        if(synthetic.Tiles.Single(t=>t.Kind=="clock").X!=originalX-10)throw new InvalidOperationException("Preview keyboard move failed.");
        StandbyManualButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        StandbyArm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(standbyWindows.Count!=0||standbyArmed||standbyPendingManual)throw new InvalidOperationException("Safe preview allowed activation.");
        foreach(var preset in StandbyLayout.Presets)
        {
            var surface=new StandbySurface(StandbyLayout.Default(@"\\.\DISPLAY1",preset),true,true);
            surface.Measure(new Size(1440,810));surface.Arrange(new Rect(0,0,1440,810));surface.UpdateLayout();
            VerifyStackLayout(surface,false);
            var bitmap=new RenderTargetBitmap(1440,810,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string name="smoke-standby-"+preset.Replace(" ","-",StringComparison.Ordinal).ToLowerInvariant()+".png";
            using var png=new FileStream(Path.Combine(store.DirectoryPath,name),FileMode.Create,FileAccess.Write);
            encoder.Save(png);
            if(png.Length<1024)throw new InvalidOperationException("StandBy preview render empty.");
            surface.PreviewNotificationsToggle!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            surface.Measure(new Size(1440,810));surface.Arrange(new Rect(0,0,1440,810));
            surface.UpdateLayout();VerifyStackLayout(surface,true);
            var expandedBitmap=new RenderTargetBitmap(1440,810,96,96,PixelFormats.Pbgra32);expandedBitmap.Render(surface);
            var expandedEncoder=new PngBitmapEncoder();expandedEncoder.Frames.Add(BitmapFrame.Create(expandedBitmap));
            using var expandedPng=new FileStream(Path.Combine(store.DirectoryPath,name.Replace(".png","-expanded.png",StringComparison.Ordinal)),FileMode.Create,FileAccess.Write);
            expandedEncoder.Save(expandedPng);
            if(expandedPng.Length<1024)throw new InvalidOperationException("StandBy expanded preview render empty.");
            surface.PreviewNotificationsToggle!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            surface.Measure(new Size(1440,810));surface.Arrange(new Rect(0,0,1440,810));
            surface.UpdateLayout();VerifyStackLayout(surface,false);
        }
        if(File.Exists(Path.Combine(store.DirectoryPath,StandbyStore.FileName)))throw new InvalidOperationException("StandBy preview wrote settings.");
        SelectAppearancePane(AppearanceThemesTab,new RoutedEventArgs());
        if(StandbyPane.IsVisible||standbyPreviewTick.IsEnabled)throw new InvalidOperationException("StandBy preview did not retire.");
    }

    private static void VerifyStackLayout(StandbySurface surface,bool expanded)
    {
        if(surface.PreviewNotificationsExpanded!=expanded)throw new InvalidOperationException("StandBy expansion state mismatch.");
        var boxes=surface.PreviewNotificationBounds();
        if(boxes.Length!=4||boxes.Any(b=>b.Width<=0||b.Height<=0||b.Left<-.01||b.Top<-.01||b.Right>456.01||b.Bottom>190.01))
            throw new InvalidOperationException("StandBy notification stack exceeds reservation.");
        if(boxes[3].Height<43.9||boxes.Take(3).Any(b=>b.Bottom>boxes[3].Top-5))
            throw new InvalidOperationException("StandBy notification control overlaps cards.");
        if(expanded)
        {
            if(boxes[0].Bottom>boxes[1].Top-3||boxes[1].Bottom>boxes[2].Top-3)
                throw new InvalidOperationException("StandBy expanded cards overlap.");
        }
        else if(!(boxes[0].Top>boxes[1].Top&&boxes[1].Top>boxes[2].Top&&
            boxes[0].Bottom>boxes[1].Bottom&&boxes[1].Bottom>boxes[2].Bottom&&
            boxes[0].Width<boxes[1].Width&&boxes[1].Width<boxes[2].Width))
            throw new InvalidOperationException("StandBy rear cards must descend and narrow behind the front card.");
    }
}
