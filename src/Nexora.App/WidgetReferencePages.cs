using System;
using System.Collections.Generic;
using Forms = System.Windows.Forms;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed record DraftLayoutChoice(string Id,string Title,(string Kind,int X,int Y)[] Places);
    // The picture is an illustration of the draft, never an instruction to replace a wallpaper.
    private static readonly DraftLayoutChoice[] LayoutChoices=[
        new("aurora","Liquid Aurora",[("clock",4,10),("summary",94,9)]),
        new("obsidian","Obsidian",[("clock",4,83),("ram",94,8),("cpu",94,28)]),
        new("ocean","Ocean",[("calendar",4,10),("clock",4,83),("network",94,83)]),
        new("sakura","Sakura",[("clock",4,8),("month",94,8)]),
        new("pure","Pure",[("clock",50,42)]),
        new("ember","Ember",[("clock",4,8),("summary",94,9),("uptime",94,81)])];
    private DraftLayoutChoice currentLayoutChoice=LayoutChoices[0];
    private readonly Dictionary<string,BitmapSource> widgetThumbs=new();
    private ImageBrush? widgetStageBrush;
    private string? widgetStageArtId;
    private DesktopWidgetPlacement[]? beforeReferenceLayout,appliedReferenceLayout;
    private static string GroupOf(string kind)=>kind switch
    {
        "clock" or "uptime" or "calendar" or "month"=>"time",
        "note" or "tasks"=>"private","photo"=>"media",_=>"system"
    };
    private static string CatalogLabel(MapRow row)=>row.Kind switch{
        "clock"=>"Часы","calendar"=>"Календарь","month"=>"Календарь месяца","summary"=>"Система",
        "tasks"=>"Задачи","photo"=>"Фото","note"=>"Заметка","network"=>"Сеть","power"=>"Питание","uptime"=>"Время работы",
        "cpu"=>"CPU","gpu"=>"GPU","vram"=>"VRAM","ram"=>"RAM","disk"=>"Диски",_=>row.ToString()};
    private void WidgetCatalogFilterChanged(object sender,RoutedEventArgs e)
    {
        if(WidgetCatalogPage?.IsVisible==true) RenderWidgetReferenceCatalog();
    }
    private FrameworkElement WidgetLibraryFace(MapRow row)
    {
        var art=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        var glyph=WidgetStripItems.Children.OfType<Button>().FirstOrDefault(b=>b.Content is MapRow candidate && candidate.Kind==row.Kind)?.Tag as Geometry;
        if(glyph!=null){
            var icon=new System.Windows.Shapes.Path{Data=glyph,Stretch=Stretch.Uniform,Width=23,Height=23,StrokeThickness=1.6,HorizontalAlignment=HorizontalAlignment.Center};
            icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Accent");art.Children.Add(icon);
        }
        // A catalog always redacts personal content, even after consent was given on the privacy page.
        string sample=row.Kind switch{
            "note"=>TranslateStudio("Текст скрыт"),"tasks"=>TranslateStudio("Только счётчик"),"photo"=>TranslateStudio("Личное фото"),
            "month"=>DateTime.Now.ToString("MMMM",studioOptions.English?System.Globalization.CultureInfo.GetCultureInfo("en-US"):System.Globalization.CultureInfo.GetCultureInfo("ru-RU")),
            _=>BuildWidgetDraft(row,TranslateStudio(CatalogLabel(row)),1) is DraftWidgetView draft?draft.Value.Text:"—"};
        var value=new TextBlock{Text=sample,FontSize=17,FontWeight=FontWeights.SemiBold,TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(5,5,5,0)};
        value.SetResourceReference(TextBlock.ForegroundProperty,"Ink");art.Children.Add(value);return art;
    }
    private void RenderWidgetReferenceCatalog()
    {
        WidgetCatalogTiles.Children.Clear();
        var group=(WidgetCatalogFilter.SelectedItem as ComboBoxItem)?.Tag as string??"all";
        string query=WidgetCatalogQuery.Text.Trim();
        foreach(var row in mapRows.Where(x=>x.Slot==0 && (group=="all" || group==GroupOf(x.Kind))))
        {
            string label=TranslateStudio(CatalogLabel(row));
            if(!label.Contains(query,StringComparison.CurrentCultureIgnoreCase) && !row.Kind.Contains(query,StringComparison.OrdinalIgnoreCase))continue;
            var content=new StackPanel();
            string sample=WidgetLibraryFace(row) is StackPanel legacy&&legacy.Children.OfType<TextBlock>().LastOrDefault() is {} reading?reading.Text:"—";
            var preview=new Border{Child=ReferenceWidgetFace(row.Kind,sample),Height=134,Padding=new Thickness(16,12,16,12),CornerRadius=new CornerRadius(10)};
            preview.SetResourceReference(Border.BackgroundProperty,"HomeTilePaint");
            var footer=new DockPanel{Margin=new Thickness(9,8,7,5)};
            var add=new TextBlock{Text="＋",HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(add,Dock.Right);
            footer.Children.Add(add);footer.Children.Add(new TextBlock{Text=label,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold});
            content.Children.Add(preview);content.Children.Add(footer);
            var button=new Button{Content=content,Tag=row.Key,Margin=new Thickness(0,0,12,12),Padding=new Thickness(6),Style=(Style)FindResource("HomeTile"),HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=TranslateStudio("Выбрать в редакторе без применения к рабочему столу")};
            button.SetResourceReference(BackgroundProperty,"HomeCardPaint");AutomationProperties.SetName(button,label+" · "+TranslateStudio("Открыть редактор"));
            button.Click+=(_,_)=>SelectDraftItem(row);WidgetCatalogTiles.Children.Add(button);
        }
        WidgetCatalogEmpty.Visibility=WidgetCatalogTiles.Children.Count==0?Visibility.Visible:Visibility.Collapsed;
    }

    private static BitmapImage LoadTemplateArt(string id,int maxWidth)
    {
        var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.UriSource=new Uri("pack://application:,,,/Nexora;component/Assets/Aurora/"+id+".png");
        bitmap.DecodePixelWidth=maxWidth;bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.EndInit();bitmap.Freeze();return bitmap;
    }
    private void RenderWidgetReferenceTemplates()
    {
        if(WidgetTemplateChoices.Children.Count==0)
            foreach(var t in LayoutChoices)
            {
                if(!widgetThumbs.TryGetValue(t.Id,out var art))widgetThumbs[t.Id]=art=LoadTemplateArt(t.Id,200);
                var content=new StackPanel();content.Children.Add(new Image{Source=art,Height=84,Stretch=Stretch.UniformToFill});
                content.Children.Add(new TextBlock{Text=t.Title,FontWeight=FontWeights.SemiBold,Margin=new Thickness(3,5,3,2),TextTrimming=TextTrimming.CharacterEllipsis});
                var pick=new Button{Content=content,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(3),
                    Margin=new Thickness(0,0,8,5),Tag=t.Id};AutomationProperties.SetName(pick,t.Title);
                pick.Click+=(_,_)=>{currentLayoutChoice=t;RenderWidgetReferenceTemplates();};WidgetTemplateChoices.Children.Add(pick);
            }
        foreach(var pick in WidgetTemplateChoices.Children.OfType<Button>())pick.SetResourceReference(BorderBrushProperty,
            Equals(pick.Tag,currentLayoutChoice.Id)?"Accent":"Divider");
        if(widgetStageArtId!=currentLayoutChoice.Id)
        {
            widgetStageBrush=new ImageBrush(LoadTemplateArt(currentLayoutChoice.Id,1100)){Stretch=Stretch.UniformToFill};widgetStageBrush.Freeze();
            widgetStageArtId=currentLayoutChoice.Id;
        }
        WidgetTemplateCanvas.Background=SystemParameters.HighContrast?SystemColors.WindowBrush:widgetStageBrush;
        int displayIndex=Array.FindIndex(Forms.Screen.AllScreens,s=>s.DeviceName==TargetTemplateDisplay);
        WidgetTemplateHint.Text=displayIndex<0?TranslateStudio("Сначала выбери доступный экран в редакторе."):
            TranslateStudio("Экран")+" "+(displayIndex+1)+". "+TranslateStudio("Изменится только черновик этого экрана. Другие экраны, обои и рабочий стол не изменятся.");
        WidgetTemplateUse.IsEnabled=!safeMode&&!readOnly&&TargetTemplateDisplay!=null&&DesktopWidgetControls.IsEnabled;
        WidgetTemplateUndo.IsEnabled=MatchesAppliedTemplate;
        WidgetTemplateGuides.Content=PreviewSnapshot(false);
        DrawTemplateStage();
    }
    private void ReferenceTemplateResized(object sender,SizeChangedEventArgs e){if(WidgetTemplatePage?.IsVisible==true)DrawTemplateStage();}
    private void DrawTemplateStage()
    {
        var stage=WidgetTemplateCanvas;stage.Children.Clear();
        double width=stage.ActualWidth,height=stage.ActualHeight;
        if(width<20 || height<20)return;
        var layer=new Canvas{IsHitTestVisible=false,ClipToBounds=true};stage.Children.Add(layer);
        foreach(var pos in currentLayoutChoice.Places)
        {
            var row=mapRows.FirstOrDefault(x=>x.Kind==pos.Kind && x.Slot==0);
            if(row==null)continue;
            var size=DesktopWidgetLayout.CardSize(row.Kind);double factor=Math.Clamp(width/1000,.47,1.30);
            double w=Math.Min(width,size.Width*factor),h=Math.Min(height,size.Height*factor);
            var card=new Border{Width=w,Height=h,CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),Child=BuildWidgetDraft(row,TranslateStudio(CatalogLabel(row)),factor,w)};
            if(row.Kind=="clock" && !SystemParameters.HighContrast && card.Child is DraftWidgetView clock)
            {
                card.BorderThickness=new Thickness(0);card.Background=Brushes.Transparent;
                clock.Value.FontSize=51*factor;clock.Value.Foreground=Brushes.White;clock.Source.Foreground=Brushes.White;
                clock.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=4,ShadowDepth=1,Opacity=.85};
            }else{
                card.SetResourceReference(Border.BackgroundProperty,"Panel");card.SetResourceReference(Border.BorderBrushProperty,"Divider");
                if(row.Kind=="summary"){
                    // Same stored placement; only the schematic's rendering weight changes.
                    card.Background=Brushes.Transparent;card.BorderThickness=new Thickness(0);
                    card.Child=new Viewbox { Stretch=Stretch.Uniform,Child=new ContentControl{Content=PreviewSnapshot(),
                        ContentTemplate=(DataTemplate)FindResource("ReferencePreviewMetrics"),IsTabStop=false} };
                }
            }
            Canvas.SetLeft(card,(width-w)*pos.X/100);Canvas.SetTop(card,(height-h)*pos.Y/100);layer.Children.Add(card);
        }
    }

    private string? TargetTemplateDisplay=>MapScreen.SelectedItem as string;
    private static bool SameLayout(DesktopWidgetPlacement[] left,DesktopWidgetPlacement[] right)=>
        left.OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Slot).SequenceEqual(right.OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Slot));
    private static DesktopWidgetPlacement[]? MergeReferenceLayout(DesktopWidgetPlacement[] before,string display,DraftLayoutChoice choice)
    {
        if(!ValidDesktopWidgetLayout(before))return null;
        var retained=before.Where(p=>!string.Equals(display,p.Display,StringComparison.OrdinalIgnoreCase)).ToList();
        foreach(var p in choice.Places){
            int slot=Enumerable.Range(0,DesktopWidgetLayout.MaxCards).FirstOrDefault(i=>!retained.Any(r=>r.Kind==p.Kind&&r.Slot==i),-1);
            if(slot<0)return null;
            retained.Add(new DesktopWidgetPlacement(p.Kind,display,p.X,p.Y,Slot:slot));
        }
        var result=retained.ToArray();return ValidDesktopWidgetLayout(result)?result:null;
    }
    private bool MatchesAppliedTemplate=>!safeMode&&!readOnly&&appliedReferenceLayout!=null&&beforeReferenceLayout!=null&&DesktopWidgetDraft().SequenceEqual(appliedReferenceLayout);
    private void UseReferenceWidgetTemplate(object sender,RoutedEventArgs e)
    {
        if(!WidgetTemplatePage.IsVisible||safeMode||readOnly||!DesktopWidgetControls.IsEnabled||TargetTemplateDisplay is not {Length:>0} display)return;
        var original=DesktopWidgetDraft();var next=MergeReferenceLayout(original,display,currentLayoutChoice);
        if(next==null){WidgetTemplateHint.Text=TranslateStudio("Шаблон превышает лимит или текущая раскладка недоступна. Черновик не изменён.");return;}
        if(SameLayout(original,next))return;
        beforeReferenceLayout=original;LoadMapDraft(next);
        appliedReferenceLayout=DesktopWidgetDraft();WidgetTemplateUndo.IsEnabled=MatchesAppliedTemplate;
        WidgetTemplateHint.Text=TranslateStudio("Шаблон в черновике. Открой редактор, чтобы проверить и применить раскладку отдельно.");
    }
    private void UndoReferenceWidgetTemplate(object sender,RoutedEventArgs e)
    {
        if(!WidgetTemplatePage.IsVisible||!DesktopWidgetControls.IsEnabled||!MatchesAppliedTemplate||beforeReferenceLayout==null)return;
        LoadMapDraft(beforeReferenceLayout);beforeReferenceLayout=null;appliedReferenceLayout=null;RenderWidgetReferenceTemplates();
    }
    private void OpenPrivateBoardCard(object sender,RoutedEventArgs e)
    {
        if(!PrivacyContent.IsVisible||noteConfirmationOpen)return;
        bool tasks=sender==PrivacyTasksBoard;
        SelectWidgetPane(BoardTab,new RoutedEventArgs());UpdateLayout();
        FrameworkElement target=tasks?(ChecklistTile==null?AddChecklistWidget:ChecklistPrivacy):WidgetNotePrivacy;
        target.BringIntoView();target.Focus();
    }
}
