using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Nexora.App;

public partial class MainWindow
{
    private bool referenceMenusOpen;
    private bool MayInspectMenuReference=>SettingsPage.IsVisible&&MenuReferencePage.IsVisible&&!desktopSessionLocked&&!gaming&&WindowState!=WindowState.Minimized;
    private void LeaveReferenceMenus()
    {
        if(!referenceMenusOpen)return;
        referenceMenusOpen=false;MenuReferencePage.Visibility=Visibility.Collapsed;MenuReferenceQuery.Clear();
        MenuReferenceRows.ItemsSource=null;MenuEventSummary.Text="";
        SettingsHubBanner.Visibility=SettingsColumnsGrid.Visibility=Visibility.Visible;
        PageTitle.Text=TranslateStudio("Настройки");PageSubtitle.Text=TranslateStudio("Язык, плавность интерфейса и запуск приложения.");
    }
    private void OpenReferenceMenus(object sender,RoutedEventArgs e)
    {
        if(!SettingsPage.IsVisible||hubRoute!=0||!MenuReferenceLink.IsVisible||desktopSessionLocked||gaming)return;
        // Entering an informational centre is not permission to send/receive, open a real tray or run its actions.
        InvalidateAuroraProposal();AuroraProposalPanel.IsExpanded=false;ConnectPanel.IsExpanded=false;
        referenceMenusOpen=true;MenuReferencePage.Visibility=Visibility.Visible;
        SettingsHubBanner.Visibility=SettingsColumnsGrid.Visibility=Visibility.Collapsed;
        PageTitle.Text=TranslateStudio("Меню и всплывающие панели");PageSubtitle.Text=TranslateStudio("Поиск по разделам, нативные меню и события Studio.");
        RefreshMenuReference();PageScroll.ScrollToTop();
    }
    private void BackFromReferenceMenus(object sender,RoutedEventArgs e)=>SelectBaseStudioRoute(SettingsNav);
    private void FilterMenuReference(object sender,TextChangedEventArgs e){if(referenceMenusOpen)RefreshMenuReference();}
    private void RefreshMenuReference()
    {
        if(!referenceMenusOpen||MenuReferenceRows==null)return;
        bool active=MayInspectMenuReference;MenuReferenceQuery.IsEnabled=active;
        var q=MenuReferenceQuery.Text.Trim();var rows=active?studioCommands.Where(x=>x.Route.IsEnabled&&
            (TranslateStudio(x.Label).Contains(q,StringComparison.OrdinalIgnoreCase)||x.Keywords.Contains(q,StringComparison.OrdinalIgnoreCase))).Take(3).ToArray():[];
        MenuReferenceRows.ItemsSource=rows;MenuReferenceEmpty.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        MenuEventSummary.Text=active?TranslateStudio("События этой сессии")+": "+sessionNotices.Count:"—";
    }
    private void ReferenceMenuNavigate(object sender,RoutedEventArgs e)
    {
        if(!MayInspectMenuReference||sender is not Button {DataContext:StudioCommand c,Tag:RadioButton route}||
            c.Route!=route||!route.IsEnabled||!MenuReferenceRows.Items.Contains(c))return;
        if(route==SettingsNav)BackFromReferenceMenus(sender,e);else SelectBaseStudioRoute(route);
    }
    private void ReferenceMenuAction(object sender,RoutedEventArgs e)
    {
        if(!MayInspectMenuReference||sender is not Button b||!b.IsVisible)return;
        switch(b.Tag){
            case "search":OpenStudioSearch(StudioSearchButton,e);break;
            case "activity":if(!ActivityPanel.IsVisible)ToggleActivityPanel(ActivityButton,e);break;
            case "island":SelectBaseStudioRoute(SettingsNav);OpenModuleShortcut(IslandLink,e);break;
            case "resources":DiagnosticsNav.IsChecked=true;SelectMonitorReference(MonitorRouteSelf,e);break;
        }
    }
}
