using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexora.App;

// Closed product operations. No arbitrary path, command, application or new grant is encoded here.
internal enum StudioConsentKind { Note, TaskCounts, RemoveLibraryCopy, RestoreStaticWallpaper }
internal sealed record StudioConsentCopy(string Title,string Eyebrow,string Heading,string Summary,string Detail,string Confirm)
{
    internal static StudioConsentCopy For(StudioConsentKind kind)=>kind switch{
        StudioConsentKind.Note=>new("Заметка на рабочем столе","ЛИЧНАЯ ЗАМЕТКА","Показать на рабочем столе?","Только подготовленный текст. Отображение — до 5 минут.","Текст смогут увидеть люди рядом. Отдельная локальная незашифрованная копия остаётся до отзыва или замены; истечение срока скрывает только отображение.","Да, показать"),
        StudioConsentKind.TaskCounts=>new("Прогресс задач","ПРИВАТНЫЕ ДАННЫЕ","Показать счётчики задач?","На рабочем столе появятся только два числа: выполнено и всего.","Названия задач не передаются. Числа могут увидеть люди рядом. Через 5 минут карточка скрывает числа; отдельный локальный снимок остаётся до отзыва или замены.","Показать числа"),
        StudioConsentKind.RemoveLibraryCopy=>new("Библиотека обоев","ЛОКАЛЬНАЯ БИБЛИОТЕКА","Убрать копию обоев?","Только выбранная PNG-копия в библиотеке NEXORA.","Исходный файл останется на месте. Чтобы вернуть копию в библиотеку, её потребуется импортировать заново.","Убрать копию"),
        StudioConsentKind.RestoreStaticWallpaper=>new("Возврат обоев","ФОН WINDOWS","Вернуть прежние обои?","Используется сохранённый снимок одного экрана.","Если фон изменили вне NEXORA, обычный возврат не перезапишет его. Принудительное восстановление здесь не выполняется.","Вернуть обои"),
        _=>throw new ArgumentOutOfRangeException(nameof(kind))};
}
// A separate owner-modal HWND, not an interactive background or capture of the desktop.
internal sealed class StudioNoteConsentWindow:Window
{
    internal Button Refuse{get;}
    internal Button Confirm{get;}
    internal Border Surface{get;}
    internal StudioNoteConsentWindow(Window owner,Func<bool> current,Func<string,string> translate,StudioConsentKind kind=StudioConsentKind.Note,string? selection=null)
    {
        var copy=StudioConsentCopy.For(kind);Owner=owner;Title=translate(copy.Title);ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ResizeMode=ResizeMode.NoResize;WindowStyle=WindowStyle.ToolWindow;SizeToContent=SizeToContent.Height;Width=Math.Min(530,Math.Max(260,owner.ActualWidth-28));MaxHeight=Math.Max(200,SystemParameters.WorkArea.Height-30);
        bool hc=SystemParameters.HighContrast;
        Brush Color(string key,Brush fallback)=>!hc&&owner.TryFindResource(key) is Brush b?b:fallback;
        var panel=Color("Panel",SystemColors.WindowBrush);var line=Color("Divider",SystemColors.ActiveBorderBrush);var ink=Color("Ink",SystemColors.WindowTextBrush);var muted=Color("Muted",SystemColors.WindowTextBrush);
        Background=panel;Foreground=ink;
        var stack=new StackPanel();
        TextBlock Text(string text,double size,Brush brush,bool bold=false)=>new(){Text=translate(text),FontSize=size,Foreground=brush,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap};
        if(kind==StudioConsentKind.Note)stack.Children.Add(Text(copy.Eyebrow,11,Color("Accent",SystemColors.HighlightBrush),true));
        else{
            var key=kind==StudioConsentKind.RemoveLibraryCopy?"M12 2 L20 5 V11 C20 15 16 19 12 21 C8 19 4 15 4 11 V5 Z":kind==StudioConsentKind.TaskCounts?"M7 10 V7 A5 5 0 0 1 17 7 V10 M5 10 H19 V21 H5 Z M12 14 V17":"M3 4 V10 H9 M4 10 A8 8 0 1 1 5 17 M12 8 V13 L15 15";
            var glyph=new System.Windows.Shapes.Path{Data=Geometry.Parse(key),Stroke=Color("Accent",SystemColors.HighlightBrush),StrokeThickness=1.6,Stretch=Stretch.Uniform,Width=19,Height=19,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
            var band=new StackPanel{Orientation=Orientation.Horizontal};band.Children.Add(new Border{Width=34,Height=34,CornerRadius=new(8),Background=Color("Elevated",SystemColors.WindowBrush),Child=glyph});
            var eyebrow=Text(copy.Eyebrow,10,muted,true);eyebrow.VerticalAlignment=VerticalAlignment.Center;eyebrow.Margin=new(10,0,0,0);band.Children.Add(eyebrow);stack.Children.Add(band);
        }
        var heading=Text(copy.Heading,23,ink,true);heading.Margin=new(0,7,0,5);AutomationProperties.SetHeadingLevel(heading,System.Windows.Automation.AutomationHeadingLevel.Level1);stack.Children.Add(heading);
        stack.Children.Add(Text(copy.Summary,14,muted));
        void Info(string caption,string value){var block=new StackPanel();block.Children.Add(Text(caption,11,muted));block.Children.Add(new TextBlock{Text=value,FontSize=14,Foreground=ink,TextWrapping=TextWrapping.Wrap});
            stack.Children.Add(new Border{Padding=new(0,7,0,7),BorderThickness=new(0,0,0,1),BorderBrush=line,Child=block});}
        if(kind==StudioConsentKind.TaskCounts){Info("Получатель",translate("Карточка прогресса на рабочем столе"));Info("Срок",translate("До 5 минут или до отзыва"));}
        if(selection is {Length:>0 and <=96})Info(kind==StudioConsentKind.TaskCounts?"Выполнено / всего":"Выбранная копия",selection);
        var warning=new Border{Margin=new(0,14,0,13),Padding=new(12),CornerRadius=new(8),BorderThickness=new(1),Background=Color("Ground",SystemColors.WindowBrush),BorderBrush=line,Child=Text(copy.Detail,13,ink)};
        stack.Children.Add(warning);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        Refuse=new Button{Content=translate(kind==StudioConsentKind.Note?"Нет":"Отмена"),IsDefault=true,IsCancel=true,MinWidth=72,Padding=new(12,6,12,6),Margin=new(0,2,7,2)};
        Confirm=new Button{Content=translate(copy.Confirm),IsDefault=false,MinWidth=100,Padding=new(12,6,12,6),Margin=new(0,2,0,2)};
        // Do not install a decorative control template in High Contrast. Both buttons remain normal UIA Invoke peers.
        if(!hc){
            foreach(var key in new[]{"Ground","Panel","Elevated","Divider","Ink","Muted","Accent","OnAccent","SceneAction","SceneActionText","ShellEdge","ControlHover","ControlPressed"})if(owner.TryFindResource(key) is Brush color)Resources[key]=color;
            if(owner.TryFindResource(typeof(Button)) is Style standard)Refuse.Style=standard;
            if(owner.TryFindResource("Primary") is Style primary)Confirm.Style=primary;
            Refuse.Background=Color("Elevated",SystemColors.ControlBrush);Refuse.Foreground=ink;Refuse.BorderBrush=line;
            Confirm.Background=Color("Accent",SystemColors.HighlightBrush);Confirm.Foreground=Color("OnAccent",SystemColors.HighlightTextBrush);Confirm.BorderBrush=Confirm.Background;
            if(kind==StudioConsentKind.RemoveLibraryCopy){bool light=panel is SolidColorBrush paint&&paint.Color.R>159;Confirm.Background=new SolidColorBrush(light?Colors.MistyRose:System.Windows.Media.Color.FromRgb(55,31,42));Confirm.Foreground=new SolidColorBrush(light?System.Windows.Media.Color.FromRgb(113,28,47):System.Windows.Media.Color.FromRgb(255,195,206));Confirm.BorderBrush=new SolidColorBrush(light?System.Windows.Media.Color.FromRgb(169,91,105):System.Windows.Media.Color.FromRgb(129,68,85));}}

        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;DialogResult=false;}};
        Refuse.Click+=(_,_)=>DialogResult=false;
        Confirm.Click+=(_,_)=>DialogResult=current();
        actions.Children.Add(Refuse);actions.Children.Add(Confirm);stack.Children.Add(actions);
        Surface=new Border{Background=panel,Padding=new(22,18,22,17),BorderThickness=new(1),BorderBrush=line,Child=stack};
        Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=Surface};
        Loaded+=(_,_)=>{Refuse.Focus();Keyboard.Focus(Refuse);};
    }
}

public partial class MainWindow
{
    private StudioNoteConsentWindow? referenceOperationDialog;
    private void RevokeReferenceOperation(){if(referenceOperationDialog is {IsVisible:true} d)d.Close();}
    private bool ConfirmReferenceOperation(StudioConsentKind kind,FrameworkElement scope,Func<bool> current,string? label=null)
    {
        bool available()=>ready&&!readOnly&&!safeMode&&!gaming&&!desktopSessionLocked&&IsVisible&&WindowState!=WindowState.Minimized&&scope.IsVisible&&current();
        if(kind==StudioConsentKind.Note||referenceOperationDialog!=null||!available())return false;
        var d=new StudioNoteConsentWindow(this,available,TranslateStudio,kind,label);referenceOperationDialog=d;
        void Changed(object sender,DependencyPropertyChangedEventArgs e){if(!scope.IsVisible)RevokeReferenceOperation();}
        void OwnerState(object? sender,EventArgs e){if(WindowState==WindowState.Minimized)RevokeReferenceOperation();}
        scope.IsVisibleChanged+=Changed;StateChanged+=OwnerState;
        try{return d.ShowDialog()==true&&available();}
        finally{scope.IsVisibleChanged-=Changed;StateChanged-=OwnerState;referenceOperationDialog=null;}
    }
}
