using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private int automationRoute;
    private sealed record AutomationCatalogRow(string Title,string Detail,string State);
    private WorkflowCatalogSnapshot? automationNamesWorkflow;
    private SequenceCatalogSnapshot? automationNamesSequence;
    private bool automationNamesRevealed;
    private void ClearAutomationNames()
    {
        if(AutomationLocalNameRows==null)return;
        automationNamesRevealed=false;automationNamesWorkflow=null;automationNamesSequence=null;
        AutomationLocalNameRows.ItemsSource=null;AutomationNamesTable.Visibility=Visibility.Collapsed;
        AutomationNamesEmpty.Visibility=Visibility.Collapsed;
        AutomationRevealNames.Content=TranslateStudio("Показать имена из открытого каталога");
        AutomationNamesCaption.Text=TranslateStudio("По умолчанию имена скрыты. Сведения только из открытых каталогов.");
    }
    private void RefreshAutomationCatalogPresentation()
    {
        if(AutomationSummaryRows==null||automationRoute!=47)return;
        AutomationCatalogRow Row(string title,int? count)=>new(TranslateStudio(title),
            count.HasValue?count.Value.ToString():"—",
            TranslateStudio(count.HasValue?"Каталог открыт":"Не загружен или недоступен"));
        AutomationSummaryRows.ItemsSource=new[]{Row("Локальные команды",workflowBook?.Entries.Count),
            Row("Сценарии оформления",sequenceCatalogSnapshot?.Entries.Count)};
        RefreshAutomationNamesAccess();
    }
    private void RefreshAutomationNamesAccess()
    {
        if(AutomationRevealNames==null)return;
        if(!MayReadOpenWorkflowNames||automationNamesRevealed&&(!ReferenceEquals(automationNamesWorkflow,workflowBook)||
            !ReferenceEquals(automationNamesSequence,sequenceCatalogSnapshot)))ClearAutomationNames();
        AutomationRevealNames.IsEnabled=MayReadOpenWorkflowNames&&(workflowBook!=null||sequenceCatalogSnapshot!=null);
    }
    private void RevealAutomationNames()
    {
        if(!MayReadOpenWorkflowNames||!AutomationRevealNames.IsEnabled)return;
        if(automationNamesRevealed){ClearAutomationNames();return;}
        // Use only snapshots already in memory. No catalog reads, scheduling,
        // launch, review ticket, execution, or write on this surface.
        automationNamesWorkflow=workflowBook;automationNamesSequence=sequenceCatalogSnapshot;
        var rows=WorkflowEntries.Take(8).Select(x=>new AutomationCatalogRow(x.Phrase,TranslateStudio("Локальные команды"),
            x.Steps.Count.ToString())).Concat(sequenceCatalogSnapshot?.Entries.Take(8).Select(x=>new AutomationCatalogRow(x.Sequence.Name,
            TranslateStudio("Сценарии оформления"),x.Sequence.Steps.Count.ToString()))??Enumerable.Empty<AutomationCatalogRow>()).ToArray();
        automationNamesRevealed=true;AutomationLocalNameRows.ItemsSource=rows;AutomationNamesTable.Visibility=Visibility.Visible;
        AutomationNamesEmpty.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        AutomationRevealNames.Content=TranslateStudio("Скрыть имена");
        // Preserve the established bounded 8+8 preview cap and tell the user.
        AutomationNamesCaption.Text=TranslateStudio("Имена показаны до скрытия, выхода или блокировки. До 8 на каталог.");
    }
    private void LayoutAutomationReference()
    {
        if(AutomationSummaryRows==null)return;
        bool inline=StudioClientWidth>=650;
        AutomationSummaryRows.Tag=AutomationLocalNameRows.Tag=!inline;
        AutomationCatalogHeader.Visibility=AutomationNamesHeader.Visibility=inline?Visibility.Visible:Visibility.Collapsed;
        LayoutWorkflowEditor();
        LayoutReminderReference();
    }
    private void LayoutReminderReference()
    {
        if(ReminderScheduleCards==null)return;
        bool route=automationRoute==49,wide=StudioClientWidth>=1190,inline=route&&StudioClientWidth>=900;
        var cardStyle=(Style)FindResource(route?"WorkspaceCard":"Card");if(SequenceCard.Style!=cardStyle)SequenceCard.Style=cardStyle;
        ReminderDailyColumn.Width=wide?new GridLength(1,GridUnitType.Star):new GridLength(0);
        Grid.SetRow(ReminderDailyCard,wide?0:1);Grid.SetColumn(ReminderDailyCard,wide?1:0);
        ReminderOnceCard.Margin=new Thickness(0,0,wide?7:0,0);
        ReminderDailyCard.Margin=wide?new Thickness(7,0,0,0):new Thickness(0,14,0,0);
        ReminderPickerColumn.Width=inline?new GridLength(320):new GridLength(0);
        Grid.SetColumn(SequenceCatalogList,inline?1:0);Grid.SetRow(SequenceCatalogList,route&&!inline?1:0);
        SequenceCatalogList.Margin=new Thickness(0,route&&!inline?7:0,0,0);
        ReminderPickerLabel.Visibility=ReminderRouteIntro.Visibility=route?Visibility.Visible:Visibility.Collapsed;
        SequenceCatalogHeading.Text=TranslateStudio(route?"Расписание":"Сохранённые сценарии");
        if(route){SequenceCatalogHeading.FontSize=17;SequenceCatalogHeading.FontWeight=FontWeights.SemiBold;}
        else{SequenceCatalogHeading.ClearValue(TextBlock.FontSizeProperty);SequenceCatalogHeading.ClearValue(TextBlock.FontWeightProperty);}
        UpdateReminderPreviewPresentation();
    }
    private void UpdateReminderPreviewPresentation()
    {
        // 049 must show the very same before/steps/after card that the original
        // sequence editor prepares. A disabled action is not a review receipt.
        if(SequencePreviewCard!=null)SequencePreviewCard.Visibility=automationRoute!=49||sequenceOffer!=null?Visibility.Visible:Visibility.Collapsed;
    }
    private void AbandonReminderRoutePreview()
    {
        // Navigation invalidates an unconfirmed review, never a waiting rule.
        if(automationRoute==49&&(reminderPreviewOrigin!=null||dailyPreviewOrigin!=null))ClearSequenceOfferAndRefresh();
    }
    private bool OpenReminderReviewSurface()
    {
        ModesNav.IsChecked=true;
        // IsChecked can already be true for another subroute with hidden controls.
        // Use the ordinary guarded route only if the existing card is hidden.
        if(ModesPage.IsVisible&&!SequenceCard.IsVisible)SetAutomationRoute(49);
        if(!CanEditSequence||!SequenceCard.IsVisible||!SequenceCatalogPanel.IsVisible)return false;
        SequenceCatalogPanel.IsExpanded=true;
        return SequenceCatalogPanel.IsExpanded;
    }
    private void RefreshAutomationHistoryPresentation()
    {
        if(automationRoute!=50||AutomationEmptyState==null)return;
        bool empty=workflowHistory.Count==0&&sequenceHistory.Count==0;
        AutomationEmptyState.Visibility=empty?Visibility.Visible:Visibility.Collapsed;
        AutomationRealHistory.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
        AutomationDetails.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
    }
    private void OpenAutomationList(object sender,RoutedEventArgs e)
    {
        if(AutomationHub.IsVisible&&automationRoute==50)SetAutomationRoute(47);
    }
    private readonly Dictionary<FrameworkElement,Visibility> automationHidden=new();
    private static readonly (int Id,string Name)[] AutomationAreas=[(47,"Сценарии"),(48,"Конструктор"),(49,"Напоминания"),(50,"Журнал")];
    private void HideAutomation(FrameworkElement e){automationHidden.TryAdd(e,e.Visibility);e.Visibility=Visibility.Collapsed;}
    private void RestoreAutomation(){foreach(var (e,v) in automationHidden)e.Visibility=v;automationHidden.Clear();}
    private void LeaveAutomationHub()
    {
        if(automationRoute==0)return;
        // The established handlers invalidate editing and review when their actual panels close.
        AbandonReminderRoutePreview();
        if(!workflowExecuting&&!workflowOwnRoute&&!workflowConfirming)WorkflowPanel.IsExpanded=false;SequenceCatalogPanel.IsExpanded=false;
        WorkflowCatalogDisclosure.IsExpanded=true;
        ClearAutomationNames();automationRoute=0;StudioNavSelection.SetOwnsSubroute(ModesNav,false);RestoreAutomation();AutomationHub.Visibility=Visibility.Collapsed;AutomationSummaryRows.ItemsSource=null;
        AutomationHubTabs.Children.Clear();WorkflowLink.ClearValue(BackgroundProperty);LayoutAutomationReference();
    }
    private void OpenAutomationEditor(object sender,RoutedEventArgs e)
    {
        if(AutomationHub.IsVisible&&automationRoute==47)SetAutomationRoute(48);
    }
    private void SetAutomationRoute(int id)
    {
        if(!ModesPage.IsVisible||!AutomationAreas.Any(x=>x.Id==id)||((workflowExecuting||workflowConfirming)&&id!=48))return;
        ClearAutomationNames();
        if(automationRoute!=id){
            AbandonReminderRoutePreview();
            if(id!=48){WorkflowPanel.IsExpanded=false;WorkflowCatalogDisclosure.IsExpanded=true;}
            if(id!=49)SequenceCatalogPanel.IsExpanded=false;
            if(id==48)WorkflowCatalogDisclosure.IsExpanded=false;
        }
        LeaveProfileReference();RestoreAutomation();automationRoute=id;StudioNavSelection.SetOwnsSubroute(ModesNav,true);AutomationHub.Visibility=Visibility.Visible;WorkflowLink.SetResourceReference(BackgroundProperty,"ShellNavSelected");
        foreach(var element in ModesPage.Children.OfType<FrameworkElement>()){
            if(element==AutomationHub||id==48&&element==WorkflowCard||id==49&&element==SequenceCard)continue;
            HideAutomation(element);
        }
        if(id==48)WorkflowPanel.IsExpanded=true;
        if(id==49){
            // Present the original picker and original reminder controls, not copies of mutable state.
            SequenceCatalogPanel.IsExpanded=true;
            if(SequenceCard.Child is StackPanel owner)foreach(var e in owner.Children.OfType<FrameworkElement>())if(e!=SequenceCatalogPanel&&e!=SequencePreviewCard&&e!=SequenceApply.Parent&&e!=SequenceStatus)HideAutomation(e);
            if(SequenceCatalogPanel.Content is StackPanel controls){
                bool reminders=false;
                foreach(var e in controls.Children.OfType<FrameworkElement>()){
                    if(e==ReminderScheduleCards)reminders=true;
                    if(!reminders&&e!=SequenceCatalogPickerRow&&e!=ReminderRouteIntro&&e!=SequenceCatalogStatus)HideAutomation(e);
                }
            }
        }
        AutomationHubTabs.Children.Clear();foreach(var tab in AutomationAreas){
            var b=new Button{Content=TranslateStudio(tab.Name),Style=(Style)FindResource("StudioTab"),Tag=tab.Id};
            b.SetResourceReference(BorderBrushProperty,tab.Id==id?"Accent":"Ground");if(tab.Id==id)b.FontWeight=FontWeights.SemiBold;
            b.Click+=(_,_)=>SetAutomationRoute((int)b.Tag);AutomationHubTabs.Children.Add(b);
        }
        RefreshAutomationOverview();
        PageTitle.Text=TranslateStudio(id switch{47=>"Автоматизации",48=>"Конструктор сценария",49=>"Напоминания оформления",_=>"Журнал сценариев"});
        PageSubtitle.Text=TranslateStudio(id switch{47=>"Сохранённые последовательности и локальные команды.",48=>"Только допустимые действия. Сохранение не запускает сценарий.",49=>"Предпросмотр по локальному времени в открытой Studio.",_=>"Только результаты этой сессии."});
        AutomationTitle.Text=TranslateStudio(id switch{47=>"Мои сценарии",48=>"Локальный редактор",49=>"Расписание",_=>"История"});
        AutomationDetails.Text=TranslateStudio(id switch{47=>"Оформление и команды хранятся отдельно. Сведения ниже относятся только к уже открытым каталогам.",48=>"Собери шаги ниже. Перед выполнением проверь их и подтверди запуск.",49=>"Выбери последовательность и время. Открытие страницы не включает напоминания.",_=>"Команды и изменения оформления не выполняются при просмотре истории."});
        AutomationSummary.Visibility=id is 48 or 49?Visibility.Collapsed:Visibility.Visible;
        AutomationCatalogContents.Visibility=id==47?Visibility.Visible:Visibility.Collapsed;
        AutomationHistoryContents.Visibility=id==50?Visibility.Visible:Visibility.Collapsed;
        AutomationLocalNames.Visibility=id==47?Visibility.Visible:Visibility.Collapsed;
        if(id==47)RefreshAutomationCatalogPresentation();else AutomationSummaryRows.ItemsSource=null;
        AutomationDetails.Visibility=id==49?Visibility.Visible:Visibility.Collapsed;
        RefreshAutomationHistoryPresentation();RefreshReferenceHubPrivacy();LayoutAutomationReference();
        PageScroll.ScrollToTop();
    }
}
