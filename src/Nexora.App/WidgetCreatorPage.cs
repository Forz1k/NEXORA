using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    // One instance of a supported existing card kind. No compositing scripts,
    // paths, URLs, external plugins, private widgets, new telemetry or runtime.
    private static readonly string[] CreatorKinds=["clock","calendar","summary","cpu","ram","disk"];
    private bool creatorUpdating,creatorHasContext,creatorClosed;
    private bool WidgetCreatorInteractive=>!creatorClosed&&ready&&!safeMode&&!readOnly&&!preferencesLocked&&!gaming&&
        desktopNotificationsActive&&!desktopSessionLocked&&IsVisible&&WindowState!=WindowState.Minimized&&
        WidgetsPage.IsVisible&&WidgetCreatorPage.IsVisible&&DesktopWidgetControls.IsEnabled;
    private int CreatorFontStyle=>(int)CreatorFont.Value switch{0=>1,2=>2,_=>0};
    private int CreatorScaleValue=>CreatorScale.SelectedIndex switch{0=>80,1=>100,2=>125,_=>0};
    private string? CreatorKind=>(CreatorSource.SelectedItem as ComboBoxItem)?.Tag as string;

    private void InitializeWidgetCreator()
    {
        WidgetCreatorPage.IsVisibleChanged+=(_,_)=>{
            RefreshWidgetCreatorProtection();
            UpdateClockTimer();
        };
        Closed+=(_,_)=>{creatorClosed=true;ClearWidgetCreatorDraft();};
        foreach(var kind in CreatorKinds)
        {
            var r=mapRows.Single(row=>row.Kind==kind&&row.Slot==0);
            string label=TranslateStudio(CatalogLabel(r));
            var row=new DockPanel{Margin=new Thickness(0,0,0,3)};
            var pick=new Button{Content=TranslateStudio("Выбрать"),Tag=kind,Style=(Style)FindResource("StudioSecondary"),MinHeight=36,Padding=new Thickness(10,4,10,4),Margin=new Thickness(8,0,0,0)};
            AutomationProperties.SetName(pick,TranslateStudio("Выбрать")+" · "+label);
            pick.Click+=SelectCreatorSource;DockPanel.SetDock(pick,Dock.Right);row.Children.Add(pick);
            row.Children.Add(new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
            var border=new Border{Child=row,BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(0,7,0,7)};
            border.SetResourceReference(Border.BorderBrushProperty,"Divider");CreatorSources.Children.Add(border);
        }
    }

    private void SelectCreatorSource(object sender,RoutedEventArgs e)
    {
        if(!WidgetCreatorInteractive||!creatorHasContext||sender is not Button {Tag:string kind} pick||
            !CreatorKinds.Contains(kind)||!CreatorSources.Children.OfType<Border>().Any(x=>x.Child is DockPanel row&&row.Children.Contains(pick)))return;
        CreatorSource.SelectedItem=CreatorSource.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,kind));
    }

    private void ClearWidgetCreatorDraft()
    {
        if(CreatorPreview==null)return;
        creatorUpdating=true;
        try{
            creatorHasContext=false;CreatorPreview.Content=null;CreatorSource.SelectedIndex=0;
            CreatorPanel.SelectedIndex=0;CreatorScale.SelectedIndex=1;CreatorFont.Value=1;
            CreatorScreen.ItemsSource=null;CreatorScreen.Tag=null;CreatorFontLabel.Text="";CreatorStatus.Text="";CreatorAdd.IsEnabled=false;
        }finally{creatorUpdating=false;}
    }

    private void RefreshWidgetCreatorProtection()
    {
        if(CreatorPreview==null||creatorUpdating)return;
        if(!WidgetCreatorInteractive)
        {
            if(creatorHasContext)ClearWidgetCreatorDraft();
            if(WidgetCreatorPage.IsVisible)CreatorStatus.Text=TranslateStudio("Редактор виджета недоступен в текущем состоянии.");
            return;
        }
        if(creatorHasContext)return;
        ClearWidgetCreatorDraft();
        creatorUpdating=true;
        try{
            var screens=Forms.Screen.AllScreens;var displays=screens.Select(s=>s.DeviceName).ToArray();
            string? preferred=MapScreen.SelectedItem as string;
            if(preferred==null)preferred=screens.FirstOrDefault(s=>s.Primary)?.DeviceName;
            CreatorScreen.ItemsSource=displays;CreatorScreen.Tag=preferred;CreatorScreen.SelectedItem=preferred;
            creatorHasContext=true;
        }finally{creatorUpdating=false;}
        RenderWidgetCreator();
    }

    private void RefreshCreatorDisplays(string[] displays)
    {
        if(!creatorHasContext||!WidgetCreatorInteractive)return;
        creatorUpdating=true;
        try{RefreshDesktopWidgetMonitor(CreatorScreen,displays);}finally{creatorUpdating=false;}
        RenderWidgetCreator();
    }

    private void LayoutWidgetCreator(bool roomy)
    {
        if(CreatorCanvasCard==null)return;
        bool beside=StudioClientWidth>=900;
        CreatorLeftColumn.Width=beside?new GridLength(258):new GridLength(0);
        CreatorRightColumn.Width=roomy?new GridLength(317):new GridLength(0);
        Grid.SetColumn(CreatorSourcesCard,beside?0:1);Grid.SetRow(CreatorSourcesCard,0);
        Grid.SetColumn(CreatorCanvasCard,1);Grid.SetRow(CreatorCanvasCard,beside?0:1);
        Grid.SetColumn(CreatorPropertiesCard,roomy?2:beside?0:1);Grid.SetRow(CreatorPropertiesCard,roomy?0:beside?1:2);
        Grid.SetColumnSpan(CreatorPropertiesCard,beside&&!roomy?2:1);
        CreatorSourcesCard.Margin=new Thickness(0,0,beside?14:0,10);
        CreatorCanvasCard.Margin=new Thickness(0,0,roomy?14:0,10);
    }

    private void WidgetCreatorChanged(object sender,RoutedEventArgs e)
    {
        if(creatorUpdating||!creatorHasContext||!WidgetCreatorInteractive)return;
        RenderWidgetCreator();
    }

    private DesktopWidgetPlacement? BuildCreatedWidgetPlacement()
    {
        if(!WidgetCreatorInteractive||!creatorHasContext||CreatorKind is not {} kind||!CreatorKinds.Contains(kind)||
            CreatorScreen.SelectedItem is not string display||!CurrentMapDisplay(display)||CreatorScaleValue==0||
            CreatorPanel.SelectedIndex is <0 or >2||CreatorFont.Value is not (0 or 1 or 2))return null;
        var before=DesktopWidgetDraft();
        if(before.Length>=DesktopWidgetLayout.MaxCards||!ValidDesktopWidgetLayout(before))return null;
        var original=mapRows.Single(r=>r.Kind==kind&&r.Slot==0);
        int slot=0;
        if(original.Enabled.IsChecked==true||IsWidgetPositionLocked(original.Key)||!original.Monitor.Items.Contains(display))
        {
            if(mapRows.Count(r=>r.Slot!=0)>=DesktopWidgetLayout.MaxCards-1)return null;
            slot=Enumerable.Range(1,DesktopWidgetLayout.MaxCards-1).FirstOrDefault(n=>mapRows.All(r=>r.Kind!=kind||r.Slot!=n));
            if(slot==0)return null;
        }
        int x=(int)original.X.Value,y=(int)original.Y.Value;
        if(slot>0)x=x<=88?x+12:x-12;
        var p=new DesktopWidgetPlacement(kind,display,x,y,CreatorScaleValue,false,slot,CreatorPanel.SelectedIndex,CreatorFontStyle);
        return ValidDesktopWidgetLayout([..before,p])?p:null;
    }

    private void RenderWidgetCreator()
    {
        if(!WidgetCreatorInteractive||!creatorHasContext||CreatorKind is not {} kind||!CreatorKinds.Contains(kind))return;
        var original=mapRows.Single(r=>r.Kind==kind&&r.Slot==0);
        int panel=CreatorPanel.SelectedIndex, font=CreatorFontStyle;
        var size=DesktopWidgetLayout.CardSize(kind);double scale=CreatorScaleValue/100d;
        if(panel is <0 or >2||scale<=0){CreatorPreview.Content=null;CreatorAdd.IsEnabled=false;return;}
        CreatorFontLabel.Text=TranslateStudio(font switch{1=>"Мелкий шрифт",2=>"Крупный шрифт",_=>"Обычный шрифт"});
        // Static snapshot of the same card renderer inputs, with overrides
        // on this preview only. No draft row changes or fresh telemetry reads.
        var body=BuildWidgetDraft(original,kind=="summary"?"CPU + RAM":TranslateStudio(CatalogLabel(original)),scale,size.Width*scale,panel,font);
        var tile=new Border{Width=size.Width*scale,Height=size.Height*scale,CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1),Child=body};
        if(panel==0)tile.SetResourceReference(Border.BackgroundProperty,"Panel");else tile.Background=DesktopWidgetPalette.Panel(panel);
        tile.SetResourceReference(Border.BorderBrushProperty,"Divider");CreatorPreview.Content=new Viewbox{Stretch=System.Windows.Media.Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,MaxWidth=260,Child=tile};
        foreach(var border in CreatorSources.Children.OfType<Border>())
            if(border.Child is DockPanel row&&row.Children.OfType<Button>().FirstOrDefault() is {} b)b.SetResourceReference(Button.BorderBrushProperty,Equals(b.Tag,kind)?"Accent":"Divider");
        CreatorAdd.IsEnabled=BuildCreatedWidgetPlacement()!=null;
        CreatorStatus.Text=TranslateStudio(CreatorAdd.IsEnabled?"Добавление меняет только черновик раскладки.":"Проверь монитор, лимит и доступность черновика.");
    }

    private void AddCreatedWidgetToDraft(object sender,RoutedEventArgs e)
    {
        if(sender!=CreatorAdd||!CreatorAdd.IsEnabled||!WidgetCreatorInteractive||!creatorHasContext)return;
        if(BuildCreatedWidgetPlacement() is not {} p||!CurrentMapProfile()||!CurrentMapDisplay(p.Display))
        {
            CreatorAdd.IsEnabled=false;CreatorStatus.Text=TranslateStudio("Раскладка изменилась или недоступна. Новый виджет не добавлен.");return;
        }
        CreatorAdd.IsEnabled=false;InvalidateMapDrag();
        mapSync=true;
        try{
            MapRow row;
            if(p.Slot==0)
            {
                row=mapRows.Single(r=>r.Kind==p.Kind&&r.Slot==0);
                var formerMonitor=row.Monitor.SelectedItem;var formerTag=row.Monitor.Tag;
                row.Monitor.Tag=p.Display;row.Monitor.SelectedItem=p.Display;
                if(!Equals(row.Monitor.SelectedItem,p.Display)||!CurrentMapDisplay(p.Display))
                {
                    row.Monitor.Tag=formerTag;row.Monitor.SelectedItem=formerMonitor;
                    CreatorStatus.Text=TranslateStudio("Раскладка изменилась или недоступна. Новый виджет не добавлен.");return;
                }
                row.X.Value=p.X;row.Y.Value=p.Y;SetDraftAppearance(row,p);row.Enabled.IsChecked=true;
            }
            else
            {
                row=AddWidgetCopy(p);
                if(!Equals(row.Monitor.SelectedItem,p.Display)||!CurrentMapDisplay(p.Display))
                {
                    // Only remove this just-created in-memory instance. Existing
                    // active and inactive row state and selected monitor remain.
                    mapRows=[..mapRows.Where(r=>r!=row)];
                    WidgetMapCopies.Children.Remove(WidgetMapCopies.Children.OfType<WrapPanel>().Single(x=>Equals(x.Tag,row.Key)));
                    widgetScales.Remove(row.Key);widgetPanels.Remove(row.Key);widgetFonts.Remove(row.Key);
                    CreatorStatus.Text=TranslateStudio("Раскладка изменилась или недоступна. Новый виджет не добавлен.");return;
                }
            }
            WidgetMapTarget.ItemsSource=mapRows;WidgetMapTarget.SelectedItem=row;
        }finally{mapSync=false;}
        // No persistence or physical desktop operation here. Only the original
        // editor's separate save/apply may be invoked by the user afterward.
        SelectWidgetPane(EditorTab,e);RenderWidgetMap();
        DesktopWidgetStatus.Text=TranslateStudio("Новый виджет добавлен в черновик. Рабочий стол не изменён.");
    }

    private void CancelWidgetCreator(object sender,RoutedEventArgs e)
    {
        if(sender==CreatorCancel&&WidgetCreatorPage.IsVisible){ClearWidgetCreatorDraft();SelectWidgetPane(EditorTab,e);}
    }
}
