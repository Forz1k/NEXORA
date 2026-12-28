using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly DispatcherTimer dailyWake=new(DispatcherPriority.Background);
    private TimeProvider dailyClock=TimeProvider.System;
    private SequenceCatalogSnapshot? dailySnapshot;
    private AppearanceReminder? dailyOccurrence,dailyPreviewOrigin;
    private bool dailyWindowLoaded,dailyClaimed,dailyTimeWatching,dailyClosed;
    private Guid? dailySuppressed,dailyObservedRule;
    private DateTimeOffset dailyObservedUtc;
    private long dailyAvailabilityEpoch;
    private string? dailyIssue;
    private bool DailyHasRule=>dailySnapshot?.Daily is not null || sequenceCatalogSnapshot?.Daily is not null;

    private void InitializeDailyReminder()
    {
        dailyWake.Tick+=DailyDeadline;
        SequenceCatalogPanel.Collapsed+=(_,_)=>{
            if(dailyPreviewOrigin is not null){ClearSequenceOffer();RenderAppearanceSequence();}
        };
        Closed+=(_,_)=>{
            dailyClosed=true;StopDailyOccurrence();dailyWake.Tick-=DailyDeadline;
        };
    }

    private TimeZoneInfo? GetDailyZone()
    {
        try
        {
            // Read fresh local zone rules only at a visible session start,
            // deadline, or deliberate review. No OS settings are changed.
            if(ReferenceEquals(dailyClock,TimeProvider.System))TimeZoneInfo.ClearCachedData();
            return dailyClock.LocalTimeZone;
        }
        catch(Exception ex) when(ex is TimeZoneNotFoundException or InvalidTimeZoneException or
            InvalidOperationException or System.Security.SecurityException or NotSupportedException)
        {return null;}
    }

    private bool DailyWatchClock()
    {
        if(dailyTimeWatching)return true;
        try{SystemEvents.TimeChanged+=DailySystemTimeChanged;dailyTimeWatching=true;return true;}
        catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {return false;}
    }
    private void DailyStopWatchingClock()
    {
        if(!dailyTimeWatching)return;
        dailyTimeWatching=false;SystemEvents.TimeChanged-=DailySystemTimeChanged;
    }
    private void DailySystemTimeChanged(object? sender,EventArgs e)
    {
        // This is only a conservative invalidation hint; the UTC/monotonic and
        // fresh zone fences also run at the deadline and before/after consent.
        if(Dispatcher.HasShutdownStarted)return;
        var identity=dailySnapshot?.Daily?.RuleId;
        Dispatcher.BeginInvoke((Action)(()=>{
            if(dailyTimeWatching&&identity is not null&&dailySnapshot?.Daily?.RuleId==identity&&ReminderWindowAvailable)
                SuspendDaily("Часы или часовой пояс изменились. Включи ежедневное напоминание заново.");
        }));
    }

    // One read on entry into eligible visible Studio; no filesystem watcher,
    // service, scheduler, hidden startup or read of an existing rule when held.
    private void RefreshDailyAvailability()
    {
        if(dailyClosed)return;
        if(!ReminderWindowAvailable)
        {
            if(dailyWindowLoaded){dailyAvailabilityEpoch++;ObserveDailyWall();}
            dailyWindowLoaded=false;
            StopDailyOccurrence();
            RenderReminderSchedules();return;
        }
        if(dailyWindowLoaded)return;
        dailyWindowLoaded=true;
        var current=new AppearanceSequenceCatalog(store).Inspect().Snapshot;
        dailySnapshot=current;
        dailyIssue=current is null?"Каталог недоступен. Ежедневное напоминание не запущено.":null;
        // Don't refresh an already open editor list implicitly except on this
        // visible transition: exact catalog checks invalidate stale offers.
        if(sequenceCatalogRead&&sequenceCatalogSnapshot?.Stamp!=current?.Stamp)
            SetSequenceCatalog(current,SelectedCatalogChoice?.Id);
        ScheduleDailyNext();
    }

    // While this Studio survives, keep only the latest observed clock for
    // this rule, including the last eligible moment before a hold. A backwards
    // move during a hold must not recreate earlier unclaimed local dates.
    private bool ObserveDailyWall()
    {
        if(dailySnapshot?.Daily is not {} rule)return true;
        var now=dailyClock.GetUtcNow();
        if(dailyObservedRule==rule.RuleId&&now<dailyObservedUtc)return false;
        dailyObservedRule=rule.RuleId;dailyObservedUtc=now;return true;
    }

    private void DailyCatalogObserved(SequenceCatalogSnapshot? current)
    {
        if(!dailyWindowLoaded || dailyClosed)return;
        if(dailySnapshot?.Scope==current?.Scope&&dailySnapshot?.Stamp==current?.Stamp)return;
        dailyAvailabilityEpoch++;
        bool hadRule=dailySnapshot?.Daily is not null;
        StopDailyOccurrence();
        dailySnapshot=current;
        dailySuppressed=current?.Daily?.RuleId;
        dailyIssue=current is null?"Каталог недоступен. Ежедневное напоминание не запущено.":
            hadRule || current.Daily is not null?"Каталог изменился. Ежедневное напоминание остановлено.":null;
        // A catalog externally edited in this live Studio cannot confer fresh
        // scheduling consent. Successful ordinary catalog edits clear the rule.
        RenderReminderSchedules();
    }

    private void StopDailyOccurrence()
    {
        dailyWake.Stop();DailyStopWatchingClock();
        dailyOccurrence?.Cancel();dailyOccurrence=null;dailyClaimed=false;
        if(dailyPreviewOrigin is not null)
        {
            dailyPreviewOrigin=null;ClearSequenceOffer();SequenceApply.IsEnabled=false;
        }
    }

    private void ScheduleDailyNext()
    {
        StopDailyOccurrence();
        if(!ReminderWindowAvailable||dailyClosed||dailySnapshot?.Daily is not {} rule||
            rule.Suspended||dailySuppressed==rule.RuleId||appearanceReminder?.Live==true)
        {RenderReminderSchedules();return;}
        var zone=GetDailyZone();
        if(zone is null||!ObserveDailyWall()||!rule.ClockCompatible(zone,dailyClock.GetUtcNow()))
        {SuspendDaily("Часы или часовой пояс изменились. Включи ежедневное напоминание заново.");return;}
        dailyOccurrence=AppearanceReminder.CreateDaily(dailySnapshot,zone,dailyClock);
        if(dailyOccurrence is not null && !DailyWatchClock())
        {SuspendDaily("Изменения часов нельзя отслеживать. Включи ежедневное напоминание заново.");return;}
        dailyIssue=null;
        QueueDailyWake();RenderReminderSchedules();
    }

    private void QueueDailyWake()
    {
        dailyWake.Stop();
        if(dailyOccurrence is not {Live:true} occurrence||!ReminderWindowAvailable)return;
        var interval=occurrence.NextDelay();
        // An offer may not survive local midnight, including the last day.
        if(dailyClaimed&&GetDailyZone() is {} zone)
        {
            var local=TimeZoneInfo.ConvertTime(dailyClock.GetUtcNow(),zone);
            var midnight=TimeSpan.FromDays(1)-local.TimeOfDay;
            if(midnight<interval)interval=midnight;
        }
        dailyWake.Interval=interval<TimeSpan.FromMilliseconds(20)?TimeSpan.FromMilliseconds(20):interval;
        dailyWake.Start();
    }

    private void PublishDailySnapshot(SequenceCatalogSnapshot current)
    {
        dailySnapshot=current;
        if(sequenceCatalogRead)SetSequenceCatalog(current,SelectedCatalogChoice?.Id);
    }

    private void SuppressDaily(string issue)
    {
        dailyAvailabilityEpoch++;dailySuppressed=dailySnapshot?.Daily?.RuleId;StopDailyOccurrence();dailyIssue=issue;
        RenderAppearanceSequence();
    }

    private void SuspendDaily(string issue)
    {
        // Only a previously opted-in rule can be suspended; the original
        // sequence and all preferences remain untouched. Uncertain writes are
        // never retried or treated as successful. The session stops regardless.
        var expected=dailySnapshot;
        SuppressDaily(issue);
        if(!ReminderWindowAvailable||expected?.Daily is not {Suspended:false})return;
        var result=new AppearanceSequenceCatalog(store).SuspendDaily(expected);
        if(result.Outcome==CatalogOutcome.Saved&&result.Snapshot is {} current)PublishDailySnapshot(current);
        else dailyIssue="Не удалось сохранить остановку. Проверь каталог перед следующим запуском.";
        RenderReminderSchedules();
    }

    private void DailyDeadline(object? sender,EventArgs e)
    {
        dailyWake.Stop();
        if(!ReminderWindowAvailable){RefreshDailyAvailability();return;}
        if(dailyOccurrence is not {} occurrence||dailySnapshot?.Daily is not {} rule)return;
        var zone=GetDailyZone();
        var state=occurrence.Advance(true);
        if(zone is null||!ObserveDailyWall()||!rule.ClockCompatible(zone,dailyClock.GetUtcNow())||state==ReminderState.ClockChanged||!rule.DueMatches(occurrence.Due,zone))
        {SuspendDaily("Часы или часовой пояс изменились. Включи ежедневное напоминание заново.");return;}
        if(state==ReminderState.Waiting){QueueDailyWake();return;}
        if(!occurrence.Live || !rule.InWindow(occurrence.Due,zone,dailyClock.GetUtcNow(),claimed:dailyClaimed))
        {
            // Missed/expired occurrence is not a request to catch up.
            ScheduleDailyNext();RenderAppearanceSequence();return;
        }
        var catalog=new AppearanceSequenceCatalog(store);
        if(!dailyClaimed)
        {
            var result=catalog.ClaimDaily(occurrence.Snapshot,occurrence.Due,zone,dailyClock);
            if(result.Outcome!=CatalogOutcome.Saved||result.Snapshot is not {} consumed)
            {SuppressDaily("Не удалось подтвердить дату в каталоге. Предложение не открыто.");return;}
            // The durable date is consumed even if the UI was held or the
            // claim took too long. Do not retry or display a stale offer.
            dailySnapshot=consumed;
            if(GetDailyZone() is not {} actualZone||!consumed.Daily!.ClockCompatible(actualZone,dailyClock.GetUtcNow())||
                !consumed.Daily.DueMatches(occurrence.Due,actualZone))
            {PublishDailySnapshot(consumed);SuspendDaily("Часы или часовой пояс изменились. Включи ежедневное напоминание заново.");return;}
            if(!ReferenceEquals(occurrence,dailyOccurrence)||!ReminderWindowAvailable||
                occurrence.Advance(true)!=ReminderState.Ready||!occurrence.BindClaim(consumed,actualZone))
            {PublishDailySnapshot(consumed);ScheduleDailyNext();RenderAppearanceSequence();return;}
            dailyClaimed=true;PublishDailySnapshot(consumed);
        }
        if(catalog.Open(occurrence.Snapshot,occurrence.EntryId).Outcome!=CatalogOutcome.Opened)
        {SuppressDaily("Каталог изменился. Ежедневное напоминание остановлено.");return;}
        RenderReminderSchedules();QueueDailyWake();
    }

    private void RenderDaily()
    {
        if(SequenceDailyArm is null)return;
        var rule=dailySnapshot?.Daily;
        var selected=SelectedCatalogChoice;
        bool configured=rule is not null||sequenceCatalogSnapshot?.Daily is not null;
        SequenceDailyTime.IsEnabled=SequenceDailyArm.IsEnabled=CanUseCatalog&&!configured&&appearanceReminder?.Live!=true;
        SequenceDailyArm.IsEnabled&=selected is not null;
        SequenceDailyRevoke.IsEnabled=CanUseCatalog&&sequenceCatalogSnapshot?.Daily is not null;
        bool show=ReminderWindowAvailable&&dailyClaimed&&dailyOccurrence?.State==ReminderState.Ready;
        SequenceDailyReview.IsEnabled=CanEditSequence&&show;
        DailyHeaderButton.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        string status=dailyIssue??(rule is null?"Ежедневное напоминание выключено.":rule.Suspended?
            "Ежедневное напоминание приостановлено. Отключи и настрой заново.":
            dailySuppressed==rule.RuleId?"Каталог изменился. Ежедневное напоминание остановлено.":
            dailyOccurrence?.State==ReminderState.Ready&&dailyClaimed?"Время наступило. Открой предпросмотр.":
            dailyOccurrence?.State==ReminderState.Reviewed?"Предпросмотр открыт. Применение требует подтверждения.":
            dailyOccurrence is not null?"Следующий ежедневный предпросмотр":
            !ReminderWindowAvailable?"Ежедневное напоминание ждёт открытой Studio.":"Срок ежедневного напоминания истёк.");
        var entry=dailySnapshot?.Entries.SingleOrDefault(x=>x.Id==rule?.EntryId);
        SequenceDailyStatus.Text=TranslateStudio(status)+(rule is null?"":
            $" · {entry?.Sequence.Name} · {rule.Time.ToString("HH:mm",CultureInfo.InvariantCulture)} · {rule.ZoneId} · {TranslateStudio("До даты (не включая)")} {rule.EndsBefore:yyyy-MM-dd}")+
            (dailyOccurrence?.State==ReminderState.Waiting?$" · {dailyOccurrence.Due:yyyy-MM-dd HH:mm zzz}":"");
    }

    private void SequenceDailyArmClicked(object sender,RoutedEventArgs e)
    {
        if(!CanUseCatalog||DailyHasRule||appearanceReminder?.Live==true||SelectedCatalogChoice is not {} choice||
            sequenceCatalogSnapshot is not {} snapshot)return;
        if(!TimeOnly.TryParseExact(SequenceDailyTime.Text.Trim(),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)||
            GetDailyZone() is not {} zone||DailyAppearanceRule.Create(choice.Id,time,zone,dailyClock.GetUtcNow()) is null)
        {dailyIssue="Укажи однозначную настройку ежедневного времени (ЧЧ:ММ).";RenderReminderSchedules();return;}
        long epoch=dailyAvailabilityEpoch,consentTicks=dailyClock.GetTimestamp();
        var consentWall=dailyClock.GetUtcNow();
        if(!ConfirmAppearanceSequence(TranslateStudio("Сохранить ежедневное напоминание на 30 календарных дней? Только открытая Studio; пропуски не восполняются, применение всегда отдельно.")+
            $"\n\n{choice.Label} · {time.ToString("HH:mm",CultureInfo.InvariantCulture)} · {zone.Id}"))return;
        var elapsed=dailyClock.GetElapsedTime(consentTicks);var drift=(dailyClock.GetUtcNow()-consentWall)-elapsed;
        if(elapsed<TimeSpan.Zero||drift.Duration()>TimeSpan.FromSeconds(30)||epoch!=dailyAvailabilityEpoch||!CanUseCatalog||DailyHasRule||appearanceReminder?.Live==true||!ReferenceEquals(snapshot,sequenceCatalogSnapshot)||
            SelectedCatalogChoice?.Id!=choice.Id||GetDailyZone() is not {} freshZone||!freshZone.HasSameRules(zone)||freshZone.Id!=zone.Id)return;
        var result=new AppearanceSequenceCatalog(store).EnableDaily(snapshot,choice.Id,time,freshZone,dailyClock.GetUtcNow());
        if(result.Outcome!=CatalogOutcome.Saved||result.Snapshot is not {} current)
        {SetSequenceCatalog(result.Snapshot,choice.Id);dailyIssue="Не удалось сохранить ежедневное напоминание. Проверь каталог.";RenderReminderSchedules();return;}
        dailySuppressed=null;dailyIssue=null;
        PublishDailySnapshot(current);ScheduleDailyNext();RenderAppearanceSequence();
    }

    private void SequenceDailyRevokeClicked(object sender,RoutedEventArgs e)
    {
        if(!CanUseCatalog||sequenceCatalogSnapshot is not {Daily:{}} snapshot)return;
        StopDailyOccurrence();dailySuppressed=snapshot.Daily.RuleId;
        // Explicit click revokes only the reminder, never the saved sequence.
        var result=new AppearanceSequenceCatalog(store).RevokeDaily(snapshot);
        if(result.Outcome==CatalogOutcome.Saved&&result.Snapshot is {} current)
        {dailyIssue=null;dailySuppressed=null;PublishDailySnapshot(current);}
        else
        {
            SetSequenceCatalog(result.Snapshot,SelectedCatalogChoice?.Id);
            dailyIssue="Не удалось отключить запись на диске. Напоминание остановлено в этой Studio; проверь каталог.";
        }
        RenderAppearanceSequence();
    }

    private bool ValidateDailyReview(AppearanceReminder occurrence,bool edited)
    {
        if(!ReferenceEquals(occurrence,dailyOccurrence)||!dailyClaimed||!ReminderWindowAvailable||
            !CanEditSequence||!SequenceCatalogPanel.IsExpanded)return false;
        if(dailySnapshot?.Daily is not {} rule||GetDailyZone() is not {} zone||!ObserveDailyWall()||!rule.ClockCompatible(zone,dailyClock.GetUtcNow())||!rule.DueMatches(occurrence.Due,zone))
        {SuspendDaily("Часы или часовой пояс изменились. Включи ежедневное напоминание заново.");return false;}
        var state=occurrence.Advance(true);
        if(state==ReminderState.ClockChanged)
        {SuspendDaily("Часы или часовой пояс изменились. Включи ежедневное напоминание заново.");return false;}
        if(state!=(edited?ReminderState.Reviewed:ReminderState.Ready)||
            !rule.InWindow(occurrence.Due,zone,dailyClock.GetUtcNow(),claimed:true))
        {ScheduleDailyNext();RenderAppearanceSequence();return false;}
        if(new AppearanceSequenceCatalog(store).Open(occurrence.Snapshot,occurrence.EntryId).Outcome!=CatalogOutcome.Opened)
        {SuppressDaily("Каталог изменился. Ежедневное напоминание остановлено.");return false;}
        return true;
    }

    private void SequenceDailyReviewClicked(object sender,RoutedEventArgs e)
    {
        if(!ReminderWindowAvailable||!dailyClaimed||dailyOccurrence is not {State:ReminderState.Ready} occurrence)return;
        if(!OpenReminderReviewSurface())return;
        if(!ValidateDailyReview(occurrence,false))return;
        var catalog=new AppearanceSequenceCatalog(store);
        var target=occurrence.ReadForReview(catalog,true);
        if(target is null){SuppressDaily("Каталог изменился. Ежедневное напоминание остановлено.");return;}
        if(ReplacesSavedDraft(target.Sequence)&&!ConfirmAppearanceSequence(TranslateStudio("Заменить текущий черновик выбранным сохранённым сценарием?")))return;
        if(!ValidateDailyReview(occurrence,false)||occurrence.ReadForReview(catalog,true) is not {} fresh||
            !occurrence.MarkReviewed(CanEditSequence))return;
        LoadSavedDraft(fresh.Sequence);SequencePreviewClicked(sender,e);
        if(sequenceOffer is not null)
        {
            dailyPreviewOrigin=occurrence;
            if(ValidateDailyReview(occurrence,true))SequencePreviewText.BringIntoView();
            else {ClearSequenceOffer();RenderAppearanceSequence();}
        }
        else ScheduleDailyNext();
        RenderReminderSchedules();QueueDailyWake();
    }

    private bool CheckDailyPreview()
    {
        if(dailyPreviewOrigin is not {} occurrence)return true;
        if(ValidateDailyReview(occurrence,true))return true;
        ClearSequenceOffer();RenderAppearanceSequence();return false;
    }

    private void DropDailyPreview()
    {
        if(dailyPreviewOrigin is null)return;
        dailyPreviewOrigin=null;
        // An abandonment or Apply (declined or completed) consumes this day.
        // No subsequent automatic second preview of the same occurrence.
        ScheduleDailyNext();
    }
}
