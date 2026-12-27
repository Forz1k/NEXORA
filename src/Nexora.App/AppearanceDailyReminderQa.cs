using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed class DailyFixtureClock:TimeProvider
    {
        internal DateTimeOffset Wall=new(2027,2,3,11,59,59,750,TimeSpan.Zero);
        internal long Ticks;
        internal TimeZoneInfo Zone=TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow()=>Wall;
        public override long GetTimestamp()=>Ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override TimeZoneInfo LocalTimeZone=>Zone;
        internal void Step(TimeSpan span){Wall+=span;Ticks+=span.Ticks;}
    }
    // Existing guarded --qa-local-features-hosted synthetic profile only.
    private void VerifyAppearanceDailyReminderHosted(string fixtureRoot,Func<bool> guard,byte[] before)
    {
        void Require(bool ok,string step){if(!guard()||!ok)throw new InvalidOperationException("Daily reminder hosted QA: "+step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Untouched()=>File.ReadAllBytes(store.FilePath).SequenceEqual(before);
        var disk=new AppearanceSequenceCatalog(store);var original=prefs;
        var path=Path.Combine(fixtureRoot,AppearanceSequenceCatalog.FileName);
        var clock=new DailyFixtureClock();var oldClock=dailyClock;var oldConsent=sequenceHostedConsent;
        const string name="Синтетический ежедневный";
        var accent=prefs.Accent=="#667799"?"#778899":"#667799";
        Require(CanEditSequence&&!desktopAllowed&&disk.Load()!.Daily is null&&!dailyWake.IsEnabled&&
            !dailyTimeWatching&&appearanceReminder is null&&Untouched(),"no automatic startup rule");
        dailyClock=clock;
        try
        {
            SequenceCatalogPanel.IsExpanded=true;Click(SequenceNew);SequenceName.Text=name;
            SequenceKind.SelectedIndex=2;SequenceAccent.Text=accent;Click(SequenceAdd);Click(SequenceCatalogSave);
            var id=SelectedCatalogChoice!.Id;
            var legacy=File.ReadAllBytes(path);
            SequenceDailyTime.Text="25:11";Click(SequenceDailyArm);
            Require(disk.Load()!.Daily is null&&File.ReadAllBytes(path).SequenceEqual(legacy)&&!dailyWake.IsEnabled,"invalid time unchanged");
            SequenceDailyTime.Text="12:00";sequenceHostedConsent=_=>false;Click(SequenceDailyArm);
            Require(disk.Load()!.Daily is null&&File.ReadAllBytes(path).SequenceEqual(legacy)&&!dailyWake.IsEnabled,"decline opt-in");
            sequenceHostedConsent=_=>{SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);return true;};
            Click(SequenceDailyArm);
            Require(disk.Load()!.Daily is null&&File.ReadAllBytes(path).SequenceEqual(legacy)&&!dailyWake.IsEnabled,"held opt-in denied after modal");
            sequenceHostedConsent=_=>true;Click(SequenceDailyArm);
            Require(disk.Load()!.Daily is {Suspended:false} rule&&rule.EntryId==id&&dailyOccurrence?.State==ReminderState.Waiting&&
                dailyWake.IsEnabled&&dailyTimeWatching&&!SequenceReminderArm.IsEnabled&&!SequenceDailyArm.IsEnabled&&SequenceDailyRevoke.IsEnabled&&Untouched(),
                "persisted explicit daily rule; one-time collision prevented");
            Click(SequenceReminderArm);Require(appearanceReminder is null,"forged one-time click rejected while daily configured");
            var due=dailyOccurrence!.Due;
            SequenceName.Text="Несохранённый черновик";HomeNav.IsChecked=true;UpdateLayout();
            Require(HomeNav.IsChecked==true&&!ModesPage.IsVisible&&dailyOccurrence.State==ReminderState.Waiting,"waiting across pages");
            clock.Step(due-clock.Wall);
            // Real WPF DispatcherTimer and header, not just direct handler tests.
            var frame=new DispatcherFrame();var timeout=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(4)};
            EventHandler done=(_,_)=>{if(dailyClaimed)frame.Continue=false;};
            dailyWake.Tick+=done;timeout.Tick+=(_,_)=>frame.Continue=false;
            try{timeout.Start();Dispatcher.PushFrame(frame);}finally{timeout.Stop();dailyWake.Tick-=done;}
            Require(dailyClaimed&&dailyOccurrence?.State==ReminderState.Ready&&DailyHeaderButton.IsVisible&&HomeNav.IsChecked==true&&
                !SequenceApply.IsEnabled&&SequenceName.Text=="Несохранённый черновик"&&Untouched()&&
                new AppearanceSequenceCatalog(new SettingsStore(fixtureRoot)).Load()!.Daily!.ConsumedThrough==DateOnly.FromDateTime(due.DateTime),
                "real header ready only after durable claim; no nav, draft or appearance mutation");
            sequenceHostedConsent=_=>false;Click(DailyHeaderButton);
            Require(ModesPage.IsVisible&&SequenceCatalogPanel.IsExpanded&&SequenceName.Text=="Несохранённый черновик"&&
                !SequenceApply.IsEnabled&&dailyOccurrence?.State==ReminderState.Ready&&Untouched(),"declined draft replacement");
            SequenceDailyStatus.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(fixtureRoot,"studio-daily-reminder.png"));
            sequenceHostedConsent=_=>true;Click(SequenceDailyReview);
            Require(dailyPreviewOrigin?.State==ReminderState.Reviewed&&SequenceName.Text==name&&SequenceApply.IsEnabled&&Untouched(),"explicit review without application");
            Click(SequenceApply);
            Require(prefs.Accent==accent&&store.Load().Value==prefs&&SequenceUndo.IsEnabled&&!SequenceApply.IsEnabled&&
                dailyPreviewOrigin is null&&!dailyClaimed&&dailyOccurrence?.Due==due.AddDays(1),"explicit application, advance exactly one day");
            Click(SequenceUndo);
            Require(prefs==original&&Untouched(),"undo preserves exact original preferences");
            // Actual shared lock/resume route, not a real OS lock. Restarts the
            // schedule from disk, never replays the already offered date.
            SetWallpaperSessionLocked(true);
            Require(!dailyWake.IsEnabled&&!dailyTimeWatching&&!DailyHeaderButton.IsVisible&&dailyOccurrence is null,"lifecycle hold stops timer");
            SetWallpaperSessionLocked(false);
            Require(dailyOccurrence?.Due==due.AddDays(1)&&dailyWake.IsEnabled&&!dailyClaimed,"fresh visible read avoids claimed-day replay");
            SetWallpaperSessionLocked(true);
            clock.Step(due.AddDays(1).AddSeconds(30)-clock.Wall);
            SetWallpaperSessionLocked(false);
            Require(dailyOccurrence?.Due==due.AddDays(2)&&!dailyClaimed&&!DailyHeaderButton.IsVisible&&Untouched(),"missed date skipped even within grace on return");
            clock.Step(dailyOccurrence!.Due-clock.Wall);DailyDeadline(this,EventArgs.Empty);
            sequenceHostedConsent=_=>true;Click(SequenceDailyReview);
            Require(SequenceApply.IsEnabled&&dailyPreviewOrigin is not null,"next future occurrence reviewed");
            sequenceHostedConsent=_=>{
                var renamed=disk.Rename(disk.Load()!,id,"Временный ежедневный");
                Require(renamed.Outcome==CatalogOutcome.Saved&&disk.Rename(renamed.Snapshot!,id,name).Outcome==CatalogOutcome.Saved,"owned catalog ABA during consent");
                return true;
            };
            Click(SequenceApply);
            Require(!SequenceApply.IsEnabled&&dailyPreviewOrigin is null&&!dailyWake.IsEnabled&&!dailyTimeWatching&&disk.Load()!.Daily is null&&Untouched(),
                "stale catalog modal denies Apply and disarms rule");
            Click(SequenceCatalogRefresh);
            sequenceHostedConsent=_=>true;
            Require(SequenceDailyArm.IsEnabled&&SequenceReminderArm.IsEnabled,"ordinary manual choices reopened after refresh");
            Click(SequenceDailyArm);
            Require(dailyOccurrence is not null&&dailyWake.IsEnabled,"explicit re-arm after catalog mutation");
            clock.Wall-=TimeSpan.FromMinutes(10);DailyDeadline(this,EventArgs.Empty);
            Require(disk.Load()!.Daily is {Suspended:true}&&!dailyWake.IsEnabled&&!dailyTimeWatching&&
                !SequenceApply.IsEnabled&&Untouched(),"active backward jump durably suspends");
            Click(SequenceDailyRevoke);Require(disk.Load()!.Daily is null&&SequenceDailyArm.IsEnabled,"explicit revoke restores choice");
            Click(SequenceDailyArm);Require(dailyOccurrence is not null,"hold rollback fixture");
            SetWallpaperSessionLocked(true);clock.Wall-=TimeSpan.FromMinutes(5);SetWallpaperSessionLocked(false);
            Require(disk.Load()!.Daily is {Suspended:true}&&!dailyWake.IsEnabled,"observed rollback during protected hold");
            Click(SequenceDailyRevoke);
            Click(SequenceDailyArm);
            Require(dailyOccurrence is not null&&dailyWake.IsEnabled,"another rule");
            clock.Zone=TimeZoneInfo.CreateCustomTimeZone("FixtureShifted",TimeSpan.FromHours(1),"FixtureShifted","FixtureShifted");
            DailyDeadline(this,EventArgs.Empty);
            Require(disk.Load()!.Daily is {Suspended:true}&&!dailyWake.IsEnabled&&!DailyHeaderButton.IsVisible,"changed timezone suspends");
            Click(SequenceDailyRevoke);clock.Zone=TimeZoneInfo.Utc;
            Click(SequenceDailyArm);Require(dailyOccurrence is not null,"expiry fixture armed");
            clock.Step(TimeSpan.FromDays(31));DailyDeadline(this,EventArgs.Empty);
            Require(!dailyWake.IsEnabled&&!dailyTimeWatching&&!dailyClaimed&&dailyOccurrence is null&&
                !SequenceApply.IsEnabled&&Untouched(),"bounded 30 day expiration, never catch up");
            Click(SequenceDailyRevoke);Require(disk.Load()!.Daily is null&&!dailyWake.IsEnabled&&!dailyTimeWatching&&
                disk.Load()!.Entries.Any(x=>x.Id==id)&&Untouched(),"revocation only removes rule");
            Click(SequenceNew);SequenceCatalogPanel.IsExpanded=false;
        }
        finally
        {
            StopDailyOccurrence();dailyClock=oldClock;sequenceHostedConsent=oldConsent;
        }
    }
}
