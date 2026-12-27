using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Real Studio + shared cap3 C# client, separately controlled synthetic peer.
    // The Rust interop/native Aurora UI fixtures are independent evidence.
    internal async Task VerifyAuroraAppearanceStudioAsync(string root,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(root),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected isolated hosted appearance fixture.");
        var checks=new List<string>();var secrets=new List<string>();
        var initial=prefs;byte[] before=File.ReadAllBytes(store.FilePath);
        var catalog=new AppearanceSequenceCatalog(store);var oldConsent=sequenceHostedConsent;var oldClock=localCommandClock;
        var clock=new LocalCommandFixtureClock();localCommandClock=clock;
        const string canonical="Синтетическая ночь",phrase="  СИНТЕТИЧЕСКАЯ\u00a0ночь  ";
        const string duplicate="Синтетическая  ночь";
        string accent=initial.Accent=="#667799"?"#778899":"#667799";
        void Require(bool ok,string step){if(!guard()||!ok)throw new InvalidOperationException("Appearance Studio QA: "+step);checks.Add(step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Untouched()=>prefs==initial&&File.ReadAllBytes(store.FilePath).SequenceEqual(before);
        async Task Wait(Func<bool> done,string step)
        {
            var time=System.Diagnostics.Stopwatch.StartNew();while(!done()&&time.ElapsedMilliseconds<7000)await Task.Delay(20);
            Require(done(),step);
        }
        void Open()
        {
            ModesNav.IsChecked=true;SequenceCatalogPanel.IsExpanded=true;AuroraAppearancePanel.IsExpanded=true;
            AuroraAppearancePanel.BringIntoView();UpdateLayout();
            Require(AuroraAppearanceOpen&&AuroraAppearancePanel.IsEnabled&&AuroraAppearancePort.IsEnabled&&AuroraAppearanceKey.IsEnabled&&
                AuroraAppearancePort.ActualWidth>0&&AuroraAppearanceKey.ActualWidth>0&&UIElementAutomationPeer.CreatePeerForElement(AuroraAppearanceKey)?.IsPassword()==true&&
                AuroraAppearanceName.IsReadOnly&&!AuroraAppearanceName.IsUndoEnabled&&AuroraAppearanceMatched.IsReadOnly&&!AuroraAppearanceMatched.IsUndoEnabled,
                "visible_actual_private_receive_controls");
        }
        void SaveNamed(string name)
        {
            Click(SequenceNew);SequenceName.Text=name;SequenceKind.SelectedIndex=2;SequenceAccent.Text=accent;Click(SequenceAdd);Click(SequenceCatalogSave);
            Require(catalog.Load()!.Entries.Any(x=>x.Sequence.Name==name),"actual_saved_fixture_target");
        }
        async Task Start(ProposalQaPeer peer)
        {
            Open();AuroraAppearancePort.Text=peer.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string code=peer.Code;secrets.Add(code);secrets.Add(code.ToLowerInvariant());AuroraAppearanceKey.Password=code;
            Require(AuroraAppearanceReceive.IsEnabled&&!peer.Accepted,"no_connection_before_explicit_receive");
            Click(AuroraAppearanceReceive);
            await Wait(()=>peer.ExpectedTicket is not null&&AuroraAppearanceTicket.Text==peer.ExpectedTicket,"real_cap3_ticket");
            await Task.Delay(60);
            using var secret=AuroraAppearanceKey.SecurePassword;
            Require(auroraAppearanceActive is not null&&secret.Length==0&&!AuroraAppearanceReceive.IsEnabled&&
                !AuroraAppearanceReview.IsEnabled&&peer.PreGrantChecks>0&&!peer.TextReceived&&Untouched(),"no_transfer_or_write_before_owner_grant");
        }
        async Task Offer(string name,string expected=AppearanceReceived,string mode="success")
        {
            await using var peer=new ProposalQaPeer(name,mode,appearance:true);
            await Start(peer);peer.Allow(true);await peer.Completion;
            await Wait(()=>auroraAppearanceActive is null,"cap3_receipt_terminated");
            Require(AuroraAppearanceStatus.Text==TranslateStudio(expected)&&peer.TextReceived==(mode=="success")&&Untouched(),"truthful_transport_status_no_automatic_write");
        }
        bool NoPending()=>auroraAppearancePending is null&&AuroraAppearanceName.Text.Length==0&&AuroraAppearanceMatched.Text.Length==0&&
            !AuroraAppearanceReviewPanel.IsVisible&&!AuroraAppearanceReview.IsEnabled&&!auroraAppearanceExpiry.IsEnabled;
        bool NoPreview()=>localCommandPreview is null&&!localCommandFromAurora&&!SequenceApply.IsEnabled&&!localCommandExpiry.IsEnabled;
        try
        {
            ModesNav.IsChecked=true;SequenceCatalogPanel.IsExpanded=true;UpdateLayout();
            Require(!AuroraAppearancePanel.IsExpanded&&auroraAppearanceActive is null&&!AuroraAppearanceReceive.IsEnabled,"default_opt_in_only");
            SaveNamed(canonical);Guid id=SelectedCatalogChoice!.Id;SaveNamed(duplicate);Guid other=SelectedCatalogChoice!.Id;
            byte[] both=File.ReadAllBytes(Path.Combine(root,AppearanceSequenceCatalog.FileName));
            await Offer(phrase,AppearanceNoMatch);Require(NoPending()&&NoPreview()&&File.ReadAllBytes(Path.Combine(root,AppearanceSequenceCatalog.FileName)).SequenceEqual(both),"ambiguous_exact_name_no_preview");
            sequenceHostedConsent=_=>true;Click(SequenceCatalogRemove);Require(catalog.Load()!.Entries.All(e=>e.Id!=other),"remove_only_owned_duplicate");
            await Offer("/shutdown",AppearanceNoMatch);Require(NoPending()&&NoPreview(),"command_shaped_unknown_remains_inert");
            await Offer(canonical,AppearanceUnconfirmed,"bad-type");Require(NoPending()&&NoPreview(),"wrong_typed_operation_no_preview");
            await using(var peer=new ProposalQaPeer(canonical,"success",appearance:true))
            {
                await Start(peer);peer.Allow(false);await peer.Completion;await Wait(()=>auroraAppearanceActive is null,"owner_denial_closes");
                Require(NoPending()&&NoPreview()&&Untouched()&&!peer.TextReceived,"owner_denial_no_preview");
            }
            await Offer(phrase);var pending=auroraAppearancePending;
            var valuePeer=UIElementAutomationPeer.CreatePeerForElement(AuroraAppearanceName);
            Require(pending is not null&&AuroraAppearanceName.Text==phrase&&AuroraAppearanceMatched.Text==canonical&&
                AuroraAppearanceReview.IsEnabled&&NoPreview()&&SequenceName.Text==duplicate,"unique_match_is_inert_pending_not_draft");
            Click(AuroraAppearanceCancel);Require(NoPending()&&NoPreview()&&Untouched()&&
                (valuePeer?.GetPattern(PatternInterface.Value) is not IValueProvider value||value.Value.Length==0),"explicit_cancel_redacts_retained_peer");
            await Offer(phrase);sequenceHostedConsent=_=>false;Click(AuroraAppearanceReview);
            Require(NoPending()&&NoPreview()&&SequenceName.Text==duplicate&&Untouched(),"declined_draft_replacement");
            await Offer(phrase);var exactTicket=auroraAppearancePending!.Ticket;sequenceHostedConsent=_=>true;Click(AuroraAppearanceReview);
            Require(NoPending()&&ReferenceEquals(localCommandPreview,exactTicket)&&localCommandFromAurora&&SequenceApply.IsEnabled&&
                SequenceName.Text==canonical&&SequencePreviewText.Text.Contains(canonical,StringComparison.Ordinal)&&Untouched(),"reuse_same_ticket_real_preview_no_apply");
            SequencePreviewText.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(root,"studio-aurora-appearance-preview.png"));
            sequenceHostedConsent=_=>false;Click(SequenceApply);Require(NoPreview()&&Untouched(),"explicit_apply_denial_no_write");
            await Offer(phrase);int approvals=0;sequenceHostedConsent=_=>{approvals++;return true;};Click(AuroraAppearanceReview);
            Require(approvals==0&&Untouched()&&SequenceApply.IsEnabled,"same_draft_no_replacement_or_auto_apply");
            Click(SequenceApply);Require(approvals==1&&prefs.Accent==accent&&store.Load().Value==prefs&&SequenceUndo.IsEnabled&&NoPreview(),"one_explicit_existing_appearance_commit");
            Click(SequenceUndo);Require(approvals==2&&Untouched(),"existing_undo_exact_preferences");
            await using(var peer=new ProposalQaPeer(canonical,"success",appearance:true))
            {
                await Start(peer);var rename=catalog.Rename(catalog.Load()!,id,"Temporary synthetic name");
                Require(rename.Outcome==CatalogOutcome.Saved&&catalog.Rename(rename.Snapshot!,id,canonical).Outcome==CatalogOutcome.Saved,"owned_catalog_revision_aba");
                peer.Allow(true);await peer.Completion;await Wait(()=>auroraAppearanceActive is null,"transfer_after_catalog_changed_finishes");
                Require(NoPending()&&NoPreview()&&Untouched()&&AuroraAppearanceStatus.Text==TranslateStudio(AppearanceChanged),"exact_catalog_change_during_receive_denied");
            }
            Click(SequenceCatalogRefresh);await Offer(phrase);clock.Step(TimeSpan.FromSeconds(60));auroraAppearanceExpiry.Interval=TimeSpan.FromMilliseconds(20);
            await Wait(()=>auroraAppearancePending is null,"actual_pending_dispatcher_expiry");Require(NoPending()&&NoPreview()&&Untouched(),"expired_pending_cannot_review");
            Click(SequenceNew);SequenceName.Text="Другая заготовка";
            await Offer(phrase);var inherited=auroraAppearancePending!.Ticket;
            sequenceHostedConsent=_=>{clock.Step(TimeSpan.FromMilliseconds(59750));return true;};Click(AuroraAppearanceReview);
            Require(ReferenceEquals(localCommandPreview,inherited)&&SequenceApply.IsEnabled&&Untouched(),"review_modal_consumes_original_ticket_budget");
            sequenceHostedConsent=_=>{clock.Step(TimeSpan.FromMilliseconds(250));return true;};Click(SequenceApply);
            Require(NoPreview()&&Untouched(),"apply_modal_cannot_extend_original_deadline");
            sequenceHostedConsent=_=>true;await Offer(phrase);Click(AuroraAppearanceReview);
            Require(localCommandFromAurora&&SequenceApply.IsEnabled,"fresh_review");AuroraAppearancePanel.IsExpanded=false;
            Require(NoPreview()&&NoPending()&&Untouched(),"closing_owner_panel_revokes_preview");
            await Offer(phrase);SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);
            Require(NoPending()&&NoPreview()&&Untouched(),"lock_unlock_revokes_pending");
            await Offer(phrase);SetDesktopSuspended(true);SetDesktopSuspended(false);
            Require(NoPending()&&NoPreview()&&Untouched(),"sleep_resume_revokes_pending");
            await Offer(phrase);bool oldGaming=gaming;gaming=true;RefreshSequenceAvailability();gaming=oldGaming;RefreshSequenceAvailability();
            Require(NoPending()&&NoPreview()&&Untouched(),"gaming_revokes_pending");
            await Offer(phrase);HomeNav.IsChecked=true;UpdateLayout();Require(NoPending()&&NoPreview()&&Untouched(),"hide_route_revokes_pending");
            await using(var peer=new ProposalQaPeer(canonical,"success",appearance:true))
            {
                await Start(peer);HomeNav.IsChecked=true;UpdateLayout();await peer.Completion;await Wait(()=>auroraAppearanceActive is null,"hide_cancels_active_socket");
                Require(peer.ClosedBeforeOffer&&!peer.TextReceived&&NoPending()&&NoPreview()&&Untouched(),"active_revoke_no_transfer");
            }
            // No private code or raw received spelling in any owned metadata/log file.
            foreach(var path in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Where(p=>!p.EndsWith(".png",StringComparison.OrdinalIgnoreCase)))
            {
                byte[] data=File.ReadAllBytes(path);
                foreach(var secret in secrets.Append(phrase))Require(data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret))<0&&
                    data.AsSpan().IndexOf(Encoding.Unicode.GetBytes(secret))<0,"private_code_and_received_spelling_not_persisted");
            }
        }
        finally
        {
            ResetAuroraAppearance(AppearanceCancelled,true);localCommandClock=oldClock;sequenceHostedConsent=oldConsent;
        }
        using var report=new FileStream(Path.Combine(root,"aurora-appearance-studio-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),syntheticOwnerPeer=true,actualStudioControls=true,
            checkedScenarios=checks.Count,checks,provider=false,microphone=false,actualAuroraDesktop=false});
    }

    // Actual WPF entry against one *real* Rust Session in a separate process,
    // invoked only by the explicit guarded hosted cross-repo test. Code and
    // comparison are over inherited private pipes, never argv/profile/logs.
    internal async Task VerifyAuroraAppearanceCrossAsync(string root,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||!Console.IsInputRedirected||!Console.IsOutputRedirected||
            safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||!guard()||
            !string.Equals(Path.GetFullPath(root),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Owned cross-process fixture only.");
        void Require(bool ok,string step){if(!guard()||!ok)throw new InvalidOperationException("Cross appearance Studio QA: "+step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Wait(Func<bool> done,string step){var clock=System.Diagnostics.Stopwatch.StartNew();while(!done()&&clock.ElapsedMilliseconds<8000)await Task.Delay(20);Require(done(),step);}
        const string target="Синтетическая ночь";
        byte[] before=File.ReadAllBytes(store.FilePath);var original=prefs;var oldConsent=sequenceHostedConsent;
        ModesNav.IsChecked=true;SequenceCatalogPanel.IsExpanded=true;AuroraAppearancePanel.IsExpanded=true;UpdateLayout();
        Click(SequenceNew);SequenceName.Text=target;SequenceKind.SelectedIndex=2;SequenceAccent.Text="#667799";Click(SequenceAdd);Click(SequenceCatalogSave);
        Require(new AppearanceSequenceCatalog(store).Load()!.Entries.Single().Sequence.Name==target&&AuroraAppearanceOpen,"actual synthetic catalog and open panel");
        string? code=Console.ReadLine();string? port=Console.ReadLine();
        Require(code is {Length:32}&&code.All(char.IsAsciiHexDigit)&&ushort.TryParse(port,out ushort parsed)&&parsed!=0,"bounded private synthetic pipe input");
        AuroraAppearancePort.Text=port!;AuroraAppearanceKey.Password=code!;code=null;port=null;
        try
        {
            Require(AuroraAppearanceReceive.IsEnabled&&auroraAppearanceActive is null,"no implicit connection");Click(AuroraAppearanceReceive);
            await Wait(()=>AuroraAppearanceTicket.Text.Length==8,"actual Rust comparison ticket");
            Console.WriteLine("TICKET="+AuroraAppearanceTicket.Text);Console.Out.Flush();
            await Wait(()=>auroraAppearanceActive is null,"actual Rust transfer closed");
            var pending=auroraAppearancePending;
            Require(pending is not null&&AuroraAppearanceName.Text==target&&AuroraAppearanceMatched.Text==target&&!SequenceApply.IsEnabled&&
                prefs==original&&File.ReadAllBytes(store.FilePath).SequenceEqual(before),"exact authenticated received name inert");
            int consent=0;sequenceHostedConsent=_=>{consent++;return true;};Click(AuroraAppearanceReview);
            Require(auroraAppearancePending is null&&ReferenceEquals(localCommandPreview,pending!.Ticket)&&localCommandFromAurora&&SequenceApply.IsEnabled&&
                SequencePreviewText.Text.Contains(target,StringComparison.Ordinal)&&consent==0&&prefs==original&&File.ReadAllBytes(store.FilePath).SequenceEqual(before),"actual same-ticket visible preview no apply");
            SequencePreviewText.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(root,"aurora-appearance-cross-studio.png"));
            Click(AuroraAppearanceCancel);
            Require(localCommandPreview is null&&!SequenceApply.IsEnabled&&prefs==original&&File.ReadAllBytes(store.FilePath).SequenceEqual(before),"owner close revoked preview and exact preferences unchanged");
            Console.WriteLine("CROSS_APPEARANCE_STUDIO=EXACT_TYPED_PREVIEW_NO_APPLY");Console.Out.Flush();
        }
        finally { sequenceHostedConsent=oldConsent;ResetAuroraAppearance(AppearanceCancelled,true); }
    }

}
