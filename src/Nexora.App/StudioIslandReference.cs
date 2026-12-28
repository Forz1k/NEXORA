using System.Windows;
using System.Windows.Controls;

namespace Nexora.App;

public partial class MainWindow
{
    private bool islandReferenceOpen;
    private void OpenIslandReference()
    {
        if(!SettingsPage.IsVisible||hubRoute!=0||referenceMenusOpen||desktopSessionLocked||gaming)return;
        // A guide to the existing native surface, not a second renderer or a permission to start Host.
        InvalidateAuroraProposal();AuroraProposalPanel.IsExpanded=false;ConnectPanel.IsExpanded=false;
        islandReferenceOpen=true;StudioNavSelection.SetOwnsSubroute(SettingsNav,true);
        IslandLink.SetResourceReference(BackgroundProperty,"ShellNavSelected");
        IslandReferencePage.Visibility=Visibility.Visible;SettingsHubBanner.Visibility=SettingsColumnsGrid.Visibility=Visibility.Collapsed;
        PageTitle.Text=TranslateStudio("NEXORA Island");
        PageSubtitle.Text=TranslateStudio("Режимы и управление нативной панелью. Изображения ниже — схемы, не рабочий стол.");
        IslandReferenceDetail.Text="";PageScroll.ScrollToTop();
    }
    private void LeaveIslandReference()
    {
        if(!islandReferenceOpen)return;
        islandReferenceOpen=false;StudioNavSelection.SetOwnsSubroute(SettingsNav,false);IslandLink.ClearValue(BackgroundProperty);
        IslandReferencePage.Visibility=Visibility.Collapsed;SettingsHubBanner.Visibility=SettingsColumnsGrid.Visibility=Visibility.Visible;
        IslandReferenceDetail.Text="";
        PageTitle.Text=TranslateStudio("Настройки");PageSubtitle.Text=TranslateStudio("Язык, плавность интерфейса и запуск приложения.");
    }
    private void OpenIslandOriginalGuide()
    {
        SelectBaseStudioRoute(SettingsNav);IslandGuide.IsExpanded=true;
        Dispatcher.BeginInvoke(()=>{if(IslandGuide.IsVisible){IslandGuide.BringIntoView();IslandGuide.Focus();}},System.Windows.Threading.DispatcherPriority.Loaded);
    }
    private void IslandReferenceAction(object sender,RoutedEventArgs e)
    {
        if(!islandReferenceOpen||!IslandReferencePage.IsVisible||desktopSessionLocked||gaming||WindowState==WindowState.Minimized||
           sender is not Button {IsVisible:true,Tag:string key})return;
        if(key=="guide"){OpenIslandOriginalGuide();return;}
        IslandReferenceDetail.Text=TranslateStudio(key switch{
            "expand"=>"Нажми заголовок нативного Island ещё раз, чтобы свернуть его. В режиме пропуска нажатий используй меню трея.",
            "timer"=>"В меню «Таймер» самого Island выбери длительность. Пауза, продолжение и отмена доступны только для запущенного отсчёта.",
            "media"=>"В сборке с поддержкой медиасессий источник выбирают в меню Island. Без источника нет команд воспроизведения. Studio не обращается к плееру.",
            _=>""});
        IslandReferenceDetail.BringIntoView();
    }
}
