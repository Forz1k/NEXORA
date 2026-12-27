using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed class WorkflowFixtureClock:TimeProvider
    {
        internal long Now;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Now;
    }
    // Actual WPF scenario and actual fixed native Notepad entry in a disposable
    // Windows runner. No user windows, screenshots of system apps, or fabricated
    // process launch. Only the exact returned Process may be closed by this QA.
    internal async Task VerifyLocalWorkflowHostedAsync(string root,Func<bool> guard)
    {
        if(!DockProcessQa.IsHostedWindowsRunner||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(root),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Owned hosted local workflow fixture required.");
        var checks=new List<string>();var original=prefs;byte[] settings=File.ReadAllBytes(store.FilePath);
        string catalogFile=Path.Combine(root,WorkflowCatalog.FileName);var disk=new WorkflowCatalog(store);
        var savedPower=smartHostedPower;var savedClock=workflowClock;var clock=new WorkflowFixtureClock();var power=SmartPower.Ac;
        var launched=new List<Process>();bool visibleNotepad=false,closedNotepad=false;
        bool None()
        {
            var items=Process.GetProcessesByName("notepad");try{return items.Length==0;}finally{foreach(var item in items)item.Dispose();}
        }
        void Require(bool good,string step){if(!guard()||!good)throw new InvalidOperationException("Local workflow hosted: "+step);checks.Add(step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void OpenEditor(){ModesNav.IsChecked=true;WorkflowPanel.IsExpanded=true;UpdateLayout();}
        bool Untouched()=>prefs==original&&File.ReadAllBytes(store.FilePath).SequenceEqual(settings)&&store.Load().Value==original;
        void Choice(WorkflowStep s)=>WorkflowStepChoice.SelectedItem=WorkflowStepChoice.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,s.ToString()));
        void Add(WorkflowStep s){Choice(s);Click(WorkflowAdd);}
        void Review(string phrase){OpenEditor();WorkflowCommandInput.Text=phrase;Click(WorkflowReview);UpdateLayout();}
        bool Reviewing()=>workflowTicket?.State==WorkflowState.Review&&WorkflowExecute.IsEnabled&&WorkflowCommandInput.Text.Length==0;
        void Begin(){Require(Reviewing(),"actual one-shot execute control available");Click(WorkflowExecute);}
        async Task End(string step)
        {
            var sw=Stopwatch.StartNew();while(workflowExecuting&&sw.Elapsed<TimeSpan.FromSeconds(20))await Task.Delay(20);
            Require(!workflowExecuting&&workflowTicket is null&&!workflowReviewWake.IsEnabled&&!WorkflowGlobalCancel.IsVisible,step);
        }
        bool NoLaunch()=>launched.Count==0&&None();
        bool LastNotLaunched()=>workflowHistory.Any(x=>x.Run==workflowRunNumber&&x.Step==WorkflowStep.Notepad&&x.Result=="Не запущено");
        void Snap(FrameworkElement anchor,string name,params FrameworkElement[] controls)
        {
            anchor.BringIntoView();UpdateLayout();
            // Actual owned scroll viewport, not a crop or a generated visual.
            var viewport=PageScroll.Template.FindName("PART_ScrollContentPresenter",PageScroll) as FrameworkElement??throw new InvalidOperationException("Missing viewport.");
            var top=anchor.TransformToAncestor(viewport).Transform(new Point(0,0));
            PageScroll.ScrollToVerticalOffset(Math.Clamp(PageScroll.VerticalOffset+top.Y-8,0,PageScroll.ScrollableHeight));UpdateLayout();
            bool Visible(FrameworkElement control)
            {
                if(!control.IsVisible||control.ActualWidth<=0||control.ActualHeight<=0)return false;
                var rect=control.TransformToAncestor(viewport).TransformBounds(new Rect(new Point(),control.RenderSize));
                return rect.Top>=-1&&rect.Bottom<=viewport.ActualHeight+1&&rect.Left>=-1&&rect.Right<=viewport.ActualWidth+1;
            }
            Require(Visible(anchor)&&controls.All(Visible),name+" visible actual editor surface");
            CaptureWindow(Path.Combine(root,name+".png"));
        }
        try
        {
            Require(None()&&!File.Exists(catalogFile)&&WorkflowEntries.Count==0&&workflowTicket is null&&!workflowExecuting&&!WorkflowPanel.IsExpanded,"no automatic recipe or process");
            smartHostedPower=()=>power;workflowClock=clock;workflowHostedConsent=_=>true;workflowHostedLaunchReceipt=p=>launched.Add(p);
            OpenEditor();WorkflowPhrase.Text="Тест утро";Add(WorkflowStep.Wait1);
            Require(!WorkflowSave.IsEnabled&&workflowDraft.Count==1&&!workflowExecuting&&NoLaunch()&&Untouched(),"waiting-only draft rejected by actual controls");
            WorkflowDraftSteps.SelectedIndex=0;Choice(WorkflowStep.Overview);Click(WorkflowUpdate);
            Add(WorkflowStep.Notepad);Add(WorkflowStep.Wait3);Add(WorkflowStep.PreviewNight);
            WorkflowDraftSteps.SelectedIndex=2;Click(WorkflowUp);
            Require(workflowDraft.SequenceEqual(new[]{WorkflowStep.Overview,WorkflowStep.Wait3,WorkflowStep.Notepad,WorkflowStep.PreviewNight})&&WorkflowSave.IsEnabled&&NoLaunch(),"actual add update reordering typed actions");
            Add(WorkflowStep.Notepad);Require(!WorkflowSave.IsEnabled,"duplicate launch and nonfinal preview blocked in editor");Click(WorkflowRemove);
            Require(workflowDraft.Count==4&&WorkflowSave.IsEnabled,"actual removal restores valid draft");
            Click(WorkflowSave);UpdateLayout();Require(WorkflowEntries.Count==1&&SelectedWorkflow is {} saved&&WorkflowSaved.Text==saved.Phrase&&Untouched(),"explicit local profile recipe save");
            Require(File.Exists(catalogFile)&&disk.Inspect().Snapshot is {Entries.Count:1} persisted&&persisted.Match("Тест утро")?.Steps.SequenceEqual(workflowDraft)==true&&NoLaunch(),"exact durable typed bytes written only by Save");
            byte[] firstSaved=File.ReadAllBytes(catalogFile);
            Click(WorkflowSave);Require(WorkflowEntries.Count==1,"duplicate phrase refused");
            Require(File.ReadAllBytes(catalogFile).SequenceEqual(firstSaved),"duplicate retained exact persisted bytes");
            WorkflowPowerSelect.SelectedIndex=2;workflowHostedConsent=_=>false;Click(WorkflowReplace);
            Require(File.ReadAllBytes(catalogFile).SequenceEqual(firstSaved)&&disk.Inspect().Snapshot!.Match("Тест утро")?.Power==WorkflowPower.Any,"actual replace decline preserved bytes");
            workflowHostedConsent=_=>true;Click(WorkflowReplace);
            Require(disk.Inspect().Snapshot!.Match("Тест утро")?.Power==WorkflowPower.Battery&&NoLaunch(),"actual replace saved new typed condition");
            WorkflowPowerSelect.SelectedIndex=0;Click(WorkflowReplace);byte[] reverted=File.ReadAllBytes(catalogFile);
            Require(disk.Inspect().Snapshot!.Match("Тест утро")?.Power==WorkflowPower.Any&&!firstSaved.SequenceEqual(reverted)&&NoLaunch(),"actual replacement reversion uses new revision");
            firstSaved=reverted;
            Click(WorkflowExport);string json=WorkflowExchangeText.Text;Require(LocalWorkflow.ImportText(json)?.Steps.Count==4&&NoLaunch(),"actual data-only manual export");
            WorkflowExchangeText.Text=json.Replace("\"Notepad\"","{\"action\":\"Notepad\",\"args\":\"bad\"}");Click(WorkflowImport);
            Require(workflowDraft.Count==4&&WorkflowEntries.Count==1&&NoLaunch()&&Untouched(),"hostile exchange did not change draft or run");
            WorkflowExchangeText.Text=json;Click(WorkflowImport);Require(workflowDraft.Count==4&&WorkflowExchangeText.Text.Length==0&&WorkflowEntries.Count==1&&NoLaunch(),"valid exchange opens only draft");
            Require(File.ReadAllBytes(catalogFile).SequenceEqual(firstSaved),"manual JSON import never writes catalog");
            Snap(WorkflowPhrase,"studio-workflow-editor",WorkflowPowerSelect,WorkflowStepChoice,WorkflowDraftSteps,WorkflowAdd,WorkflowUpdate,WorkflowUp,WorkflowDown,WorkflowRemove,WorkflowSave);
            Review("несовпадающая фраза");Require(workflowTicket is null&&WorkflowCommandInput.Text.Length==0&&NoLaunch(),"unknown phrase no preview or process");
            Review("  ТЕСТ\u00a0  УТРО ");Require(Reviewing()&&WorkflowPreviewText.Text.Contains(WorkflowLabel(WorkflowStep.Notepad),StringComparison.Ordinal)&&NoLaunch()&&Untouched(),"normalized exact phrase opens complete typed preview only");
            Snap(WorkflowCommandInput,"studio-workflow-review",WorkflowReview,WorkflowPreviewText,WorkflowExecute,WorkflowCancel);
            workflowHostedConsent=_=>false;Begin();await End("decline consumes preview");
            Click(WorkflowExecute);Require(NoLaunch()&&workflowHistory.Count==0&&Untouched(),"decline and replay cannot launch");
            workflowHostedConsent=_=>true;Review("Тест утро");WorkflowPhrase.Text="Другой черновик";
            Require(workflowTicket is null&&!WorkflowExecute.IsEnabled&&NoLaunch(),"actual draft edit revokes review");
            Review("Тест утро");workflowHostedConsent=_=>{SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);return true;};Begin();await End("lock during confirmation revokes review");
            Require(NoLaunch()&&Untouched(),"revoked confirmation cannot launch");
            workflowHostedConsent=_=>true;Review("Тест утро");clock.Now+=TimeSpan.FromSeconds(60).Ticks;Begin();await End("exact review deadline denies execution");Require(NoLaunch(),"expired review has no effects");workflowClock=TimeProvider.System;
            // Save another named recipe with an actual whole-run power requirement.
            OpenEditor();WorkflowPhrase.Text="Тест сеть";WorkflowPowerSelect.SelectedIndex=1;Click(WorkflowSave);Require(WorkflowEntries.Count==2,"actual conditional recipe saved");
            power=SmartPower.Unavailable;Review("Тест сеть");Begin();await End("unknown power fails closed");Require(NoLaunch()&&Untouched(),"unknown source no effect");
            power=SmartPower.Battery;Review("Тест сеть");Begin();await End("mismatched power fails closed");Require(NoLaunch(),"condition mismatch no effect");
            power=SmartPower.Ac;Review("Тест сеть");Begin();Require(workflowExecuting&&OverviewPage.IsVisible&&WorkflowGlobalCancel.IsVisible,"own route changes keep explicit run and global cancel");
            power=SmartPower.Battery;RefreshWorkflowPower();await End("observed power change revokes remaining run");Require(NoLaunch()&&LastNotLaunched()&&Untouched(),"power drift no launch, truthful not-run history");
            power=SmartPower.Ac;Click(WorkflowLink);Click(AutomationAction);UpdateLayout();
            Require(automationRoute==48&&WorkflowPanel.IsVisible,"actual automation hub opens the durable workflow editor");
            WorkflowCommandInput.Text="Тест утро";Click(WorkflowReview);UpdateLayout();Begin();UpdateLayout();
            Require(workflowExecuting&&OverviewPage.IsVisible&&!AutomationHub.IsVisible&&WorkflowGlobalCancel.IsVisible&&WorkflowGlobalCancel.IsEnabled&&WorkflowGlobalCancel.Focusable,"actual first internal navigation before wait");
            Click(WorkflowGlobalCancel);await End("global cancel stops pending delay");Require(NoLaunch()&&LastNotLaunched()&&Untouched(),"explicit cancellation leaves completed route and no launch");
            Review("Тест утро");Begin();LooksNav.IsChecked=true;await End("manual navigation cancels while waiting");Require(NoLaunch()&&LooksPage.IsVisible&&LastNotLaunched(),"manual route preserved, no launch");
            Review("Тест утро");Begin();SetDesktopSuspended(true);await End("suspend cancels pending delay");SetDesktopSuspended(false);Require(NoLaunch()&&LastNotLaunched()&&!workflowExecuting,"resume never replays");
            Review("Тест утро");Begin();Hide();await End("owned hidden window cancels pending delay");Show();UpdateLayout();Require(NoLaunch()&&!workflowExecuting&&LastNotLaunched(),"show never replays");
            Review("Тест утро");Begin();var external=original with{Accent="#123456"};store.Save(external);byte[] changed=File.ReadAllBytes(store.FilePath);
            await End("external profile drift checked after actual delay");Require(NoLaunch()&&LastNotLaunched()&&File.ReadAllBytes(store.FilePath).SequenceEqual(changed)&&store.Load().Value==external&&prefs==original,"external state preserved, remaining steps not run");
            store.Save(original);settings=File.ReadAllBytes(store.FilePath);
            // Exact durable CAS, not merely the cached book revision.
            Review("Тест утро");
            var externalCatalog=disk.Save(disk.Inspect().Snapshot!,LocalWorkflow.Create("Внешний тест",WorkflowPower.Any,[WorkflowStep.Appearance])!);
            Require(externalCatalog.Outcome==CatalogOutcome.Saved,"synthetic competing catalog revision created");
            byte[] newerCatalog=File.ReadAllBytes(catalogFile);Begin();await End("durable catalog drift revokes reviewed recipe");
            Require(NoLaunch()&&workflowBook is null&&!WorkflowSave.IsEnabled&&!WorkflowExecute.IsEnabled&&File.ReadAllBytes(catalogFile).SequenceEqual(newerCatalog),"no stale launch or write after catalog drift");
            Click(WorkflowReload);Require(WorkflowEntries.Count==3&&workflowTicket is null&&NoLaunch(),"explicit reload reads newer catalog only");
            var currentCatalog=disk.Inspect().Snapshot!;
            var changedCatalog=disk.Remove(currentCatalog,currentCatalog.Match("Внешний тест")!);
            Require(changedCatalog.Outcome==CatalogOutcome.Saved,"competing removal committed");
            WorkflowPhrase.Text="Устаревший черновик";Click(WorkflowSave);
            Require(workflowBook is null&&!WorkflowSave.IsEnabled&&disk.Inspect().Snapshot?.Entries.Count==2&&NoLaunch(),"stale UI save rejected without retry");
            Click(WorkflowReload);Require(WorkflowEntries.Count==2&&workflowTicket is null,"explicit reload after CAS conflict");
            Review("Тест утро");Begin();
            using(var locked=new FileStream(catalogFile,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {await End("locked durable catalog cancels pending delay");Require(NoLaunch()&&workflowBook is null&&LastNotLaunched(),"locked snapshot cannot authorize remaining launch");}
            OpenEditor();Click(WorkflowReload);
            byte[] goodCatalog=File.ReadAllBytes(catalogFile),corrupt="invalid workflow fixture"u8.ToArray();
            File.WriteAllBytes(catalogFile,corrupt);Click(WorkflowReload);
            Require(workflowBook is null&&!WorkflowSave.IsEnabled&&!WorkflowReview.IsEnabled&&File.ReadAllBytes(catalogFile).SequenceEqual(corrupt)&&NoLaunch(),"corrupt catalog preserved and controls unavailable");
            File.WriteAllBytes(catalogFile,goodCatalog);Click(WorkflowReload);
            Require(WorkflowEntries.Count==2&&workflowTicket is null&&NoLaunch(),"explicit refresh restored valid synthetic catalog without replay");
            // Only here authorize the actual existing fixed Notepad request.
            Require(None()&&DockWindow.Resolve("note") is not null,"fresh exact built-in Notepad fixture");
            Review("Тест утро");var elapsed=Stopwatch.StartNew();Begin();await End("actual navigation delay launch and final preview completed");
            Require(elapsed.Elapsed>=TimeSpan.FromSeconds(2.8)&&elapsed.Elapsed<WorkflowRun.RunLifetime,"actual bounded elapsed delay measured");
            Require(launched.Count==1&&ModesPage.IsVisible&&SelectedMode()==ModePresetCatalog.Find("night")&&Untouched(),"actual built-in preview shown without applying preferences");
            var receipt=workflowHistory.Where(x=>x.Run==workflowRunNumber).ToArray();
            Require(receipt.Length==4&&receipt[0].Result=="Выполнено"&&receipt[1].Result=="Выполнено"&&receipt[2].Result=="Запрос открытия принят"&&receipt[3].Result=="Выполнено","truthful exact per-step result sequence");
            var child=launched.Single();var expected=DockWindow.Resolve("note")!;var wait=Stopwatch.StartNew();
            while(wait.Elapsed<TimeSpan.FromSeconds(10))
            {child.Refresh();if(child.HasExited||child.MainWindowHandle!=IntPtr.Zero)break;await Task.Delay(100);}
            Require(!child.HasExited&&child.MainWindowHandle!=IntPtr.Zero&&string.Equals(child.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase),"actual original owned Notepad HWND and native path verified");visibleNotepad=true;
            Require(child.CloseMainWindow()&&child.WaitForExit(3000),"actual original Notepad normal close verified");closedNotepad=true;
            Click(WorkflowExecute);Require(launched.Count==1&&None()&&Untouched(),"consumed authorization cannot launch twice");
            OpenEditor();WorkflowHistoryPanel.IsExpanded=true;Snap(WorkflowStatus,"studio-workflow-result");
            Require(workflowHistory.Count<=32&&workflowHistory.All(x=>Enum.IsDefined(x.Step))&&WorkflowEntries.Count==2,"bounded typed history without raw phrases");
            // Exact owner removes an entry; the retained recipe is loaded by a fresh process.
            WorkflowSaved.SelectedItem=workflowBook!.Match("Тест сеть");Click(WorkflowDelete);Require(WorkflowEntries.Count==1&&workflowBook!.Match("Тест сеть") is null&&None(),"actual durable recipe removal");
            Require(disk.Inspect().Snapshot is {Entries.Count:1} final&&final.Match("Тест утро") is not null&&None(),"retained recipe remains on disk without authorization");
        }
        finally
        {
            CancelWorkflow(WorkflowState.Cancelled);workflowHostedConsent=null;workflowHostedLaunchReceipt=null;smartHostedPower=savedPower;workflowClock=savedClock;
            SetWallpaperSessionLocked(false);SetDesktopSuspended(false);
            foreach(var child in launched)
            {
                using(child){if(!child.HasExited){child.Kill();if(!child.WaitForExit(3000))throw new InvalidOperationException("Owned Notepad cleanup failed.");}}
            }
            if(store.Load().Value!=original)store.Save(original);
        }
        Require(visibleNotepad&&closedNotepad&&None()&&Untouched(),"exact owned process cleanup, saved profile unmodified by recipe");
        using var report=new FileStream(Path.Combine(root,"workflow-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),actualWpfControls=true,
            syntheticPower=true,actualDelay=true,actualFixedNotepad=visibleNotepad,exactOwnedNormalClose=closedNotepad,
            userProfile=false,automaticWrites=false,remote=false,persistentRecipes=true,
            catalogSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(catalogFile))),settingsSha256=Convert.ToHexString(SHA256.HashData(settings)),count=checks.Count,checks});
    }
    // Reopen only an exact prior synthetic fixture produced by the first
    // hosted process. The normal Studio constructor performs actual loading.
    internal static bool IsOwnedWorkflowReopen(SettingsStore profile)
    {
        if(!DockProcessQa.IsHostedWindowsRunner||Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"||Environment.GetEnvironmentVariable("GITHUB_SHA") is not {Length:40} sha||!sha.All(char.IsAsciiHexDigit))return false;
        try
        {
            using var pins=new WorkflowProfilePins(profile.DirectoryPath,false);if(!pins.Exists)return false;
            byte[] Read(string path,int bound)
            {
                WallpaperLibrary.RequireLocal(path);
                using var input=WindowsCatalogFile.OpenOwnedRead(path);
                _=WindowsCatalogFile.ReadIdentity(input,path,true);
                if(input.Length is <2||input.Length>bound)throw new InvalidDataException("Owned receipt size.");
                var data=new byte[(int)input.Length];input.ReadExactly(data);if(input.ReadByte()!=-1)throw new InvalidDataException("Owned receipt changed.");
                return data;
            }
            using var proof=JsonDocument.Parse(Read(Path.Combine(profile.DirectoryPath,"workflow-result.json"),64*1024));
            var receipt=proof.RootElement;
            string CatalogHash()=>Convert.ToHexString(SHA256.HashData(Read(Path.Combine(profile.DirectoryPath,WorkflowCatalog.FileName),WorkflowCatalog.MaximumBytes)));
            string SettingsHash()=>Convert.ToHexString(SHA256.HashData(Read(profile.FilePath,16384)));
            var disk=new WorkflowCatalog(profile).Inspect().Snapshot;
            return receipt.GetProperty("commit").GetString()==sha&&
                receipt.GetProperty("physical").ValueKind==JsonValueKind.False&&receipt.GetProperty("persistentRecipes").ValueKind==JsonValueKind.True&&
                receipt.GetProperty("exactOwnedNormalClose").ValueKind==JsonValueKind.True&&
                receipt.GetProperty("catalogSha256").GetString()==CatalogHash()&&receipt.GetProperty("settingsSha256").GetString()==SettingsHash()&&
                disk is {Entries.Count:1}&&disk.Match("Тест утро") is {} recipe&&
                recipe.Steps.SequenceEqual(new[]{WorkflowStep.Overview,WorkflowStep.Wait3,WorkflowStep.Notepad,WorkflowStep.PreviewNight})&&recipe.Power==WorkflowPower.Any&&
                profile.Load().Value==new Preferences{Theme="Dark",Accent="#7755AA",ReduceMotion=true};
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException){return false;}
    }
    internal void VerifyLocalWorkflowReopenedHosted(string root,Func<bool> guard)
    {
        if(!guard()||!IsOwnedWorkflowReopen(store)||safeMode||readOnly||desktopAllowed||!string.Equals(root,store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Exact prior hosted workflow fixture required.");
        var checks=new List<string>();var original=prefs;
        string file=Path.Combine(root,WorkflowCatalog.FileName);
        byte[] before=File.ReadAllBytes(file),settings=File.ReadAllBytes(store.FilePath);
        bool NoNotepad(){var all=Process.GetProcessesByName("notepad");try{return all.Length==0;}finally{foreach(var p in all)p.Dispose();}}
        void Require(bool good,string step){if(!guard()||!good)throw new InvalidOperationException("Fresh workflow reopen: "+step);checks.Add(step);}
        Require(WorkflowEntries.Count==1&&workflowBook?.Revision!=Guid.Empty&&workflowTicket is null&&workflowHistory.Count==0&&
            !workflowExecuting&&!WorkflowPanel.IsExpanded&&OverviewPage.IsVisible&&NoNotepad(),"fresh Studio loaded recipe only, no automatic launch or consent/history");
        ModesNav.IsChecked=true;WorkflowPanel.IsExpanded=true;UpdateLayout();
        var recipe=workflowBook!.Match("Тест утро")!;WorkflowSaved.SelectedItem=recipe;
        WorkflowOpen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(WorkflowPhrase.Text==recipe.Phrase&&workflowDraft.SequenceEqual(recipe.Steps)&&WorkflowPowerSelect.SelectedIndex==0&&NoNotepad(),"actual reopened recipe editor restored all typed steps");
        WorkflowSaved.BringIntoView();UpdateLayout();
        var viewport=PageScroll.Template.FindName("PART_ScrollContentPresenter",PageScroll) as FrameworkElement??throw new InvalidOperationException("Missing viewport.");
        var point=WorkflowSaved.TransformToAncestor(viewport).Transform(new Point(0,0));
        PageScroll.ScrollToVerticalOffset(Math.Clamp(PageScroll.VerticalOffset+point.Y-8,0,PageScroll.ScrollableHeight));UpdateLayout();
        bool Visible(FrameworkElement item)
        {
            var box=item.TransformToAncestor(viewport).TransformBounds(new Rect(new Point(),item.RenderSize));
            return item.IsVisible&&item.ActualWidth>0&&item.ActualHeight>0&&box.Top>=-1&&box.Bottom<=viewport.ActualHeight+1&&box.Left>=-1&&box.Right<=viewport.ActualWidth+1;
        }
        Require(new FrameworkElement[]{WorkflowSaved,WorkflowCatalogState,WorkflowReload,WorkflowOpen,WorkflowPhrase,WorkflowPowerSelect}.All(Visible),"actual reopened catalog and draft controls visible");
        CaptureWindow(Path.Combine(root,"studio-workflow-reopened.png"));
        WorkflowCommandInput.Text="Тест утро";WorkflowReview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(workflowTicket?.State==WorkflowState.Review&&WorkflowExecute.IsEnabled&&NoNotepad(),"fresh explicit review required after restart");
        workflowHostedConsent=_=>false;try{WorkflowExecute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}finally{workflowHostedConsent=null;}
        Require(workflowTicket is null&&!workflowExecuting&&workflowHistory.Count==0&&NoNotepad()&&prefs==original&&
            File.ReadAllBytes(file).SequenceEqual(before)&&File.ReadAllBytes(store.FilePath).SequenceEqual(settings),"reopened decline did not write or execute");
        using var report=new FileStream(Path.Combine(root,"workflow-reopen-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),freshProcess=true,actualWpfControls=true,
            catalogSha256=Convert.ToHexString(SHA256.HashData(before)),settingsSha256=Convert.ToHexString(SHA256.HashData(settings)),
            userProfile=false,automaticLaunch=false,persistentConsent=false,count=checks.Count,checks});
    }

}
