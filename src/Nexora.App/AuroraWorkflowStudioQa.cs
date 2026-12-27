using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Actual WPF controls + exactly the normal one-shot bridge, synthetic data
    // only. Cross case reads the private fixture port/code from child pipes.
    internal async Task VerifyAuroraWorkflowHostedAsync(string root,Func<bool> guard,bool cross)
    {
        if(!DockProcessQa.IsHostedWindowsRunner||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(root),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected isolated hosted workflow proposal fixture.");
        const string target="Синтетическое утро",normalized="  СИНТЕТИЧЕСКОЕ\u00a0УТРО  ",unknown="Неизвестная тестовая фраза";
        var checks=new List<string>();var secrets=new List<string>();var initial=prefs;byte[] settings=File.ReadAllBytes(store.FilePath);
        var oldClock=workflowClock;var oldConsent=workflowHostedConsent;var oldLaunch=workflowHostedLaunchReceipt;
        var clock=new WorkflowFixtureClock();workflowClock=clock;int consents=0;
        workflowHostedLaunchReceipt=_=>throw new InvalidOperationException("Navigation-only fixture must not launch a process.");
        string catalogFile=Path.Combine(root,WorkflowCatalog.FileName);
        void Require(bool good,string step){if(!guard()||!good)throw new InvalidOperationException("Workflow proposal Studio QA: "+step);checks.Add(step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Untouched()=>prefs==initial&&File.ReadAllBytes(store.FilePath).SequenceEqual(settings);
        bool PrivateCleared()=>AuroraWorkflowPort.Text.Length==0&&AuroraWorkflowKey.Password.Length==0&&AuroraWorkflowTicket.Text.Length==0&&
            AuroraWorkflowMatched.Text.Length==0&&!AuroraWorkflowTicketPanel.IsVisible&&!AuroraWorkflowReviewPanel.IsVisible;
        bool Empty()=>auroraWorkflowActive is null&&auroraWorkflowPending is null&&auroraWorkflowBinding is null&&auroraWorkflowRun is null&&workflowTicket is null&&
            !WorkflowExecute.IsEnabled&&PrivateCleared()&&!workflowExecuting;
        async Task Wait(Func<bool> done,string step)
        {
            var sw=Stopwatch.StartNew();while(!done()&&sw.ElapsedMilliseconds<8000)await Task.Delay(20);
            Require(done(),step);
        }
        void Open()
        {
            ModesNav.IsChecked=true;WorkflowPanel.IsExpanded=true;AuroraWorkflowPanel.IsExpanded=true;AuroraWorkflowPanel.BringIntoView();UpdateLayout();
            Require(AuroraWorkflowScope&&AuroraWorkflowPanel.IsEnabled&&AuroraWorkflowKey.ActualWidth>0&&AuroraWorkflowPort.ActualWidth>0&&
                UIElementAutomationPeer.CreatePeerForElement(AuroraWorkflowKey)?.IsPassword()==true&&!AuroraWorkflowPort.IsUndoEnabled&&
                AuroraWorkflowTicket.IsReadOnly&&!AuroraWorkflowTicket.IsUndoEnabled,"actual private workflow proposal controls");
        }
        void VerifyKeyStyle(bool enabled,string state)
        {
            // Inspect the painted template chrome, not only the PasswordBox's
            // dependency properties (the system template had ignored them).
            AuroraWorkflowKey.ApplyTemplate();UpdateLayout();
            var chrome=AuroraWorkflowKey.Template.FindName("AuroraWorkflowKeyChrome",AuroraWorkflowKey) as Border;
            var host=AuroraWorkflowKey.Template.FindName("PART_ContentHost",AuroraWorkflowKey) as ScrollViewer;
            Color Tone(string key)=>((SolidColorBrush)ResourceBrush(key)).Color;
            if(chrome?.Background is not SolidColorBrush fill||chrome.BorderBrush is not SolidColorBrush edge||
                AuroraWorkflowKey.Foreground is not SolidColorBrush ink||host is null)
                throw new InvalidOperationException("Actual workflow password template chrome missing.");
            double ratio=StudioContrast(ink.Color,fill.Color);
            Require(AuroraWorkflowKey.IsVisible&&AuroraWorkflowKey.IsEnabled==enabled&&AuroraWorkflowKey.Password.Length==0&&
                AuroraWorkflowKey.ActualWidth>0&&AuroraWorkflowKey.ActualHeight>=38&&chrome.ActualHeight>=38&&
                Math.Abs(AuroraWorkflowKey.ActualWidth-AuroraWorkflowPort.ActualWidth)<1&&chrome.CornerRadius==new CornerRadius(7)&&
                chrome.Padding==new Thickness(8,4,8,4)&&chrome.Opacity==1&&AuroraWorkflowKey.Opacity==1&&
                fill.Color==Tone(enabled?"Ground":"Panel")&&ink.Color==Tone(enabled?"Ink":"Muted")&&
                edge.Color==Tone(enabled&&AuroraWorkflowKey.IsKeyboardFocusWithin?"Accent":"Divider")&&ratio>=4.5&&
                UIElementAutomationPeer.CreatePeerForElement(AuroraWorkflowKey)?.IsPassword()==true,
                $"actual password contrast and chrome {state}; contrast={ratio:F2}");
        }
        void VerifyKeyThemes()
        {
            Require(!SystemParameters.HighContrast,"normal theme comparison (High Contrast uses native template)");
            var before=prefs;
            try
            {
                foreach(string theme in new[]{"Dark","Light"})
                {
                    prefs=before with {Theme=theme};ApplyTheme();Open();RenderAuroraWorkflow();
                    AuroraWorkflowKey.BringIntoView();UpdateLayout();
                    VerifyKeyStyle(true,theme+" enabled");
                    CaptureWindow(Path.Combine(root,"studio-aurora-workflow-key-"+theme.ToLowerInvariant()+"-enabled.png"));
                    // Visual-only disabled state on the same empty, owned input.
                    // The actual protocol review separately exercises real disable.
                    AuroraWorkflowKey.IsEnabled=false;AuroraWorkflowKey.BringIntoView();UpdateLayout();
                    VerifyKeyStyle(false,theme+" disabled");
                    CaptureWindow(Path.Combine(root,"studio-aurora-workflow-key-"+theme.ToLowerInvariant()+"-disabled.png"));
                    RenderAuroraWorkflow();
                }
            }
            finally{prefs=before;ApplyTheme();RenderAuroraWorkflow();}
            Require(Untouched()&&AuroraWorkflowKey.IsEnabled,"theme-only fixture restored exact profile without writing settings");
        }
        void Seed()
        {
            ModesNav.IsChecked=true;WorkflowPanel.IsExpanded=true;UpdateLayout();
            Click(WorkflowNew);WorkflowPhrase.Text=target;WorkflowPowerSelect.SelectedIndex=0;
            WorkflowStepChoice.SelectedItem=WorkflowStepChoice.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,"Overview"));Click(WorkflowAdd);
            WorkflowStepChoice.SelectedItem=WorkflowStepChoice.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,"Profiles"));Click(WorkflowAdd);
            Click(WorkflowSave);
            Require(workflowBook?.Entries.Single().Phrase==target&&workflowBook.Entries.Single().Steps.SequenceEqual(new[]{WorkflowStep.Overview,WorkflowStep.Profiles}),"exact actual saved navigation-only recipe");
        }
        async Task Start(ProposalQaPeer peer)
        {
            Open();string code=peer.Code;secrets.Add(code);secrets.Add(code.ToLowerInvariant());AuroraWorkflowPort.Text=peer.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);AuroraWorkflowKey.Password=code;
            Require(AuroraWorkflowReceive.IsEnabled&&!peer.Accepted&&workflowTicket is null,"no connection before receive");
            Click(AuroraWorkflowReceive);await Wait(()=>peer.ExpectedTicket is not null&&AuroraWorkflowTicket.Text.Length==8,"actual comparison ticket");
            Require(AuroraWorkflowTicket.Text==peer.ExpectedTicket&&AuroraWorkflowKey.Password.Length==0&&auroraWorkflowPending is null&&workflowTicket is null&&
                !WorkflowExecute.IsEnabled&&Untouched(),"exact comparison, no grant or Run");
        }
        async Task Deliver(string phrase,string mode="success")
        {
            await using var peer=new ProposalQaPeer(phrase,mode,workflow:true);
            await Start(peer);peer.Allow(true);await peer.Completion.WaitAsync(TimeSpan.FromSeconds(8));
            await Wait(()=>auroraWorkflowActive is null,"transport terminal");
            Require(peer.TextReceived==(mode=="success"),"typed receipt only for valid domain and kind");
        }
        void Review()
        {
            Require(auroraWorkflowPending?.Phrase==target&&workflowTicket is null&&!WorkflowExecute.IsEnabled&&AuroraWorkflowMatched.Text==target&&Untouched(),"inert matching local recipe only");
            ApplyStudioLanguage();Require(AuroraWorkflowMatched.Text==target&&!studioTranslationStates.TryGetValue(AuroraWorkflowMatched,out _),"canonical matched recipe not transformed or cached by localization");
            Click(AuroraWorkflowReview);UpdateLayout();
            VerifyKeyStyle(false,"actual pending-to-review disabled");
            Require(WorkflowPreviewText.IsVisible&&WorkflowPreviewText.ActualWidth>0&&WorkflowPreviewText.ActualHeight>0&&auroraWorkflowPending is null&&workflowTicket is {} run&&ReferenceEquals(run,auroraWorkflowRun)&&run.State==WorkflowState.Review&&
                WorkflowExecute.IsEnabled&&PrivateCleared()&&WorkflowPreviewText.Text.Contains(target,StringComparison.Ordinal)&&
                WorkflowPreviewText.Text.Contains(WorkflowLabel(WorkflowStep.Overview),StringComparison.Ordinal)&&
                WorkflowPreviewText.Text.Contains(WorkflowLabel(WorkflowStep.Profiles),StringComparison.Ordinal)&&Untouched(),"explicit complete existing WorkflowRun preview no execution");
            ApplyStudioLanguage();Require(WorkflowPreviewText.Text.Contains(target,StringComparison.Ordinal)&&!studioTranslationStates.TryGetValue(WorkflowPreviewText,out _),"local workflow preview excluded from translation cache");
        }
        try
        {
            Seed();byte[] saved=File.ReadAllBytes(catalogFile);workflowHostedConsent=_=>{consents++;return false;};
            if(!cross)VerifyKeyThemes();
            if(cross)
            {
                Open();string? code=Console.ReadLine(),port=Console.ReadLine();
                Require(code is {Length:32}&&code.All(char.IsAsciiHexDigit)&&ushort.TryParse(port,out ushort parsed)&&parsed!=0,"bounded private pipe input");
                secrets.Add(code!);secrets.Add(code!.ToLowerInvariant());AuroraWorkflowPort.Text=port!;AuroraWorkflowKey.Password=code!;code=null;port=null;
                Require(AuroraWorkflowReceive.IsEnabled&&auroraWorkflowActive is null,"no implicit cross connection");Click(AuroraWorkflowReceive);
                await Wait(()=>AuroraWorkflowTicket.Text.Length==8,"real Rust comparison ticket");Console.WriteLine("TICKET="+AuroraWorkflowTicket.Text);Console.Out.Flush();
                await Wait(()=>auroraWorkflowActive is null,"real Rust transfer closed");Review();
                Require(consents==0&&workflowHistory.Count==0&&ModesPage.IsVisible,"shared full local preview before any Run consent");
                WorkflowPreviewText.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(root,"aurora-workflow-cross-studio.png"));
                Click(WorkflowExecute);Require(consents==1&&Empty()&&workflowHistory.Count==0&&ModesPage.IsVisible,"explicit default-No Run declined");
                Console.WriteLine("CROSS_WORKFLOW_STUDIO=EXACT_TYPED_REVIEW_NO_RUN");Console.Out.Flush();
            }
            else
            {
                await Deliver(unknown);Require(Empty()&&workflowHistory.Count==0,"unknown name not displayed or reviewed");
                await Deliver(target,"bad-type");Require(Empty(),"wrong typed kind no pending or Run");
                await using(var peer=new ProposalQaPeer(target,"success",workflow:true))
                {
                    await Start(peer);Click(AuroraWorkflowCancel);await peer.Completion.WaitAsync(TimeSpan.FromSeconds(8));
                    await Wait(()=>auroraWorkflowActive is null,"cancelled connection closed");Require(peer.ClosedBeforeOffer&&!peer.TextReceived&&Empty(),"owner revoke before grant");
                }
                await Deliver(normalized);Review();Require(consents==0&&workflowHistory.Count==0,"review does not request Run consent");
                Click(WorkflowExecute);Require(consents==1&&Empty()&&workflowHistory.Count==0,"decline consumes preview");
                Click(WorkflowExecute);Require(consents==1&&workflowHistory.Count==0,"declined review replay denied");
                await Deliver(target);var matchedPeer=UIElementAutomationPeer.CreatePeerForElement(AuroraWorkflowMatched);Click(AuroraWorkflowCancel);
                Require(Empty()&&(matchedPeer is null||matchedPeer.GetName().Length==0),"cancel pending clears private fields and retained UIA name");
                await Deliver(target);SetDesktopSuspended(true);SetDesktopSuspended(false);Require(Empty(),"suspend/resume revokes pending proposal");
                await Deliver(target);bool oldGaming=gaming;try{gaming=true;RefreshSequenceAvailability();Require(Empty(),"Gaming activation revokes pending proposal");}
                finally{gaming=oldGaming;RefreshSequenceAvailability();}Require(Empty(),"Gaming release cannot revive proposal");
                await Deliver(target);Hide();Require(Empty(),"hidden Studio revokes pending proposal");Show();UpdateLayout();
                await using(var peer=new ProposalQaPeer(target,"success",workflow:true))
                {
                    await Start(peer);HomeNav.IsChecked=true;await peer.Completion.WaitAsync(TimeSpan.FromSeconds(8));
                    await Wait(()=>auroraWorkflowActive is null,"navigation closed active connection");Require(peer.ClosedBeforeOffer&&!peer.TextReceived&&Empty(),"active route change before grant blocks transfer");
                }
                await Deliver(target);Review();AuroraWorkflowPanel.IsExpanded=false;Require(Empty(),"panel close revokes existing preview");
                await Deliver(target);Review();WorkflowPhrase.Text="Синтетический черновик";Require(Empty(),"draft edit revokes preview");
                await Deliver(target);Review();workflowHostedConsent=_=>{consents++;SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);return true;};
                Click(WorkflowExecute);Require(Empty()&&workflowHistory.Count==0,"lock during separate Run consent revokes");
                await Deliver(target);clock.Now+=TimeSpan.FromSeconds(59).Ticks;Review();
                workflowHostedConsent=_=>{consents++;clock.Now+=TimeSpan.FromSeconds(1).Ticks;return true;};Click(WorkflowExecute);
                Require(Empty()&&workflowHistory.Count==0,"60 seconds inclusive of transport + review + nested Run confirmation");
                await Deliver(target);clock.Now+=TimeSpan.FromSeconds(60).Ticks;AuroraWorkflowDeadline(null,EventArgs.Empty);Require(Empty(),"pending expiry clears private fields");
                await Deliver(target);Review();WindowState=WindowState.Minimized;Require(Empty(),"minimize revokes review");WindowState=WindowState.Normal;
                await Deliver(target);Review();LooksNav.IsChecked=true;Require(Empty(),"manual route change revokes review");
                // Actual catalog commit/replacement and re-add invalidate the old
                // raw SHA + revision, even if the user-visible recipe is restored.
                await Deliver(target);var disk=new WorkflowCatalog(store);var prior=disk.Inspect().Snapshot!;
                var removed=disk.Remove(prior,prior.Entries.Single());Require(removed.Outcome==CatalogOutcome.Saved&&removed.Snapshot is not null,"actual removal committed");
                Require(disk.Save(removed.Snapshot!,prior.Entries.Single()).Outcome==CatalogOutcome.Saved,"actual recreate with same visible recipe");
                Click(AuroraWorkflowReview);Require(Empty()&&workflowHistory.Count==0,"catalog remove/re-add/ABA invalidated pending review");
                Click(WorkflowReload);Require(workflowBook?.Entries.Single().Phrase==target,"explicit catalog reload after conflict");saved=File.ReadAllBytes(catalogFile);
                await Deliver(target);Review();workflowHostedConsent=_=>{consents++;return true;};
                int consentBefore=consents;Click(WorkflowExecute);await Wait(()=>workflowTicket is null&&!workflowExecuting,"explicit locally confirmed navigation-only Run terminal");
                Require(consents==consentBefore+1&&workflowHistory.Count==2&&workflowHistory.All(x=>x.Result=="Выполнено")&&ModesPage.IsVisible&&Empty(),"existing exact two navigation steps ran once after local Run");
                Click(WorkflowExecute);Require(workflowHistory.Count==2&&consents==consentBefore+1,"successful Run never replays");
                // A fresh inert review screenshot is independent of the run and
                // contains no live pairing code, ticket, raw phrase or account.
                await Deliver(target);Review();WorkflowPreviewText.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(root,"studio-aurora-workflow-review.png"));
                Click(AuroraWorkflowCancel);Require(Empty(),"final proposal cleanup");
            }
            Require(Untouched()&&File.ReadAllBytes(catalogFile).SequenceEqual(saved),"exact settings/catalog unchanged by transfer and review/Run");
            foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))
            {
                var info=new FileInfo(file);Require((info.Attributes&FileAttributes.ReparsePoint)==0&&info.Length<=32*1024*1024,"bounded owned fixture file");
                byte[] bytes=File.ReadAllBytes(file);
                foreach(var secret in secrets.Append(unknown).Append(normalized))
                    if(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret))>=0||bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(secret))>=0)
                        throw new InvalidOperationException("Private raw phrase/code persisted in fixture.");
            }
            using var receipt=new FileStream(Path.Combine(root,cross?"aurora-workflow-cross-result.json":"aurora-workflow-result.json"),FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(receipt,new{commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),actualWpfControls=true,crossRust=cross,physical=false,
                exactOwnedNavigationOnly=!cross,explicitRunConsent=true,automaticRun=false,provider=false,microphone=false,privateTextLogged=false,count=checks.Count,checks});
        }
        finally{workflowClock=oldClock;workflowHostedConsent=oldConsent;workflowHostedLaunchReceipt=oldLaunch;ResetAuroraWorkflow(AuroraWorkflowCancelled,true);}
    }
}
