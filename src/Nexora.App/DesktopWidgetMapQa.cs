using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Nexora.Core;
using Forms=System.Windows.Forms;
using Rectangle=System.Drawing.Rectangle;

namespace Nexora.App;

internal sealed partial class DesktopWidgetHost
{
    internal sealed record MapChildReceipt(string Kind,int Slot,int X,int Y,int Scale,int Left,int Top,int Width,int Height);
    internal MapChildReceipt[] VerifyOwnedMapCoordinates(Window surface,DesktopWidgetPlacement[] expected)
    {
        RequireOwnedMonthQa(surface); // Existing exact same-process, visible synthetic parent guard.
        if(!placements.SequenceEqual(expected)||VerifiedChildren()!=expected.Length||ReadStamp(parent) is not {} stamp)
            throw new InvalidOperationException("Owned map renderer generation/rows unavailable.");
        var hostRect=new Rectangle(stamp.X,stamp.Y,stamp.Width,stamp.Height);
        var origin=new Point32();
        if(!ClientToScreen(parent,ref origin))throw new InvalidOperationException("Owned parent origin unavailable.");
        return expected.Select((row,i)=>{
            var monitor=Forms.Screen.AllScreens.Single(s=>s.DeviceName==row.Display);
            var work=Rectangle.Intersect(monitor.WorkingArea,hostRect);
            var size=DesktopWidgetLayout.CardSize(row.Kind);
            int w=(int)Math.Ceiling(size.Width*stamp.Dpi*row.Scale/9600d),
                h=(int)Math.Ceiling(size.Height*stamp.Dpi*row.Scale/9600d);
            int x=work.Left-origin.X+(work.Width-w)*row.X/100,y=work.Top-origin.Y+(work.Height-h)*row.Y/100;
            var child=sources[i];var observed=new Point32();VerifyChild(child);
            (child.RootVisual as FrameworkElement)?.UpdateLayout();
            if(work.Width<w||work.Height<h||!IsWindowVisible(child.Handle)||
                !ClientToScreen(child.Handle,ref observed)||!GetClientRect(child.Handle,out var dimensions)||
                observed.X-origin.X!=x||observed.Y-origin.Y!=y||dimensions.Right!=w||dimensions.Bottom!=h||
                child.RootVisual is not FrameworkElement {ActualWidth:>0,ActualHeight:>0})
                throw new InvalidOperationException("Actual owned renderer bounds differ from edited coordinates or scale.");
            return new MapChildReceipt(row.Kind,row.Slot,row.X,row.Y,row.Scale,observed.X-origin.X,observed.Y-origin.Y,dimensions.Right,dimensions.Bottom);
        }).ToArray();
    }
}

public partial class MainWindow
{
    // This existing isolated hosted app window is the only parent and the
    // fixed test profile is the only layout touched. No actual mouse injection,
    // desktop placement, system display changes, personal files or IPC.
    internal void VerifyDesktopCanvasHosted(string fixtureRoot,Func<bool> guard)
    {
        void Require(bool ok,string detail){if(!ok||!guard())throw new InvalidOperationException("Desktop canvas hosted QA: "+detail);}
        Require(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"&&
            Environment.GetEnvironmentVariable("RUNNER_OS")=="Windows"&&!safeMode&&!readOnly&&!desktopWidgetsReady&&desktopWidgets is null&&
            !File.Exists(DesktopWidgetFile)&&desktopWidgetSnapshot is null&&
            string.Equals(Path.GetFullPath(fixtureRoot),store.DirectoryPath,StringComparison.OrdinalIgnoreCase),"exact owned profile");
        var priorPage=studioCommands.Single(c=>c.Route.IsChecked==true).Route;
        var priorTarget=WidgetMapTarget.SelectedItem;
        var priorExpanded=WidgetMapEditor.IsExpanded;var priorSnap=WidgetMapSnap.IsChecked;var priorHeight=WidgetMap.Height;
        var clock=mapRows.Single(r=>r.Key=="clock");var calendar=mapRows.Single(r=>r.Key=="calendar");
        var saved=new[]{clock,calendar}.Select(r=>(Row:r,X:r.X.Value,Y:r.Y.Value,Screen:r.Monitor.SelectedItem,Tag:r.Monitor.Tag,
            On:r.Enabled.IsChecked,Scale:WidgetScale(r.Key),Locked:IsWidgetPositionLocked(r.Key))).ToArray();
        byte[] settings=File.ReadAllBytes(store.FilePath);
        byte[]? ownedLayout=null;
        bool keyboardFocusObserved=false,logicalFocusObserved=false;
        try
        {
            WidgetsNav.IsChecked=true;SelectWidgetPane(EditorTab,new RoutedEventArgs());WidgetMapEditor.IsExpanded=true;WidgetMapEditor.BringIntoView();UpdateLayout();
            string display=Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).DeviceName;
            clock.Monitor.SelectedItem=calendar.Monitor.SelectedItem=display;
            clock.Enabled.IsChecked=calendar.Enabled.IsChecked=true;
            clock.X.Value=12;clock.Y.Value=23;calendar.X.Value=85;calendar.Y.Value=80;
            WidgetMapTarget.SelectedItem=clock;
            WidgetMapPositionLock.IsChecked=false;WidgetMapScale.SelectedIndex=1;WidgetMapSnap.IsChecked=true;
            RenderWidgetMap();UpdateLayout();
            var presentation=PresentationSource.FromVisual(this)??throw new InvalidOperationException("Owned window source missing.");
            Thumb Handle()=>WidgetMap.Children.OfType<Thumb>().Single();
            Border ActiveTile()=>WidgetMap.Children.OfType<Border>().Last();
            System.Windows.Shapes.Path Guides()=>WidgetMap.Children.OfType<System.Windows.Shapes.Path>().Single(x=>Equals(x.Tag,"widget-travel-guides"));
            bool OriginalSettings()=>settings.SequenceEqual(File.ReadAllBytes(store.FilePath));
            bool Inactive()=>!DesktopWidgetApply.IsEnabled&&desktopWidgets is null&&!File.Exists(DesktopWidgetFile)&&OriginalSettings();
            void Press(Key key,Thumb? target=null,bool handled=true)
            {
                var h=target??Handle();
                var args=new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,key){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                h.RaiseEvent(args);
                if(handled)Require(args.Handled,"keyboard command handled: "+key);
            }
            void Start(Thumb h)=>h.RaiseEvent(new DragStartedEventArgs(10,10){RoutedEvent=Thumb.DragStartedEvent});
            void Delta(Thumb h,int x,int y)
            {
                double dx=(WidgetMap.ActualWidth-h.Width)*(x-clock.X.Value)/100d,dy=(WidgetMap.ActualHeight-h.Height)*(y-clock.Y.Value)/100d;
                h.RaiseEvent(new DragDeltaEventArgs(dx,dy){RoutedEvent=Thumb.DragDeltaEvent});
            }
            void End(Thumb h,bool cancelled=false)=>h.RaiseEvent(new DragCompletedEventArgs(0,0,cancelled){RoutedEvent=Thumb.DragCompletedEvent});
            void Still(double x,double y,string detail)=>Require(clock.X.Value==x&&clock.Y.Value==y&&Inactive(),detail);
            Require(MapGesturesAvailable&&WidgetMap.ActualWidth>Handle().Width&&WidgetMap.ActualHeight>Handle().Height&&
                Handle().Focusable&&Handle().IsTabStop&&Handle().IsEnabled&&Inactive(),"actual accessible editor");
            var first=Handle();
            var peer=UIElementAutomationPeer.CreatePeerForElement(first);
            Require(peer is not null&&!string.IsNullOrWhiteSpace(peer.GetName())&&!string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(first)),"UI Automation name/help");
            // Direct app-controlled focus only. A non-activated hosted window
            // may decline global keyboard focus: record logical focus separately.
            first.Focus();
            keyboardFocusObserved=first.IsKeyboardFocused;
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(first),first);
            logicalFocusObserved=ReferenceEquals(FocusManager.GetFocusedElement(FocusManager.GetFocusScope(first)),first);
            Require(logicalFocusObserved||keyboardFocusObserved,"owned focus scope");
            first.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice,Environment.TickCount,null,first){RoutedEvent=Keyboard.GotKeyboardFocusEvent});
            Require(Guides().Visibility==Visibility.Visible&&!Guides().IsHitTestVisible&&Guides().Data is GeometryGroup {Children.Count:42}&&
                ActiveTile().BorderThickness.Left==2.5,"actual focus guide, exact selected-card travel lines");
            CaptureWindow(Path.Combine(fixtureRoot,"studio-widget-canvas-synthetic.png"));
            Press(Key.Right);Still(15,23,"grid step from off-grid x");
            Press(Key.Down);Still(15,25,"grid step from off-grid y");
            WidgetMapSnap.IsChecked=false;Press(Key.Left);Still(14,25,"fine step");
            Press(Key.PageUp);Press(Key.PageUp);Require(WidgetScale(clock.Key)==125&&WidgetMapScale.SelectedIndex==2,"largest preset clamp");
            Press(Key.PageDown);Press(Key.PageDown);Press(Key.PageDown);Require(WidgetScale(clock.Key)==80&&WidgetMapScale.SelectedIndex==0,"smallest preset clamp");
            Press(Key.Tab,handled:false);Still(14,25,"Tab never changes layout");
            // Visible sibling click selects only. No actual OS cursor movement.
            var sibling=WidgetMap.Children.OfType<Border>().First();
            sibling.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonDownEvent});
            Require(ReferenceEquals(WidgetMapTarget.SelectedItem,calendar)&&calendar.X.Value==85&&calendar.Y.Value==80&&
                DesktopWidgetDraft().Length==2&&Inactive(),"sibling pointer selection");
            WidgetMapTarget.SelectedItem=clock;WidgetMapSnap.IsChecked=true;UpdateLayout();
            var h=Handle();Start(h);Delta(h,55,65);
            Require(mapDrag is not null&&mapDrag.NextX==55&&mapDrag.NextY==65&&
                Math.Abs(Canvas.GetLeft(ActiveTile())-(WidgetMap.ActualWidth-h.Width)*.55)<.01&&
                Math.Abs(Canvas.GetTop(ActiveTile())-(WidgetMap.ActualHeight-h.Height)*.65)<.01&&
                clock.X.Value==14&&clock.Y.Value==25&&Inactive(),"pointer visual-only fixed-origin delta");
            End(h);Still(55,65,"committed bounded pointer placement");
            var stale=h;Press(Key.Left,stale,handled:false);Still(55,65,"detached old keyboard handle");
            h=Handle();Start(h);Delta(h,10,10);End(h,true);Still(55,65,"cancelled capture");
            h=Handle();Start(h);Delta(h,10,10);Press(Key.Escape,h);End(h);Still(55,65,"Escape cancels without stale release");
            h=Handle();Start(h);Delta(h,10,10);WidgetMapPositionLock.IsChecked=true;End(h);
            Still(55,65,"lock during capture");Require(!WidgetMap.Children.OfType<Thumb>().Any()&&!WidgetMapScale.IsEnabled,"locked editor");
            WidgetMapPositionLock.IsChecked=false;
            h=Handle();Start(h);Delta(h,10,10);WidgetMapTarget.SelectedItem=calendar;End(h);Still(55,65,"selection during capture");
            WidgetMapTarget.SelectedItem=clock;
            h=Handle();Start(h);Delta(h,10,10);clock.Monitor.SelectedItem=null;End(h);Still(55,65,"monitor during capture");
            clock.Monitor.SelectedItem=display;UpdateLayout();
            h=Handle();Start(h);Delta(h,10,10);WidgetMap.Height=priorHeight+18;UpdateLayout();End(h);Still(55,65,"extent during capture");
            WidgetMap.Height=priorHeight;UpdateLayout();
            h=Handle();Start(h);Delta(h,10,10);
            SetWallpaperSessionLocked(true);Press(Key.Left,h,handled:false);SetWallpaperSessionLocked(false);End(h);
            Still(55,65,"session hold during capture; stale handle cannot commit");
            h=Handle();Start(h);Delta(h,10,10);
            ownedLayout=JsonSerializer.SerializeToUtf8Bytes(DesktopWidgetDraft(),DesktopWidgetLayout.Json);
            using(var output=new FileStream(DesktopWidgetFile,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(ownedLayout);output.Flush(true);}
            End(h);
            Require(clock.X.Value==55&&clock.Y.Value==65&&File.ReadAllBytes(DesktopWidgetFile).SequenceEqual(ownedLayout)&&
                OriginalSettings()&&desktopWidgets is null,"external fixed profile bytes unchanged; stale capture blocked");
            File.Delete(DesktopWidgetFile);ownedLayout=null;
            // Keep the exact edited coordinates, obtain 125% via the real
            // keyboard command, then exercise the existing explicit save/load.
            Press(Key.PageUp);Press(Key.PageUp);Require(WidgetScale(clock.Key)==125,"final keyboard scale");
            var draft=DesktopWidgetDraft();
            Require(draft.Length==2&&draft.Any(p=>p is {Kind:"clock",X:55,Y:65,Scale:125})&&
                draft.Any(p=>p is {Kind:"calendar",X:85,Y:80})&&DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(draft)).SequenceEqual(draft)&&Inactive(),
                "layout schema/export and untouched sibling");
            SaveDesktopWidgetLayout(draft);ownedLayout=File.ReadAllBytes(DesktopWidgetFile);
            var persisted=LoadDesktopWidgetLayout();
            Require(persisted.SequenceEqual(draft)&&desktopWidgets is null&&OriginalSettings(),"actual guarded save/load without desktop apply");
            DesktopWidgetHost.MapChildReceipt[] rectangles;
            IntPtr[] children;int retired=0;
            using(var host=DesktopWidgetHost.CreateOwnedQaHost(this,persisted,()=>retired++))
            {
                children=host.ReadOwnedMonthHandles(this);
                rectangles=host.VerifyOwnedMapCoordinates(this,persisted);
                Require(rectangles.Length==2&&children.Length==2&&children.Distinct().Count()==2,"real owned visible children");
            }
            Require(DesktopWidgetHost.OwnedMonthHandlesGone(children)&&retired==0&&desktopWidgets is null&&
                File.ReadAllBytes(DesktopWidgetFile).SequenceEqual(ownedLayout)&&OriginalSettings(),"owned children retired; settings untouched");
            using var report=new FileStream(Path.Combine(fixtureRoot,"widget-canvas-result.json"),FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(report,new{physical=false,buildCommit=Environment.GetEnvironmentVariable("GITHUB_SHA"),actualChildren=rectangles.Length,
                logicalFocusObserved,keyboardFocusObserved,keyboardRoutedEvents=true,pointerRoutedEvents=true,syntheticFocusGuide=true,
                clickSelection=true,gridFineAndPresets=true,cancelAndStaleCapture=true,profileConflict=true,layoutRoundtrip=true,
                disposed=true,desktopApplied=false,settingsUnchanged=true,rectangles});
        }
        finally
        {
            InvalidateMapDrag();
            if(ownedLayout is not null&&File.Exists(DesktopWidgetFile)&&File.ReadAllBytes(DesktopWidgetFile).SequenceEqual(ownedLayout))
                File.Delete(DesktopWidgetFile);
            LoadDesktopWidgetLayout();
            mapSync=true;
            try
            {
                foreach(var old in saved)
                {
                    old.Row.Enabled.IsChecked=old.On;old.Row.Monitor.SelectedItem=old.Screen;old.Row.Monitor.Tag=old.Tag;
                    old.Row.X.Value=old.X;old.Row.Y.Value=old.Y;widgetScales[old.Row.Key]=old.Scale;
                    if(old.Locked)lockedWidgets.Add(old.Row.Key);else lockedWidgets.Remove(old.Row.Key);
                }
                WidgetMapTarget.SelectedItem=priorTarget;WidgetMapSnap.IsChecked=priorSnap;WidgetMap.Height=priorHeight;
                WidgetMapEditor.IsExpanded=priorExpanded;
            }
            finally{mapSync=false;}
            priorPage.IsChecked=true;RenderWidgetMap();
        }
        Require(!File.Exists(DesktopWidgetFile)&&desktopWidgetSnapshot is null&&desktopWidgets is null&&
            File.ReadAllBytes(store.FilePath).SequenceEqual(settings),"fixture profile restored");
    }
}
