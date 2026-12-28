using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private WorkflowCatalog? workflowCatalog;
    private WorkflowCatalogSnapshot? workflowBook;
    private IReadOnlyList<LocalWorkflow> WorkflowEntries=>workflowBook?.Entries??(IReadOnlyList<LocalWorkflow>)[];
    private CatalogOutcome workflowCatalogStatus=CatalogOutcome.Unavailable;
    private readonly List<WorkflowStep> workflowDraft=[];
    private sealed record WorkflowStepPresentation(int Index,string Label,string Kind)
    {
        public string Text=>$"{Index}. {Label}";
        public override string ToString()=>Text;
    }
    private void LayoutWorkflowEditor()
    {
        if(WorkflowEditorGrid==null)return;
        bool visual=automationRoute==48,wide=visual&&StudioClientWidth>=1190;
        WorkflowCheckColumn.Width=wide?new GridLength(1,GridUnitType.Star):new GridLength(0);
        Grid.SetRow(WorkflowCheckCard,wide?0:1);Grid.SetColumn(WorkflowCheckCard,wide?1:0);
        WorkflowEditorPrimary.Margin=new Thickness(0,0,wide?7:0,0);
        WorkflowCheckCard.Margin=wide?new Thickness(7,0,0,0):new Thickness(0,visual?8:0,0,0);
        WorkflowCheckCard.Padding=new Thickness(visual?14:0);WorkflowCheckCard.BorderThickness=new Thickness(visual?1:0);
        WorkflowCheckCard.CornerRadius=new CornerRadius(8);WorkflowCheckCard.SetResourceReference(Border.BorderBrushProperty,"Divider");
        if(visual)WorkflowCheckCard.SetResourceReference(Border.BackgroundProperty,"Panel");else WorkflowCheckCard.Background=null;
        WorkflowCheckHeading.Visibility=visual?Visibility.Visible:Visibility.Collapsed;
        bool inline=visual&&StudioClientWidth>=900;
        WorkflowPowerColumn.Width=inline?new GridLength(1,GridUnitType.Star):new GridLength(0);
        Grid.SetRow(WorkflowPowerField,inline?0:1);Grid.SetColumn(WorkflowPowerField,inline?1:0);
        WorkflowPhraseField.Margin=new Thickness(0,0,inline?7:0,0);
        WorkflowPowerField.Margin=new Thickness(inline?7:0,0,0,0);
        var rowHeight=wide?74.0:58.0;var rowMargin=new Thickness(0,0,0,wide?18:8);
        if(!Equals(WorkflowDraftSteps.Resources["WorkflowChainRowHeight"],rowHeight))WorkflowDraftSteps.Resources["WorkflowChainRowHeight"]=rowHeight;
        if(!Equals(WorkflowDraftSteps.Resources["WorkflowChainRowMargin"],rowMargin))WorkflowDraftSteps.Resources["WorkflowChainRowMargin"]=rowMargin;
        var cardStyle=(Style)FindResource(visual?"WorkspaceCard":"Card");if(WorkflowCard.Style!=cardStyle)WorkflowCard.Style=cardStyle;
        WorkflowDraftSteps.Tag=visual;
        WorkflowDraftSteps.MaxHeight=visual?double.PositiveInfinity:170;
        WorkflowDraftSteps.SetResourceReference(Control.BackgroundProperty,visual?"Panel":"Ground");
        WorkflowDraftSteps.BorderThickness=new Thickness(visual?0:1);
    }
    private readonly Queue<(int Run,int Index,WorkflowStep Step,string Result)> workflowHistory=new();
    private readonly DispatcherTimer workflowReviewWake=new(DispatcherPriority.Background){Interval=WorkflowRun.ReviewLifetime};
    private WorkflowRun? workflowTicket;
    private CancellationTokenSource? workflowCancellation;
    private bool workflowReady,workflowSync,workflowConfirming,workflowExecuting,workflowOwnRoute,workflowClosed;
    private int workflowRunNumber;
    private long workflowConsentEpoch;
    private string workflowStatus="Выбери сценарий или создай новый черновик.";
    // Private hosted fixture only: confirm through same boundary, inspect actual
    // returned Process (ownership transferred to fixture); never substitute launch.
    private Func<string,bool>? workflowHostedConsent;
    private Action<Process>? workflowHostedLaunchReceipt;
    private TimeProvider workflowClock=TimeProvider.System;
    private bool CanRunWorkflow=>workflowReady&&!workflowClosed&&ready&&!safeMode&&!readOnly&&!gaming&&desktopNotificationsActive&&
        !desktopSessionLocked&&IsVisible&&WindowState!=WindowState.Minimized&&smartSession is null;
    private bool CanEditWorkflow=>CanRunWorkflow&&ModesPage.IsVisible&&WorkflowPanel.IsExpanded&&!workflowExecuting&&!workflowConfirming;
    private LocalWorkflow? SelectedWorkflow=>WorkflowSaved.SelectedItem as LocalWorkflow;
    private WorkflowPower DraftWorkflowPower=>WorkflowPowerSelect.SelectedIndex switch{1=>WorkflowPower.Ac,2=>WorkflowPower.Battery,_=>WorkflowPower.Any};
    private LocalWorkflow? DraftWorkflow()=>LocalWorkflow.Create(WorkflowPhrase.Text,DraftWorkflowPower,workflowDraft);
    private WorkflowStep? SelectedWorkflowStep()=>WorkflowStepChoice.SelectedItem is ComboBoxItem {Tag:string tag}&&
        Enum.TryParse<WorkflowStep>(tag,out var action)&&Enum.IsDefined(action)&&Enum.GetName(action)==tag?action:null;

    private void InitializeLocalWorkflow()
    {
        workflowReady=true;
        WorkflowPanel.Expanded+=(_,_)=>RenderWorkflow();
        WorkflowPanel.Collapsed+=(_,e)=>{if(ReferenceEquals(e.Source,WorkflowPanel)){CancelWorkflow(WorkflowState.Cancelled);RenderWorkflow();}};
        workflowReviewWake.Tick+=WorkflowReviewExpired;
        Closing+=(_,_)=>CancelWorkflow(WorkflowState.Cancelled);
        Closed+=(_,_)=>{workflowClosed=true;CancelWorkflow(WorkflowState.Cancelled);workflowReviewWake.Tick-=WorkflowReviewExpired;};
        workflowCatalog=new(store);
        if(!safeMode&&!readOnly)LoadWorkflowCatalog();
        else RefreshWorkflowBook(null);
        InitializeAuroraWorkflow();
        RefreshWorkflowDraft(-1);
    }
    private string WorkflowLabel(WorkflowStep step)=>TranslateStudio(step switch
    {
        WorkflowStep.Overview=>"Открыть Обзор",WorkflowStep.Appearance=>"Открыть Оформление",WorkflowStep.Profiles=>"Открыть Профили",
        WorkflowStep.Effects=>"Открыть Эффекты",WorkflowStep.Workshop=>"Открыть Мастерскую",WorkflowStep.Diagnostics=>"Открыть Мониторинг",
        WorkflowStep.Notepad=>"Запросить открытие Блокнота",WorkflowStep.Wait1=>"Пауза 1 с",WorkflowStep.Wait3=>"Пауза 3 с",WorkflowStep.Wait5=>"Пауза 5 с",
        WorkflowStep.PreviewGames=>"Предпросмотр: Игра",WorkflowStep.PreviewWork=>"Предпросмотр: Работа",WorkflowStep.PreviewStream=>"Предпросмотр: Стрим",
        WorkflowStep.PreviewNight=>"Предпросмотр: Ночь",WorkflowStep.PreviewMusic=>"Предпросмотр: Музыка",_=>"Недоступно"
    });
    private string WorkflowPowerLabel(WorkflowPower power)=>TranslateStudio(power switch
    {WorkflowPower.Any=>"Любое питание",WorkflowPower.Ac=>"Только от сети (или без батареи)",_=>"Только от батареи"});
    private string WorkflowStateText(WorkflowState state)=>state switch
    {
        WorkflowState.Completed=>"Сценарий завершён. Блокнот, если запрошен, не закрывается автоматически.",
        WorkflowState.Expired=>"Предпросмотр или время выполнения истекло. Открой новый предпросмотр.",
        WorkflowState.Conflict=>"Черновик, настройки или список сценариев изменились. Оставшиеся шаги не выполнены.",
        WorkflowState.Unavailable=>"Источник условия питания недоступен. Оставшиеся шаги не выполнены.",
        WorkflowState.ConditionBlocked=>"Условие питания не совпало. Оставшиеся шаги не выполнены.",
        WorkflowState.Failed=>"Шаг не выполнен. Повторного запуска и автоматической отмены действий нет.",
        _=>"Сценарий отменён. Уже выполненные действия не откатываются."
    };
    private string DescribeWorkflow(LocalWorkflow recipe)=>TranslateStudio("Сценарий:")+" "+recipe.Phrase+"\n"+TranslateStudio("Условие:")+" "+WorkflowPowerLabel(recipe.Power)+"\n"+
        string.Join("\n",recipe.Steps.Select((s,i)=>$"{i+1}. {WorkflowLabel(s)}"))+"\n\n"+
        TranslateStudio("Предпросмотр оформления не применяет настройки. Запрос открытия Блокнота не гарантирует новое окно и не отменяется.");
    private void RenderWorkflow()
    {
        if(!workflowReady||workflowClosed)return;
        bool editable=CanEditWorkflow;int index=WorkflowDraftSteps.SelectedIndex;
        bool available=workflowBook is not null;
        WorkflowPhrase.IsEnabled=WorkflowPowerSelect.IsEnabled=WorkflowStepChoice.IsEnabled=WorkflowExchangeText.IsEnabled=editable;
        WorkflowSaved.IsEnabled=WorkflowCommandInput.IsEnabled=editable&&available;
        WorkflowNew.IsEnabled=WorkflowReload.IsEnabled=editable;
        WorkflowOpen.IsEnabled=WorkflowDelete.IsEnabled=editable&&available&&SelectedWorkflow is not null;
        WorkflowAdd.IsEnabled=editable&&workflowDraft.Count<LocalWorkflow.MaximumSteps;
        WorkflowUpdate.IsEnabled=WorkflowRemove.IsEnabled=editable&&index>=0&&index<workflowDraft.Count;
        WorkflowUp.IsEnabled=editable&&index>0;WorkflowDown.IsEnabled=editable&&index>=0&&index<workflowDraft.Count-1;
        bool valid=DraftWorkflow() is not null;
        WorkflowDraftValidity.Text=TranslateStudio(valid?"Черновик готов к сохранению в локальный профиль.":"Нужна фраза и допустимая последовательность с хотя бы одним действием.");
        WorkflowSave.IsEnabled=editable&&available&&valid&&WorkflowEntries.Count<WorkflowCatalog.MaximumEntries;
        WorkflowReplace.IsEnabled=editable&&available&&valid&&SelectedWorkflow is not null;
        WorkflowExport.IsEnabled=editable&&valid;WorkflowImport.IsEnabled=editable&&WorkflowExchangeText.Text.Length>0;
        WorkflowReview.IsEnabled=editable&&available&&WorkflowEntries.Count>0;
        WorkflowExecute.IsEnabled=editable&&available&&workflowTicket?.State==WorkflowState.Review;
        WorkflowCancel.IsEnabled=workflowTicket?.State is WorkflowState.Review or WorkflowState.Running;
        WorkflowGlobalCancel.Visibility=workflowExecuting?Visibility.Visible:Visibility.Collapsed;
        WorkflowGlobalCancel.IsEnabled=workflowTicket?.State==WorkflowState.Running;
        WorkflowStatus.Text=TranslateStudio(workflowStatus);
        WorkflowCatalogState.Text=TranslateStudio(workflowBook is not null?"Локальный каталог готов. Сохранены только данные сценариев.":workflowCatalogStatus switch
        {
            CatalogOutcome.Conflict=>"Каталог изменился. Обнови список; ничего не перезаписано.",
            CatalogOutcome.RecoveryRequired=>"Остались файлы незавершённого сохранения. Каталог заблокирован до проверки.",
            _=>"Каталог недоступен. Исходные данные не изменены. Обнови список после устранения причины."
        });
        WorkflowPreviewText.Text=workflowTicket?.State is WorkflowState.Review or WorkflowState.Running?DescribeWorkflow(workflowTicket.Recipe):TranslateStudio("Введи точную фразу сохранённого сценария для предпросмотра.");
        WorkflowHistory.Text=string.Join("\n",workflowHistory.OrderByDescending(h=>h.Run).ThenBy(h=>h.Index).Select(h=>$"#{h.Run} · {h.Index+1}. {WorkflowLabel(h.Step)} · {TranslateStudio(h.Result)}"));
        RefreshAutomationHistoryPresentation();
        RenderAuroraWorkflow();
    }
    private void RefreshWorkflowBook(LocalWorkflow? selected)
    {
        workflowSync=true;try{WorkflowSaved.ItemsSource=WorkflowEntries.ToArray();WorkflowSaved.SelectedItem=selected;}finally{workflowSync=false;}
        RefreshAutomationCatalogPresentation();
        RenderWorkflow();
    }
    private void LoadWorkflowCatalog()
    {
        if(workflowCatalog is null)return;
        var read=workflowCatalog.Inspect();workflowBook=read.Snapshot;workflowCatalogStatus=read.Outcome;
        RefreshWorkflowBook(null);
    }
    private void WorkflowReloadClicked(object sender,RoutedEventArgs e)
    {
        if(!CanEditWorkflow)return;
        CancelWorkflow(WorkflowState.Conflict);LoadWorkflowCatalog();
        workflowStatus=workflowBook is null?"Каталог не удалось прочитать. Ничего не выполнено.":"Список обновлён из профиля. Ничего не выполнено.";RenderWorkflow();
    }
    private void InvalidateWorkflowCatalog(CatalogOutcome status)
    {
        workflowBook=null;workflowCatalogStatus=status;CancelWorkflow(WorkflowState.Conflict);RefreshWorkflowBook(null);
    }
    private bool WorkflowCatalogCurrent()
    {
        if(workflowCatalog is null||workflowBook is not {} basis)return false;
        // Exact fresh bounded read only on user/step boundaries, never as a
        // new poll. Failed/changed reads invalidate all pending authorizations.
        var live=workflowCatalog.Inspect();
        if(live.Snapshot is {} current&&current.Version==basis.Version&&current.Revision==basis.Revision)return true;
        InvalidateWorkflowCatalog(live.Snapshot is null?live.Outcome:CatalogOutcome.Conflict);
        return false;
    }
    private void WorkflowSavedResult(CatalogStoreResult<WorkflowCatalogSnapshot> result,string? selected,bool removed)
    {
        CancelWorkflow(WorkflowState.Conflict);
        if(result.Outcome is CatalogOutcome.Conflict or CatalogOutcome.Unavailable or CatalogOutcome.RecoveryRequired||result.Snapshot is null)
        {
            InvalidateWorkflowCatalog(result.Outcome);
            workflowStatus="Изменение не подтверждено. Автоматического повтора не было.";RenderWorkflow();return;
        }
        workflowBook=result.Snapshot;workflowCatalogStatus=result.Outcome;
        workflowStatus=result.Outcome switch
        {
            CatalogOutcome.Saved=>removed?"Сценарий убран из локального профиля. Настройки не изменены.":"Сценарий сохранён в локальном профиле. Ничего не выполнено.",
            CatalogOutcome.Unchanged=>"Сценарий не изменился.",
            CatalogOutcome.DuplicateName or CatalogOutcome.Full=>"Фраза уже занята или список заполнен.",
            _=>"Операция недоступна. Данные не изменены."
        };
        RefreshWorkflowBook(selected is null?null:workflowBook.Match(selected));
    }
    private void RefreshWorkflowDraft(int selection)
    {
        workflowSync=true;try{WorkflowDraftSteps.ItemsSource=workflowDraft.Select((s,i)=>new WorkflowStepPresentation(i+1,WorkflowLabel(s),TranslateStudio("ДЕЙСТВИЕ"))).ToArray();
            WorkflowDraftSteps.SelectedIndex=Math.Clamp(selection,-1,workflowDraft.Count-1);
            if(WorkflowDraftSteps.SelectedIndex>=0)WorkflowStepChoice.SelectedItem=WorkflowStepChoice.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,workflowDraft[WorkflowDraftSteps.SelectedIndex].ToString()));}
        finally{workflowSync=false;}
        RenderWorkflow();
    }
    private void RefreshWorkflowAvailability()
    {
        if(!workflowReady||workflowClosed)return;
        if(!CanRunWorkflow)++workflowConsentEpoch;
        if(workflowTicket is {} ticket&&(!CanRunWorkflow||ticket.State==WorkflowState.Review&&(!ModesPage.IsVisible||!WorkflowPanel.IsExpanded)))
            CancelWorkflow(WorkflowState.Cancelled);
        if(!ModesPage.IsVisible||!IsVisible||desktopSessionLocked||gaming)WorkflowCommandInput.Clear();
        if(!IsVisible||desktopSessionLocked||WindowState==WindowState.Minimized)WorkflowExchangeText.Clear();
        RefreshAuroraWorkflowAvailability();
        RenderWorkflow();
    }
    private void ObserveWorkflowNavigation(){if(!workflowOwnRoute)CancelWorkflow(WorkflowState.Conflict);}
    private void CancelWorkflowForManualChange(){if(!workflowOwnRoute)CancelWorkflow(WorkflowState.Conflict);}
    private void CancelWorkflow(WorkflowState reason)
    {
        if(!workflowReady)return;
        CancelAuroraWorkflowFromLocal(reason);
        if(workflowTicket is not {} run)return;
        run.Cancel(reason);workflowReviewWake.Stop();workflowCancellation?.Cancel();
        if(!workflowExecuting){workflowTicket=null;workflowStatus=WorkflowStateText(run.State);}
        else workflowStatus=WorkflowStateText(run.State);
        RenderWorkflow();
    }
    private void RefreshWorkflowPower()
    {
        if(workflowTicket is {State:WorkflowState.Running} run&&run.Recipe.Power!=WorkflowPower.Any&&
            !run.CanStep(ObserveWorkflow(run,true)))CancelWorkflow(run.State);
    }
    private void WorkflowReviewExpired(object? sender,EventArgs e)=>CancelWorkflow(WorkflowState.Expired);
    private void WorkflowCancelClicked(object sender,RoutedEventArgs e)=>CancelWorkflow(WorkflowState.Cancelled);
    private void WorkflowDraftEdited(object sender,RoutedEventArgs e)
    {
        if(!workflowReady||workflowSync)return;
        CancelWorkflow(WorkflowState.Conflict);RenderWorkflow();
    }
    private void WorkflowExchangeEdited(object sender,TextChangedEventArgs e){if(workflowReady&&!workflowSync)RenderWorkflow();}
    private void WorkflowSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!workflowReady||workflowSync)return;
        if(ReferenceEquals(sender,WorkflowSaved))CancelWorkflow(WorkflowState.Conflict);
        if(ReferenceEquals(sender,WorkflowDraftSteps)&&WorkflowDraftSteps.SelectedIndex is var index&&index>=0&&index<workflowDraft.Count)
        {
            workflowSync=true;try{WorkflowStepChoice.SelectedItem=WorkflowStepChoice.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,workflowDraft[index].ToString()));}
            finally{workflowSync=false;}
        }
        RenderWorkflow();
    }
    private void WorkflowEditStep(object sender,RoutedEventArgs e)
    {
        if(!CanEditWorkflow||SelectedWorkflowStep() is not {} action)return;
        int index=ReferenceEquals(sender,WorkflowAdd)?workflowDraft.Count:WorkflowDraftSteps.SelectedIndex;
        if(index<0||index>=LocalWorkflow.MaximumSteps||index>workflowDraft.Count)return;
        CancelWorkflow(WorkflowState.Conflict);
        if(index==workflowDraft.Count)workflowDraft.Add(action);else workflowDraft[index]=action;
        workflowStatus="Черновик сценария изменён. Проверь ограничения перед сохранением.";RefreshWorkflowDraft(index);
    }
    private void WorkflowMoveStep(object sender,RoutedEventArgs e)
    {
        int index=WorkflowDraftSteps.SelectedIndex,next=index+(ReferenceEquals(sender,WorkflowUp)?-1:1);
        if(!CanEditWorkflow||index<0||next<0||index>=workflowDraft.Count||next>=workflowDraft.Count)return;
        CancelWorkflow(WorkflowState.Conflict);(workflowDraft[index],workflowDraft[next])=(workflowDraft[next],workflowDraft[index]);RefreshWorkflowDraft(next);
    }
    private void WorkflowRemoveStep(object sender,RoutedEventArgs e)
    {
        int index=WorkflowDraftSteps.SelectedIndex;if(!CanEditWorkflow||index<0||index>=workflowDraft.Count)return;
        CancelWorkflow(WorkflowState.Conflict);workflowDraft.RemoveAt(index);RefreshWorkflowDraft(Math.Min(index,workflowDraft.Count-1));
    }
    private bool ConfirmWorkflow(string prompt)=>workflowHostedConsent?.Invoke(prompt)??
        MessageBox.Show(this,prompt,"NEXORA",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    private void LoadWorkflowDraft(LocalWorkflow? recipe)
    {
        CancelWorkflow(WorkflowState.Conflict);workflowSync=true;
        try{workflowDraft.Clear();if(recipe is not null)workflowDraft.AddRange(recipe.Steps);WorkflowPhrase.Text=recipe?.Phrase??"";
            WorkflowPowerSelect.SelectedIndex=(int)(recipe?.Power??WorkflowPower.Any);WorkflowExchangeText.Clear();}
        finally{workflowSync=false;}
        workflowStatus="Черновик открыт. Ничего не выполнено.";RefreshWorkflowDraft(workflowDraft.Count==0?-1:0);
    }
    private bool CanReplaceWorkflowDraft(LocalWorkflow? recipe)
    {
        if(!CanEditWorkflow)return false;
        if(workflowDraft.Count==0&&WorkflowPhrase.Text.Length==0)return true;
        var before=DraftWorkflow();var basis=workflowBook;var selected=SelectedWorkflow;var epoch=workflowConsentEpoch;
        if(before is not null&&recipe is not null&&before.Phrase==recipe.Phrase&&before.Power==recipe.Power&&before.Steps.SequenceEqual(recipe.Steps))return true;
        // Modal nested event loop: recheck the full actual draft, even if invalid.
        var phrase=WorkflowPhrase.Text;var power=DraftWorkflowPower;var steps=workflowDraft.ToArray();
        bool ok=ConfirmWorkflow(TranslateStudio("Заменить текущий черновик сценария?"));
        return ok&&CanEditWorkflow&&epoch==workflowConsentEpoch&&ReferenceEquals(workflowBook,basis)&&ReferenceEquals(selected,SelectedWorkflow)&&
            phrase==WorkflowPhrase.Text&&power==DraftWorkflowPower&&steps.SequenceEqual(workflowDraft);
    }
    private void WorkflowNewClicked(object sender,RoutedEventArgs e){if(CanReplaceWorkflowDraft(null))LoadWorkflowDraft(null);}
    private void WorkflowOpenClicked(object sender,RoutedEventArgs e)
    {
        if(!CanEditWorkflow||!WorkflowCatalogCurrent()||SelectedWorkflow is not {} recipe)return;
        if(CanReplaceWorkflowDraft(recipe)&&WorkflowCatalogCurrent())LoadWorkflowDraft(recipe);
    }
    private void WorkflowSaveClicked(object sender,RoutedEventArgs e)
    {
        if(!CanEditWorkflow||workflowCatalog is null||workflowBook is not {} basis||DraftWorkflow() is not {} draft)return;
        LocalWorkflow? replace=ReferenceEquals(sender,WorkflowReplace)?SelectedWorkflow:null;
        if(ReferenceEquals(sender,WorkflowReplace)&&replace is null)return;
        var epoch=workflowConsentEpoch;
        if(replace is not null&&(!ConfirmWorkflow(TranslateStudio("Заменить выбранный сценарий в локальном профиле?"))||!CanEditWorkflow||
            epoch!=workflowConsentEpoch||!ReferenceEquals(replace,SelectedWorkflow)||!ReferenceEquals(basis,workflowBook)||DraftWorkflow() is not {} current||
            draft.Phrase!=current.Phrase||draft.Power!=current.Power||!draft.Steps.SequenceEqual(current.Steps)))return;
        WorkflowSavedResult(workflowCatalog.Save(basis,draft,replace),draft.Phrase,false);
    }
    private void WorkflowDeleteClicked(object sender,RoutedEventArgs e)
    {
        if(!CanEditWorkflow||workflowCatalog is null||workflowBook is not {} basis||SelectedWorkflow is not {} exact)return;
        var epoch=workflowConsentEpoch;
        if(!ConfirmWorkflow(TranslateStudio("Убрать выбранный сценарий из локального профиля?"))||!CanEditWorkflow||
            epoch!=workflowConsentEpoch||!ReferenceEquals(exact,SelectedWorkflow)||!ReferenceEquals(basis,workflowBook))return;
        WorkflowSavedResult(workflowCatalog.Remove(basis,exact),null,true);
    }
    private void WorkflowExportClicked(object sender,RoutedEventArgs e)
    {
        if(CanEditWorkflow&&DraftWorkflow() is {} draft){WorkflowExchangeText.Text=draft.ExportText();workflowStatus="Данные готовы для ручного копирования. Буфер обмена не изменён.";RenderWorkflow();}
    }
    private void WorkflowImportClicked(object sender,RoutedEventArgs e)
    {
        if(!CanEditWorkflow)return;string data=WorkflowExchangeText.Text;
        if(LocalWorkflow.ImportText(data) is not {} recipe){workflowStatus="Некорректные данные сценария. Ничего не выполнено.";RenderWorkflow();return;}
        if(CanReplaceWorkflowDraft(recipe)&&data==WorkflowExchangeText.Text)LoadWorkflowDraft(recipe);
    }
    private WorkflowObservation ObserveWorkflow(WorkflowRun run,bool withPower)
    {
        bool permitted=CanRunWorkflow&&AuroraWorkflowPermitsReview(run);
        var revision=permitted&&WorkflowCatalogCurrent()?workflowBook!.Revision:Guid.Empty;
        return new(permitted,revision,prefs,SmartStoredProfileMatches(),
            !withPower||run.Recipe.Power==WorkflowPower.Any?null:ReadSmartPower() switch{SmartPower.Ac or SmartPower.NoBattery=>false,SmartPower.Battery=>true,_=>null});
    }
    private void WorkflowReviewClicked(object sender,RoutedEventArgs e)
    {
        if(!CanEditWorkflow)return;
        var phrase=WorkflowCommandInput.Text;WorkflowCommandInput.Clear();CancelWorkflow(WorkflowState.Cancelled);
        if(!WorkflowCatalogCurrent()||workflowBook is not {} basis){workflowStatus="Каталог изменился или недоступен. Обнови список.";RenderWorkflow();return;}
        var recipe=basis.Match(phrase);
        if(recipe is null){workflowStatus="Фраза не совпала с сохранённым сценарием.";RenderWorkflow();return;}
        var run=new WorkflowRun(recipe,basis.Revision,prefs,workflowClock);
        if(!run.ReviewValid(ObserveWorkflow(run,false))){workflowStatus=WorkflowStateText(run.State);RenderWorkflow();return;}
        InstallWorkflowReview(run,WorkflowRun.ReviewLifetime);
    }
    private void InstallWorkflowReview(WorkflowRun run,TimeSpan remaining)
    {
        workflowTicket=run;workflowStatus="Проверь все шаги. Для выполнения нужна отдельная команда.";
        workflowReviewWake.Stop();workflowReviewWake.Interval=remaining;workflowReviewWake.Start();RenderWorkflow();
    }
    private void WorkflowCommandKey(object sender,KeyEventArgs e)
    {if(e.Key==Key.Enter){e.Handled=true;if(!e.IsRepeat)WorkflowReviewClicked(sender,e);}}

    private WorkflowStepResult PerformWorkflowStep(WorkflowStep action)
    {
        if(action==WorkflowStep.Notepad)
        {
            var child=DockWindow.StartBuiltInProcess("note");if(child is null)return WorkflowStepResult.Failed;
            // Return truthfully at request acceptance; no wait, PID lookup, retry,
            // automatic close, undo or termination of the owner application.
            if(workflowHostedLaunchReceipt is {} own)own(child);else child.Dispose();
            return WorkflowStepResult.LaunchRequested;
        }
        workflowOwnRoute=true;try
        {
            RadioButton? route=action switch
            {WorkflowStep.Overview=>HomeNav,WorkflowStep.Appearance=>LooksNav,WorkflowStep.Profiles=>ModesNav,
                WorkflowStep.Effects=>EffectsNav,WorkflowStep.Workshop=>WorkshopNav,WorkflowStep.Diagnostics=>DiagnosticsNav,
                _=>LocalWorkflow.IsPreview(action)?ModesNav:null};
            if(route is null)return WorkflowStepResult.Failed;
            route.IsChecked=true;
            if(LocalWorkflow.PreviewPreset(action) is {} preset)
            {
                ModePresetSelect.SelectedItem=ModePresetSelect.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,preset));RenderModesPreview();
                ModePreviewName.BringIntoView();UpdateLayout();
                return ModesPage.IsVisible&&ModePreviewName.IsVisible&&ModePreviewName.Text.Length>0&&SelectedMode()==ModePresetCatalog.Find(preset)?WorkflowStepResult.Completed:WorkflowStepResult.Failed;
            }
            var page=action switch{WorkflowStep.Overview=>OverviewPage,WorkflowStep.Appearance=>LooksPage,WorkflowStep.Profiles=>ModesPage,
                WorkflowStep.Effects=>EffectsPage,WorkflowStep.Workshop=>WorkshopPage,_=>DiagnosticsPage};
            return route.IsChecked==true&&page.IsVisible?WorkflowStepResult.Completed:WorkflowStepResult.Failed;
        }
        finally{workflowOwnRoute=false;}
    }
    private void RecordWorkflowStep(int run,int index,WorkflowStep step,string result)
    {
        if(workflowHistory.Count==32)workflowHistory.Dequeue();workflowHistory.Enqueue((run,index,step,result));RenderWorkflow();
    }
    private async void WorkflowExecuteClicked(object sender,RoutedEventArgs e)
    {
        if(!CanEditWorkflow||workflowTicket is not {} run||run.State!=WorkflowState.Review)return;
        workflowConfirming=true;RenderWorkflow();bool confirmed;
        try{confirmed=ConfirmWorkflow(TranslateStudio("Выполнить показанные шаги один раз?")+"\n\n"+DescribeWorkflow(run.Recipe));}
        catch(InvalidOperationException){confirmed=false;}
        finally{workflowConfirming=false;}
        if(!ReferenceEquals(workflowTicket,run)||!CanEditWorkflow||!run.Begin(confirmed,ObserveWorkflow(run,true)))
        {if(ReferenceEquals(workflowTicket,run))CancelWorkflow(run.State==WorkflowState.Review?WorkflowState.Cancelled:run.State);RenderWorkflow();return;}
        FinishAuroraWorkflowReview(run);
        workflowReviewWake.Stop();workflowExecuting=true;workflowCancellation=new CancellationTokenSource();var token=workflowCancellation.Token;
        int id=++workflowRunNumber,recorded=0;bool attempting=false;
        workflowStatus="Сценарий выполняется. Можно остановить оставшиеся шаги.";RenderWorkflow();
        try
        {
            while(run.State==WorkflowState.Running&&run.CanStep(ObserveWorkflow(run,true)))
            {
                int index=run.NextIndex;var action=run.Recipe.Steps[index];attempting=true;WorkflowStepResult result;
                if(LocalWorkflow.WaitSeconds(action) is >0 and var seconds)
                {
                    await Task.Delay(TimeSpan.FromSeconds(seconds),token);
                    if(run.State!=WorkflowState.Running||!run.CanStep(ObserveWorkflow(run,true)))break;
                    result=WorkflowStepResult.Completed;
                }
                else
                {
                    if(token.IsCancellationRequested){run.Cancel();break;}
                    if(!run.CanStep(ObserveWorkflow(run,true)))break;
                    result=PerformWorkflowStep(action);
                }
                // Record the actual accepted effect even if a nested UI event
                // revoked the remaining run during a synchronous action.
                RecordWorkflowStep(id,index,action,result switch{WorkflowStepResult.Completed=>"Выполнено",WorkflowStepResult.LaunchRequested=>"Запрос открытия принят",_=>"Не выполнено"});
                recorded=index+1;attempting=false;if(!run.Advance(index,result))break;
            }
        }
        catch(OperationCanceledException){run.Cancel();}
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or System.IO.IOException or Win32Exception or UnauthorizedAccessException or NotSupportedException)
        {run.Cancel(WorkflowState.Failed);}
        finally
        {
            if(run.State==WorkflowState.Running)run.Cancel();
            for(int i=recorded;i<run.Recipe.Steps.Count;i++)RecordWorkflowStep(id,i,run.Recipe.Steps[i],i==recorded&&attempting?"Шаг прерван":"Не запущено");
            workflowCancellation.Dispose();workflowCancellation=null;workflowExecuting=false;workflowTicket=null;workflowStatus=WorkflowStateText(run.State);RenderWorkflow();
        }
    }
}
