using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;
public partial class MainWindow
{
    private int careRoute=29;
    private void OpenCareRoute(object sender,RoutedEventArgs e)
    {
        if(sender is Button {Tag:string id} && int.TryParse(id,out int route))SelectCareRoute(route);
    }
    private void SelectCareRoute(int route)
    {
        if(route is <29 or >32 || !SystemCarePage.IsVisible || (route!=careRoute && (cacheCareBusy || diskScan!=null || binActive)))return;
        if(route!=careRoute){PermitCache.IsChecked=false;ClearCareFileDetail();}
        careRoute=route;
        CareOverviewGrid.Visibility=CareFolderPane.Visibility=CareToolsPane.Visibility=route==29?Visibility.Visible:Visibility.Collapsed;
        CareAnalysisPane.Visibility=route==30?Visibility.Visible:Visibility.Collapsed;
        CareFilesPane.Visibility=route==31?Visibility.Visible:Visibility.Collapsed;
        CareHistoryPane.Visibility=route==32?Visibility.Visible:Visibility.Collapsed;
        CareSharedFeedback.Visibility=route!=32 || cacheCareBusy?Visibility.Visible:Visibility.Collapsed;
        if(route==32)CareHistoryDetails.IsExpanded=true;
        var (title,subtitle)=route switch {
            30=>("Результаты анализа","Выбери категории. Построение плана не изменяет файлы."),
            31=>("Файлы в плане","Проверь список и исключи файлы перед подтверждением."),
            32=>("История очистки","Фактические итоги отдельно от оценки."),
            _=>("Очистка","Хранилище NEXORA: анализ и безопасная очистка.")};
        PageTitle.Text=TranslateStudio(title);PageSubtitle.Text=TranslateStudio(subtitle);
        foreach(var b in CareRouteTabs.Children.OfType<Button>()){
            bool selected=Equals(b.Tag,route.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if(selected)b.SetResourceReference(BorderBrushProperty,"Accent");
            b.SetResourceReference(ForegroundProperty,selected?"Ink":"Muted");b.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
            if(!selected)b.BorderBrush=System.Windows.Media.Brushes.Transparent;
        }
        SetDiskScanControls();PageScroll.ScrollToTop();
    }
    private CareRegistry.Batch? displayedCareBreakdown;
    private void RefreshCareBreakdown()
    {
        if(CareCategoryBreakdown==null || ReferenceEquals(cachePlan,displayedCareBreakdown))return;
        displayedCareBreakdown=cachePlan;
        CareCategoryBreakdown.ItemsSource=cachePlan?.Categories.Select(c=>new {Title=CareRegistry.Labels[c.Index],Count=c.Files.ToString("N0"),Size=CareVolume(c.LogicalBytes), State=TranslateStudio(c.Limited?"Проверено частично":"Проверено")}).ToArray();
        CareCategoryBreakdown.Visibility=(cachePlan?.Categories.Count??0)>0?Visibility.Visible:Visibility.Collapsed;
    }
    private void RefreshCareRouteControls()
    {
        if(CareRouteTabs==null || CareFilesPane==null || CachePlanItems==null || CareSharedFeedback==null)return;
        RefreshCareBreakdown();
        CareRouteTabs.IsEnabled=!cacheCareBusy && diskScan==null && !binActive;
        CareInspectFiles.IsEnabled=CareRouteTabs.IsEnabled;
        CareFilesEmpty.Visibility=CachePlanItems.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        if(cacheCareBusy)CareSharedFeedback.Visibility=Visibility.Visible;
        else CareSharedFeedback.Visibility=careRoute!=32?Visibility.Visible:Visibility.Collapsed;
        RefreshCarePlanReview();
    }
    private void CareFileSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(PermitCache!=null)PermitCache.IsChecked=false;
        ClearCareFileDetail();if(CareFileDetails!=null)CareFileDetails.IsEnabled=MayShowCareFileDetail;
        RefreshCarePlanReview();
    }
    private bool MayShowCareFileDetail=>careRoute==31&&CareFilesPane.IsVisible&&IsVisible&&WindowState!=WindowState.Minimized&&!desktopSessionLocked&&!gaming&&cachePlan!=null&&!cacheCareBusy&&CachePlanItems.SelectedItems.Count==1&&CachePlanItems.SelectedItem is PlanRow;
    private void ClearCareFileDetail()
    {
        if(CareFileDetails==null)return;
        CareFileDetails.IsExpanded=false;CareFileDetailValue.Text="";CareFileDetails.IsEnabled=false;
    }
    private void InspectCareDetail(object sender,RoutedEventArgs e)
    {
        if(!MayShowCareFileDetail||CachePlanItems.SelectedItem is not PlanRow row){ClearCareFileDetail();return;}
        CareFileDetailValue.Text=row.Name;
    }
    private void CloseCareDetail(object sender,RoutedEventArgs e){if(CareFileDetailValue!=null)CareFileDetailValue.Text="";}
}
