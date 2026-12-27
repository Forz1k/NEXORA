using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private LocalAppearanceCommandTicket? localCommandPreview;
    private bool localCommandFromAurora;
    private readonly DispatcherTimer localCommandExpiry=new(DispatcherPriority.Background);
    private TimeProvider localCommandClock=TimeProvider.System;
    private long localCommandGeneration;
    private bool CanLookupLocalCommand=>CanEditSequence&&SequenceCatalogPanel.IsExpanded;

    private void InitializeLocalCommand()
    {
        localCommandExpiry.Tick+=LocalCommandDeadline;
        SequenceCatalogPanel.Collapsed+=(_,_)=>RefreshLocalCommandAvailability();
        Closed+=(_,_)=>{if(localCommandPreview is not null)ClearSequenceOffer();localCommandExpiry.Stop();localCommandExpiry.Tick-=LocalCommandDeadline;SequenceCommandInput.Clear();};
    }

    private void RenderLocalCommand()
    {
        if(SequenceCommandInput is null)return;
        SequenceCommandInput.IsEnabled=SequenceCommandLookup.IsEnabled=CanLookupLocalCommand;
    }

    private void DropLocalCommandPreview()
    {
        if(localCommandPreview is not {} ticket)return;
        bool fromAurora=localCommandFromAurora;
        ticket.Cancel();localCommandPreview=null;localCommandFromAurora=false;localCommandExpiry.Stop();
        if(fromAurora&&auroraAppearanceReady&&!auroraAppearanceResetting)AuroraAppearanceStatus.Text=TranslateStudio("Предпросмотр из Aurora закрыт.");
        SequenceCommandStatus.Text=TranslateStudio("Предпросмотр команды закрыт.");
    }

    private void RefreshLocalCommandAvailability()
    {
        if(SequenceCommandInput is null||CanLookupLocalCommand)return;
        localCommandGeneration++;
        if(SequenceCommandInput.Text.Length>0)SequenceCommandInput.Clear();
        if(localCommandPreview is not null){ClearSequenceOffer();RenderAppearanceSequence();}
        RenderLocalCommand();
    }

    private void LocalCommandCatalogUpdated(SequenceCatalogSnapshot? current)
    {
        if(localCommandPreview is not {} ticket)return;
        if(current is not null&&current.Scope==ticket.Snapshot.Scope&&current.Stamp==ticket.Snapshot.Stamp)return;
        ticket.CatalogChanged();EndLocalCommandPreview(ticket);
    }

    private void EndLocalCommandPreview(LocalAppearanceCommandTicket ticket)
    {
        ClearSequenceOffer();
        SequenceCommandStatus.Text=LocalCommandFailure(ticket);
        RenderAppearanceSequence();
    }

    private string LocalCommandFailure(LocalAppearanceCommandTicket ticket)=>TranslateStudio(ticket.State switch{
        LocalAppearanceCommandState.Expired=>"Время команды истекло. Введи название снова.",
        LocalAppearanceCommandState.CatalogChanged=>"Каталог изменился или недоступен. Команда не применена.",
        _=>"Команда отменена. Настройки не изменены."
    });

    private void LocalCommandDeadline(object? sender,EventArgs e)
    {
        localCommandExpiry.Stop();
        if(localCommandPreview is not {} ticket)return;
        var remaining=ticket.Remaining(CanReviewCurrentLocalCommand);
        if(remaining<=TimeSpan.Zero){EndLocalCommandPreview(ticket);return;}
        localCommandExpiry.Interval=remaining;localCommandExpiry.Start();
    }

    private void SequenceCommandChanged(object sender,RoutedEventArgs e)
    {
        if(!ready)return;
        localCommandGeneration++;
        InvalidatePendingAuroraAppearance();
        if(!CanLookupLocalCommand&&SequenceCommandInput.Text.Length>0)SequenceCommandInput.Clear();
        if(localCommandPreview is not null){ClearSequenceOffer();RenderAppearanceSequence();}
    }

    private void SequenceCommandKey(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter||!CanLookupLocalCommand)return;
        e.Handled=true;LookupSequenceCommand(sender,e);
    }

    private void LookupSequenceCommand(object sender,RoutedEventArgs e)
    {
        if(!CanLookupLocalCommand)return;
        long requestedAt=localCommandClock.GetTimestamp();
        var phrase=SequenceCommandInput.Text;SequenceCommandInput.Clear();
        // A new submitted lookup supersedes any older explicit preview,
        // without changing the existing draft even on an unknown command.
        if(sequenceOffer is not null||localCommandPreview is not null){ClearSequenceOffer();RenderAppearanceSequence();}
        // Refresh through the existing guarded catalog path. No file is written;
        // the transient typed phrase never enters history or a stored catalog.
        RefreshSequenceCatalog();
        if(sequenceCatalogSnapshot is not {} snapshot)
        {SequenceCommandStatus.Text=TranslateStudio("Каталог недоступен. Команда не найдена.");return;}
        var hit=AppearanceLocalCommand.Match(snapshot,phrase,out var id);
        if(hit!=LocalAppearanceMatch.Matched)
        {
            SequenceCommandStatus.Text=TranslateStudio(hit switch{
                LocalAppearanceMatch.Ambiguous=>"Несколько сценариев совпадают. Выбери запись в каталоге.",
                LocalAppearanceMatch.Unknown=>"Сценарий с таким названием не найден.",
                _=>"Введи одно название без управляющих символов."
            });
            return;
        }

        long generation=localCommandGeneration;
        var ticket=new LocalAppearanceCommandTicket(snapshot,id,localCommandClock,requestedAt);
        OpenBoundLocalCommand(ticket,()=>generation==localCommandGeneration&&CanLookupLocalCommand,fromAurora:false);
    }

    // Both keyboard lookup and the independently approved typed Aurora proposal
    // use exactly one catalog ticket and the existing draft/preview/apply flow.
    // The incoming name never becomes an executable command or a new saved entry.
    private bool OpenBoundLocalCommand(LocalAppearanceCommandTicket ticket,Func<bool> permitted,bool fromAurora)
    {
        var catalog=new AppearanceSequenceCatalog(store);
        if(ticket.Read(catalog,permitted()) is not {} entry)
        {SequenceCommandStatus.Text=LocalCommandFailure(ticket);return false;}
        // Preserve a different unsaved editor draft until the user expressly agrees.
        if(ReplacesSavedDraft(entry.Sequence)&&!ConfirmAppearanceSequence(TranslateStudio("Заменить текущий черновик выбранным сохранённым сценарием?")+"\n\n"+entry.Sequence.Name))
        {ticket.Cancel();SequenceCommandStatus.Text=LocalCommandFailure(ticket);return false;}
        if(!permitted()){ticket.Cancel();SequenceCommandStatus.Text=LocalCommandFailure(ticket);return false;}
        if(ticket.Read(catalog,true) is not {} fresh)
        {SequenceCommandStatus.Text=LocalCommandFailure(ticket);return false;}
        LoadSavedDraft(fresh.Sequence);
        SequencePreviewClicked(SequenceCommandLookup,new RoutedEventArgs());
        if(sequenceOffer is null){ticket.Cancel();SequenceCommandStatus.Text=LocalCommandFailure(ticket);return false;}
        if(ticket.Read(catalog,permitted()) is null)
        {ClearSequenceOffer();SequenceCommandStatus.Text=LocalCommandFailure(ticket);RenderAppearanceSequence();return false;}
        localCommandPreview=ticket;localCommandFromAurora=fromAurora;
        SequencePreviewText.Text=TranslateStudio(fromAurora?"Сценарий из Aurora:":"Сценарий команды:")+" "+fresh.Sequence.Name+"\n"+SequencePreviewText.Text;
        SequenceCommandStatus.Text=TranslateStudio("Команда найдена. Проверь предпросмотр и отдельно подтверди применение.");
        SequencePreviewText.BringIntoView();LocalCommandDeadline(null,EventArgs.Empty);
        return localCommandPreview==ticket;
    }

    private bool CanReviewCurrentLocalCommand=>CanLookupLocalCommand&&(!localCommandFromAurora||AuroraAppearanceOpen);
    private bool CheckLocalCommandPreview()
    {
        if(localCommandPreview is not {} ticket)return true;
        if(ticket.Read(new AppearanceSequenceCatalog(store),CanReviewCurrentLocalCommand)!=null)return true;
        EndLocalCommandPreview(ticket);return false;
    }

    // Shared draft transfer for saved catalog open, reminder and local command.
    private bool ReplacesSavedDraft(AppearanceSequence target)
    {
        var current=DraftSequence();
        return (sequenceDraft.Count>0||SequenceName.Text.Length>0)&&
            (current is null||!System.Linq.Enumerable.SequenceEqual(current.Export(),target.Export()));
    }
    private void LoadSavedDraft(AppearanceSequence target)
    {
        syncingSequence=true;
        try{SequenceName.Text=target.Name;sequenceDraft.Clear();sequenceDraft.AddRange(target.Steps);}
        finally{syncingSequence=false;}
        SetSequenceSteps(0);
    }
}
