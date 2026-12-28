using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private int hubRoute;
    private readonly Dictionary<FrameworkElement,Visibility> hubHidden=new();
    private static readonly (int Id,string Name)[] AuroraAreas=[(33,"Обзор"),(36,"Команды"),(37,"Разрешения")],
        DeviceAreas=[(38,"Устройства"),(39,"Сопряжение"),(42,"Запросы")];
    private bool MayInspectReferenceCommand=>hubRoute==36&&HubSearchPanel.IsVisible&&!safeMode&&!readOnly&&!gaming&&!desktopSessionLocked&&WindowState!=WindowState.Minimized&&IsVisible;
    private sealed record RevealedHubCommand(string Phrase,string Summary,string ReviewLabel,Guid Revision);
    private sealed record HubFact(string Title,string Detail,string State)
    {
        public Visibility BadgeVisibility=>State.Length==0?Visibility.Collapsed:Visibility.Visible;
        public Visibility DetailVisibility=>Detail.Length==0?Visibility.Collapsed:Visibility.Visible;
    }
    private Panel? hubFormParent;
    private FrameworkElement? hubFormControl;
    private int hubFormIndex=-1;
    private void ClearHubNames()
    {
        if(HubLocalNameRows==null)return;
        HubLocalNameRows.ItemsSource=null;HubRevealedCommands.Visibility=Visibility.Collapsed;HubCommandEmpty.Visibility=Visibility.Collapsed;
        HubLocalNames.Content=TranslateStudio("Показать имена из открытого каталога");
        HubNamesCaption.Text=TranslateStudio("По умолчанию имена скрыты.");
    }
    private void ClearReferenceHubPrivate(){if(HubPhrase==null)return;HubPhrase.Clear();HubMatchText.Text="";ClearHubNames();}
    private void RestoreReferenceHubForm()
    {
        if(hubFormControl==null)return;
        HubFormSlot.Content=null;HubFormSlot.Visibility=Visibility.Collapsed;
        hubFormParent!.Children.Insert(Math.Clamp(hubFormIndex,0,hubFormParent.Children.Count),hubFormControl);
        hubFormControl=null;hubFormParent=null;hubFormIndex=-1;
    }
    private void PlaceReferenceHubForm(FrameworkElement control,Panel parent)
    {
        if(control.Parent!=parent||hubFormControl!=null)return;
        hubFormIndex=parent.Children.IndexOf(control);if(hubFormIndex<0)return;
        hubFormParent=parent;hubFormControl=control;parent.Children.Remove(control);
        HubFormSlot.Content=control;HubFormSlot.Visibility=Visibility.Visible;
    }
    private void PreviewRevealedHubCommand(object sender,RoutedEventArgs e)
    {
        // This is the existing local review route, not execution or a remote call.
        if(!MayInspectReferenceCommand||!HubRevealedCommands.IsVisible||
            sender is not Button {Tag:RevealedHubCommand row}||!HubLocalNameRows.Items.OfType<RevealedHubCommand>().Any(candidate=>ReferenceEquals(candidate,row))||workflowBook is not {} basis||basis.Revision!=row.Revision||
            basis.Match(row.Phrase) is not {} selected)return;
        if(!WorkflowCatalogCurrent()){ClearHubNames();return;}
        string phrase=selected.Phrase;Guid revision=basis.Revision;
        ModesNav.IsChecked=true;WorkflowPanel.IsExpanded=true;UpdateLayout();
        if(!CanEditWorkflow||workflowBook is not {} current||current.Revision!=revision||current.Match(phrase)==null)return;
        WorkflowCommandInput.Text=phrase;WorkflowReviewClicked(WorkflowReview,e);
        WorkflowReview.BringIntoView();
    }
    private void ClearHubMatch(object sender,TextChangedEventArgs e){if(HubMatchText!=null)HubMatchText.Text="";}
    private void RefreshReferenceHubPrivacy()
    {
        if(CareFileDetails!=null&&!MayShowCareFileDetail)ClearCareFileDetail();
        if(SettingsCategoryBody!=null)SettingsCategoryBody.IsEnabled=!desktopSessionLocked&&!gaming&&WindowState!=WindowState.Minimized;
        RefreshRgbAccess();RefreshProfileReferenceAccess();RefreshToolReferenceAccess();
        if(referenceMenusOpen){if(!MayInspectMenuReference)MenuReferenceQuery.Clear();RefreshMenuReference();}
        if(HubMatch!=null)HubMatch.IsEnabled=HubPhrase.IsEnabled=MayInspectReferenceCommand;
        if(!MayInspectReferenceCommand)ClearReferenceHubPrivate();
        if(AutomationLocalNameRows!=null && !MayReadOpenWorkflowNames)AutomationLocalNameRows.ItemsSource=null;
        if(HubLocalNames!=null){
            HubLocalNames.IsEnabled=MayInspectReferenceCommand && workflowBook!=null;
            if(HubRevealedCommands?.IsVisible==true&&(workflowBook is not {} current||HubLocalNameRows.Items.OfType<RevealedHubCommand>().Any(row=>row.Revision!=current.Revision)))ClearHubNames();
        }
        if(AutomationRevealNames!=null)AutomationRevealNames.IsEnabled=MayReadOpenWorkflowNames && (workflowBook!=null||sequenceCatalogSnapshot!=null);
    }
    private bool MayReadOpenWorkflowNames=>automationRoute==47 && AutomationLocalNames.IsVisible&&!safeMode&&!readOnly&&!desktopSessionLocked&&!gaming&&IsVisible&&WindowState!=WindowState.Minimized;
    private void RevealLoadedLocalNames(object sender,RoutedEventArgs e)
    {
        if(sender==HubLocalNames && MayInspectReferenceCommand && workflowBook is {} basis){
            if(HubRevealedCommands.IsVisible){ClearHubNames();return;}
            if(!WorkflowCatalogCurrent()||workflowBook?.Revision!=basis.Revision){ClearHubNames();return;}
            var rows=basis.Entries.Take(8).Select(x=>new RevealedHubCommand(x.Phrase,
                TranslateStudio("Шагов")+": "+x.Steps.Count,TranslateStudio("Предпросмотр")+": "+x.Phrase,basis.Revision)).ToArray();
            HubLocalNameRows.ItemsSource=rows;HubCommandEmpty.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
            HubRevealedCommands.Visibility=Visibility.Visible;HubLocalNames.Content=TranslateStudio("Скрыть имена");
            HubNamesCaption.Text=TranslateStudio(rows.Length==0?"Каталог открыт до скрытия, выхода или блокировки.":"Имена показаны до скрытия, выхода или блокировки.");
        }else if(sender==AutomationRevealNames && MayReadOpenWorkflowNames){
            AutomationLocalNameRows.ItemsSource=WorkflowEntries.Take(8).Select(x=>x.Phrase).Concat(sequenceCatalogSnapshot?.Entries.Take(8).Select(x=>x.Sequence.Name)??Enumerable.Empty<string>()).ToArray();
        }
    }
    private void MatchReferenceHubCommand(object sender,RoutedEventArgs e)
    {
        if(!MayInspectReferenceCommand)return;
        // An in-memory lookup only. Do not query another process or create a review/execution ticket.
        var match=workflowBook?.Match(HubPhrase.Text);
        HubMatchText.Text=workflowBook==null?TranslateStudio("Каталог ещё не загружен. Открой редактор для просмотра."):
            match==null?TranslateStudio("Совпадений нет. Ничего не выполнялось."):TranslateStudio("Точное совпадение. Шагов: ")+match.Steps.Count;
    }
    private void HubHide(FrameworkElement element)
    {
        hubHidden.TryAdd(element,element.Visibility);element.Visibility=Visibility.Collapsed;
    }
    private void RestoreHubChildren(){foreach(var (e,v) in hubHidden)e.Visibility=v;hubHidden.Clear();}
    private void LeaveReferenceHub()
    {
        if(hubRoute==0)return;
        // Leaving a subroute for the same Settings page can keep the WPF visual visible.
        // Explicitly dismiss private entry before restoring any layout; do not stop an owned Connect child.
        InvalidateAuroraProposal();AuroraProposalPanel.IsExpanded=false;ConnectPanel.IsExpanded=false;
        RestoreReferenceHubForm();
        hubRoute=0;StudioNavSelection.SetOwnsSubroute(SettingsNav,false);ClearReferenceHubPrivate();
        PageTitle.Text=TranslateStudio("Настройки");PageSubtitle.Text=TranslateStudio("Язык, плавность интерфейса и запуск приложения.");RestoreHubChildren();ReferenceHub.Visibility=Visibility.Collapsed;HubRows.ItemsSource=null;
        BindingOperations.ClearBinding(HubState,TextBlock.TextProperty);HubState.Text="";HubTabs.Children.Clear();
        AuroraLink.ClearValue(BackgroundProperty);DeviceLink.ClearValue(BackgroundProperty);
        LayoutStudioElements();
    }
    private void LayoutReferenceHub()
    {
        if(hubRoute==0)return;
        bool standalone=hubRoute is 36 or 37 or 42;
        bool wide=StudioClientWidth>=1020&&!standalone;
        HubSideColumn.Width=wide?new GridLength(1,GridUnitType.Star):new GridLength(0);
        Grid.SetRow(HubInspector,wide?0:1);Grid.SetColumn(HubInspector,wide?1:0);
        HubPrimary.Margin=new(0,0,wide?7:0,10);HubInspector.Margin=new(wide?7:0,0,0,10);
        HubInspector.Visibility=standalone?Visibility.Collapsed:Visibility.Visible;
        HubInlineConnection.Visibility=standalone?Visibility.Visible:Visibility.Collapsed;
        bool inlineFind=StudioClientWidth>=650;
        HubLocalNameRows.Tag=!inlineFind;
        HubCommandHeader.Visibility=inlineFind?Visibility.Visible:Visibility.Collapsed;
        HubFindColumn.Width=inlineFind?GridLength.Auto:new GridLength(0);
        Grid.SetColumn(HubMatch,inlineFind?1:0);Grid.SetRow(HubMatch,inlineFind?0:1);
        Grid.SetColumnSpan(HubPhrase,inlineFind?1:2);
        HubMatch.Margin=inlineFind?new Thickness(7,0,0,0):new Thickness(0,6,0,0);
        SettingsColumnsColumn.Width=new GridLength(0);
        Grid.SetColumn(SettingsColumnsRight,0);Grid.SetRow(SettingsColumnsRight,0);
        SettingsColumnsLeft.Margin=SettingsColumnsRight.Margin=new Thickness(0);
    }
    private void SetHubRoute(int id)
    {
        if(!SettingsPage.IsVisible||!AuroraAreas.Concat(DeviceAreas).Any(x=>x.Id==id))return;
        LeaveReferenceMenus();
        // Reselecting a route is also a revocation boundary, even when the Settings page stays visible.
        ClearReferenceHubPrivate();InvalidateAuroraProposal();AuroraProposalPanel.IsExpanded=false;ConnectPanel.IsExpanded=false;
        RestoreReferenceHubForm();RestoreHubChildren();
        bool aurora=id<38;hubRoute=id;StudioNavSelection.SetOwnsSubroute(SettingsNav,true);ReferenceHub.Visibility=Visibility.Visible;HubHide(SettingsHubBanner);
        var active=aurora?AuroraLink:DeviceLink;var other=aurora?DeviceLink:AuroraLink;
        active.SetResourceReference(BackgroundProperty,"ShellNavSelected");other.ClearValue(BackgroundProperty);
        bool showForm=id is 33 or 38 or 39;
        HubHide(SettingsColumnsGrid);
        if(showForm){
            var matching=aurora?SettingsColumnsRight:SettingsColumnsLeft;var keep=aurora?AuroraSettingsCard:ConnectSettingsCard;
            PlaceReferenceHubForm(keep,matching);
            if(!aurora){HubHide(IslandGuide);ConnectPanel.IsExpanded=true;}
        }
        HubTabs.Children.Clear();
        foreach(var tab in aurora?AuroraAreas:DeviceAreas){
            var b=new Button{Content=TranslateStudio(tab.Name),Style=(Style)FindResource("StudioTab"),Tag=tab.Id};
            b.SetResourceReference(BorderBrushProperty,tab.Id==id?"Accent":"Ground");if(tab.Id==id)b.FontWeight=FontWeights.SemiBold;
            b.Click+=(_,_)=>SetHubRoute((int)b.Tag);HubTabs.Children.Add(b);
        }
        var copy=id switch{
            33=>("Аврора","Локальный обмен с Aurora Desktop.","Локальный диалог","Подготовь одно предложение для Aurora. История чатов в NEXORA не сохраняется.","Подготовить предложение",
                new[]{"Предпросмотр не создаёт соединение.","Для передачи нужен одноразовый код из Aurora."}),
            36=>("Команды Авроры","Локальные сценарии, без голосового запуска.","Мои команды","Проверь точное совпадение с сохранённой фразой. Для выполнения всегда нужен отдельный просмотр и подтверждение.","Открыть редактор команд",Array.Empty<string>()),
            37=>("Разрешения Авроры","Условия обмена с Aurora Desktop.","Локальные возможности","Постоянного разрешения на передачу текста нет.","К локальному обмену",new[]{"Предложение текста — только после подтверждения.","Передача готового ответа — отдельное разрешение в Aurora.","Микрофон и управление системой в этом разделе не подключены."}),
            38=>("Устройства","NEXORA Connect · локальное управление.","Мои устройства","Studio не получает перечень сопряжённых телефонов. Проверка устройства выполняется в отдельном окне Connect.","Сопряжение",new[]{"Без запуска Connect сеть не открывается."}),
            39=>("Сопряжение телефона","QR и подтверждение доступны в проверенном Connect.","Новое приглашение","Открой Connect кнопкой ниже и следуй его мастеру. Код и QR здесь не генерируются и не копируются.","К параметрам запуска",new[]{"Проверка сертификата и подтверждение телефона остаются обязательными."}),
            _=>("Входящие запросы","Запросы обрабатывает отдельное окно Connect.","Запросы устройства","Количество ожидающих запросов в Studio недоступно. Нет данных не означает, что запросов нет.","К настройкам Connect",new[]{"Приглашение не выдаёт разрешения автоматически.","Предпросмотр оформления не применяет настройки."})
        };
        PageTitle.Text=TranslateStudio(copy.Item1);PageSubtitle.Text=TranslateStudio(copy.Item2);
        HubHeading.Text=TranslateStudio(copy.Item3);HubDescription.Text=TranslateStudio(copy.Item4);HubAction.Content=TranslateStudio(copy.Item5);
        HubFact Fact(string title,string detail="",string state="")=>new(TranslateStudio(title),detail.Length==0?"":TranslateStudio(detail),state.Length==0?"":TranslateStudio(state));
        HubRows.ItemsSource=id==37?new[]{
            Fact("Передача предложения","Предложение текста — только после подтверждения.","По подтверждению"),
            Fact("Готовый ответ Aurora","Передача готового ответа — отдельное разрешение в Aurora.","Отдельное разрешение"),
            Fact("Микрофон и управление системой","Микрофон и управление системой в этом разделе не подключены.","Недоступно")
        }:copy.Item6.Select(line=>Fact(line)).ToArray();
        BindingOperations.ClearBinding(HubAction,IsEnabledProperty);HubAction.IsEnabled=true;
        if(id==33)HubAction.SetBinding(IsEnabledProperty,new Binding("IsEnabled"){Source=AuroraProposalPanel});
        HubSearchPanel.Visibility=id==36?Visibility.Visible:Visibility.Collapsed;
        HubSideHeading.Text=TranslateStudio(aurora?"Локальный Bridge":"Подключение");
        HubState.SetBinding(TextBlock.TextProperty,new Binding("Text"){Source=aurora?AuroraProposalAvailability:ConnectAvailability});
        HubBoundary.Text=TranslateStudio(aurora?"Доступность канала не означает, что модель или голос подключены.":"Локальный мастер запускается вручную. Наличие сети или сопряжения не предполагается.");

        RefreshReferenceHubPrivacy();LayoutReferenceHub();PageScroll.ScrollToTop();
    }
    private void OpenReferenceHubAction(object sender,RoutedEventArgs e)
    {
        if(!ReferenceHub.IsVisible||sender!=HubAction||desktopSessionLocked||gaming)return;
        switch(hubRoute){
            case 33:
                if(AuroraProposalPanel.IsEnabled){AuroraProposalPanel.IsExpanded=true;AuroraProposalPanel.BringIntoView();}
                break;
            case 36:
                ModesNav.IsChecked=true;WorkflowPanel.IsExpanded=true;WorkflowPanel.BringIntoView();break;
            case 37:SetHubRoute(33);break;
            case 38:SetHubRoute(39);break;
            case 39:ConnectPanel.IsExpanded=true;ConnectPanel.BringIntoView();break;
            case 42:SetHubRoute(39);break;
        }
    }
}
