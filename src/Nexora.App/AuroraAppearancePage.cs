using System;
using System.Globalization;
using System.IO;
using System.Linq;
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
    private sealed record AuroraAppearancePending(LocalAppearanceCommandTicket Ticket);
    private AuroraAppearancePending? auroraAppearancePending;
    private SequenceCatalogSnapshot? auroraAppearanceCatalog;
    private CancellationTokenSource? auroraAppearanceActive;
    private readonly DispatcherTimer auroraAppearanceExpiry = new(DispatcherPriority.Background);
    private long auroraAppearanceGeneration;
    private bool auroraAppearanceReady, auroraAppearanceResetting, auroraAppearanceClosed, auroraAppearanceReviewing;
    private bool AuroraAppearanceOpen => auroraAppearanceReady && !auroraAppearanceClosed && CanLookupLocalCommand &&
        AuroraAppearancePanel.IsExpanded && AuroraAppearancePanel.IsVisible && AesGcm.IsSupported;
    private bool AuroraAppearanceEditable => AuroraAppearanceOpen && auroraAppearanceActive is null &&
        auroraAppearancePending is null && !auroraAppearanceReviewing;
    private const string AppearanceIdle = "Нет соединения. Открой разовое предложение в Aurora.";
    private const string AppearanceReceived = "Предложение получено. Проверь совпавшее название; настройки не изменены.";
    private const string AppearanceNoMatch = "Полученное название не совпало с одним сохранённым сценарием. Ничего не открыто.";
    private const string AppearanceChanged = "Каталог или состояние изменились. Предложение отменено.";
    private const string AppearanceUnconfirmed = "Предложение не подтверждено. Повтор возможен только с новым одноразовым кодом.";
    private const string AppearanceCancelled = "Предложение закрыто. Настройки не изменены.";
    private const string AppearanceExpired = "Срок предложения истёк. Запроси новое из Aurora.";

    private void InitializeAuroraAppearance()
    {
        auroraAppearanceReady = true;
        auroraAppearanceExpiry.Tick += AuroraAppearanceDeadline;
        AuroraAppearancePanel.Expanded += (_,_) => { if(!auroraAppearanceResetting){AuroraAppearanceStatus.Text=TranslateStudio(AppearanceIdle);RenderAuroraAppearance();} };
        AuroraAppearancePanel.Collapsed += (_,_) => { if(!auroraAppearanceResetting)ResetAuroraAppearance(AppearanceCancelled,false); };
        SequenceCatalogPanel.Collapsed += (_,_) => RefreshAuroraAppearanceAvailability();
        AuroraAppearancePanel.IsVisibleChanged += (_,_) => RefreshAuroraAppearanceAvailability();
        Closing += (_,_) => ResetAuroraAppearance(AppearanceCancelled,true);
        Closed += (_,_) => { auroraAppearanceClosed=true;ResetAuroraAppearance(AppearanceCancelled,true);auroraAppearanceExpiry.Tick-=AuroraAppearanceDeadline; };
        AuroraAppearanceStatus.Text=TranslateStudio(AppearanceIdle);
        RenderAuroraAppearance();
    }

    private void RefreshAuroraAppearanceAvailability()
    {
        if(!auroraAppearanceReady || auroraAppearanceResetting)return;
        if(!AuroraAppearanceOpen && (auroraAppearancePending is not null || auroraAppearanceActive is not null || localCommandFromAurora || AuroraAppearancePanel.IsExpanded))
            ResetAuroraAppearance(AppearanceCancelled,true);
        else RenderAuroraAppearance();
    }
    private static bool SameAuroraCatalog(SequenceCatalogSnapshot? a,SequenceCatalogSnapshot? b) =>
        a is not null && b is not null && a.Scope==b.Scope && a.Stamp==b.Stamp;
    private void AuroraAppearanceCatalogUpdated(SequenceCatalogSnapshot? current)
    {
        if(auroraAppearanceCatalog is { } bound && !SameAuroraCatalog(bound,current))
            ResetAuroraAppearance(AppearanceChanged,false);
    }
    private void InvalidatePendingAuroraAppearance()
    {
        if(auroraAppearanceReady && !auroraAppearanceResetting && (auroraAppearancePending is not null || auroraAppearanceActive is not null))
            ResetAuroraAppearance(AppearanceCancelled,false);
    }

    private void RenderAuroraAppearance()
    {
        if(!auroraAppearanceReady || auroraAppearanceResetting)return;
        AuroraAppearancePanel.IsEnabled=CanLookupLocalCommand && AesGcm.IsSupported;
        AuroraAppearancePort.IsEnabled=AuroraAppearanceKey.IsEnabled=AuroraAppearanceEditable;
        using var secret=AuroraAppearanceKey.SecurePassword;
        AuroraAppearanceReceive.IsEnabled=AuroraAppearanceEditable && !localCommandFromAurora && secret.Length==32 && TryAuroraAppearancePort(out _);
        AuroraAppearanceCancel.IsEnabled=AuroraAppearanceOpen;
        AuroraAppearanceReview.IsEnabled=AuroraAppearanceOpen && auroraAppearancePending is not null && !auroraAppearanceReviewing;
    }
    private bool TryAuroraAppearancePort(out ushort port)=>ushort.TryParse(AuroraAppearancePort.Text,NumberStyles.None,CultureInfo.InvariantCulture,out port)&&port!=0;

    private void ClearAuroraAppearanceFields(bool cancelTicket)
    {
        auroraAppearanceExpiry.Stop();
        if(cancelTicket)auroraAppearancePending?.Ticket.Cancel();
        auroraAppearancePending=null;auroraAppearanceCatalog=null;
        AuroraAppearancePort.Clear();AuroraAppearanceKey.Clear();AuroraAppearanceTicket.Clear();AuroraAppearanceName.Clear();AuroraAppearanceMatched.Clear();
        AuroraAppearanceTicketPanel.Visibility=AuroraAppearanceReviewPanel.Visibility=Visibility.Collapsed;
    }
    private void ResetAuroraAppearance(string status,bool collapse)
    {
        if(!auroraAppearanceReady||auroraAppearanceResetting)return;
        auroraAppearanceResetting=true;
        try
        {
            ++auroraAppearanceGeneration;
            auroraAppearanceActive?.Cancel();
            ClearAuroraAppearanceFields(cancelTicket:true);
            if(localCommandFromAurora)ClearSequenceOffer();
            if(collapse)AuroraAppearancePanel.IsExpanded=false;
            AuroraAppearanceStatus.Text=TranslateStudio(status);
        }
        finally { auroraAppearanceResetting=false; }
        RenderAppearanceSequence();RenderAuroraAppearance();
    }
    private void AuroraAppearanceEdited(object sender,TextChangedEventArgs e)
    {
        if(!auroraAppearanceReady||auroraAppearanceResetting)return;
        if(auroraAppearanceActive is not null || auroraAppearancePending is not null || localCommandFromAurora)
            ResetAuroraAppearance(AppearanceCancelled,false);
        else RenderAuroraAppearance();
    }
    private void AuroraAppearanceKeyChanged(object sender,RoutedEventArgs e)
    {
        if(!auroraAppearanceReady||auroraAppearanceResetting)return;
        if(auroraAppearanceActive is not null || auroraAppearancePending is not null || localCommandFromAurora)
            ResetAuroraAppearance(AppearanceCancelled,false);
        else RenderAuroraAppearance();
    }
    private void CancelAuroraAppearance(object sender,RoutedEventArgs e)
    { if(AuroraAppearanceOpen)ResetAuroraAppearance(AppearanceCancelled,false); }

    private async void ReceiveAuroraAppearance(object sender,RoutedEventArgs e)
    {
        if(!AuroraAppearanceEditable || localCommandFromAurora || !TryAuroraAppearancePort(out ushort port))return;
        await ExchangeAuroraAppearance(port);
    }
    private async Task ExchangeAuroraAppearance(ushort port)
    {
        byte[]? key=ReadAuroraCode(AuroraAppearanceKey);
        CancellationTokenSource? attempt=null;
        long generation=0;
        string? name=null;
        SequenceCatalogSnapshot? bound=null;
        string status=AppearanceUnconfirmed;
        try
        {
            auroraAppearanceResetting=true;
            try{AuroraAppearanceKey.Clear();}
            finally{auroraAppearanceResetting=false;}
            if(key is null){AuroraAppearanceStatus.Text=TranslateStudio("Проверь одноразовый код из 32 шестнадцатеричных символов.");return;}
            var catalog=new AppearanceSequenceCatalog(store);
            bound=catalog.Inspect().Snapshot;
            if(bound is null||bound.Entries.Count==0){AuroraAppearanceStatus.Text=TranslateStudio("Нужен непустой доступный каталог сценариев.");return;}
            attempt=new CancellationTokenSource();auroraAppearanceActive=attempt;auroraAppearanceCatalog=bound;
            generation=++auroraAppearanceGeneration;
            AuroraAppearanceStatus.Text=TranslateStudio("Проверка локального сопряжения сценария…");
            RenderAuroraAppearance();
            void ShowComparison(string ticket)
            {
                if(generation!=auroraAppearanceGeneration||!AuroraAppearanceOpen||!ReferenceEquals(auroraAppearanceActive,attempt)||
                    !SameAuroraCatalog(bound,catalog.Inspect().Snapshot)) { attempt.Cancel();return; }
                AuroraAppearanceTicket.Text=ticket;AuroraAppearanceTicketPanel.Visibility=Visibility.Visible;
                AuroraAppearanceStatus.Text=TranslateStudio("Ожидается явное разрешение предложения в Aurora.");
            }
            name=await AuroraProposalSession.ReceiveAppearanceNameAsync(port,key,ShowComparison,attempt.Token);
            status=AppearanceReceived;
        }
        catch(OperationCanceledException){status=AppearanceCancelled;}
        catch(Exception ex) when(ex is IOException or InvalidDataException or SocketException or InvalidOperationException or CryptographicException or NotSupportedException or ArgumentException)
        { status=AppearanceUnconfirmed; } // no private text/key/error details in logs
        finally
        {
            if(key is not null)CryptographicOperations.ZeroMemory(key);
            if(attempt is not null)
            {
                if(ReferenceEquals(auroraAppearanceActive,attempt))auroraAppearanceActive=null;
                attempt.Dispose();
            }
            if(attempt is not null && generation==auroraAppearanceGeneration && !auroraAppearanceClosed)
            {
                auroraAppearanceResetting=true;
                try
                {
                    ClearAuroraAppearanceFields(cancelTicket:true);
                    // Receipt was only transport acknowledgement. No catalog lookup is
                    // allowed unless the exact initial snapshot is still current.
                    if(name is not null && status==AppearanceReceived && AuroraAppearanceOpen && bound is not null)
                    {
                        var catalog=new AppearanceSequenceCatalog(store);
                        if(!SameAuroraCatalog(bound,catalog.Inspect().Snapshot))status=AppearanceChanged;
                        else if(AppearanceLocalCommand.Match(bound,name,out var id)!=LocalAppearanceMatch.Matched)status=AppearanceNoMatch;
                        else
                        {
                            var ticket=new LocalAppearanceCommandTicket(bound,id,localCommandClock);
                            if(ticket.Read(catalog,AuroraAppearanceOpen) is not {} selected)status=AppearanceChanged;
                            else
                            {
                                auroraAppearancePending=new(ticket);auroraAppearanceCatalog=bound;
                                AuroraAppearanceName.Text=name;AuroraAppearanceMatched.Text=selected.Sequence.Name;
                                AuroraAppearanceReviewPanel.Visibility=Visibility.Visible;
                            }
                        }
                    }
                    AuroraAppearanceStatus.Text=TranslateStudio(status);
                }
                finally{auroraAppearanceResetting=false;}
                AuroraAppearanceDeadline(null,EventArgs.Empty);
            }
            RenderAuroraAppearance();
        }
    }

    private void AuroraAppearanceDeadline(object? sender,EventArgs e)
    {
        auroraAppearanceExpiry.Stop();
        if(auroraAppearancePending is not {} pending)return;
        var remaining=pending.Ticket.Remaining(AuroraAppearanceOpen);
        if(remaining<=TimeSpan.Zero){ResetAuroraAppearance(AppearanceExpired,false);return;}
        auroraAppearanceExpiry.Interval=remaining;auroraAppearanceExpiry.Start();
    }
    private void ReviewAuroraAppearance(object sender,RoutedEventArgs e)
    {
        if(!AuroraAppearanceOpen||auroraAppearanceReviewing||auroraAppearancePending is not {} pending)return;
        long generation=auroraAppearanceGeneration;
        auroraAppearanceReviewing=true;
        RenderAuroraAppearance();
        bool opened=false;
        try
        {
            // No call to Apply. The existing V41 catalog ticket survives this
            // transfer of ownership, including its original 60-second deadline.
            if(sequenceOffer is not null||localCommandPreview is not null){ClearSequenceOffer();RenderAppearanceSequence();}
            opened=OpenBoundLocalCommand(pending.Ticket,()=>AuroraAppearanceOpen&&generation==auroraAppearanceGeneration&&ReferenceEquals(pending,auroraAppearancePending),fromAurora:true);
        }
        finally
        {
            auroraAppearanceReviewing=false;
            if(generation==auroraAppearanceGeneration && ReferenceEquals(pending,auroraAppearancePending))
            {
                auroraAppearanceResetting=true;
                try{ClearAuroraAppearanceFields(cancelTicket:!opened);AuroraAppearanceStatus.Text=TranslateStudio(opened?
                    "Открыт предпросмотр сценария. Применение требует отдельного подтверждения в Studio.":AppearanceCancelled);}
                finally{auroraAppearanceResetting=false;}
            }
            RenderAuroraAppearance();
        }
    }
}
