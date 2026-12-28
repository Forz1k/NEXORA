using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Nexora.Core;
using Forms=System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private Thumb? mapActiveThumb;
    private MapRow? mapFocusRequested;
    private MapDrag? mapDrag;
    private bool? mapLastAvailable;
    private bool mapClosed;
    private sealed class MapDrag(MapRow row,Thumb handle,string display,int x,int y,int scale,
        bool snap,double width,double height,double w,double h,byte[]? snapshot)
    {
        internal readonly MapRow Row=row;
        internal readonly Thumb Handle=handle;
        internal readonly string Display=display;
        internal readonly int X=x,Y=y,Scale=scale;
        internal readonly bool Snap=snap;
        internal readonly double Width=width,Height=height,W=w,H=h;
        internal readonly byte[]? Snapshot=snapshot;
        internal int NextX=x,NextY=y;
    }
    private bool MapGesturesAvailable=>!mapClosed&&ready&&!safeMode&&!readOnly&&!gaming&&desktopNotificationsActive&&
        !desktopSessionLocked&&IsVisible&&WindowState!=WindowState.Minimized&&WidgetsPage.IsVisible&&
        WidgetMapEditor.IsExpanded&&WidgetMap.IsVisible&&DesktopWidgetControls.IsEnabled;

    private void InitializeMapGestures()
    {
        WidgetMapSnap.Checked+=WidgetMapChanged;WidgetMapSnap.Unchecked+=WidgetMapChanged;
        WidgetsPage.IsVisibleChanged+=(_,_)=>RefreshMapGestureAvailability();
        WidgetMapEditor.Expanded+=(_,_)=>RefreshMapGestureAvailability();
        WidgetMapEditor.Collapsed+=(_,_)=>RefreshMapGestureAvailability();
        WidgetMap.IsVisibleChanged+=(_,_)=>RefreshMapGestureAvailability();
        DesktopWidgetControls.IsEnabledChanged+=(_,_)=>RefreshMapGestureAvailability();
        IsVisibleChanged+=(_,_)=>RefreshMapGestureAvailability();
        StateChanged+=(_,_)=>RefreshMapGestureAvailability();
        Deactivated+=(_,_)=>{
            // Losing the window while dragging is not a successful release.
            if(mapDrag is not null){InvalidateMapDrag();RenderWidgetMap();}
        };
        Closed+=(_,_)=>{mapClosed=true;InvalidateMapDrag();};
    }

    private void RefreshMapGestureAvailability()
    {
        RefreshWidgetCreatorProtection();
        RefreshDesktopPositionStudio();
        if(mapRows.Length==0||mapClosed)return;
        bool available=MapGesturesAvailable;
        if(mapLastAvailable==available)return;
        mapLastAvailable=available;
        InvalidateMapDrag();
        RenderWidgetMap();
    }

    private bool AttachedMapHandle(MapRow row,Thumb handle,string display)=>
        MapGesturesAvailable&&ReferenceEquals(WidgetMapTarget.SelectedItem,row)&&mapRows.Contains(row)&&
        !IsWidgetPositionLocked(row.Key)&&Equals(row.Monitor.SelectedItem,display)&&ReferenceEquals(mapActiveThumb,handle)&&
        WidgetMap.Children.Contains(handle);

    private bool CurrentMapProfile()
    {
        // This is a bounded read of the existing fixed local layout only, at
        // gesture boundaries, not a watcher or repeated drag-delta disk IO.
        try
        {
            WallpaperLibrary.RequireLocal(DesktopWidgetFile,requireLeaf:false);
            var current=ReadDesktopWidgetFile();
            WallpaperLibrary.RequireLocal(DesktopWidgetFile,requireLeaf:false);
            bool original=current is null?desktopWidgetSnapshot is null:
                desktopWidgetSnapshot is not null&&current.SequenceEqual(desktopWidgetSnapshot);
            return original&&CurrentDesktopPositionDraft();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or
            NotSupportedException or System.Security.SecurityException){return false;}
    }

    private static bool CurrentMapDisplay(string display)
    {
        try{return Forms.Screen.AllScreens.Any(s=>s.DeviceName==display);}
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or
            System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {return false;}
    }

    private void RejectMapChanged()
    {
        DesktopWidgetStatus.Text=TranslateStudio("Раскладка или монитор изменились. Проверь черновик и открой редактор заново.");
    }

    private void SelectMapCard(MapRow row,Border tile,string display,MouseButtonEventArgs e)
    {
        if(!MapGesturesAvailable||mapDrag is not null||!WidgetMap.Children.Contains(tile)||
            !mapRows.Contains(row)||row.Enabled.IsChecked!=true||!Equals(row.Monitor.SelectedItem,display)||
            !CurrentMapDisplay(display))return;
        e.Handled=true;
        mapFocusRequested=row;
        WidgetMapTarget.SelectedItem=row;
        if(IsWidgetPositionLocked(row.Key))WidgetMapTarget.Focus();
    }

    private void InvalidateMapDrag()
    {
        var before=mapDrag;mapDrag=null;
        // Only our current transparent Thumb can own a capture. CancelDrag
        // raises a cancelled completion; stale handlers reject it by identity.
        if(before?.Handle.IsDragging==true)before.Handle.CancelDrag();
    }

    private System.Windows.Shapes.Path MapGuides(double w,double h)
    {
        double width=WidgetMap.ActualWidth,height=WidgetMap.ActualHeight;
        var lines=new GeometryGroup();
        if(WidgetMapGeometry.ValidAxis(width,w)&&width>w)
            for(int i=0;i<=100;i+=5)
            {double x=(width-w)*i/100d;lines.Children.Add(new LineGeometry(new(x,0),new(x,height)));}
        if(WidgetMapGeometry.ValidAxis(height,h)&&height>h)
            for(int i=0;i<=100;i+=5)
            {double y=(height-h)*i/100d;lines.Children.Add(new LineGeometry(new(0,y),new(width,y)));}
        lines.Freeze();
        var guides=new System.Windows.Shapes.Path{Data=lines,StrokeThickness=1,Opacity=.20,IsHitTestVisible=false,
            Stretch=Stretch.None,Visibility=Visibility.Collapsed,Tag="widget-travel-guides"};
        guides.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Accent");
        // Not a pixel-exact physical monitor grid. These are possible top/left
        // origins for the selected preview card's own available travel.
        WidgetMap.Children.Insert(0,guides);return guides;
    }

    private Thumb AddMapGesture(MapRow row,Border tile,string display,double w,double h,double x,double y,string fullName)
    {
        var guide=MapGuides(w,h);
        string hint=TranslateStudio("Перетащи карточку. Стрелки: шаг по сетке, Shift + стрелки: 1 %, Page Up / Page Down: размер, Esc: отмена перетаскивания.");
        var handle=new Thumb{Width=w,Height=h,Opacity=0,Cursor=Cursors.SizeAll,
            Focusable=true,IsTabStop=true,IsEnabled=MapGesturesAvailable,Tag=row,ToolTip=fullName+"\n"+hint};
        AutomationProperties.SetName(handle,fullName+" · "+TranslateStudio("Редактирование позиции и размера")+
            $" · X {row.X.Value:0} %, Y {row.Y.Value:0} %, {WidgetScale(row.Key)} %");
        AutomationProperties.SetHelpText(handle,hint);
        WidgetMap.Children.Add(handle);Canvas.SetLeft(handle,x);Canvas.SetTop(handle,y);
        void FocusAppearance(bool focused)
        {
            bool editing=focused||ReferenceEquals(mapDrag?.Handle,handle);
            tile.BorderThickness=new Thickness(editing?2.5:1.5);
            guide.Visibility=editing&&WidgetMapSnap.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        }
        handle.GotKeyboardFocus+=(_,_)=>FocusAppearance(true);
        handle.LostKeyboardFocus+=(_,_)=>FocusAppearance(false);
        handle.PreviewKeyDown+=(_,e)=>MapGestureKey(row,handle,display,w,h,e);
        handle.DragStarted+=(_,_)=>{
            if(!AttachedMapHandle(row,handle,display)||!CurrentMapDisplay(display)||!CurrentMapProfile()||
                !WidgetMapGeometry.ValidAxis(WidgetMap.ActualWidth,w)||!WidgetMapGeometry.ValidAxis(WidgetMap.ActualHeight,h))
            {
                if(handle.IsDragging)handle.CancelDrag();
                RejectMapChanged();return;
            }
            mapDrag=new(row,handle,display,(int)row.X.Value,(int)row.Y.Value,WidgetScale(row.Key),
                WidgetMapSnap.IsChecked==true,WidgetMap.ActualWidth,WidgetMap.ActualHeight,w,h,desktopWidgetSnapshot);
            FocusAppearance(true);
        };
        handle.DragDelta+=(_,e)=>{
            if(mapDrag is not {} drag||!ReferenceEquals(drag.Handle,handle))return;
            if(!MapDragCurrent(drag))
            {InvalidateMapDrag();RenderWidgetMap();return;}
            // Thumb remains at its original origin and retains WPF mouse
            // capture. DragDelta is relative to that fixed thumb; move only
            // the visible preview tile, never the committed slider values.
            if(WidgetMapGeometry.Drag(drag.X,e.HorizontalChange,drag.Width,drag.W,drag.Snap) is not int px||
                WidgetMapGeometry.Drag(drag.Y,e.VerticalChange,drag.Height,drag.H,drag.Snap) is not int py)
            {InvalidateMapDrag();RenderWidgetMap();return;}
            drag.NextX=px;drag.NextY=py;
            Canvas.SetLeft(tile,(drag.Width-drag.W)*px/100d);Canvas.SetTop(tile,(drag.Height-drag.H)*py/100d);
        };
        handle.DragCompleted+=(_,e)=>{
            if(mapDrag is not {} drag||!ReferenceEquals(drag.Handle,handle))return;
            mapDrag=null;
            bool valid=!e.Canceled&&MapDragCurrent(drag)&&CurrentMapDisplay(display)&&CurrentMapProfile();
            if(valid)CommitMapGeometry(row,drag.NextX,drag.NextY,drag.Scale);
            else {if(!e.Canceled)RejectMapChanged();RenderWidgetMap();}
        };
        // Thumb's built-in capture-loss logic raises a cancelled completion;
        // this extra fence also covers a stale detached handle.
        handle.Unloaded+=(_,_)=>{if(ReferenceEquals(mapDrag?.Handle,handle))InvalidateMapDrag();};
        return handle;
    }

    private bool MapDragCurrent(MapDrag drag)=>
        AttachedMapHandle(drag.Row,drag.Handle,drag.Display)&&
        WidgetMap.ActualWidth==drag.Width&&WidgetMap.ActualHeight==drag.Height&&WidgetMapSnap.IsChecked==drag.Snap&&
        drag.Row.X.Value==drag.X&&drag.Row.Y.Value==drag.Y&&WidgetScale(drag.Row.Key)==drag.Scale&&
        ReferenceEquals(desktopWidgetSnapshot,drag.Snapshot);

    private void MapGestureKey(MapRow row,Thumb handle,string display,double w,double h,KeyEventArgs e)
    {
        if(e.Key==Key.Escape&&ReferenceEquals(mapDrag?.Handle,handle))
        {e.Handled=true;InvalidateMapDrag();RenderWidgetMap();return;}
        if(e.Key is not(Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown))return;
        if((Keyboard.Modifiers&(ModifierKeys.Control|ModifierKeys.Alt|ModifierKeys.Windows))!=0)return;
        if(!AttachedMapHandle(row,handle,display)||mapDrag is not null)return;
        e.Handled=true;
        if(!CurrentMapDisplay(display)||!CurrentMapProfile()){RejectMapChanged();return;}
        bool snap=WidgetMapSnap.IsChecked==true&&(Keyboard.Modifiers&ModifierKeys.Shift)==0;
        var dx=e.Key==Key.Left?-1:e.Key==Key.Right?1:0;
        var dy=e.Key==Key.Up?-1:e.Key==Key.Down?1:0;
        var ds=e.Key==Key.PageUp?1:e.Key==Key.PageDown?-1:0;
        if(WidgetMapGeometry.Move((int)row.X.Value,dx,snap,WidgetMap.ActualWidth,w) is int x&&
            WidgetMapGeometry.Move((int)row.Y.Value,dy,snap,WidgetMap.ActualHeight,h) is int y&&
            WidgetMapGeometry.Scale(WidgetScale(row.Key),ds) is int scale)
            {if(row.X.Value!=x||row.Y.Value!=y||WidgetScale(row.Key)!=scale)CommitMapGeometry(row,x,y,scale);}
    }

    private void CommitMapGeometry(MapRow row,int x,int y,int scale)
    {
        // One explicit draft mutation only; do not touch the live layout,
        // independent worker, task/photo payload, enable state or monitor.
        bool unchanged=row.X.Value==x&&row.Y.Value==y&&WidgetScale(row.Key)==scale;
        if(!unchanged)
        {
            mapSync=true;
            try{row.X.Value=x;row.Y.Value=y;widgetScales[row.Key]=scale;}
            finally{mapSync=false;}
            DesktopWidgetStatus.Text=TranslateStudio("Положение и размер черновика изменены. Рабочий стол не изменён.");
        }
        RenderWidgetMap();
    }
}
