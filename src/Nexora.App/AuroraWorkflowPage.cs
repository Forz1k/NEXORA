using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nexora.AuroraBridge;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Closed proposal only. The existing immutable recipe and WorkflowRun are
    // the sole source of steps and authority. Received raw text is never shown.
    private sealed class AuroraWorkflowBinding(WorkflowCatalogSnapshot catalog,Preferences baseline,TimeProvider clock)
    {
        internal WorkflowCatalogSnapshot Catalog {get;}=catalog;
        internal Preferences Baseline {get;}=baseline;
        internal long Started {get;}=clock.GetTimestamp();
        private long? last;
        private bool expired;
        internal TimeSpan Remaining()
        {
            long now=clock.GetTimestamp();
            if(expired||now<Started||last is {} seen&&now<seen){expired=true;return TimeSpan.Zero;}
            last=now;
            var elapsed=clock.GetElapsedTime(Started,now);
            if(elapsed>=WorkflowRun.ReviewLifetime){expired=true;return TimeSpan.Zero;}
            return WorkflowRun.ReviewLifetime-elapsed;
        }
        internal bool Same(WorkflowCatalogSnapshot? live)=>live is not null&&live.Version==Catalog.Version&&live.Revision==Catalog.Revision;
    }
    private readonly DispatcherTimer auroraWorkflowExpiry=new(DispatcherPriority.Background);
    private AuroraWorkflowBinding? auroraWorkflowBinding;
    private LocalWorkflow? auroraWorkflowPending;
    private WorkflowRun? auroraWorkflowRun;
    private CancellationTokenSource? auroraWorkflowActive;
    private long auroraWorkflowGeneration;
    private bool auroraWorkflowReady,auroraWorkflowResetting,auroraWorkflowClosed;
    private bool AuroraWorkflowScope=>auroraWorkflowReady&&!auroraWorkflowClosed&&CanRunWorkflow&&ModesPage.IsVisible&&
        WorkflowPanel.IsExpanded&&AuroraWorkflowPanel.IsExpanded&&AuroraWorkflowPanel.IsVisible&&AesGcm.IsSupported;
    private bool AuroraWorkflowEditable=>AuroraWorkflowScope&&CanEditWorkflow&&workflowTicket is null&&auroraWorkflowBinding is null&&auroraWorkflowActive is null;
    private const string AuroraWorkflowIdle="Открой разовое предложение локальной команды в Aurora.";
    private const string AuroraWorkflowCancelled="Предложение закрыто. Шаги не выполнены.";
    private const string AuroraWorkflowChanged="Каталог или состояние изменились. Предложение отменено.";
    private const string AuroraWorkflowExpired="Срок предложения истёк. Запроси новое из Aurora.";
    private const string AuroraWorkflowUnconfirmed="Предложение не подтверждено. Повтор возможен только с новым одноразовым кодом.";
    private const string AuroraWorkflowNoMatch="Фраза не совпала с сохранённым локальным сценарием. Ничего не открыто.";

    private void InitializeAuroraWorkflow()
    {
        auroraWorkflowReady=true;auroraWorkflowExpiry.Tick+=AuroraWorkflowDeadline;
        AuroraWorkflowPanel.Expanded+=(_,e)=>{if(ReferenceEquals(e.Source,AuroraWorkflowPanel)&&!auroraWorkflowResetting){AuroraWorkflowStatus.Text=TranslateStudio(AuroraWorkflowIdle);RenderAuroraWorkflow();}};
        AuroraWorkflowPanel.Collapsed+=(_,e)=>{if(ReferenceEquals(e.Source,AuroraWorkflowPanel))ResetAuroraWorkflow(AuroraWorkflowCancelled,false);};
        AuroraWorkflowPanel.IsVisibleChanged+=(_,_)=>RefreshAuroraWorkflowAvailability();
        Closing+=(_,_)=>ResetAuroraWorkflow(AuroraWorkflowCancelled,true);
        Closed+=(_,_)=>{auroraWorkflowClosed=true;ResetAuroraWorkflow(AuroraWorkflowCancelled,true);auroraWorkflowExpiry.Tick-=AuroraWorkflowDeadline;};
        AuroraWorkflowStatus.Text=TranslateStudio(AuroraWorkflowIdle);RenderAuroraWorkflow();
    }
    private void RefreshAuroraWorkflowAvailability()
    {
        if(!auroraWorkflowReady||auroraWorkflowResetting||auroraWorkflowClosed)return;
        if(!AuroraWorkflowScope&&(auroraWorkflowBinding is not null||auroraWorkflowActive is not null||AuroraWorkflowPanel.IsExpanded))
            ResetAuroraWorkflow(AuroraWorkflowCancelled,true);
        else RenderAuroraWorkflow();
    }
    private void RenderAuroraWorkflow()
    {
        if(!auroraWorkflowReady||auroraWorkflowResetting||auroraWorkflowClosed)return;
        // Never disable the parent merely because a separate Run confirmation
        // is in its nested modal loop: lifetime is independently checked then.
        AuroraWorkflowPanel.IsEnabled=CanRunWorkflow&&AesGcm.IsSupported;
        AuroraWorkflowPort.IsEnabled=AuroraWorkflowKey.IsEnabled=AuroraWorkflowEditable;
        using var secret=AuroraWorkflowKey.SecurePassword;
        AuroraWorkflowReceive.IsEnabled=AuroraWorkflowEditable&&workflowBook is { Entries.Count:>0 }&&secret.Length==32&&TryAuroraWorkflowPort(out _);
        AuroraWorkflowCancel.IsEnabled=AuroraWorkflowScope;
        AuroraWorkflowReview.IsEnabled=AuroraWorkflowScope&&CanEditWorkflow&&workflowTicket is null&&auroraWorkflowPending is not null;
    }
    private bool TryAuroraWorkflowPort(out ushort port)=>ushort.TryParse(AuroraWorkflowPort.Text,NumberStyles.None,CultureInfo.InvariantCulture,out port)&&port!=0;
    private void AuroraWorkflowPortChanged(object sender,TextChangedEventArgs e)=>AuroraWorkflowFieldsEdited();
    private void AuroraWorkflowKeyChanged(object sender,RoutedEventArgs e)=>AuroraWorkflowFieldsEdited();
    private void AuroraWorkflowFieldsEdited()
    {
        if(!auroraWorkflowReady||auroraWorkflowResetting)return;
        if(auroraWorkflowBinding is not null||auroraWorkflowActive is not null)ResetAuroraWorkflow(AuroraWorkflowCancelled,false);
        else RenderAuroraWorkflow();
    }
    private void ClearAuroraWorkflowFields()
    {
        AuroraWorkflowPort.Clear();AuroraWorkflowKey.Clear();AuroraWorkflowTicket.Clear();AuroraWorkflowMatched.Text="";
        AuroraWorkflowTicketPanel.Visibility=AuroraWorkflowReviewPanel.Visibility=Visibility.Collapsed;
    }
    private void ResetAuroraWorkflow(string status,bool collapse)
    {
        if(!auroraWorkflowReady||auroraWorkflowResetting)return;
        auroraWorkflowResetting=true;
        try
        {
            ++auroraWorkflowGeneration;auroraWorkflowActive?.Cancel();auroraWorkflowExpiry.Stop();
            auroraWorkflowPending=null;auroraWorkflowBinding=null;
            var run=auroraWorkflowRun;auroraWorkflowRun=null;
            ClearAuroraWorkflowFields();
            if(run is not null&&ReferenceEquals(workflowTicket,run)&&run.State==WorkflowState.Review)
                CancelWorkflow(status==AuroraWorkflowExpired?WorkflowState.Expired:status==AuroraWorkflowChanged?WorkflowState.Conflict:WorkflowState.Cancelled);
            if(collapse)AuroraWorkflowPanel.IsExpanded=false;
            AuroraWorkflowStatus.Text=TranslateStudio(status);
        }
        finally{auroraWorkflowResetting=false;}
        RenderAuroraWorkflow();
    }
    private void CancelAuroraWorkflowFromLocal(WorkflowState reason)
    {
        if(auroraWorkflowBinding is not null||auroraWorkflowActive is not null)
            ResetAuroraWorkflow(reason==WorkflowState.Expired?AuroraWorkflowExpired:reason==WorkflowState.Conflict?AuroraWorkflowChanged:AuroraWorkflowCancelled,false);
    }
    private void CancelAuroraWorkflow(object sender,RoutedEventArgs e)
    {if(AuroraWorkflowScope)ResetAuroraWorkflow(AuroraWorkflowCancelled,false);}
    private bool AuroraWorkflowCurrent(AuroraWorkflowBinding binding)=>AuroraWorkflowScope&&binding.Remaining()>TimeSpan.Zero&&
        binding.Baseline==prefs&&binding.Same(workflowBook)&&SmartStoredProfileMatches()&&
        workflowCatalog is {} catalog&&binding.Same(catalog.Inspect().Snapshot);
    private bool AuroraWorkflowPermitsReview(WorkflowRun run)=>!ReferenceEquals(auroraWorkflowRun,run)||
        run.State!=WorkflowState.Review||auroraWorkflowBinding is {} binding&&AuroraWorkflowCurrent(binding);
    private void FinishAuroraWorkflowReview(WorkflowRun run)
    {
        if(!ReferenceEquals(auroraWorkflowRun,run))return;
        // The separate explicit local Run has consumed review authority. The
        // existing workflow state machine alone owns the bounded running phase.
        auroraWorkflowRun=null;auroraWorkflowBinding=null;auroraWorkflowExpiry.Stop();
        AuroraWorkflowStatus.Text=TranslateStudio("Предложение использовано. Выполнение подтверждено отдельно в Studio.");
    }
    private async void ReceiveAuroraWorkflow(object sender,RoutedEventArgs e)
    {if(AuroraWorkflowEditable&&TryAuroraWorkflowPort(out ushort port))await ExchangeAuroraWorkflow(port);}
    private async Task ExchangeAuroraWorkflow(ushort port)
    {
        byte[]? key=ReadAuroraCode(AuroraWorkflowKey);CancellationTokenSource? attempt=null;
        AuroraWorkflowBinding? bound=null;long generation=0;string? phrase=null;string status=AuroraWorkflowUnconfirmed;
        try
        {
            auroraWorkflowResetting=true;try{AuroraWorkflowKey.Clear();}finally{auroraWorkflowResetting=false;}
            if(key is null){AuroraWorkflowStatus.Text=TranslateStudio("Проверь одноразовый код из 32 шестнадцатеричных символов.");return;}
            if(!WorkflowCatalogCurrent()||workflowBook is not { Entries.Count:>0 } book||!SmartStoredProfileMatches())
            {AuroraWorkflowStatus.Text=TranslateStudio(AuroraWorkflowChanged);return;}
            bound=new(book,prefs,workflowClock);attempt=new CancellationTokenSource(WorkflowRun.ReviewLifetime);
            auroraWorkflowBinding=bound;auroraWorkflowActive=attempt;generation=++auroraWorkflowGeneration;
            AuroraWorkflowStatus.Text=TranslateStudio("Проверка локального сопряжения команды…");RenderAuroraWorkflow();AuroraWorkflowDeadline(null,EventArgs.Empty);
            void ShowComparison(string ticket)
            {
                if(generation!=auroraWorkflowGeneration||!ReferenceEquals(auroraWorkflowActive,attempt)||!AuroraWorkflowCurrent(bound))
                {attempt.Cancel();return;}
                AuroraWorkflowTicket.Text=ticket;AuroraWorkflowTicketPanel.Visibility=Visibility.Visible;
                AuroraWorkflowStatus.Text=TranslateStudio("Ожидается явное разрешение предложения в Aurora.");
            }
            phrase=await AuroraProposalSession.ReceiveWorkflowPhraseAsync(port,key,ShowComparison,attempt.Token);
        }
        catch(OperationCanceledException){status=AuroraWorkflowCancelled;}
        catch(Exception ex) when(ex is IOException or InvalidDataException or SocketException or InvalidOperationException or CryptographicException or NotSupportedException or ArgumentException)
        {status=AuroraWorkflowUnconfirmed;}
        finally
        {
            if(key is not null)CryptographicOperations.ZeroMemory(key);
            if(attempt is not null)
            {
                if(ReferenceEquals(auroraWorkflowActive,attempt))auroraWorkflowActive=null;
                attempt.Dispose();
            }
            if(attempt is not null&&generation==auroraWorkflowGeneration&&!auroraWorkflowClosed&&bound is not null)
            {
                auroraWorkflowResetting=true;
                try
                {
                    ClearAuroraWorkflowFields();
                    if(bound.Remaining()<=TimeSpan.Zero)status=AuroraWorkflowExpired;
                    else if(!AuroraWorkflowCurrent(bound))status=AuroraWorkflowChanged;
                    else if(phrase is not null)
                    {
                        if(bound.Catalog.Match(phrase) is not {} recipe)status=AuroraWorkflowNoMatch;
                        else
                        {
                            auroraWorkflowPending=recipe;AuroraWorkflowMatched.Text=recipe.Phrase;
                            AuroraWorkflowReviewPanel.Visibility=Visibility.Visible;
                            status="Предложение получено. Ничего не выполнено. Открой все шаги отдельной кнопкой.";
                        }
                    }
                    if(auroraWorkflowPending is null){auroraWorkflowBinding=null;auroraWorkflowExpiry.Stop();}
                    AuroraWorkflowStatus.Text=TranslateStudio(status);
                }
                finally{auroraWorkflowResetting=false;}
            }
            RenderAuroraWorkflow();
        }
    }
    private void AuroraWorkflowDeadline(object? sender,EventArgs e)
    {
        auroraWorkflowExpiry.Stop();if(auroraWorkflowBinding is not {} bound)return;
        var remaining=bound.Remaining();
        if(remaining<=TimeSpan.Zero){ResetAuroraWorkflow(AuroraWorkflowExpired,false);return;}
        auroraWorkflowExpiry.Interval=remaining;auroraWorkflowExpiry.Start();
    }
    private void ReviewAuroraWorkflow(object sender,RoutedEventArgs e)
    {
        if(!AuroraWorkflowScope||!CanEditWorkflow||workflowTicket is not null||auroraWorkflowBinding is not {} bound||auroraWorkflowPending is not {} recipe)return;
        var remaining=bound.Remaining();
        if(remaining<=TimeSpan.Zero){ResetAuroraWorkflow(AuroraWorkflowExpired,false);return;}
        if(!AuroraWorkflowCurrent(bound)){ResetAuroraWorkflow(AuroraWorkflowChanged,false);return;}
        var run=new WorkflowRun(recipe,bound.Catalog.Revision,bound.Baseline,workflowClock,bound.Started);
        auroraWorkflowRun=run;
        if(!run.ReviewValid(ObserveWorkflow(run,false))||!ReferenceEquals(auroraWorkflowRun,run))
        {ResetAuroraWorkflow(AuroraWorkflowChanged,false);return;}
        remaining=bound.Remaining();if(remaining<=TimeSpan.Zero){ResetAuroraWorkflow(AuroraWorkflowExpired,false);return;}
        auroraWorkflowResetting=true;
        try{auroraWorkflowPending=null;ClearAuroraWorkflowFields();AuroraWorkflowStatus.Text=TranslateStudio("Открыты все шаги. Для выполнения нужно отдельное подтверждение в Studio.");}
        finally{auroraWorkflowResetting=false;}
        InstallWorkflowReview(run,remaining);WorkflowPreviewText.BringIntoView();
    }
}
