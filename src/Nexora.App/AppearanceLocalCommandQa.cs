using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed class LocalCommandFixtureClock:TimeProvider
    {
        private long ticks;
        public override long GetTimestamp()=>ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        internal void Step(TimeSpan span)=>ticks+=span.Ticks;
    }
    // Invoked only by the existing isolated hosted appearance editor fixture.
    private void VerifyLocalAppearanceCommandHosted(string fixtureRoot,Func<bool> guard,byte[] before)
    {
        void Require(bool ok,string step){if(!ok||!guard())throw new InvalidOperationException("Local command hosted QA: "+step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Untouched()=>File.ReadAllBytes(store.FilePath).SequenceEqual(before);
        var disk=new AppearanceSequenceCatalog(store);var original=prefs;
        var clock=new LocalCommandFixtureClock();var oldClock=localCommandClock;var oldConsent=sequenceHostedConsent;
        const string canonical="Фокус Café";
        const string duplicate="Фокус  Café";
        string accent=original.Accent=="#667799"?"#778899":"#667799";
        Require(CanEditSequence&&!desktopAllowed&&Untouched()&&localCommandPreview is null,"owned clean start");
        localCommandClock=clock;SequenceCatalogPanel.IsExpanded=true;
        try
        {
            void SaveNamed(string name)
            {
                Click(SequenceNew);SequenceName.Text=name;SequenceKind.SelectedIndex=2;SequenceAccent.Text=accent;Click(SequenceAdd);
                Click(SequenceCatalogSave);
                Require(disk.Load()!.Entries.Any(x=>x.Sequence.Name==name),"actual editor save");
            }
            SaveNamed(canonical);Guid id=SelectedCatalogChoice!.Id;
            SaveNamed(duplicate);Guid other=SelectedCatalogChoice!.Id;
            void Submit(string name){SequenceCommandInput.Text=name;Click(SequenceCommandLookup);}
            byte[] both=File.ReadAllBytes(Path.Combine(fixtureRoot,AppearanceSequenceCatalog.FileName));
            Submit("ФОКУС café");
            Require(SequenceCommandStatus.Text==TranslateStudio("Несколько сценариев совпадают. Выбери запись в каталоге.")&&
                SequenceName.Text==duplicate&&!SequenceApply.IsEnabled&&SequenceCommandInput.Text.Length==0&&
                File.ReadAllBytes(Path.Combine(fixtureRoot,AppearanceSequenceCatalog.FileName)).SequenceEqual(both)&&Untouched(),"ambiguous names no selection");
            Require(SelectedCatalogChoice?.Id==other,"ambiguity did not change ordinary selection");
            sequenceHostedConsent=_=>true;Click(SequenceCatalogRemove);
            Require(disk.Load()!.Entries.All(e=>e.Id!=other)&&disk.Load()!.Entries.Any(e=>e.Id==id),"ordinary explicit resolution");
            Click(SequencePreview);Require(SequenceApply.IsEnabled,"older ordinary preview exists");
            Submit("Фокус");
            Require(SequenceCommandStatus.Text==TranslateStudio("Сценарий с таким названием не найден.")&&!SequenceApply.IsEnabled&&
                SequenceName.Text==duplicate&&Untouched(),"unknown lookup revokes old authorization but preserves draft");
            Submit("  ");Require(!SequenceApply.IsEnabled&&SequenceCommandInput.Text.Length==0&&Untouched(),"blank denied");

            const string phrase="  ФОКУС\u00a0Cafe\u0301  ";
            sequenceHostedConsent=_=>false;Submit(phrase);
            Require(SequenceName.Text==duplicate&&!SequenceApply.IsEnabled&&Untouched(),"declined draft replacement");
            sequenceHostedConsent=_=>true;Submit(phrase);
            var inputPeer=UIElementAutomationPeer.CreatePeerForElement(SequenceCommandInput);
            Require(localCommandPreview is not null&&SequenceApply.IsEnabled&&SequenceName.Text==canonical&&
                SequencePreviewText.Text.Contains(canonical,StringComparison.Ordinal)&&SequenceCommandInput.Text.Length==0&&!SequenceCommandInput.CanUndo&&
                (inputPeer?.GetPattern(PatternInterface.Value) is not IValueProvider val||val.Value.Length==0)&&Untouched(),
                "normalized unique preview and raw phrase redacted");
            SequencePreviewText.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(fixtureRoot,"studio-local-command.png"));
            sequenceHostedConsent=_=>false;Click(SequenceApply);Click(SequenceApply);
            Require(localCommandPreview is null&&!SequenceApply.IsEnabled&&Untouched(),"declined apply and no replay");
            int consentCalls=0;sequenceHostedConsent=_=>{consentCalls++;return true;};
            Submit(canonical);Require(consentCalls==0&&Untouched(),"same draft no replacement modal");
            Click(SequenceApply);Require(consentCalls==1&&prefs.Accent==accent&&store.Load().Value==prefs&&SequenceUndo.IsEnabled&&
                localCommandPreview is null&&!SequenceApply.IsEnabled,"one explicit existing commit");
            Click(SequenceUndo);Require(consentCalls==2&&prefs==original&&Untouched(),"existing undo restored exact bytes");

            // Make the review modal consume nearly all of the original call's budget,
            // then prove the actual one-shot DispatcherTimer revokes the Apply button.
            SequenceName.Text="Несохранённый локальный черновик";
            sequenceHostedConsent=_=>{clock.Step(TimeSpan.FromMilliseconds(59750));return true;};
            Submit(canonical);Require(localCommandPreview is not null&&SequenceApply.IsEnabled&&localCommandExpiry.IsEnabled,"deadline from lookup");
            clock.Step(TimeSpan.FromMilliseconds(250));
            var frame=new DispatcherFrame();var timeout=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(4)};
            EventHandler done=(_,_)=>{if(localCommandPreview is null)frame.Continue=false;};
            localCommandExpiry.Tick+=done;timeout.Tick+=(_,_)=>frame.Continue=false;
            try{timeout.Start();Dispatcher.PushFrame(frame);}finally{timeout.Stop();localCommandExpiry.Tick-=done;}
            Require(localCommandPreview is null&&!SequenceApply.IsEnabled&&!localCommandExpiry.IsEnabled&&Untouched()&&
                SequenceCommandStatus.Text==TranslateStudio("Время команды истекло. Введи название снова."),"real expiry callback");
            sequenceHostedConsent=_=>true;Submit(canonical);Require(SequenceApply.IsEnabled,"new command after expiry");
            sequenceHostedConsent=_=>{
                var renamed=disk.Rename(disk.Load()!,id,"Временный Фокус");
                Require(renamed.Outcome==CatalogOutcome.Saved&&disk.Rename(renamed.Snapshot!,id,canonical).Outcome==CatalogOutcome.Saved,"synthetic ABA during Apply");
                return true;
            };
            Click(SequenceApply);
            Require(localCommandPreview is null&&!SequenceApply.IsEnabled&&Untouched()&&
                SequenceCommandStatus.Text==TranslateStudio("Каталог изменился или недоступен. Команда не применена."),"revalidation after confirmation");
            Click(SequenceCatalogRefresh);sequenceHostedConsent=_=>true;Submit(canonical);
            Require(SequenceApply.IsEnabled,"fresh catalog accepted");
            SequenceCommandInput.Text="Новый текст";
            Require(localCommandPreview is null&&!SequenceApply.IsEnabled&&Untouched(),"typing revokes previous command");
            HomeNav.IsChecked=true;UpdateLayout();
            Require(SequenceCommandInput.Text.Length==0&&!SequenceCommandInput.CanUndo&&!localCommandExpiry.IsEnabled,"route clears input");
            ModesNav.IsChecked=true;SequenceCatalogPanel.IsExpanded=true;
            SequenceName.Text="Локальный черновик";
            sequenceHostedConsent=_=>{SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);return true;};
            Submit(canonical);
            Require(localCommandPreview is null&&!SequenceApply.IsEnabled&&SequenceName.Text=="Локальный черновик"&&Untouched(),"held replacement consent cannot survive");
            sequenceHostedConsent=_=>true;Submit(canonical);Require(SequenceApply.IsEnabled,"explicit next command");
            SequenceCatalogPanel.IsExpanded=false;
            Require(localCommandPreview is null&&!SequenceApply.IsEnabled&&!localCommandExpiry.IsEnabled&&Untouched(),"collapse revokes");
            Click(SequenceNew);
        }
        finally
        {
            localCommandExpiry.Stop();DropLocalCommandPreview();SequenceCommandInput.Clear();
            localCommandClock=oldClock;sequenceHostedConsent=oldConsent;
        }
    }
}
