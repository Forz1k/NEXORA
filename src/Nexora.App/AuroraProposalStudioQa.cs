using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

// Actual Studio controls and actual shared SDK-v2 client, with an independent
// synthetic owner-controlled peer bound exclusively to an ephemeral IPv4 loopback.
// Not Aurora Desktop, a provider, ChatGPT, a system service, or a physical test.
public partial class MainWindow
{
    [DllImport("user32.dll", EntryPoint = "IsWindow")]
    private static extern bool IsProposalFixtureWindow(IntPtr hwnd);

    internal async Task VerifyAuroraProposalStudioAsync(string root)
    {
        if (safeMode || readOnly || gaming || desktopWidgetsReady || desktopWidgets != null ||
            !AesGcm.IsSupported || !desktopNotificationsActive || !IsVisible || AuroraProposalPanel.IsExpanded)
            throw new InvalidOperationException("Proposal QA requires its own normal inactive WPF fixture.");
        var checks = new List<string>();
        var needles = new List<string>();
        const string sentinel = "NEXORA-PRIVATE-FIXTURE-ONLY-";
        string text = sentinel + Guid.NewGuid().ToString("N") + "\nПривет /chatgpt";
        needles.Add(text.Split('\n')[0]);
        void Require(bool ok, string step)
        {
            if (!ok) throw new InvalidOperationException("Studio proposal QA: " + step);
        }
        async Task Wait(Func<bool> condition, string step)
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && time.ElapsedMilliseconds < 6000) await Task.Delay(20);
            Require(condition(), step);
        }
        void ClearExpected()
        {
            using var secret = AuroraProposalKey.SecurePassword;
            Require(AuroraProposalInput.Text.Length == 0 && AuroraProposalPort.Text.Length == 0 &&
                AuroraProposalPreviewText.Text.Length == 0 && AuroraProposalTicket.Text.Length == 0 &&
                secret.Length == 0 && auroraPreview is null && auroraPreviewPort == 0 &&
                AuroraReplyText.Text.Length == 0 && !AuroraReplyPanel.IsVisible &&
                !AuroraProposalSend.IsEnabled && !AuroraReplyReceive.IsEnabled, "cleared inactive controls");
        }
        void Open()
        {
            SettingsNav.IsChecked = true;
            AuroraProposalPanel.IsExpanded = true;
            AuroraProposalPanel.BringIntoView();
            UpdateLayout();
            Require(AuroraProposalPanel.IsEnabled && AuroraProposalPanel.IsVisible &&
                AuroraProposalInput.IsEnabled && AuroraProposalKey.IsEnabled &&
                AuroraProposalInput.ActualWidth > 0 && AuroraProposalKey.ActualWidth > 0 &&
                AuroraProposalKey.MaxLength == 32 && !AuroraProposalInput.IsUndoEnabled &&
                !AuroraProposalPreviewText.IsUndoEnabled && AuroraProposalPreviewText.IsReadOnly &&
                UIElementAutomationPeer.CreatePeerForElement(AuroraProposalKey)?.IsPassword() == true,
                "visible masked input and read-only no-undo preview");
        }
        void Draft(ProposalQaPeer peer)
        {
            Open();
            string code = peer.Code; needles.Add(code); needles.Add(code.ToLowerInvariant());
            AuroraProposalInput.Text = text.Replace("\n", "\r\n", StringComparison.Ordinal);
            AuroraProposalPort.Text = peer.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            AuroraProposalKey.Password = code; // synthetic key only, never the owner's code
            Require(!AuroraProposalSend.IsEnabled && !peer.Accepted, "draft did not implicitly connect");
            AuroraProposalPreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(auroraPreview == text && NormalizeAuroraProposal(AuroraProposalPreviewText.Text) == text &&
                AuroraProposalPreviewPanel.IsVisible && AuroraProposalSend.IsEnabled && !peer.Accepted,
                "exact preview, no connection before Send");
        }
        async Task Start(ProposalQaPeer peer)
        {
            Draft(peer);
            AuroraProposalSend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => peer.ExpectedTicket is not null && AuroraProposalTicket.Text == peer.ExpectedTicket,
                "authenticated comparison ticket");
            await Task.Delay(70);
            using var secret = AuroraProposalKey.SecurePassword;
            Require(auroraProposalActive is not null && secret.Length == 0 && !AuroraProposalSend.IsEnabled &&
                !AuroraProposalInput.IsEnabled && !AuroraProposalPort.IsEnabled && AuroraProposalTicketPanel.IsVisible &&
                AuroraProposalStatus.Text == TranslateStudio(ProposalWaiting) && peer.PreGrantChecks > 0 &&
                !peer.TextReceived, "one-use masked code scrubbed; correct ticket; no early offer");
        }
        async Task Finish(ProposalQaPeer peer, string result, bool delivered)
        {
            await peer.Completion;
            await Wait(() => auroraProposalActive is null, "client session terminated");
            Require(peer.TextReceived == delivered && AuroraProposalStatus.Text == TranslateStudio(result),
                "truthful completion and actual peer receipt");
            ClearExpected();
        }

        // Initial collapsed/opt-in state, malformed text/port/key, and stale preview.
        SettingsNav.IsChecked = true;
        Require(!AuroraProposalPanel.IsExpanded && auroraProposalActive is null && !AuroraProposalSend.IsEnabled,
            "default disabled until explicit expansion");
        Open(); ClearExpected();
        await using (var peer = new ProposalQaPeer(text, "success"))
        {
            AuroraProposalInput.Text = new string('я', 1025);
            AuroraProposalPort.Text = peer.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            AuroraProposalPreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!AuroraProposalSend.IsEnabled && auroraPreview is null, "over-byte-limit text rejected");
            AuroraProposalInput.Text = text; AuroraProposalPort.Text = "65536";
            AuroraProposalPreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(auroraPreview is null && !AuroraProposalSend.IsEnabled, "out-of-range port rejected");
            Draft(peer);
            AuroraProposalInput.Text = text + " edited";
            Require(auroraPreview is null && !AuroraProposalSend.IsEnabled, "edit invalidates preview");
            using (var secret = AuroraProposalKey.SecurePassword)
                Require(secret.Length == 0, "edit deletes stale code");
            Draft(peer);
            AuroraProposalKey.Password = new string('z', 32);
            AuroraProposalSend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using (var secret = AuroraProposalKey.SecurePassword)
                Require(secret.Length == 0 && auroraProposalActive is null && !AuroraProposalSend.IsEnabled,
                    "invalid hexadecimal input rejected and cleared");
            await Task.Delay(80);
            Require(!peer.Accepted && !peer.Pending, "invalid and preview-only paths opened no socket");
            AuroraProposalCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); ClearExpected();
        }
        checks.Add("masked_input_preview_validation_no_connection");

        // Authenticated grant, exact encrypted offer and authenticated local receipt.
        await using (var peer = new ProposalQaPeer(text, "success"))
        {
            await Start(peer);
            peer.Allow(true);
            await Finish(peer, ProposalReceived, true);
        }
        checks.Add("actual_ticket_owner_fixture_grant_encrypted_offer_receipt");

        // Revocation and malformed authenticated grant both close without an offer.
        await using (var peer = new ProposalQaPeer(text, "success"))
        {
            await Start(peer); peer.Allow(false);
            await Finish(peer, ProposalUnconfirmed, false);
        }
        checks.Add("revocation_no_offer");
        await using (var peer = new ProposalQaPeer(text, "bad-grant"))
        {
            await Start(peer); peer.Allow(true);
            await Finish(peer, ProposalUnconfirmed, false);
            Require(peer.ClosedBeforeOffer, "bad grant did not send any offer");
        }
        checks.Add("bad_grant_no_offer");
        await using (var peer = new ProposalQaPeer(text, "bad-receipt"))
        {
            await Start(peer); peer.Allow(true);
            await Finish(peer, ProposalUnconfirmed, true);
        }
        checks.Add("lost_or_bad_receipt_not_success");

        // User Cancel, mode setting change, route leave, and window hide all revoke
        // a real waiting socket before grant; no retry or stale ticket may appear.
        foreach (var kind in new[] { "explicit", "profile", "route", "hidden", "gaming", "locked", "suspended", "notifications" })
        {
            await using var peer = new ProposalQaPeer(text, "success");
            await Start(peer);
            switch (kind)
            {
                case "explicit":
                    AuroraProposalCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
                case "profile":
                    ReduceMotionCheck.IsChecked = ReduceMotionCheck.IsChecked != true; break;
                case "route":
                    HomeNav.IsChecked = true; break;
                case "hidden":
                    Hide(); break; // only this test's WPF owner window
                case "gaming":
                    // Same isolated gate pattern as the existing hosted gaming QA.
                    // Do not invoke real priority/profile/system operations.
                    gaming = true; InvalidateAuroraProposal();
                    Require(!AuroraProposalPanel.IsEnabled && !OpenAuroraFromOriginalTray(), "gaming disables proposal navigation");
                    break;
                case "locked":
                    SetWallpaperSessionLocked(true);
                    Require(!AuroraProposalPanel.IsEnabled && !OpenAuroraFromOriginalTray(), "lock disables proposal navigation");
                    break;
                case "suspended":
                    SetDesktopSuspended(true);
                    Require(!AuroraProposalPanel.IsEnabled && !OpenAuroraFromOriginalTray(), "suspend disables proposal navigation");
                    break;
                case "notifications":
                    // Actual registration removal revokes the wait. Inject a
                    // bounded failure between the two shared subscriptions to
                    // verify rollback and fail-closed UI, not OS lock/power.
                    RemoveDesktopNotifications();
                    RegisterWallpaperSessionNotifications(() => throw new InvalidOperationException("synthetic notification registration failure"));
                    Require(!desktopNotificationsActive && !AuroraProposalPanel.IsEnabled && !OpenAuroraFromOriginalTray(),
                        "notification registration failure disables proposal navigation");
                    break;
            }
            await peer.Completion;
            await Wait(() => auroraProposalActive is null, kind + " cancellation settled");
            Require(peer.ClosedBeforeOffer && !peer.TextReceived, kind + " canceled socket before offer");
            ClearExpected();
            if (kind == "explicit") Require(AuroraProposalStatus.Text == TranslateStudio(ProposalCancelled),
                "explicit cancellation visible");
            if (kind == "hidden") Show();
            if (kind == "gaming") { gaming = false; InvalidateAuroraProposal(); }
            if (kind == "locked") SetWallpaperSessionLocked(false);
            if (kind == "suspended") SetDesktopSuspended(false);
            if (kind == "notifications")
            {
                RegisterWallpaperSessionNotifications();
                Require(desktopNotificationsActive && AuroraProposalPanel.IsEnabled && !AuroraProposalPanel.IsExpanded,
                    "actual shared registration restores availability, not previous draft");
            }
            if (kind == "profile") ReduceMotionCheck.IsChecked = ReduceMotionCheck.IsChecked != true;
            checks.Add(kind + "_cancels_clears_and_no_offer");
        }
        Require(IsVisible && auroraProposalActive is null, "owned window restored");

        async Task BeginReply(ProposalQaPeer peer)
        {
            Open();
            string code=peer.Code;needles.Add(code);needles.Add(code.ToLowerInvariant());
            AuroraProposalPort.Text=peer.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            AuroraProposalKey.Password=code;
            Require(AuroraReplyReceive.IsEnabled && !peer.Accepted && !AuroraProposalSend.IsEnabled,
                "separate explicit reply entry enabled, no implicit connection");
            AuroraReplyReceive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>peer.ExpectedTicket is not null && AuroraProposalTicket.Text==peer.ExpectedTicket,
                "reply comparison ticket");
            await Task.Delay(70);
            Require(AuroraReplyText.Text.Length==0 && !AuroraReplyPanel.IsVisible &&
                !peer.TextReceived && !AuroraReplyReceive.IsEnabled && auroraProposalActive is not null,
                "no reply before owner grant");
        }

        // Real WPF read-only output, independent synthetic authenticated peer. Even a
        // command-shaped response stays inert. Exercise post-display invalidation too.
        foreach (var kind in new[] {"clear","collapse","route","hidden","minimized","gaming","locked","suspended"})
        {
            await using var peer=new ProposalQaPeer(text+" /shutdown","success",reply:true);
            await BeginReply(peer); peer.Allow(true);
            await peer.Completion;
            await Wait(()=>auroraProposalActive is null && AuroraReplyPanel.IsVisible,"received reply displayed");
            Require(peer.TextReceived && NormalizeAuroraProposal(AuroraReplyText.Text)==text+" /shutdown" &&
                AuroraReplyText.IsReadOnly && !AuroraReplyText.IsUndoEnabled &&
                AuroraProposalInput.Text.Length==0 && AuroraProposalStatus.Text==TranslateStudio(ReplyReceived),
                "exact inert displayed reply and no new proposal");
            // The local TextBox permits UIA read-only inspection while shown, but
            // translation processing must cache only its static accessibility label.
            ApplyStudioLanguage();
            Require(NormalizeAuroraProposal(AuroraReplyText.Text)==text+" /shutdown" &&
                (!studioTranslationStates.TryGetValue(AuroraReplyText,out var translation) ||
                    (!translation.Entries.ContainsKey("text") &&
                     translation.Entries.Values.All(entry=>!entry.Original.Contains(sentinel,StringComparison.Ordinal) &&
                         !entry.Translated.Contains(sentinel,StringComparison.Ordinal)))),
                "reply text excluded from translation cache");
            if (kind == "clear")
                Require(!OpenAuroraFromOriginalTray() && AuroraReplyPanel.IsVisible &&
                    NormalizeAuroraProposal(AuroraReplyText.Text) == text + " /shutdown",
                    "Aurora route preserves already displayed inert synthetic reply without re-opening");
            switch(kind)
            {
                case "clear": AuroraProposalCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
                case "collapse": AuroraProposalPanel.IsExpanded=false; break;
                case "route": HomeNav.IsChecked=true; break;
                case "hidden": Hide(); break;
                case "minimized": WindowState=WindowState.Minimized; break;
                case "gaming": gaming=true; InvalidateAuroraProposal(); break;
                case "locked": SetWallpaperSessionLocked(true); break;
                case "suspended": SetDesktopSuspended(true); break;
            }
            await Wait(()=>AuroraReplyText.Text.Length==0 && !AuroraReplyPanel.IsVisible,kind+" clears reply");
            ClearExpected();
            var valuePeer = UIElementAutomationPeer.CreatePeerForElement(AuroraReplyText)?
                .GetPattern(PatternInterface.Value) as System.Windows.Automation.Provider.IValueProvider;
            Require(valuePeer is null || valuePeer.Value.Length==0,"UIA value cleared after reply dismissal");
            if(kind=="hidden") Show();
            if(kind=="minimized") WindowState=WindowState.Normal;
            if(kind=="gaming"){gaming=false;InvalidateAuroraProposal();}
            if(kind=="locked") SetWallpaperSessionLocked(false);
            if(kind=="suspended") SetDesktopSuspended(false);
            await Wait(()=>AuroraProposalAvailable,kind+" restored explicit ability");
            checks.Add("reply_"+kind+"_clears_exact_plain_text");
        }
        await using(var peer=new ProposalQaPeer(text,"success",reply:true))
        {
            await BeginReply(peer);
            AuroraProposalCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await peer.Completion;
            await Wait(()=>auroraProposalActive is null,"reply canceled before grant");
            Require(peer.ClosedBeforeOffer && !peer.TextReceived && AuroraProposalStatus.Text==TranslateStudio(ReplyCancelled),
                "reply refused before grant");
            ClearExpected();
        }
        checks.Add("reply_cancel_before_grant_no_display");

        // Protected Studio instances are isolated to new synthetic profiles.
        // Leave owned auxiliaries hidden until App.Stop closes the complete
        // fixture: MainWindow's normal Close is intentionally application exit.
        var fixtureWindows = new List<MainWindow> { this };
        foreach (bool safe in new[] { true, false })
        {
            string sub = Path.Combine(root, safe ? "safe-proposal" : "readonly-proposal");
            Directory.CreateDirectory(sub);
            var fixtureStore = new SettingsStore(sub);
            var fixtureLog = new LocalLog(sub);
            var protectedWindow = new MainWindow(fixtureStore, fixtureLog,
                new SettingsRead(new Preferences(), safe ? SettingsStatus.Default : SettingsStatus.NewerVersion),
                safe, isolatedQa: true) { ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false };
            fixtureWindows.Add(protectedWindow);
            try
            {
                protectedWindow.Show(); protectedWindow.SettingsNav.IsChecked = true;
                protectedWindow.AuroraProposalPanel.IsExpanded = true;
                protectedWindow.UpdateLayout();
                Require(!protectedWindow.AuroraProposalPanel.IsEnabled && !protectedWindow.AuroraProposalPanel.IsExpanded &&
                    !protectedWindow.AuroraProposalSend.IsEnabled && protectedWindow.auroraProposalActive is null &&
                    !protectedWindow.OpenAuroraFromOriginalTray() && !protectedWindow.OpenWidgetEditorFromOriginalTray() &&
                    !protectedWindow.OpenNotesLandingFromOriginalTray(),
                    safe ? "safe mode gate" : "read-only gate");
            }
            finally { protectedWindow.Hide(); }
            checks.Add(safe ? "safe_mode_disabled" : "readonly_disabled");
        }
        Require(ReferenceEquals(Application.Current.MainWindow, this) && !Dispatcher.HasShutdownStarted &&
            IsVisible && fixtureWindows.Skip(1).All(w => !w.IsVisible && w.IsLoaded),
            "primary dispatcher stays alive while protected fixtures are hidden");

        // A real private anonymous byte pipe in the hosted fixture exercises the
        // exact production command reader and WPF navigation. The owner predicate
        // is synthetic here; the production parent/manifest/named-Host fence
        // remains required and is not waived by this test.
        HomeNav.IsChecked = true;
        IntPtr studioWindow = new WindowInteropHelper(this).Handle;
        Require(studioWindow != IntPtr.Zero, "existing owned Studio HWND");
        Hide(); // only our own WPF surface; the typed command must restore that HWND
        int routes = 0, closes = 0;
        using (var output = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None))
        using (var input = new AnonymousPipeClientStream(PipeDirection.In, output.ClientSafePipeHandle))
        {
            // Use the same SafePipeHandle object in this single-process fixture;
            // both streams dispose it safely, not separately wrapped raw handles.
            Task read = ConsumeOriginalStudioCommands(input, () => true,
                () =>
                {
                    Require(OpenAuroraFromOriginalTray() && new WindowInteropHelper(this).Handle == studioWindow &&
                        IsVisible && SettingsPage.IsVisible && AuroraProposalPanel.IsExpanded &&
                        auroraProposalActive is null && !AuroraProposalSend.IsEnabled,
                        "fixed Aurora route opens the same actual Studio with no send");
                    ClearExpected(); routes++;
                }, () => closes++);
            output.WriteByte(0x41); await Wait(() => routes == 1, "first typed route");
            SettingsNav.Focus(); // an actual non-editing navigation focus before the second explicit action
            Require(System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase,
                "repeat route is not issued during text editing");
            output.WriteByte(0x41); await Wait(() => routes == 2, "repeat on same Studio");
            output.WriteByte(0x53); await read.WaitAsync(TimeSpan.FromSeconds(4));
            Require(routes == 2 && closes == 1, "old close byte terminal after repeated navigation");
        }
        foreach (var bytes in new[] { new byte[] { 0x42, 0x41, 0x53 }, new byte[] { 0x41, 0x53 }, Array.Empty<byte>() })
        {
            using var input = new MemoryStream(bytes);
            int beforeRoutes = routes, beforeCloses = closes;
            await ConsumeOriginalStudioCommands(input, () => false, () => routes++, () => closes++);
            Require(routes == beforeRoutes && closes == beforeCloses + (bytes.Length == 2 ? 1 : 0),
                "unknown/EOF/stale owner cannot navigate; already queued terminal close remains valid");
        }
        checks.Add("owned_private_byte_pipe_reopens_same_studio_route_no_send");
        checks.Add("unknown_eof_stale_route_rejected_old_close_terminal");

        // Reuse the same 0x41 protected navigation, now with the shared W26/W27
        // state-only draft guard. An unrelated disabled WidgetControls must not
        // prevent the real Aurora dialog from opening. No settings/offer send.
        SettingsNav.Focus();
        bool widgetControlsBefore = DesktopWidgetControls.IsEnabled;
        DesktopWidgetControls.IsEnabled = false;
        try
        {
            Require(OpenAuroraFromOriginalTray() && new WindowInteropHelper(this).Handle == studioWindow &&
                SettingsPage.IsVisible && AuroraProposalPanel.IsVisible && !AuroraProposalSend.IsEnabled,
                "unrelated disabled widget controls do not block Aurora route");
            ClearExpected();
        }
        finally { DesktopWidgetControls.IsEnabled = widgetControlsBefore; }
        var auroraRouteRecipe = LocalWorkflow.Create("aurora route fixture", WorkflowPower.Any, new[] { WorkflowStep.Overview })!;
        var auroraRouteReview = new WorkflowRun(auroraRouteRecipe, Guid.NewGuid(), prefs, TimeProvider.System);
        workflowTicket = auroraRouteReview;
        try { Require(!OpenAuroraFromOriginalTray() && ReferenceEquals(workflowTicket, auroraRouteReview) &&
            auroraRouteReview.State == WorkflowState.Review, "Aurora route preserves unrelated local workflow review"); }
        finally { workflowTicket = null; }
        auroraPreview = "synthetic aurora route draft";
        try { Require(!OpenAuroraFromOriginalTray() && auroraPreview == "synthetic aurora route draft",
            "Aurora route preserves prepared proposal"); }
        finally { auroraPreview = null; }
        using (var pending = new CancellationTokenSource())
        {
            auroraProposalActive = pending;
            try { Require(!OpenAuroraFromOriginalTray() && ReferenceEquals(auroraProposalActive, pending) && !pending.IsCancellationRequested,
                "Aurora route preserves active synthetic session"); }
            finally { auroraProposalActive = null; }
        }
        var protectedNote = new PreparedDesktopNote("fixture", "synthetic route draft", Array.Empty<byte>());
        notePreview = protectedNote;
        try { Require(!OpenAuroraFromOriginalTray() && ReferenceEquals(notePreview, protectedNote),
            "Aurora route preserves unrelated prepared note draft"); }
        finally { notePreview = null; }
        Require(!WidgetEditorRouteHasDraft && auroraProposalActive is null && !AuroraProposalSend.IsEnabled,
            "Aurora draft refusals did not initiate send or leave a pending offer");
        checks.Add("aurora_route_preserves_drafts_reply_and_widget_independence");

        // A held Notes message can reach only the existing gated landing. The
        // original Studio has not opened its note board yet: verify it remains
        // unloaded, without reading any note text or privacy preference.
        HomeNav.IsChecked = true;
        Hide();
        var noteBoardBefore = board;
        var noteLoadedBefore = loadedBoard;
        bool noteOpenedBefore = widgetNoteOpened, noteHiddenBefore = widgetNoteHidden;
        string gateBoardPath = Path.Combine(store.DirectoryPath, "widgets", "widget-board.json");
        bool gateBoardExists = File.Exists(gateBoardPath);
        Require(!noteOpenedBefore && !gateBoardExists, "fresh synthetic profile has not opened note board");
        int noteRoutes = 0;
        using (var output = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None))
        using (var input = new AnonymousPipeClientStream(PipeDirection.In, output.ClientSafePipeHandle))
        {
            int terminal = 0;
            Task read = ConsumeOriginalStudioCommands(input, () => true,
                () => throw new InvalidOperationException("Notes byte misrouted to Aurora"),
                () => terminal++, () => throw new InvalidOperationException("Notes byte misrouted to Widgets"),
                () =>
                {
                    Require(OpenNotesLandingFromOriginalTray() && new WindowInteropHelper(this).Handle == studioWindow &&
                        ToolsPage.IsVisible && ToolNotePanel.IsVisible && ToolNoteOpen.IsVisible && ToolNoteOpen.IsEnabled && ToolNoteOpen.Focusable &&
                        ToolNoteSlot.Content is null && !PortableNoteEditor.IsVisible && !WidgetNote.IsVisible &&
                        !widgetNoteOpened && widgetNoteHidden == noteHiddenBefore,
                        "actual typed Notes landing opens same HWND and leaves editor gated");
                    noteRoutes++;
                });
            output.WriteByte(0x4e); await Wait(() => noteRoutes == 1, "first typed Notes landing");
            output.WriteByte(0x4e); await Wait(() => noteRoutes == 2, "repeat same gated panel");
            output.WriteByte(0x53); await read.WaitAsync(TimeSpan.FromSeconds(4));
            Require(terminal == 1, "Notes gate keeps terminal close");
        }
        Require(widgetNoteOpened == noteOpenedBefore && widgetNoteHidden == noteHiddenBefore &&
            ReferenceEquals(noteBoardBefore, board) && ReferenceEquals(noteLoadedBefore, loadedBoard) &&
            File.Exists(gateBoardPath) == gateBoardExists && ToolNoteSlot.Content is null,
            "Notes gate did not load, reveal or persist the note board");
        checks.Add("owned_notes_landing_same_hwnd_no_board_load_reveal_or_write");
        foreach (var bytes in new[] { new byte[] { 0x4d, 0x4e, 0x53 }, new byte[] { 0x4e, 0x53 }, new byte[] { 0x53, 0x4e }, Array.Empty<byte>() })
        {
            using var input = new MemoryStream(bytes);
            int terminal = 0, before = noteRoutes;
            await ConsumeOriginalStudioCommands(input, () => bytes.FirstOrDefault() != 0x4e,
                () => throw new InvalidOperationException("unexpected Aurora"), () => terminal++,
                () => throw new InvalidOperationException("unexpected Widgets"), () => noteRoutes++);
            Require(noteRoutes == before && terminal == (bytes.Length == 2 ? 1 : 0), "unknown, EOF, stale host and terminal close fence Notes route");
        }
        using (var legacy = new MemoryStream(new byte[] { 0x4e, 0x53 }))
        {
            int terminal = 0;
            await ConsumeOriginalStudioCommands(legacy, () => true,
                () => throw new InvalidOperationException("unexpected legacy Aurora"), () => terminal++,
                () => throw new InvalidOperationException("unexpected legacy Widgets"));
            Require(terminal == 0, "without a bound Notes handler, unknown navigation ends old reader");
        }
        auroraPreview = "synthetic gated Notes conflict";
        try { Require(!OpenNotesLandingFromOriginalTray() && auroraPreview == "synthetic gated Notes conflict" && ToolNoteSlot.Content is null,
            "gated Notes route shares protected-draft refusal"); }
        finally { auroraPreview = null; }
        checks.Add("notes_landing_stale_unknown_eof_terminal_legacy_and_active_draft_refused");

        // Separate exact typed Widgets byte on the same protected pipe. The fixture
        // is the synthetic Studio profile already used above; no user content or
        // desktop surfaces are exported. No widget is selected or applied.
        HomeNav.IsChecked = true;
        Hide();
        byte[]? widgetLayoutBefore = ReadDesktopWidgetFile();
        string boardPath = Path.Combine(store.DirectoryPath, "widgets", "widget-board.json");
        byte[]? boardBefore = File.Exists(boardPath) ? File.ReadAllBytes(boardPath) : null;
        DesktopWidgetPlacement[] existingLayout = activeLayout.ToArray();
        IDisposable? existingHost = desktopWidgets;
        int widgetRoutes = 0;
        using (var output = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None))
        using (var input = new AnonymousPipeClientStream(PipeDirection.In, output.ClientSafePipeHandle))
        {
            int terminal = 0;
            Task read = ConsumeOriginalStudioCommands(input, () => true,
                () => throw new InvalidOperationException("Widget byte misrouted to Aurora"),
                () => terminal++, () =>
                {
                    Require(OpenWidgetEditorFromOriginalTray() && new WindowInteropHelper(this).Handle == studioWindow &&
                        WidgetsPage.IsVisible && WidgetMapEditor.IsVisible && WidgetCanvasFrame.IsVisible,
                        "actual typed widget editor opens same HWND");
                    widgetRoutes++;
                });
            output.WriteByte(0x57); await Wait(() => widgetRoutes == 1, "first typed widget route");
            output.WriteByte(0x57); await Wait(() => widgetRoutes == 2, "repeat same widget editor");
            output.WriteByte(0x53); await read.WaitAsync(TimeSpan.FromSeconds(4));
            Require(terminal == 1, "widget route keeps terminal close");
        }
        static bool SameBytes(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.SequenceEqual(b);
        Require(SameBytes(widgetLayoutBefore, ReadDesktopWidgetFile()) &&
            SameBytes(boardBefore, File.Exists(boardPath) ? File.ReadAllBytes(boardPath) : null) &&
            activeLayout.SequenceEqual(existingLayout) && ReferenceEquals(existingHost, desktopWidgets),
            "editor route must not save layout, board or mutate desktop widgets");
        checks.Add("owned_widget_editor_route_same_hwnd_no_layout_board_or_desktop_mutation");
        foreach (var bytes in new[] { new byte[] { 0x58, 0x57, 0x53 }, new byte[] { 0x57, 0x53 }, new byte[] { 0x53, 0x57 }, Array.Empty<byte>() })
        {
            using var input = new MemoryStream(bytes);
            int terminal = 0;
            int before = widgetRoutes;
            await ConsumeOriginalStudioCommands(input, () => bytes.FirstOrDefault() != 0x57, () => throw new InvalidOperationException("unexpected Aurora"),
                () => terminal++, () => widgetRoutes++);
            Require(widgetRoutes == before && terminal == (bytes.Length == 2 ? 1 : 0), "unknown, EOF, stale host and terminal close fence widget route");
        }
        using (var legacy = new MemoryStream(new byte[] { 0x57, 0x53 }))
        {
            int terminal = 0;
            await ConsumeOriginalStudioCommands(legacy, () => true,
                () => throw new InvalidOperationException("unexpected legacy Aurora"), () => terminal++);
            Require(terminal == 0, "without a bound widget handler, unknown navigation ends old reader");
        }
        IsEnabled = false;
        try { Require(!OpenWidgetEditorFromOriginalTray(), "disabled Studio rejects widget navigation"); }
        finally { IsEnabled = true; }
        checks.Add("widget_editor_stale_unknown_eof_terminal_disabled_refused");

        // Synthetic protected state only, no private text/image/recipe contents
        // from the user's profile. Refused navigation must not cancel a review
        // or dispose a prepared draft. No preview is published/executed.
        Require(!WidgetEditorRouteHasDraft, "fixture starts without protected draft");
        EditorTab.Focus();
        var reviewRecipe = LocalWorkflow.Create("widget route fixture", WorkflowPower.Any, new[] { WorkflowStep.Overview })!;
        var review = new WorkflowRun(reviewRecipe, Guid.NewGuid(), prefs, TimeProvider.System);
        workflowTicket = review;
        try { Require(!OpenWidgetEditorFromOriginalTray() && ReferenceEquals(workflowTicket, review) && review.State == WorkflowState.Review, "preserve genuine local review ticket"); }
        finally { workflowTicket = null; }
        workflowExecuting = true;
        try { Require(!OpenWidgetEditorFromOriginalTray() && workflowExecuting, "refuse active workflow execution"); }
        finally { workflowExecuting = false; }
        using (var proposal = new CancellationTokenSource())
        {
            auroraProposalActive = proposal;
            try { Require(!OpenWidgetEditorFromOriginalTray() && ReferenceEquals(auroraProposalActive, proposal) && !proposal.IsCancellationRequested, "preserve active Aurora session"); }
            finally { auroraProposalActive = null; }
        }
        auroraPreview = "synthetic route preview";
        try { Require(!OpenWidgetEditorFromOriginalTray() && auroraPreview == "synthetic route preview", "preserve Aurora preview"); }
        finally { auroraPreview = null; }
        var note = new PreparedDesktopNote("fixture", "synthetic draft", Array.Empty<byte>());
        notePreview = note; noteDraftDirty = true;
        try { Require(!OpenWidgetEditorFromOriginalTray() && ReferenceEquals(notePreview, note) && noteDraftDirty, "preserve synthetic note draft"); }
        finally { notePreview = null; noteDraftDirty = false; }
        using (var decode = new CancellationTokenSource())
        {
            photoDecode = decode;
            try { Require(!OpenWidgetEditorFromOriginalTray() && ReferenceEquals(photoDecode, decode) && !decode.IsCancellationRequested, "preserve photo decode"); }
            finally { photoDecode = null; }
        }
        var icon = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32, null, new byte[] { 40,60,80,255, 70,90,110,255, 15,25,35,255, 90,100,120,255 }, 8);
        icon.Freeze();
        var cleanPhoto = StillWallpaperImport.EncodeCleanBitmap(icon, DesktopPhotoStore.MaxPngBytes, CancellationToken.None);
        var photo = new PreparedDesktopPhoto(WallpaperLibrary.ParsePhotoSnapshot(cleanPhoto.Bytes), icon);
        photoDraft = photo;
        try { Require(!OpenWidgetEditorFromOriginalTray() && ReferenceEquals(photoDraft, photo), "preserve real prepared synthetic photo draft without publication"); }
        finally { photoDraft = null; }
        // Real WPF creator UI: existing supported source + edited scale, no add
        // or Apply action. The explicit remote route refuses while this draft
        // is in context; normal manual Cancel must keep its original behavior.
        WidgetCreatorTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        Require(WidgetCreatorPage.IsVisible && creatorHasContext, "existing widget creator context");
        CreatorScale.SelectedIndex = 2;
        object? creatorDraft = CreatorPreview.Content;
        Require(creatorDraft is not null && !OpenWidgetEditorFromOriginalTray() && !OpenAuroraFromOriginalTray() && WidgetCreatorPage.IsVisible &&
            creatorHasContext && CreatorScale.SelectedIndex == 2 && ReferenceEquals(CreatorPreview.Content, creatorDraft), "preserve actual edited creator draft");
        CreatorCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        Require(!WidgetCreatorPage.IsVisible && !creatorHasContext && WidgetMapEditor.IsVisible,
            "existing manual creator cancel preserved");
        Require(!WidgetEditorRouteHasDraft && SameBytes(widgetLayoutBefore, ReadDesktopWidgetFile()) &&
            SameBytes(boardBefore, File.Exists(boardPath) ? File.ReadAllBytes(boardPath) : null) &&
            activeLayout.SequenceEqual(existingLayout) && ReferenceEquals(existingHost, desktopWidgets),
            "protected refusal and manual cancel leave widget state unchanged");
        checks.Add("widget_editor_preserves_active_reviews_private_drafts_and_actual_creator_edit");
        // Existing navigation intentionally discards a staged theme, care plan,
        // import selection and collection editor. Only external-to-this-window
        // Widget editor request is fenced; manual navigation is unchanged.
        LooksNav.IsChecked = true;
        SelectAppearancePane(AppearanceThemesTab, new RoutedEventArgs());
        var themePick = LooksScenes.Children.OfType<Button>().First(b => b.Tag is string id && id != CurrentScene.Id);
        StageReferenceScene(themePick, new RoutedEventArgs());
        var themeDraft = stagedTheme;
        Require(themeDraft is not null && AppearanceApplyScene.IsEnabled && !OpenWidgetEditorFromOriginalTray() &&
            stagedTheme == themeDraft && AppearanceApplyScene.IsEnabled && LooksPage.IsVisible, "preserve actual staged theme, never apply");
        RevokeAppearanceDraft();
        var emptyPlan = new CareRegistry.Batch(); // synthetic review object, no scan/delete
        cachePlan = emptyPlan;
        try { Require(!OpenWidgetEditorFromOriginalTray() && ReferenceEquals(cachePlan, emptyPlan), "preserve pending care review, no scan or delete"); }
        finally { cachePlan = null; }
        string[] selectedFiles = ["synthetic-only-not-a-path"];
        pendingWallFiles = selectedFiles;
        try { Require(!OpenWidgetEditorFromOriginalTray() && ReferenceEquals(pendingWallFiles, selectedFiles), "preserve synthetic import selection without opening files"); }
        finally { pendingWallFiles = []; }
        stagedImportInFlight = true;
        try { Require(!OpenWidgetEditorFromOriginalTray() && stagedImportInFlight, "preserve active staged import flag"); }
        finally { stagedImportInFlight = false; }
        WallpaperNav.IsChecked = true;
        CollectionsTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        CollectionEdit.Visibility = Visibility.Visible;
        UpdateLayout();
        Require(CollectionEdit.IsVisible && !OpenWidgetEditorFromOriginalTray() && CollectionEdit.IsVisible, "preserve visible collection edit");
        CloseCollectionEdit();
        CollectionRenameEditor.Visibility = Visibility.Visible;
        UpdateLayout();
        Require(CollectionRenameEditor.IsVisible && !OpenWidgetEditorFromOriginalTray() && CollectionRenameEditor.IsVisible, "preserve visible collection rename");
        ClearCollectionRename();
        Require(!WidgetEditorRouteHasDraft, "manual cancellation did not leave active draft");
        checks.Add("widget_editor_preserves_staged_theme_care_import_and_collection_edit");

        // W28 material/radius draft is local UI preview only. Use its actual
        // existing Slider handler, no save, then check all three fixed private
        // routes preserve the same genuine dirty state by the shared fence.
        LooksNav.IsChecked = true;
        SelectAppearancePane(AppearanceColorsTab, new RoutedEventArgs());
        UpdateLayout();
        AppearanceColorsTab.Focus();
        Require(CanNavigateOwnedPage && CanNavigateOwnedEditor && !StudioMaterialDraftActive,
            "clean material page has normal private route availability");
        var materialSaved = studioOptions;
        var radiusDraft = materialSaved.WorkspaceRadius == 20 ? 4 : materialSaved.WorkspaceRadius + 1;
        StudioMaterialRadius.Value = radiusDraft;
        UpdateLayout();
        Require(StudioMaterialDraftActive && StudioCancelMaterial.IsEnabled && StudioMaterialRadius.Value == radiusDraft &&
            !CanNavigateOwnedPage && !CanNavigateOwnedEditor, "actual dirty material disables shared private navigation");
        Require(!OpenAuroraFromOriginalTray() && !OpenWidgetEditorFromOriginalTray() && !OpenNotesLandingFromOriginalTray() &&
            StudioMaterialDraftActive && StudioMaterialRadius.Value == radiusDraft && StudioCancelMaterial.IsEnabled &&
            LooksPage.IsVisible && AppearanceColorsPane.IsVisible && studioOptions == materialSaved,
            "all typed routes preserve actual material draft and saved options");
        StudioCancelMaterial.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        Require(!StudioMaterialDraftActive && studioOptions == materialSaved && StudioMaterialRadius.Value == materialSaved.WorkspaceRadius &&
            CanNavigateOwnedPage && CanNavigateOwnedEditor, "manual material Cancel retains existing behavior and restores navigation");
        checks.Add("owned_navigation_preserves_actual_material_draft_all_three_routes");
        InvalidateAuroraProposal();
        // Only our newly-created fixture files. No raw text, code, ticket or profile
        // content is emitted; verify raw synthetic key/text do not appear in files/logs.
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            Require((info.Attributes & FileAttributes.ReparsePoint) == 0 && info.Length <= 2 * 1024 * 1024,
                "bounded private fixture file");
            var data = File.ReadAllBytes(file);
            foreach (string needle in needles)
                Require(data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(needle)) < 0 &&
                    data.AsSpan().IndexOf(Encoding.Unicode.GetBytes(needle)) < 0, "synthetic input not persisted or logged");
        }
        checks.Add("synthetic_code_text_absent_from_owned_fixture_files");

        // Independently record actual final teardown on Application.Exit, after
        // the successful scenario receipt and existing App.Stop. No window
        // handles, profile paths or data are exposed to the log.
        IntPtr[] ownedHandles = fixtureWindows.Select(w => new WindowInteropHelper(w).Handle).ToArray();
        Require(ownedHandles.Length == 3 && ownedHandles.Distinct().Count() == 3 &&
            ownedHandles.All(h => h != IntPtr.Zero && IsProposalFixtureWindow(h)), "all three exact owned fixture windows exist before teardown");
        int closedEvents = 0;
        foreach (var window in fixtureWindows) window.Closed += (_, _) => closedEvents++;
        Application.Current.Exit += (_, exit) =>
        {
            using var final = new FileStream(Path.Combine(root, "aurora-proposal-studio-teardown.json"), FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(final, new
            {
                buildCommit = Environment.GetEnvironmentVariable("GITHUB_SHA"), physical = false,
                ownedWindows = ownedHandles.Length, closedEvents, liveOwnedHwnds = ownedHandles.Count(IsProposalFixtureWindow),
                exitCode = exit.ApplicationExitCode
            });
        };
        using var report = new FileStream(Path.Combine(root, "aurora-proposal-studio-result.json"), FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(report, new
        {
            schema = "nexora.aurora-proposal.studio.v29", buildCommit = Environment.GetEnvironmentVariable("GITHUB_SHA"),
            hosted = true, physical = false, syntheticOwnerPeer = true, actualStudioControls = true,
            checkedScenarios = checks.Count, checks, scope = "local-proposal-and-explicit-reply-no-provider-model-or-audio",
            codeAndTextLogged = false, actualAuroraDesktop = false
        });
    }

    private sealed class ProposalQaPeer : IAsyncDisposable
    {
        private readonly bool reply,appearance,workflow;
        private readonly byte[] key = RandomNumberGenerator.GetBytes(16);
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(9));
        private readonly TaskCompletionSource<bool> decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly string text, mode;
        private string? expectedTicket;
        private int accepted, observed, closedBeforeOffer, checks;
        internal ushort Port { get; }
        internal string Code => Convert.ToHexString(key);
        internal bool Accepted => Volatile.Read(ref accepted) != 0;
        internal bool Pending => listener.Pending();
        internal bool TextReceived => Volatile.Read(ref observed) != 0;
        internal bool ClosedBeforeOffer => Volatile.Read(ref closedBeforeOffer) != 0;
        internal int PreGrantChecks => Volatile.Read(ref checks);
        internal string? ExpectedTicket => Volatile.Read(ref expectedTicket);
        internal Task Completion { get; }

        internal ProposalQaPeer(string text, string mode, bool reply=false,bool appearance=false,bool workflow=false)
        {
            if((reply?1:0)+(appearance?1:0)+(workflow?1:0)>1)throw new ArgumentException("single fixture direction only");
            this.text = text; this.mode = mode; this.reply=reply; this.appearance=appearance; this.workflow=workflow;
            listener.Start(1); Port = checked((ushort)((IPEndPoint)listener.LocalEndpoint).Port);
            Completion = Task.Run(Run);
        }

        internal void Allow(bool approve) => decision.TrySetResult(approve);
        private static void Assert(bool valid, string step)
        { if (!valid) throw new InvalidOperationException("Synthetic proposal peer: " + step); }

        private async Task Run()
        {
            var ct = lifetime.Token;
            using var sock = await listener.AcceptTcpClientAsync(ct);
            Interlocked.Exchange(ref accepted, 1);
            using var stream = sock.GetStream();
            Assert(((IPEndPoint)sock.Client.RemoteEndPoint!).Address.Equals(IPAddress.Loopback), "loopback only");
            async Task<byte[]> Read(byte op, int size)
            {
                byte[] header = new byte[4];
                await stream.ReadExactlyAsync(header, ct);
                Assert(header[2] == 2 && header[3] == op && BinaryPrimitives.ReadUInt16BigEndian(header) == size + 2, "frame");
                byte[] data = new byte[size]; await stream.ReadExactlyAsync(data, ct); return data;
            }
            async Task Send(byte op, byte[] body)
            {
                byte[] header = new byte[4]; BinaryPrimitives.WriteUInt16BigEndian(header, checked((ushort)(body.Length + 2)));
                header[2] = 2; header[3] = op;
                await stream.WriteAsync(header, ct); await stream.WriteAsync(body, ct);
            }
            byte[] hello = await Read(1, 17); Assert(hello[0] == (workflow?4:appearance?3:reply ? 2 : 1), "exact transfer capability");
            byte[] nonce = RandomNumberGenerator.GetBytes(16);
            byte[] Transcript(byte role)
            {
                using var buffer = new MemoryStream(); buffer.Write(workflow?"AURORA-LOCAL-WORKFLOW-REVIEW"u8:appearance?"AURORA-LOCAL-APPEARANCE-PREVIEW"u8:reply ? "AURORA-LOCAL-REPLY"u8 : "AURORA-LOCAL-PROPOSAL"u8); buffer.Write([2, role, workflow?(byte)4:appearance?(byte)3:reply ? (byte)2 : (byte)1]);
                byte[] ports = new byte[4]; BinaryPrimitives.WriteUInt16BigEndian(ports, Port);
                BinaryPrimitives.WriteUInt16BigEndian(ports.AsSpan(2), checked((ushort)((IPEndPoint)sock.Client.RemoteEndPoint!).Port));
                buffer.Write(ports); buffer.Write(hello, 1, 16); buffer.Write(nonce); return buffer.ToArray();
            }
            await Send(2, [.. nonce, .. HMACSHA256.HashData(key, Transcript(2))]);
            Assert(CryptographicOperations.FixedTimeEquals(await Read(3, 32), HMACSHA256.HashData(key, Transcript(3))), "client proof");
            Volatile.Write(ref expectedTicket, Convert.ToHexStringLower(HMACSHA256.HashData(key, Transcript(4)).AsSpan(0, 4)));

            // Observe the actual socket while the fixture's owner decision is absent.
            // An early byte is a failure, and a closed socket is explicit cancellation.
            while (!decision.Task.IsCompleted)
            {
                if (sock.Client.Poll(0, SelectMode.SelectRead))
                {
                    Assert(sock.Available == 0, "text arrived before grant");
                    Interlocked.Exchange(ref closedBeforeOffer, 1); return;
                }
                Interlocked.Increment(ref checks);
                await Task.Delay(10, ct);
            }
            Assert(sock.Available == 0, "offer before owner decision");
            if (!await decision.Task) return;

            byte[] Seal(byte role, byte[] plain)
            {
                byte[] derived = HMACSHA256.HashData(key, Transcript((byte)(0x80 | role)));
                byte[] cipher = new byte[plain.Length + 16];
                try { using var aes = new AesGcm(derived, 16); aes.Encrypt(new byte[12], plain, cipher.AsSpan(0, plain.Length), cipher.AsSpan(plain.Length), Transcript(role)); return cipher; }
                finally { CryptographicOperations.ZeroMemory(derived); }
            }
            byte[] grant = Seal(5, [1]);
            if (mode == "bad-grant") grant[^1] ^= 1;
            await Send(5, grant);
            if (mode == "bad-grant")
            {
                Assert(await stream.ReadAsync(new byte[1], ct) == 0, "plaintext or request after bad grant");
                Interlocked.Exchange(ref closedBeforeOffer, 1); return;
            }
            if(reply||appearance||workflow)
            {
                byte[] payload=Encoding.UTF8.GetBytes(text);
                if(appearance||workflow)payload=[workflow?(mode=="bad-type"?(byte)1:(byte)2):(mode=="bad-type"?(byte)2:(byte)1),..payload];
                await Send(6,Seal(6,payload));
                if(mode=="bad-type"){Assert(await stream.ReadAsync(new byte[1],ct)==0,"untyped offer refused without receipt");return;}
                byte[] ack=await Read(7,17), clear=new byte[1];
                byte[] replyKey=HMACSHA256.HashData(key,Transcript(0x87));
                try
                {
                    using var aes=new AesGcm(replyKey,16);
                    aes.Decrypt(new byte[12],ack.AsSpan(0,1),ack.AsSpan(1),clear,Transcript(7));
                    Assert(clear[0]==1,"authenticated reply receipt");
                    Interlocked.Exchange(ref observed,1);
                }
                finally{CryptographicOperations.ZeroMemory(clear);CryptographicOperations.ZeroMemory(replyKey);}
                return;
            }
            byte[] offer = await Read(6, Encoding.UTF8.GetByteCount(text) + 16);
            byte[] plain = new byte[offer.Length - 16]; byte[] derived = HMACSHA256.HashData(key, Transcript(0x86));
            try
            {
                Assert(!offer.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(text)), "offer should be sealed");
                using var aes = new AesGcm(derived, 16);
                aes.Decrypt(new byte[12], offer.AsSpan(0, plain.Length), offer.AsSpan(plain.Length), plain, Transcript(6));
                Assert(Encoding.UTF8.GetString(plain) == text, "exact local preview delivered");
                Interlocked.Exchange(ref observed, 1);
            }
            finally { CryptographicOperations.ZeroMemory(plain); CryptographicOperations.ZeroMemory(derived); }
            byte[] receipt = Seal(7, [1]); if (mode == "bad-receipt") receipt[^1] ^= 1;
            await Send(7, receipt);
        }

        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel(); listener.Stop();
            try { await Completion; }
            catch (Exception ex) when (lifetime.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            finally { lifetime.Dispose(); CryptographicOperations.ZeroMemory(key); }
        }
    }
}
