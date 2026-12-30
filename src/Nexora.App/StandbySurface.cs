using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Nexora.Core;

namespace Nexora.App;

// One actual WPF composition for both the editable preview and live window.
// Logical 16:9 canvas preserves typography at differing DPI and pixel sizes.
internal sealed class StandbySurface : Grid
{
    private const double W=1440,H=810;
    private readonly Canvas scene=new(){Width=W,Height=H,ClipToBounds=true};
    private readonly bool preview;
    private readonly bool reducedMotion;
    private readonly Func<StandbyScreen,string,int,int,StandbyScreen?>? move;
    private StandbyScreen model;
    private readonly Dictionary<string,(TextBlock Value,TextBlock Detail)> data=new();
    private readonly TextBlock time=new(),date=new();
    private readonly RadialGradientBrush drift=new();
    private readonly Grid stack=new();
    private readonly WidgetCpuObservation cpu=new();
    private double phase;
    private bool expanded;

    internal StandbySurface(StandbyScreen model,bool preview,bool reducedMotion,
        Func<StandbyScreen,string,int,int,StandbyScreen?>? move=null)
    {
        this.model=model;this.preview=preview;this.reducedMotion=reducedMotion;this.move=move;
        ClipToBounds=true;
        var colors=model.Preset switch {
            "OLED Night"=>("#030408","#080B1B","#11132C","#303875"),
            "Minimal"=>("#EDF5F3","#B8D1DE","#B9C9E0","#FFFFFF"),
            "Sakura"=>("#722652","#AA5085","#392557","#F4A8CE"),
            _=>("#24E8B4","#168DDC","#242099","#72FFDC")};
        var bg=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,.78)};
        bg.GradientStops.Add(new(ColorOf(colors.Item1),0));
        bg.GradientStops.Add(new(ColorOf(colors.Item2),.49));
        bg.GradientStops.Add(new(ColorOf(colors.Item3),1));
        Background=bg;
        var glow=ColorOf(colors.Item4);
        drift.Center=new(.56,.57);drift.GradientOrigin=drift.Center;drift.RadiusX=.36;drift.RadiusY=.60;
        drift.GradientStops.Add(new(Color.FromArgb(190,glow.R,glow.G,glow.B),0));
        drift.GradientStops.Add(new(Color.FromArgb(68,glow.R,glow.G,glow.B),.5));
        drift.GradientStops.Add(new(Color.FromArgb(0,glow.R,glow.G,glow.B),1));
        Children.Add(new Border{Background=drift,IsHitTestVisible=false});
        if(model.Preset=="Liquid Aurora")
            Children.Add(new Border{Background=Glow("#A05AEE",new(.94,.91),.55,.65,160),IsHitTestVisible=false});
        Children.Add(new Viewbox{Stretch=Stretch.Uniform,Child=scene});
        var badge=Text(preview?"STANDBY  /  ПРЕДПРОСМОТР":"NEXORA  /  РЕЖИМ ОЖИДАНИЯ",11,true);
        badge.Foreground=Brush("#F1F4FF");
        var chip=Glass(new Thickness(15,9,15,9),16);chip.Child=badge;
        chip.Width=245;Canvas.SetLeft(chip,(W-chip.Width)/2);Canvas.SetTop(chip,19);scene.Children.Add(chip);
        foreach(var tile in model.Tiles.Where(t=>t.Visible))
        {
            FrameworkElement el=tile.Kind=="clock"?MakeClock():MakeCard(tile.Kind);
            el.Width=tile.Width*W/1000;el.Height=tile.Height*H/1000;
            Place(el,tile.X,tile.Y);
            if(preview&&move is not null)AttachDrag(el,tile);
            scene.Children.Add(el);
        }
        if(model.Notifications)
        {
            stack.Width=456;stack.Height=190;Canvas.SetLeft(stack,(W-stack.Width)/2);Canvas.SetTop(stack,H-209);
            scene.Children.Add(stack);BuildNotifications();
        }
        Update(DateTime.Now,null);
    }

    private static void Place(FrameworkElement el,int x,int y){Canvas.SetLeft(el,x*W/1000);Canvas.SetTop(el,y*H/1000);}
    private static Color ColorOf(string hex)=>(Color)ColorConverter.ConvertFromString(hex);
    private static SolidColorBrush Brush(string hex)=>new(ColorOf(hex));
    private static TextBlock Text(string value,double size,bool strong=false)=>new(){Text=value,FontSize=size,
        FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,Foreground=Brush("#F4F6FF"),
        TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap};
    private static RadialGradientBrush Glow(string hex,Point center,double rx,double ry,byte alpha)
    {
        var color=ColorOf(hex);
        var brush=new RadialGradientBrush{Center=center,GradientOrigin=center,RadiusX=rx,RadiusY=ry};
        brush.GradientStops.Add(new(Color.FromArgb(alpha,color.R,color.G,color.B),0));
        brush.GradientStops.Add(new(Color.FromArgb(0,color.R,color.G,color.B),1));
        return brush;
    }
    private Border Glass(Thickness padding,double radius=22,bool rear=false)
    {
        var palette=model.Preset switch {
            "OLED Night"=>("#E829304C","#F111172D","#8D9DB8E4"),
            "Minimal"=>("#E2365469","#F020384F","#B8E8F6FF"),
            "Sakura"=>("#E35C365E","#EE301F48","#B8F3C2E8"),
            _=>("#D822586D","#F019275E","#BDCBF8FF")};
        var fill=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,1)};
        fill.GradientStops.Add(new(ColorOf(palette.Item1),0));
        fill.GradientStops.Add(new(ColorOf(palette.Item2),1));
        var edge=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,1)};
        edge.GradientStops.Add(new(ColorOf(palette.Item3),0));
        edge.GradientStops.Add(new(ColorOf("#40E1E5FF"),.65));
        edge.GradientStops.Add(new(ColorOf("#88909CE0"),1));
        // Back layers do not cast shadows above the face. The front shadow
        // is soft and downward, and no desktop backdrop is sampled.
        return new(){Background=fill,CornerRadius=new(radius),BorderBrush=edge,BorderThickness=new(1.2),Padding=padding,
            Effect=rear?null:new DropShadowEffect{Color=ColorOf("#10152C"),Opacity=.24,BlurRadius=14,ShadowDepth=3,Direction=270}};
    }
    private FrameworkElement LineIcon(string kind,double size=24,string color="#D8F3FF")
    {
        var geometry=kind switch {
            "weather"=>"M 11,7 A 5,5 0 1 1 16,12 M 11,1 L 11,3 M 3,7 L 5,7 M 17,3 L 19,1 M 18,7 L 21,7 M 6,3 L 4,1 M 6,20 C 1,20 1,13 6,13 C 7,7 15,8 16,13 C 22,12 24,20 18,20 Z",
            "calendar"=>"M 5,5 L 19,5 Q 21,5 21,7 L 21,20 Q 21,22 19,22 L 5,22 Q 3,22 3,20 L 3,7 Q 3,5 5,5 Z M 7,2 L 7,8 M 17,2 L 17,8 M 3,10 L 21,10 M 7,14 L 9,14 M 15,14 L 17,14 M 7,18 L 9,18 M 15,18 L 17,18",
            "memory"=>"M 2,7 L 22,7 L 22,17 L 2,17 Z M 6,10 L 10,10 L 10,14 L 6,14 Z M 14,10 L 18,10 L 18,14 L 14,14 Z M 5,17 L 5,20 M 9,17 L 9,20 M 15,17 L 15,20 M 19,17 L 19,20",
            "cpu"=>"M 6,6 L 18,6 L 18,18 L 6,18 Z M 9,9 L 15,9 L 15,15 L 9,15 Z M 9,2 L 9,6 M 15,2 L 15,6 M 9,18 L 9,22 M 15,18 L 15,22 M 2,9 L 6,9 M 2,15 L 6,15 M 18,9 L 22,9 M 18,15 L 22,15",
            "music"=>"M 8,18 L 8,5 L 20,2 L 20,15 M 8,18 C 8,22 2,23 2,19 C 2,16 8,15 8,18 M 20,15 C 20,19 14,20 14,16 C 14,13 20,12 20,15 M 8,9 L 20,6",
            _=>"M 3,10 L 12,3 L 21,10 M 6,8 L 6,20 L 18,20 L 18,8 M 10,20 L 10,14 L 14,14 L 14,20"};
        return new Path{Width=size,Height=size,Data=Geometry.Parse(geometry),Stroke=Brush(color),
            Stretch=Stretch.Uniform,StrokeThickness=1.65,StrokeStartLineCap=PenLineCap.Round,
            StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    }
    private FrameworkElement MakeClock()
    {
        time.FontFamily=new(model.ClockFont);time.FontSize=model.ClockSize;time.FontWeight=FontWeights.Medium;
        time.Foreground=Brush(model.ClockColor);time.TextWrapping=TextWrapping.NoWrap;
        Typography.SetNumeralAlignment(time,FontNumeralAlignment.Tabular);
        date.FontSize=26;date.FontWeight=FontWeights.Normal;date.Foreground=time.Foreground;date.Opacity=.92;
        var panel=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        panel.Children.Add(time);panel.Children.Add(date);
        // Keep the entire clock and date in the user's assigned rectangle.
        return new Border{Background=Brush("#00111111"),Child=new Viewbox{StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=HorizontalAlignment.Left,Child=panel}};
    }
    private FrameworkElement MakeCard(string kind)
    {
        var label=kind switch {
            "weather"=>"Погода","memory"=>"Память","cpu"=>"CPU",
            "calendar"=>"Календарь",_=>"Музыка"};
        var accent=kind switch {"weather"=>"#FFE3A0","calendar"=>"#E7C8FF","memory"=>"#ACF6ED",_=>"#D6E8FF"};
        var icon=new Border{Width=44,Height=44,CornerRadius=new(14),Background=Brush("#442D385F"),
            BorderBrush=Brush("#40D7EEFF"),BorderThickness=new(1),Child=LineIcon(kind,25,accent)};
        var value=Text("—",26,true);var detail=Text(label,13);detail.Foreground=Brush("#BECBE2");
        data.Add(kind,(value,detail));
        var col=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,0,0)};
        col.Children.Add(value);col.Children.Add(detail);
        var row=new DockPanel{LastChildFill=true};DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);row.Children.Add(col);
        var card=Glass(new Thickness(16,10,16,10));card.Child=row;
        return card;
    }
    internal void Update(DateTime now, (string Value,string Detail)? weather)
    {
        (time.Text,date.Text)=WidgetClockLabel.Format(now);
        // Actual counters only while a visible tile needs them. Preview never
        // acquires media or personal notifications. No network request.
        if(data.TryGetValue("memory",out var memory))
        {
            var value=preview?(Total:32ul*1024*1024*1024,Available:20ul*1024*1024*1024):ReadOnlySystemCounters.Memory();
            memory.Value.Text=value is { } m?$"{(m.Total-m.Available)/(1024.0*1024*1024):F1} ГБ":"—";
            memory.Detail.Text=value is not null?(preview?"Память · пример":"Оперативная память · занято"):"Память · нет данных";
        }
        if(data.TryGetValue("cpu",out var processor))
        {
            var value=preview?12:cpu.Observe(ReadOnlySystemCounters.Cpu());
            processor.Value.Text=value is { } p?$"{p:F0} %":"—";
            processor.Detail.Text=value is not null?(preview?"CPU · пример":"CPU · загрузка"):"CPU · нет данных";
        }
        if(data.TryGetValue("calendar",out var calendar))
        {calendar.Value.Text=now.ToString("d MMMM",System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));calendar.Detail.Text="Локальная дата · без событий";}
        if(data.TryGetValue("weather",out var forecast))
        {forecast.Value.Text=preview?"−7°":weather?.Value??"—";forecast.Detail.Text=preview?"Погода · пример":weather?.Detail??"Погода · нет свежих данных";}
        if(data.TryGetValue("music",out var music))
        {music.Value.Text="—";music.Detail.Text="Музыка · не подключена";}
    }
    internal void AnimateFrame()
    {
        if(!model.Animate||reducedMotion||SystemParameters.HighContrast||!SystemParameters.ClientAreaAnimation)return;
        phase=(phase+.040)%(Math.PI*2);
        drift.Center=new(.57+.11*Math.Sin(phase),.55+.12*Math.Cos(phase*.5));
        drift.GradientOrigin=drift.Center;
    }
    private void AttachDrag(FrameworkElement el,StandbyTile tile)
    {
        el.Focusable=true;
        AutomationProperties.SetName(el,$"Переместить {tile.Kind}");
        el.Cursor=Cursors.SizeAll;
        Point anchor=new();bool moving=false;
        double left=0,top=0;
        el.PreviewMouseLeftButtonDown+=(_,e)=>{anchor=e.GetPosition(scene);left=Canvas.GetLeft(el);top=Canvas.GetTop(el);
            moving=el.CaptureMouse();if(moving){el.Focus();e.Handled=true;}};
        el.PreviewMouseMove+=(_,e)=>{if(!moving||e.LeftButton!=MouseButtonState.Pressed)return;
            var at=e.GetPosition(scene);Canvas.SetLeft(el,Math.Clamp(left+at.X-anchor.X,0,W-el.Width));
            Canvas.SetTop(el,Math.Clamp(top+at.Y-anchor.Y,0,H-el.Height));};
        void Complete(int x,int y)
        {
            var candidate=move?.Invoke(model,tile.Kind,x,y);
            if(candidate is not null)model=candidate;
            var settled=model.Tiles.Single(t=>t.Kind==tile.Kind);Place(el,settled.X,settled.Y);
        }
        el.PreviewMouseLeftButtonUp+=(_,e)=>{if(!moving)return;moving=false;el.ReleaseMouseCapture();
            Complete((int)Math.Round(Canvas.GetLeft(el)*1000/W),(int)Math.Round(Canvas.GetTop(el)*1000/H));e.Handled=true;};
        el.LostMouseCapture+=(_,_)=>{if(moving){moving=false;var current=model.Tiles.Single(t=>t.Kind==tile.Kind);Place(el,current.X,current.Y);}};
        el.PreviewKeyDown+=(_,e)=>{
            int dx=e.Key==Key.Left?-10:e.Key==Key.Right?10:0,dy=e.Key==Key.Up?-10:e.Key==Key.Down?10:0;
            if(dx==0&&dy==0)return;
            var current=model.Tiles.Single(t=>t.Kind==tile.Kind);Complete(current.X+dx,current.Y+dy);e.Handled=true;};
    }

    internal bool PreviewNotificationsExpanded=>preview&&expanded;
    internal Button? PreviewNotificationsToggle=>preview?stack.Children.OfType<Button>().LastOrDefault():null;
    internal Rect[] PreviewNotificationBounds()=>preview?stack.Children.OfType<FrameworkElement>()
        .Select(child=>child.TransformToAncestor(stack).TransformBounds(new Rect(child.RenderSize))).ToArray():[];
    internal FrameworkElement? PreviewDragTarget(string kind)=>preview?scene.Children.OfType<FrameworkElement>().FirstOrDefault(x=>AutomationProperties.GetName(x)=="Переместить "+kind):null;
    internal bool HasNotificationSlot=>model.Notifications&&!preview;
    internal string[] NotificationCardTextForQa()=>stack.Children.OfType<Border>().SelectMany(card=>card.Child switch {
        TextBlock text=>new[]{text.Text},
        DockPanel row=>row.Children.OfType<TextBlock>().Select(t=>t.Text).Concat(row.Children.OfType<StackPanel>()
            .SelectMany(p=>p.Children.OfType<TextBlock>().Select(t=>t.Text))),
        _=>Array.Empty<string>()}).ToArray();
    private StandbyNotificationState? lastLiveState;
    private bool lastLiveExpanded;
    private (string Name,int Count)[] lastLiveGroups=[];
    internal FrameworkElement? LiveNotificationCardForQa()=>HasNotificationSlot?stack.Children.OfType<FrameworkElement>().LastOrDefault():null;
    internal Rect[] LiveNotificationBoundsForQa()=>HasNotificationSlot?stack.Children.OfType<FrameworkElement>()
        .Select(child=>child.TransformToAncestor(stack).TransformBounds(new Rect(child.RenderSize))).ToArray():[];
    internal void SetLiveNotifications(StandbyNotificationSnapshot snapshot,Func<int,string> label,bool expandGroups=false)
    {
        if(!HasNotificationSlot)return;
        // Notification state is already admission checked; do not retain prior
        // display text when off, unavailable or waiting. Compare values to avoid
        // recreating the same cards on a normal successful poll.
        var state=snapshot.State;
        (string Name,int Count)[] groups=[];
        if(state==StandbyNotificationState.Ready)
        {
            // A malformed nonempty result (or a missing local alias) is never
            // an empty-success receipt. Real session already validates counts;
            // this is defense-in-depth at the rendering boundary.
            if(snapshot.Counts.IsDefault||snapshot.Counts.Length>StandbyNotificationSelection.MaximumApps||
                snapshot.Counts.Any(x=>x.Slot<0||x.Slot>=StandbyNotificationSelection.MaximumApps||x.Count is <1 or >StandbyNotificationSelection.MaximumToasts)||
                snapshot.Counts.Select(x=>x.Slot).Distinct().Count()!=snapshot.Counts.Length||
                snapshot.Counts.Sum(x=>x.Count)>StandbyNotificationSelection.MaximumToasts)
                state=StandbyNotificationState.Error;
            else if(!snapshot.Counts.IsEmpty)
            {
                groups=snapshot.Counts.OrderBy(x=>x.Slot).Select(x=>(Name:label(x.Slot),x.Count)).ToArray();
                if(groups.Any(x=>string.IsNullOrWhiteSpace(x.Name))) {groups=[];state=StandbyNotificationState.Error;}
            }
        }
        if(lastLiveState==state&&lastLiveExpanded==expandGroups&&lastLiveGroups.SequenceEqual(groups))return;
        lastLiveState=state;lastLiveExpanded=expandGroups;lastLiveGroups=groups;
        stack.Children.Clear();
        if(groups.Length==0)
        {
            string message=state switch {
                StandbyNotificationState.Ready=>"Нет уведомлений выбранных приложений",
                StandbyNotificationState.Waiting=>"Уведомления · проверка счётчиков",
                StandbyNotificationState.Denied=>"Уведомления · доступ отозван",
                StandbyNotificationState.Error=>"Уведомления · источник недоступен",
                _=>"Уведомления Windows · не подключены"};
            var card=Glass(new Thickness(18,12,18,12),20);
            card.Child=Text(message,15,true);card.VerticalAlignment=VerticalAlignment.Bottom;stack.Children.Add(card);return;
        }
        // Default iPhone-style collapsed stack: each additional real group
        // contributes only one narrower layer descending below the front.
        // No buttons and no input capture on the desktop surface.
        if(!expandGroups)
        {
            for(int j=groups.Length-1;j>=1;j--)
            {
                var layer=Glass(new Thickness(0),21,true);layer.Height=72;layer.Width=456-j*26;
                layer.Opacity=.86-j*.08;layer.HorizontalAlignment=HorizontalAlignment.Center;layer.VerticalAlignment=VerticalAlignment.Top;
                layer.Margin=new(0,86+j*8,0,0);stack.Children.Add(layer);
            }
            var detail=groups.Length==1?"Содержимое скрыто":$"Всего по {groups.Length} группам · содержимое скрыто";
            stack.Children.Add(LiveCountCard(groups[0].Name,groups.Sum(x=>x.Count),detail,72,86));
            return;
        }
        for(int i=0;i<groups.Length;i++)
            stack.Children.Add(LiveCountCard(groups[i].Name,groups[i].Count,"Содержимое скрыто",54,7+i*57));
    }
    private Border LiveCountCard(string name,int count,string detail,double height,double top)
    {
        var card=Glass(new Thickness(14,6,14,6),18);
        card.Height=height;card.VerticalAlignment=VerticalAlignment.Top;card.Margin=new(0,top,0,0);
        var row=new DockPanel();
        var badge=Text(count.ToString(System.Globalization.CultureInfo.InvariantCulture),19,true);
        badge.VerticalAlignment=VerticalAlignment.Center;badge.Margin=new(12,0,0,0);DockPanel.SetDock(badge,Dock.Right);row.Children.Add(badge);
        var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        labels.Children.Add(Text(name,15,true));labels.Children.Add(Text(detail,12));
        row.Children.Add(labels);card.Child=row;return card;
    }

    private void BuildNotifications()
    {
        stack.Children.Clear();
        stack.ClipToBounds=true;
        if(!preview)
        {
            var status=Glass(new Thickness(18,12,18,12),20);
            status.Child=Text("Уведомления Windows · не подключены",15,true);
            status.HorizontalAlignment=HorizontalAlignment.Stretch;status.VerticalAlignment=VerticalAlignment.Bottom;
            stack.Children.Add(status);return;
        }
        string[] names=["NEXORA · тестовая группа","Календарь · тестовая группа","Система · тестовая группа"];
        string[] counts=["3","2","1"];
        if(!expanded)
        {
            for(int j=2;j>=1;j--)
            {
                var layer=Glass(new Thickness(0),21,true);layer.Height=72;layer.Width=456-j*26;
                layer.Opacity=.86-j*.08;
                layer.HorizontalAlignment=HorizontalAlignment.Center;layer.VerticalAlignment=VerticalAlignment.Top;
                layer.Margin=new(0,50+j*8,0,0);stack.Children.Add(layer);
            }
        }
        var visible=expanded?3:1;
        for(int i=0;i<visible;i++)
        {
            var card=Glass(new Thickness(14,expanded?4:11,14,expanded?4:11),19);card.Height=expanded?44:72;
            card.VerticalAlignment=VerticalAlignment.Top;card.Margin=new(0,expanded?i*48:50,0,0);
            var row=new DockPanel();
            var icon=new Grid{Width=36,Height=34,Margin=new(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
            icon.Children.Add(new Border{Width=32,Height=32,CornerRadius=new(10),
                VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,
                Background=Brush(i==0?"#8267D9":i==1?"#225EB4":"#20666F"),
                Child=i==0?new TextBlock{Text="N",FontSize=17,FontWeight=FontWeights.Bold,
                    Foreground=Brush("#FFFFFF"),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center}
                    :LineIcon(i==1?"calendar":"cpu",18,"#FFFFFF")});
            icon.Children.Add(new Border{Width=19,Height=19,CornerRadius=new(10),Background=Brush("#E6EAFE"),
                VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Right,
                Child=new TextBlock{Text=counts[i],FontSize=11,FontWeight=FontWeights.Bold,Foreground=Brush("#151D3D"),
                    VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center}});
            DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
            var when=Text(i==0?"сейчас":i==1?"5 мин":"1 ч",13);when.VerticalAlignment=VerticalAlignment.Center;when.Margin=new(12,0,0,0);
            DockPanel.SetDock(when,Dock.Right);row.Children.Add(when);
            var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center};labels.Children.Add(Text(names[i],15,true));
            var d=Text("Содержимое скрыто · пример",12);d.Foreground=Brush("#C4CDE2");labels.Children.Add(d);
            row.Children.Add(labels);card.Child=row;
            stack.Children.Add(card);
        }
        // Click or Enter toggles the collection, never touches the OS queue.
        var toggle=new Button{Content=expanded?"Свернуть примеры":"6 · раскрыть примеры уведомлений",FontSize=13,
            VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Center,Height=44,MinWidth=236,
            Padding=new(14,5,14,5),Cursor=Cursors.Hand,
            Background=Brush("#B0111738"),Foreground=Brush("#FFFFFF"),BorderBrush=Brush("#8293A4D7")};
        AutomationProperties.SetName(toggle,expanded?"Свернуть примеры уведомлений":"Раскрыть шесть примеров уведомлений");
        var template=new ControlTemplate(typeof(Button));
        var pill=new FrameworkElementFactory(typeof(Border),"TogglePill");pill.SetValue(Border.CornerRadiusProperty,new CornerRadius(14));
        pill.SetValue(Border.BackgroundProperty,Brush("#B0111A39"));pill.SetValue(Border.BorderBrushProperty,Brush("#7DADBCE2"));
        pill.SetValue(Border.BorderThicknessProperty,new Thickness(1));pill.SetValue(Border.PaddingProperty,new Thickness(12,5,12,5));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));content.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Center);pill.AppendChild(content);template.VisualTree=pill;
        var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};
        hover.Setters.Add(new Setter(Border.BackgroundProperty,Brush("#E82E4567"),"TogglePill"));template.Triggers.Add(hover);
        var focus=new Trigger{Property=UIElement.IsKeyboardFocusedProperty,Value=true};
        focus.Setters.Add(new Setter(Border.BorderBrushProperty,Brush("#E6F3FF"),"TogglePill"));template.Triggers.Add(focus);
        toggle.Template=template;
        toggle.Click+=(_,_)=>{expanded=!expanded;BuildNotifications();
            if(!reducedMotion&&!SystemParameters.HighContrast&&SystemParameters.ClientAreaAnimation)
                stack.BeginAnimation(OpacityProperty,new DoubleAnimation(.68,1,TimeSpan.FromMilliseconds(180)));
            if(stack.Children.OfType<Button>().LastOrDefault() is { } next)next.Focus();};
        stack.Children.Add(toggle);
    }
}
