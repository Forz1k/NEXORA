using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private AppearanceReminder? appearanceReminder, reminderPreviewOrigin;
    private readonly DispatcherTimer reminderWake = new(DispatcherPriority.Background);
    private TimeProvider reminderClock = TimeProvider.System;
    private bool ReminderWindowAvailable => ready && !safeMode && !readOnly && !gaming && desktopNotificationsActive &&
        !desktopSessionLocked && IsVisible && WindowState!=WindowState.Minimized;
    private void InitializeAppearanceReminder()
    {
        reminderWake.Tick+=ReminderDeadline;
        Closed+=(_,_)=>{reminderWake.Stop();reminderWake.Tick-=ReminderDeadline;appearanceReminder?.Cancel();};
        SequenceCatalogPanel.Expanded+=(_,_)=>{
            if(SequenceReminderDate.Text.Length!=0)return;
            var next=TimeZoneInfo.ConvertTime(reminderClock.GetUtcNow().AddMinutes(5),reminderClock.LocalTimeZone);
            SequenceReminderDate.Text=next.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            SequenceReminderTime.Text=next.ToString("HH:mm",CultureInfo.InvariantCulture);
        };
    }

    private void RenderReminderSchedules()
    {
        // Both actual schedule forms share one documented exclusion rule.
        // Render the corresponding enabled/status state together whenever
        // either changes; keep the hard execution guards in the handlers.
        RenderReminder();
        RenderDaily();
    }

    private void RenderReminder()
    {
        if(SequenceReminderArm is null)return;
        var state=appearanceReminder?.State;
        bool live=appearanceReminder?.Live==true;
        SequenceReminderArm.IsEnabled=CanUseCatalog && SelectedCatalogChoice is not null && !live && !DailyHasRule;
        SequenceReminderCancel.IsEnabled=ReminderWindowAvailable && live;
        SequenceReminderReview.IsEnabled=CanEditSequence && state==ReminderState.Ready;
        ReminderHeaderButton.Visibility=ReminderWindowAvailable && state==ReminderState.Ready?Visibility.Visible:Visibility.Collapsed;
        SequenceReminderDate.IsEnabled=SequenceReminderTime.IsEnabled=CanUseCatalog && !live && !DailyHasRule;
    }

    private void UpdateReminderStatus()
    {
        if(appearanceReminder is not {} r)return;
        string text=r.State switch{
            ReminderState.Waiting=>"Запланирован предпросмотр",
            ReminderState.Ready=>"Время наступило. Открой предпросмотр.",
            ReminderState.Reviewed=>"Предпросмотр открыт. Применение требует подтверждения.",
            ReminderState.Finished=>"Напоминание завершено.",
            ReminderState.ClockChanged=>"Часы изменились. Запланируй заново.",
            ReminderState.Expired=>"Время истекло. Сценарий не запущен.",
            ReminderState.CatalogChanged=>"Каталог изменился или недоступен. Запланируй заново.",
            _=>"Напоминание отменено."
        };
        SequenceReminderStatus.Text=TranslateStudio(text)+(r.State is ReminderState.Waiting or ReminderState.Ready
            ? $" · {r.Name} · {r.Due:yyyy-MM-dd HH:mm zzz}" : "");
    }

    private void QueueReminderWake()
    {
        reminderWake.Stop();
        if(appearanceReminder is not {Live:true} r)return;
        reminderWake.Interval=r.NextDelay();reminderWake.Start();
    }

    private void ReminderDeadline(object? sender,EventArgs e)
    {
        reminderWake.Stop();
        if(appearanceReminder is not {Live:true} r)return;
        var state=r.Advance(ReminderWindowAvailable);
        if(state==ReminderState.Ready) r.ReadForReview(new AppearanceSequenceCatalog(store),ReminderWindowAvailable);
        if(!r.Live && ReferenceEquals(reminderPreviewOrigin,r))ClearSequenceOffer();
        UpdateReminderStatus();RenderAppearanceSequence();QueueReminderWake();
    }

    private void CancelReminderForUnavailableWindow()
    {
        if(ReminderWindowAvailable || appearanceReminder is not {Live:true} r)return;
        r.Cancel();reminderWake.Stop();
        if(ReferenceEquals(reminderPreviewOrigin,r))ClearSequenceOffer();
        UpdateReminderStatus();RenderReminderSchedules();
    }

    private void SequenceReminderArmClicked(object sender,RoutedEventArgs e)
    {
        if(!CanUseCatalog||DailyHasRule||appearanceReminder?.Live==true||SelectedCatalogChoice is not {} choice||
            sequenceCatalogSnapshot is not {} snapshot)return;
        if(!DateTime.TryParseExact(SequenceReminderDate.Text.Trim(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day) ||
            !DateTime.TryParseExact(SequenceReminderTime.Text.Trim(),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time) ||
            AppearanceReminder.Create(snapshot,choice.Id,DateTime.SpecifyKind(day.Date.Add(time.TimeOfDay),DateTimeKind.Unspecified),
                    reminderClock.LocalTimeZone,reminderClock) is not {} next)
        {SequenceReminderStatus.Text=TranslateStudio("Выбери однозначное местное время в следующие 24 часа (ЧЧ:ММ).");return;}
        if(new AppearanceSequenceCatalog(store).Open(snapshot,choice.Id).Outcome!=CatalogOutcome.Opened)
        {SequenceReminderStatus.Text=TranslateStudio("Каталог изменился или недоступен. Запланируй заново.");return;}
        appearanceReminder=next;UpdateReminderStatus();RenderReminderSchedules();QueueReminderWake();
    }

    private void SequenceReminderCancelClicked(object sender,RoutedEventArgs e)
    {
        if(appearanceReminder is not {Live:true} r)return;
        r.Cancel();reminderWake.Stop();if(ReferenceEquals(reminderPreviewOrigin,r))ClearSequenceOffer();
        UpdateReminderStatus();RenderAppearanceSequence();
    }

    private void SequenceReminderReviewClicked(object sender,RoutedEventArgs e)
    {
        if(!ReminderWindowAvailable || appearanceReminder is not {State:ReminderState.Ready} r)return;
        if(!OpenReminderReviewSurface())return;
        var catalog=new AppearanceSequenceCatalog(store);
        var target=r.ReadForReview(catalog,CanEditSequence);
        if(target is null){UpdateReminderStatus();RenderReminderSchedules();return;}
        if(ReplacesSavedDraft(target.Sequence)&&!ConfirmAppearanceSequence(TranslateStudio("Заменить текущий черновик выбранным сохранённым сценарием?")))return;
        if(!ReferenceEquals(r,appearanceReminder)||r.ReadForReview(catalog,CanEditSequence) is not {} fresh||!r.MarkReviewed(CanEditSequence))
        {UpdateReminderStatus();RenderReminderSchedules();return;}
        LoadSavedDraft(fresh.Sequence);SequencePreviewClicked(sender,e);
        if(sequenceOffer is not null){reminderPreviewOrigin=r;SequencePreviewText.BringIntoView();}
        else r.Cancel();
        UpdateReminderStatus();RenderReminderSchedules();QueueReminderWake();
    }

    private bool CheckReminderPreview()
    {
        if(reminderPreviewOrigin is not {} r)return true;
        if(ReferenceEquals(r,appearanceReminder)&&r.CheckReviewed(new AppearanceSequenceCatalog(store),CanEditSequence))return true;
        ClearSequenceOffer();UpdateReminderStatus();RenderAppearanceSequence();return false;
    }
}
