using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Nexora.App;

public partial class MainWindow
{
    private int automationRoute;
    private readonly Dictionary<FrameworkElement,Visibility> automationHidden=new();
    private static readonly (int Id,string Name)[] AutomationAreas=[(47,"Сценарии"),(48,"Конструктор"),(49,"Напоминания"),(50,"Журнал")];
    private void HideAutomation(FrameworkElement e){automationHidden.TryAdd(e,e.Visibility);e.Visibility=Visibility.Collapsed;}
    private void RestoreAutomation(){foreach(var (e,v) in automationHidden)e.Visibility=v;automationHidden.Clear();}
    private void LeaveAutomationHub()
    {
        if(automationRoute==0)return;
        // The established handlers invalidate editing and review when their actual panels close.
        if(!workflowExecuting&&!workflowOwnRoute&&!workflowConfirming)WorkflowPanel.IsExpanded=false;SequenceCatalogPanel.IsExpanded=false;
        AutomationLocalNameRows.ItemsSource=null;automationRoute=0;StudioNavSelection.SetOwnsSubroute(ModesNav,false);RestoreAutomation();AutomationHub.Visibility=Visibility.Collapsed;AutomationSummaryRows.ItemsSource=null;
        AutomationHubTabs.Children.Clear();WorkflowLink.ClearValue(BackgroundProperty);
    }
    private void OpenAutomationEditor(object sender,RoutedEventArgs e)
    {
        if(AutomationHub.IsVisible&&automationRoute!=0)SetAutomationRoute(48);
    }
    private void SetAutomationRoute(int id)
    {
        if(!ModesPage.IsVisible||!AutomationAreas.Any(x=>x.Id==id)||((workflowExecuting||workflowConfirming)&&id!=48))return;
        if(automationRoute!=id){AutomationLocalNameRows.ItemsSource=null;if(id!=48)WorkflowPanel.IsExpanded=false;if(id!=49)SequenceCatalogPanel.IsExpanded=false;}
        LeaveProfileReference();RestoreAutomation();automationRoute=id;StudioNavSelection.SetOwnsSubroute(ModesNav,true);AutomationHub.Visibility=Visibility.Visible;WorkflowLink.SetResourceReference(BackgroundProperty,"ShellNavSelected");
        foreach(var element in ModesPage.Children.OfType<FrameworkElement>()){
            if(element==AutomationHub||id==48&&element==WorkflowCard||id==49&&element==SequenceCard)continue;
            HideAutomation(element);
        }
        if(id==48)WorkflowPanel.IsExpanded=true;
        if(id==49){
            // Present the original picker and original reminder controls, not copies of mutable state.
            SequenceCatalogPanel.IsExpanded=true;
            if(SequenceCard.Child is StackPanel owner)foreach(var e in owner.Children.OfType<FrameworkElement>())if(e!=SequenceCatalogPanel&&e!=SequencePreviewText.Parent&&e!=SequenceApply.Parent&&e!=SequenceStatus)HideAutomation(e);
            if(SequenceCatalogPanel.Content is StackPanel controls){
                bool reminders=false;
                foreach(var e in controls.Children.OfType<FrameworkElement>()){
                    if(e==ReminderScheduleCards)reminders=true;
                    if(!reminders&&e!=SequenceCatalogList&&e!=SequenceCatalogStatus)HideAutomation(e);
                }
            }
        }
        AutomationHubTabs.Children.Clear();foreach(var tab in AutomationAreas){
            var b=new Button{Content=TranslateStudio(tab.Name),Style=(Style)FindResource("StudioTab"),Tag=tab.Id};
            b.SetResourceReference(BorderBrushProperty,tab.Id==id?"Accent":"Ground");if(tab.Id==id)b.FontWeight=FontWeights.SemiBold;
            b.Click+=(_,_)=>SetAutomationRoute((int)b.Tag);AutomationHubTabs.Children.Add(b);
        }
        PageTitle.Text=TranslateStudio(id switch{47=>"Автоматизации",48=>"Конструктор сценария",49=>"Напоминания оформления",_=>"Журнал сценариев"});
        PageSubtitle.Text=TranslateStudio(id switch{47=>"Сохранённые последовательности и локальные команды.",48=>"Только допустимые действия. Сохранение не запускает сценарий.",49=>"Предпросмотр по локальному времени в открытой Studio.",_=>"Только результаты этой сессии."});
        AutomationTitle.Text=TranslateStudio(id switch{47=>"Мои сценарии",48=>"Локальный редактор",49=>"Расписание",_=>"История"});
        AutomationDetails.Text=TranslateStudio(id switch{47=>"Оформление и команды хранятся отдельно. Сведения ниже относятся только к уже открытым каталогам.",48=>"Собери шаги ниже. Перед выполнением проверь их и подтверди запуск.",49=>"Выбери последовательность и время. Открытие страницы не включает напоминания.",_=>"Команды и изменения оформления не выполняются при просмотре истории."});
        AutomationSummaryRows.ItemsSource=id==47?new[]{
            TranslateStudio("Локальные команды")+": "+(workflowBook==null?"—":WorkflowEntries.Count.ToString()),
            TranslateStudio("Сценарии оформления")+": "+(sequenceCatalogSnapshot==null?"—":sequenceCatalogSnapshot.Entries.Count.ToString())
        }:null;
        AutomationHistoryContents.Visibility=id==50?Visibility.Visible:Visibility.Collapsed;
        AutomationLocalNames.Visibility=id==47?Visibility.Visible:Visibility.Collapsed;RefreshReferenceHubPrivacy();
        AutomationEmptyState.Visibility=workflowHistory.Count==0&&sequenceHistory.Count==0?Visibility.Visible:Visibility.Collapsed;
        AutomationAction.Visibility=id is 47 or 50?Visibility.Visible:Visibility.Collapsed;
        PageScroll.ScrollToTop();
    }
}
