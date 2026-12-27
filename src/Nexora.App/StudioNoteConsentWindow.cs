using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexora.App;

// A separate owner-modal HWND, not an interactive background or capture of the desktop.
internal sealed class StudioNoteConsentWindow:Window
{
    internal Button Refuse{get;}
    internal Button Confirm{get;}
    internal Border Surface{get;}
    internal StudioNoteConsentWindow(Window owner,Func<bool> current,Func<string,string> translate)
    {
        Owner=owner;Title=translate("Заметка на рабочем столе");ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ResizeMode=ResizeMode.NoResize;WindowStyle=WindowStyle.ToolWindow;SizeToContent=SizeToContent.Height;Width=Math.Min(530,Math.Max(260,owner.ActualWidth-28));MaxHeight=Math.Max(200,SystemParameters.WorkArea.Height-30);
        bool hc=SystemParameters.HighContrast;
        Brush Color(string key,Brush fallback)=>!hc&&owner.TryFindResource(key) is Brush b?b:fallback;
        var panel=Color("Panel",SystemColors.WindowBrush);var line=Color("Divider",SystemColors.ActiveBorderBrush);var ink=Color("Ink",SystemColors.WindowTextBrush);var muted=Color("Muted",SystemColors.WindowTextBrush);
        Background=panel;Foreground=ink;
        var stack=new StackPanel();
        TextBlock Text(string text,double size,Brush brush,bool bold=false)=>new(){Text=translate(text),FontSize=size,Foreground=brush,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap};
        stack.Children.Add(Text("ЛИЧНАЯ ЗАМЕТКА",11,Color("Accent",SystemColors.HighlightBrush),true));
        var heading=Text("Показать на рабочем столе?",23,ink,true);heading.Margin=new(0,7,0,5);AutomationProperties.SetHeadingLevel(heading,System.Windows.Automation.AutomationHeadingLevel.Level1);stack.Children.Add(heading);
        stack.Children.Add(Text("Только подготовленный текст. Отображение — до 5 минут.",14,muted));
        var warning=new Border{Margin=new(0,14,0,13),Padding=new(12),CornerRadius=new(8),BorderThickness=new(1),Background=Color("Ground",SystemColors.WindowBrush),BorderBrush=line,Child=Text("Текст смогут увидеть люди рядом. Отдельная локальная незашифрованная копия остаётся до отзыва или замены; истечение срока скрывает только отображение.",13,ink)};
        stack.Children.Add(warning);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        Refuse=new Button{Content=translate("Нет"),IsDefault=true,IsCancel=true,MinWidth=72,Padding=new(12,6,12,6),Margin=new(0,2,7,2)};
        Confirm=new Button{Content=translate("Да, показать"),IsDefault=false,MinWidth=100,Padding=new(12,6,12,6),Margin=new(0,2,0,2)};
        // Do not install a decorative control template in High Contrast. Both buttons remain normal UIA Invoke peers.
        if(!hc){
            foreach(var key in new[]{"Ground","Panel","Elevated","Divider","Ink","Muted","Accent","OnAccent","SceneAction","SceneActionText","ShellEdge","ControlHover","ControlPressed"})if(owner.TryFindResource(key) is Brush color)Resources[key]=color;
            if(owner.TryFindResource(typeof(Button)) is Style standard)Refuse.Style=standard;
            if(owner.TryFindResource("Primary") is Style primary)Confirm.Style=primary;
            Refuse.Background=Color("Elevated",SystemColors.ControlBrush);Refuse.Foreground=ink;Refuse.BorderBrush=line;
            Confirm.Background=Color("Accent",SystemColors.HighlightBrush);Confirm.Foreground=Color("OnAccent",SystemColors.HighlightTextBrush);Confirm.BorderBrush=Confirm.Background;}
        Refuse.Click+=(_,_)=>DialogResult=false;
        Confirm.Click+=(_,_)=>DialogResult=current();
        actions.Children.Add(Refuse);actions.Children.Add(Confirm);stack.Children.Add(actions);
        Surface=new Border{Background=panel,Padding=new(22,18,22,17),BorderThickness=new(1),BorderBrush=line,Child=stack};
        Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=Surface};
        Loaded+=(_,_)=>{Refuse.Focus();Keyboard.Focus(Refuse);};
    }
}
