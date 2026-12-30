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
            StandbyManualButton.IsEnabled||StandbyArm.IsEnabled||StandbySave.IsEnabled||StandbyNotificationEnable.IsEnabled||
            standbyNotificationSession.Permitted||standbyWindows.Count!=0)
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
        // Pure owned surface, not a desktop window and not a real source.
        // Exercise the new live-count renderer without any OS access or content.
        var metadataSurface=new StandbySurface(synthetic,false,true);
        var liveGroups=new StandbyNotificationSnapshot(StandbyNotificationState.Ready,[new(0,3),new(1,1),new(2,2)]);
        string Label(int index)=>index==0?"Fixture Calendar":index==1?"Fixture Mail":"Fixture System";
        metadataSurface.SetLiveNotifications(liveGroups,Label);
        metadataSurface.Measure(new Size(1440,810));metadataSurface.Arrange(new Rect(0,0,1440,810));metadataSurface.UpdateLayout();
        string[] labels=metadataSurface.NotificationCardTextForQa();
        if(!labels.Contains("Fixture Calendar")||!labels.Contains("6")||labels.Contains("Fixture Mail")||labels.Contains("Fixture System"))
            throw new InvalidOperationException("StandBy synthetic collapsed total or alias is incorrect.");
        var front=metadataSurface.LiveNotificationCardForQa();
        metadataSurface.SetLiveNotifications(new StandbyNotificationSnapshot(StandbyNotificationState.Ready,[new(0,3),new(1,1),new(2,2)]),Label);
        if(front is null||!ReferenceEquals(front,metadataSurface.LiveNotificationCardForQa()))
            throw new InvalidOperationException("Stable StandBy counts recreated visual tree.");
        VerifyLiveNotificationBounds(metadataSurface,false,3);
        metadataSurface.SetLiveNotifications(new StandbyNotificationSnapshot(StandbyNotificationState.Ready,[new(0,3)]),Label);
        metadataSurface.Measure(new Size(1440,810));metadataSurface.Arrange(new Rect(0,0,1440,810));metadataSurface.UpdateLayout();
        VerifyLiveNotificationBounds(metadataSurface,false,1);
        metadataSurface.SetLiveNotifications(new StandbyNotificationSnapshot(StandbyNotificationState.Ready,[new(0,3),new(1,1)]),Label);
        metadataSurface.Measure(new Size(1440,810));metadataSurface.Arrange(new Rect(0,0,1440,810));metadataSurface.UpdateLayout();
        VerifyLiveNotificationBounds(metadataSurface,false,2);
        metadataSurface.SetLiveNotifications(liveGroups,Label,true);
        metadataSurface.Measure(new Size(1440,810));metadataSurface.Arrange(new Rect(0,0,1440,810));metadataSurface.UpdateLayout();
        labels=metadataSurface.NotificationCardTextForQa();
        if(!labels.Contains("Fixture Calendar")||!labels.Contains("Fixture Mail")||!labels.Contains("Fixture System")||
            !labels.Contains("3")||!labels.Contains("1")||!labels.Contains("2"))
            throw new InvalidOperationException("StandBy synthetic expanded counts not rendered.");
        VerifyLiveNotificationBounds(metadataSurface,true,3);
        metadataSurface.SetLiveNotifications(StandbyNotificationSnapshot.Empty(StandbyNotificationState.Waiting),_=>"");
        if(metadataSurface.NotificationCardTextForQa().Any(t=>t.Contains("Fixture",StringComparison.Ordinal)||t.Contains("Нет уведомлений",StringComparison.Ordinal)))
            throw new InvalidOperationException("StandBy pending source showed stale or falsely empty results.");
        metadataSurface.SetLiveNotifications(StandbyNotificationSnapshot.Empty(StandbyNotificationState.Ready),_=>"");
        if(!metadataSurface.NotificationCardTextForQa().Contains("Нет уведомлений выбранных приложений"))
            throw new InvalidOperationException("StandBy confirmed empty is indistinct from pending.");
        metadataSurface.SetLiveNotifications(new StandbyNotificationSnapshot(StandbyNotificationState.Ready,[new(0,1)]),_=>"");
        if(!metadataSurface.NotificationCardTextForQa().Contains("Уведомления · источник недоступен"))
            throw new InvalidOperationException("StandBy malformed nonempty result was falsely reported empty.");
        metadataSurface.SetLiveNotifications(liveGroups,Label);
        metadataSurface.SetLiveNotifications(StandbyNotificationSnapshot.Empty(StandbyNotificationState.Off),_=>"");
        if(metadataSurface.NotificationCardTextForQa().Any(t=>t.Contains("Fixture",StringComparison.Ordinal)))
            throw new InvalidOperationException("StandBy live count revoke did not clear.");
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
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"&&
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")=="Forz1k/NEXORA"&&
            Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/standby-notification-source-qa"&&
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")=="push")
        {
            string receipt=StandbyWindowsNotificationSource.VerifyUnpackagedFixture();
            using var file=new FileStream(Path.Combine(store.DirectoryPath,"standby-notification-no-package.txt"),FileMode.CreateNew);
            using var writer=new StreamWriter(file);
            writer.WriteLine(receipt);
        }
        if(File.Exists(Path.Combine(store.DirectoryPath,StandbyStore.FileName)))throw new InvalidOperationException("StandBy preview wrote settings.");
        SelectAppearancePane(AppearanceThemesTab,new RoutedEventArgs());
        if(StandbyPane.IsVisible||standbyPreviewTick.IsEnabled)throw new InvalidOperationException("StandBy preview did not retire.");
    }

    private static void VerifyLiveNotificationBounds(StandbySurface surface,bool expanded,int expected)
    {
        var boxes=surface.LiveNotificationBoundsForQa();
        if(boxes.Length!=expected||boxes.Any(b=>b.Width<=0||b.Height<=0||b.Left<-.01||b.Top<-.01||b.Right>456.01||b.Bottom>190.01))
            throw new InvalidOperationException("Live notification cards escape reserved area.");
        for(int i=1;i<boxes.Length;i++)
        {
            if(expanded)
            {
                if(boxes[i-1].Bottom>boxes[i].Top-2)throw new InvalidOperationException("Expanded live notification cards overlap.");
            }
            else if(!(boxes[i-1].Top>boxes[i].Top&&boxes[i-1].Bottom>boxes[i].Bottom&&boxes[i-1].Width<boxes[i].Width))
                throw new InvalidOperationException("Collapsed live cards do not descend/narrow behind front.");
        }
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
