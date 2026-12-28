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
    // Private to the existing isolated, hosted-only fixture. Product has no fake clock/consent switch.
    private sealed class ReminderFixtureClock : TimeProvider
    {
        private DateTimeOffset wall=new(2027,2,3,11,59,59,750,TimeSpan.Zero);
        private long ticks;
        public override DateTimeOffset GetUtcNow()=>wall;
        public override long GetTimestamp()=>ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override TimeZoneInfo LocalTimeZone=>TimeZoneInfo.Utc;
        public void Advance(TimeSpan span){wall+=span;ticks+=span.Ticks;}
    }
    private void VerifyAppearanceReminderHosted(string fixtureRoot,Func<bool> guard,byte[] before)
    {
        void Require(bool ok,string step){if(!guard()||!ok)throw new InvalidOperationException("Appearance reminder hosted QA: "+step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Unchanged()=>File.ReadAllBytes(store.FilePath).SequenceEqual(before);
        var disk=new AppearanceSequenceCatalog(store);
        var clock=new ReminderFixtureClock();var oldClock=reminderClock;
        var oldConsent=sequenceHostedConsent;var beforePrefs=prefs;
        Require(CanEditSequence && !desktopAllowed && Unchanged() && !reminderWake.IsEnabled,"owned inactive fixture");
        reminderClock=clock;
        try
        {
            SequenceCatalogPanel.IsExpanded=true;Click(SequenceNew);SequenceName.Text="Тест V34";
            SequenceKind.SelectedIndex=2;SequenceAccent.Text=prefs.Accent=="#667799"?"#778899":"#667799";Click(SequenceAdd);
            Click(SequenceCatalogSave);
            var id=SelectedCatalogChoice!.Id;var path=Path.Combine(fixtureRoot,AppearanceSequenceCatalog.FileName);
            var catalogBytes=File.ReadAllBytes(path);
            void EnterNext()
            {
                var next=clock.GetUtcNow().AddMinutes(1);
                SequenceReminderDate.Text=next.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
                SequenceReminderTime.Text=next.ToString("HH:mm",System.Globalization.CultureInfo.InvariantCulture);
            }
            void Arm(){EnterNext();Click(SequenceReminderArm);Require(appearanceReminder?.State==ReminderState.Waiting&&reminderWake.IsEnabled,"armed once");}
            void Due()
            {
                clock.Advance(appearanceReminder!.Due-clock.GetUtcNow());ReminderDeadline(this,EventArgs.Empty);
                Require(appearanceReminder.State==ReminderState.Ready,"due");
            }
            // Bad input cannot silently reuse the previous day or an old reminder.
            EnterNext();SequenceReminderDate.Text="2027-02-31";Click(SequenceReminderArm);
            Require(appearanceReminder is null&&!reminderWake.IsEnabled,"rejected invalid date");
            Arm();var first=appearanceReminder;Click(SequenceReminderArm);Require(ReferenceEquals(appearanceReminder,first),"no implicit replacement");
            SequenceName.Text="Несохранённый черновик";HomeNav.IsChecked=true;UpdateLayout();
            Require(!ModesPage.IsVisible && appearanceReminder?.State==ReminderState.Waiting,"armed across ordinary navigation");
            // Prove the real DispatcherTimer/handler connection once, not only direct synthetic tick simulation.
            clock.Advance(TimeSpan.FromMilliseconds(250));
            var frame=new DispatcherFrame();var timeout=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(4)};
            EventHandler done=(_,_)=>{if(appearanceReminder?.State==ReminderState.Ready)frame.Continue=false;};
            reminderWake.Tick+=done;timeout.Tick+=(_,_)=>frame.Continue=false;
            try{timeout.Start();Dispatcher.PushFrame(frame);}finally{timeout.Stop();reminderWake.Tick-=done;}
            Require(appearanceReminder?.State==ReminderState.Ready && ReminderHeaderButton.IsVisible && HomeNav.IsChecked==true &&
                SequenceName.Text=="Несохранённый черновик" && !SequenceApply.IsEnabled && Unchanged() && File.ReadAllBytes(path).SequenceEqual(catalogBytes),
                "notification without navigation, mutation or replacement");
            sequenceHostedConsent=_=>false; Click(ReminderHeaderButton);
            Require(ModesPage.IsVisible&&SequenceName.Text=="Несохранённый черновик"&&!SequenceApply.IsEnabled&&appearanceReminder?.State==ReminderState.Ready,"declined draft replacement");
            SequenceReminderStatus.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(fixtureRoot,"studio-appearance-reminder.png"));
            sequenceHostedConsent=_=>true;Click(SequenceReminderReview);
            Require(appearanceReminder?.State==ReminderState.Reviewed&&SequenceName.Text=="Тест V34"&&SequenceApply.IsEnabled&&Unchanged(),"review is not apply");
            Click(SequenceApply);
            Require(appearanceReminder?.State==ReminderState.Finished && !reminderWake.IsEnabled && !SequenceApply.IsEnabled && SequenceUndo.IsEnabled &&
                prefs!=beforePrefs && store.Load().Value==prefs,"explicit existing appearance commit only");
            Click(SequenceUndo);Require(prefs==beforePrefs&&Unchanged(),"original settings restored exactly");
            Arm();Due();Click(SequenceReminderReview);Require(SequenceApply.IsEnabled,"second explicit review");
            sequenceHostedConsent=_=>{
                var renamed=disk.Rename(disk.Load()!,id,"Внешнее имя");
                Require(renamed.Outcome==CatalogOutcome.Saved,"isolated edit during consent");
                return true;
            };
            Click(SequenceApply);Require(appearanceReminder?.State==ReminderState.CatalogChanged&&!SequenceApply.IsEnabled&&Unchanged(),"catalog changed during modal/no write");
            Click(SequenceCatalogRefresh);Arm();Click(SequenceReminderCancel);Require(appearanceReminder?.State==ReminderState.Cancelled&&!reminderWake.IsEnabled,"cancel");
            Arm();clock.Advance(TimeSpan.FromMinutes(6));ReminderDeadline(this,EventArgs.Empty);
            Require(appearanceReminder?.State==ReminderState.Expired && !reminderWake.IsEnabled && !SequenceApply.IsEnabled && Unchanged(),"overdue no catch-up");
            Arm();bool savedGaming=gaming;
            try{gaming=true;RefreshSequenceAvailability();Require(appearanceReminder?.State==ReminderState.Cancelled && !reminderWake.IsEnabled,"gaming revokes");}
            finally{gaming=savedGaming;RefreshSequenceAvailability();}
            Click(SequenceReminderReview);Require(!SequenceApply.IsEnabled&&Unchanged(),"old reminder not reactivated");
            Click(SequenceNew);SequenceCatalogPanel.IsExpanded=false;
        }
        finally{reminderWake.Stop();appearanceReminder?.Cancel();reminderPreviewOrigin=null;appearanceReminder=null;reminderClock=oldClock;sequenceHostedConsent=oldConsent;RenderReminderSchedules();}
    }
}
