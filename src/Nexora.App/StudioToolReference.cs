using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private int toolRoute;
    private static readonly (int Id,string Title,string Description,string Glyph)[] LocalTools=[
        (59,"Таймер","Локальный обратный отсчёт без звука.","M12 3V1 M8 1H16 M12 7V12L16 14 M12 3A9 9 0 1 1 11.99 3"),
        (61,"Заметки","Одна локальная заметка с отдельным разрешением на показ.","M5 3H15L20 8V21H5Z M15 3V8H20 M8 12H16 M8 16H14"),
        (1,"Календарь","Открыть календарь на доске Studio.","M3 5H21V21H3Z M3 9H21 M7 2V7 M17 2V7"),
        (2,"Список дел","Открыть управление локальным списком без раскрытия его содержимого.","M2 5L4 7L7 3 M9 5H21 M2 13L4 15L7 11 M9 13H21 M9 20H21")];
    private bool MayUseTool=>ready && ToolsPage.IsVisible && !safeMode && !readOnly && !desktopSessionLocked && !gaming && IsVisible && WindowState!=WindowState.Minimized;
    private void LayoutToolCatalog()
    {
        if(ToolCatalogue==null||!ToolCatalogue.IsVisible)return;
        double w=StudioClientWidth-Sidebar.ActualWidth-56;ToolCatalogue.Columns=w>=900?3:w>=530?2:1;
    }
    private void BuildToolCatalogue()
    {
        ToolCatalogue.Children.Clear();
        foreach(var item in LocalTools){
            var box=new StackPanel();var heading=new TextBlock{Text=TranslateStudio(item.Title),FontSize=17,FontWeight=FontWeights.SemiBold};box.Children.Add(heading);
            var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(item.Glyph),Width=25,Height=25,Stretch=Stretch.Uniform,StrokeThickness=1.5,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,14,0,9)};
            icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Accent");box.Children.Add(icon);
            var hint=new TextBlock{Text=TranslateStudio(item.Description),TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,12)};hint.SetResourceReference(ForegroundProperty,"Muted");box.Children.Add(hint);
            var open=new Button{Content=TranslateStudio("Открыть"),Tag=item.Id,HorizontalAlignment=HorizontalAlignment.Left};
            System.Windows.Automation.AutomationProperties.SetName(open,TranslateStudio(item.Title));open.Click+=OpenToolCatalogueEntry;box.Children.Add(open);
            ToolCatalogue.Children.Add(new Border{Style=(Style)FindResource("WorkspaceCard"),Margin=new Thickness(5,0,5,10),Child=box});
        }
        LayoutToolCatalog();
    }
    private void OpenToolCatalogueEntry(object sender,RoutedEventArgs e)
    {
        if(toolRoute!=53||!MayUseTool||sender is not Button {Tag:int id} b||!b.IsVisible)return;
        if(id is 59 or 61){SelectToolRoute(id);return;}
        if(id is not (1 or 2))return;
        SelectBaseStudioRoute(WidgetsNav);SelectWidgetPane(id==1?BoardTab:PrivacyTab,e);UpdateLayout();
        if(id==1)CalendarCard.BringIntoView();else PrivacyTasksBoard.BringIntoView();
    }
    private void ResetToolEditor()
    {
        if(ToolNoteSlot.Content!=null){
            PortableNoteActions.Children.Remove(ToolNoteToPreview);ToolNoteRouteActions.Children.Add(ToolNoteToPreview);
            ToolNoteSlot.Content=null;BoardNoteSlot.Content=PortableNoteEditor;
        }
        ToolNoteOpen.Visibility=Visibility.Visible;ToolNoteStatus.Text="";
    }
    private void LeaveToolReference()
    {
        if(toolRoute==0)return;
        toolRoute=0;ResetToolEditor();ToolCatalogue.Children.Clear();UpdateClockTimer();
    }
    private void SelectToolRoute(int id)
    {
        if(!ToolsPage.IsVisible||id is not (53 or 59 or 61))return;
        ResetToolEditor();toolRoute=id;
        ToolCatalogue.Visibility=ToolCatalogueBoundary.Visibility=id==53?Visibility.Visible:Visibility.Collapsed;
        ToolTimerPanel.Visibility=id==59?Visibility.Visible:Visibility.Collapsed;
        ToolNotePanel.Visibility=id==61?Visibility.Visible:Visibility.Collapsed;
        ToolCatalogueBack.Visibility=id==53?Visibility.Collapsed:Visibility.Visible;
        PageTitle.Text=TranslateStudio(id==53?"Инструменты":id==59?"Таймер":"Заметки");
        PageSubtitle.Text=TranslateStudio(id==53?"Быстрые утилиты Studio.":id==59?"Локальный обратный отсчёт.":"Локальные записи.");
        if(id==53)BuildToolCatalogue();RefreshToolReferenceAccess();UpdateClockTimer();PageScroll.ScrollToTop();
    }
    private void RefreshToolReferenceAccess()
    {
        if(toolRoute==0||ToolNoteOpen==null)return;
        bool usable=MayUseTool;
        ToolCatalogue.IsEnabled=ToolTimerPanel.IsEnabled=ToolNoteOpen.IsEnabled=ToolNoteToPreview.IsEnabled=usable;
        if(!usable)ResetToolEditor();
        if(toolRoute==59)UpdateClockTimer();
    }
    private void ReturnToolCatalog(object sender,RoutedEventArgs e)=>SelectToolRoute(53);
    private void OpenToolNoteEditor(object sender,RoutedEventArgs e)
    {
        if(sender!=ToolNoteOpen||toolRoute!=61||!MayUseTool||!ToolNoteOpen.IsVisible)return;
        LoadWidgetBoardForEditing();
        if(!widgetNoteAvailable||!EditLayout.IsEnabled){ToolNoteStatus.Text=TranslateStudio("Редактор недоступен. Исходная заметка не изменена.");return;}
        // Move the existing editor after an explicit click. There is only one draft, one privacy
        // toggle and one original stale-store check; no mirror, no persisted route or desktop grant.
        BoardNoteSlot.Content=null;ToolNoteSlot.Content=PortableNoteEditor;ToolNoteOpen.Visibility=Visibility.Collapsed;
        ToolNoteRouteActions.Children.Remove(ToolNoteToPreview);PortableNoteActions.Children.Add(ToolNoteToPreview);
        ToolNoteStatus.Text="";WidgetNotePrivacy.Focus();
    }
    private void OpenToolNotePreview(object sender,RoutedEventArgs e)
    {
        if(sender!=ToolNoteToPreview||toolRoute!=61||!MayUseTool||!ToolNoteToPreview.IsVisible)return;
        SelectBaseStudioRoute(WidgetsNav);SelectWidgetPane(PrivacyTab,e);
        OpenNoteReference(OpenAdvancedNotePreview,e); // No prepared text, publication or implicit permission.
    }
}
