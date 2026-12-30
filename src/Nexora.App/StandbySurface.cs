using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
            "OLED Night"=>("#030408","#080A17","#070B19","#313569"),
            "Minimal"=>("#E1E9EB","#A9C3D0","#B5C9DB","#F1F4F7"),
            "Sakura"=>("#7C275C","#C16195","#59336E","#FFC0D6"),
            _=>("#12E3A4","#0570EA","#2208C6","#00F0D1")};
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
    private static Border Glass(Thickness padding,double radius=22)
    {
        var fill=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,1)};
        fill.GradientStops.Add(new(ColorOf("#D3202C4E"),0));fill.GradientStops.Add(new(ColorOf("#CB0D1738"),1));
        var edge=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,1)};
        edge.GradientStops.Add(new(ColorOf("#8CCDDCFF"),0));edge.GradientStops.Add(new(ColorOf("#32E1E5FF"),.55));edge.GradientStops.Add(new(ColorOf("#84909CE0"),1));
        return new(){Background=fill,CornerRadius=new(radius),BorderBrush=edge,BorderThickness=new(1.2),Padding=padding};
    }
    private FrameworkElement MakeClock()
    {
        time.FontFamily=new(model.ClockFont);time.FontSize=model.ClockSize;time.FontWeight=FontWeights.Light;
        time.Foreground=Brush(model.ClockColor);time.TextWrapping=TextWrapping.NoWrap;
        date.FontSize=26;date.FontWeight=FontWeights.Medium;date.Foreground=time.Foreground;
        var panel=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        panel.Children.Add(time);panel.Children.Add(date);
        // Keep the entire clock and date in the user's assigned rectangle.
        return new Border{Background=Brush("#00111111"),Child=new Viewbox{StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=HorizontalAlignment.Left,Child=panel}};
    }
    private FrameworkElement MakeCard(string kind)
    {
        var (label,glyph)=kind switch {
            "weather"=>("Погода","☀"),"memory"=>("Память","▤"),"cpu"=>("CPU","◈"),
            "calendar"=>("Календарь","□"),_=>("Музыка","♫")};
        var icon=new Border{Width=42,Height=42,CornerRadius=new(13),Background=Brush("#30375F"),
            Child=new TextBlock{Text=glyph,FontSize=23,Foreground=Brush("#CAF1FF"),HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center}};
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
    internal FrameworkElement? PreviewDragTarget(string kind)=>preview?scene.Children.OfType<FrameworkElement>().FirstOrDefault(x=>AutomationProperties.GetName(x)=="Переместить "+kind):null;
    private void BuildNotifications()
    {
        stack.Children.Clear();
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
                var layer=Glass(new Thickness(0),21);layer.Height=67;layer.Width=456-j*26;
                layer.HorizontalAlignment=HorizontalAlignment.Center;layer.VerticalAlignment=VerticalAlignment.Bottom;
                layer.Margin=new(0,0,0,6+j*11);stack.Children.Add(layer);
            }
        }
        var visible=expanded?3:1;
        for(int i=0;i<visible;i++)
        {
            var card=Glass(new Thickness(14,8,14,8),19);card.Height=expanded?48:56;
            card.VerticalAlignment=VerticalAlignment.Bottom;card.Margin=new(0,0,0,expanded?34+(2-i)*51:30);
            var row=new DockPanel();
            var icon=new Grid{Width=36,Height=36,Margin=new(0,0,12,0)};
            icon.Children.Add(new Border{Width=32,Height=32,CornerRadius=new(10),
                VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,
                Background=Brush(i==0?"#8267D9":i==1?"#225EB4":"#20666F"),
                Child=new TextBlock{Text=i==0?"N":i==1?"▦":"◈",FontSize=17,FontWeight=FontWeights.Bold,
                    Foreground=Brush("#FFFFFF"),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center}});
            icon.Children.Add(new Border{Width=17,Height=17,CornerRadius=new(9),Background=Brush("#E6EAFE"),
                VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Right,
                Child=new TextBlock{Text=counts[i],FontSize=10,FontWeight=FontWeights.Bold,Foreground=Brush("#151D3D"),
                    VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center}});
            DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
            var when=Text(i==0?"сейчас":i==1?"5 мин":"1 ч",12);when.VerticalAlignment=VerticalAlignment.Center;
            DockPanel.SetDock(when,Dock.Right);row.Children.Add(when);
            var labels=new StackPanel();labels.Children.Add(Text(names[i],14,true));
            var d=Text("Содержимое скрыто · пример",11);d.Foreground=Brush("#C4CDE2");labels.Children.Add(d);
            row.Children.Add(labels);card.Child=row;
            stack.Children.Add(card);
        }
        // Click or Enter toggles the collection, never touches the OS queue.
        var toggle=new Button{Content=expanded?"Свернуть примеры":"6 · раскрыть примеры уведомлений",FontSize=13,
            VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Center,Padding=new(12,3,12,3),
            Background=Brush("#E7111738"),Foreground=Brush("#FFFFFF"),BorderBrush=Brush("#8293A4D7")};
        var template=new ControlTemplate(typeof(Button));
        var pill=new FrameworkElementFactory(typeof(Border));pill.SetValue(Border.CornerRadiusProperty,new CornerRadius(14));
        pill.SetValue(Border.BackgroundProperty,Brush("#ED111A39"));pill.SetValue(Border.BorderBrushProperty,Brush("#A6ADBCE2"));
        pill.SetValue(Border.BorderThicknessProperty,new Thickness(1));pill.SetValue(Border.PaddingProperty,new Thickness(12,5,12,5));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));content.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Center);pill.AppendChild(content);template.VisualTree=pill;
        toggle.Template=template;
        if(expanded)toggle.Margin=new(0,0,0,-1);
        toggle.Click+=(_,_)=>{expanded=!expanded;BuildNotifications();
            if(!reducedMotion&&SystemParameters.ClientAreaAnimation)
                stack.BeginAnimation(OpacityProperty,new DoubleAnimation(.68,1,TimeSpan.FromMilliseconds(180)));
            if(stack.Children.OfType<Button>().LastOrDefault() is { } next)next.Focus();};
        stack.Children.Add(toggle);
    }
}
