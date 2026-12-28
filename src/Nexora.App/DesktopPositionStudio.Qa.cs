using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Existing owned reference route only; all data belongs to its fresh
    // synthetic profile. No attachment, worker launch, desktop or OS mutation.
    private async Task VerifyDesktopPositionStudioAsync(string root,Func<bool> owned,Action<bool,string> check,Func<string,Task> shot)
    {
        if(!owned()||desktopAllowed||desktopWidgetsReady||desktopWidgets!=null||safeMode||readOnly||!desktopNotificationsActive||
            !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(root),store.DirectoryPath)||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/design/liquid-reference-rc"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")throw new InvalidOperationException("WDP fixture scope");
        string sidecar=Path.Combine(root,DesktopWidgetPositionStore.FileName), marker=Path.Combine(root,DesktopWorkerWidgetSettings.Marker),
            rollback=Path.Combine(root,DesktopWidgetRollback.SnapshotName);
        var files=new[]{DesktopWidgetFile,sidecar,marker,rollback};
        if(files.Any(File.Exists)||PositionStore.ProbeSupport()!=DesktopWidgetPositionSupport.Supported)throw new InvalidOperationException("WDP fresh NTFS fixture required");
        static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Task Idle()=>Dispatcher.InvokeAsync(()=>UpdateLayout(),DispatcherPriority.ApplicationIdle).Task;
        void Require(bool ok,string id)=>check(ok&&owned()&&desktopWidgets==null&&!desktopAllowed,"WDP "+id);
        var original=DesktopWidgetDraft();bool? previousWorker=DesktopWidgetIndependent.IsChecked;
        var ps=PositionStore;
        var display=System.Windows.Forms.Screen.AllScreens.Select(d=>d.DeviceName).FirstOrDefault(d=>DesktopWidgetPositionPolicy.Hash(LivePositionTarget(d)))??
            throw new InvalidOperationException("WDP real display identity unavailable");
        string token=LivePositionTarget(display)!;
        byte[] Bytes(string path)=>File.ReadAllBytes(path);
        string[] StampFiles()=>files.Select(f=>File.Exists(f)?Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Bytes(f))):"absent").ToArray();
        DesktopWidgetPlacement Row(int slot)=>ps.Read()?.EffectiveLayout.Single(p=>p.Kind=="clock"&&p.Slot==slot)??
            ps.Inspect().Base!.Rows.Single(p=>p.Kind=="clock"&&p.Slot==slot);
        void SelectClock(int slot){DesktopPositionClockTarget.SelectedItem=mapRows.Single(r=>r.Kind=="clock"&&r.Slot==slot);RefreshDesktopPositionStudio();}
        var sibling=new DesktopWidgetPlacement("cpu",display,33,66,100,true,0,1,2);
        try
        {
            positionHostedQa=true;
            // Standalone disabled marker predates a first layout: it must be
            // included in the exact captured receipt, not treated as absent.
            File.WriteAllBytes(marker,"disabled"u8.ToArray());
            LoadDesktopWidgetLayout();
            Require(positionLoaded is {Base:null,MarkerFile:not null,Status:DesktopWidgetPositionStatus.Missing},"standalone marker has exact receipt");
            WidgetsNav.IsChecked=true;Click(DesktopPositionTab);LoadMapDraft([sibling,new("clock",display,21,34,100,false,1)]);SelectClock(0);await Idle();
            DesktopQuickClockMonitor.SelectedItem=display;DesktopQuickClockEnabled.IsChecked=true;DesktopQuickClockScale.SelectedIndex=2;
            DesktopQuickClockPanel.SelectedIndex=1;DesktopQuickClockFont.SelectedIndex=2;DesktopQuickIndependent.IsChecked=true;await Idle();
            Require(DesktopPositionPage.IsVisible&&!WidgetMapEditor.IsVisible&&DesktopPositionApply.IsVisible&&DesktopPositionApply.IsEnabled&&
                DesktopQuickClockEnabled.IsChecked==true&&DesktopQuickClockScale.SelectedIndex==2&&DesktopQuickClockPanel.SelectedIndex==1&&DesktopQuickClockFont.SelectedIndex==2&&
                DesktopWidgetDraft().Any(p=>p is {Kind:"clock",Slot:0,Scale:125,Panel:1,Font:2})&&!File.Exists(DesktopWidgetFile)&&!File.Exists(sidecar),"real clock controls configure draft only");
            var draft=DesktopWidgetDraft();
            // A same-byte replacement of the standalone marker must fail the
            // identity receipt before creating a first base or a sidecar.
            string replacement=Path.Combine(root,"wdp-owned-marker-replacement.tmp");
            try{File.WriteAllBytes(replacement,Bytes(marker));File.Move(replacement,marker,true);}
            finally{if(File.Exists(replacement))File.Delete(replacement);}
            var replaced=StampFiles();Click(DesktopPositionApply);await Idle();
            Require(!File.Exists(DesktopWidgetFile)&&!File.Exists(sidecar)&&StampFiles().SequenceEqual(replaced),"same-byte standalone marker replacement refuses first apply");
            LoadDesktopWidgetLayout(); // explicit fixture read, preserve the draft above
            Require(SamePositionRows(draft,DesktopWidgetDraft()),"reload of receipt alone did not alter fixture draft");
            Click(DesktopPositionApply);await Idle();
            Require(ps.Inspect().Base is {Stamp.WorkerEnabled:true} first&&SamePositionRows(first.Rows,draft)&&DesktopWorkerWidgetSettings.TryRead(root).SequenceEqual(first.Rows)&&!File.Exists(sidecar),"explicit apply binds ordinary base only");
            Require(DesktopPositionUnlock.IsEnabled&&DesktopPositionLock.IsEnabled&&PositionDirty==false,"separate direct-position permission, no inferred unlock");
            Click(DesktopPositionUnlock);await Idle();
            var firstEpoch=ps.Read()??throw new InvalidOperationException("WDP first permission not saved");
            Require(firstEpoch.CanDrag("clock",0,display,token)&&!firstEpoch.CanDrag("clock",1,display,token)&&!DesktopPositionUnlock.IsEnabled,"only explicitly selected clock authorized");
            // A non-cooperating synthetic rewrite may keep the generation
            // and advance revision, but it is not a committed move if the
            // granted identity set changes. No settings/permission write.
            var firstSidecar=Bytes(sidecar);var forgedDoc=DesktopWidgetPositionPolicy.Decode(firstSidecar);
            var unauthorizedEntry=new DesktopWidgetPositionEntry("clock",1,display,token,21,34);
            try
            {
                File.WriteAllBytes(sidecar,DesktopWidgetPositionPolicy.Encode(forgedDoc with {Revision=forgedDoc.Revision+1,Entries=[..forgedDoc.Entries,unauthorizedEntry]}));
                var forged=StampFiles();
                Require(ps.Read() is { } changed&&changed.Stamp.Generation==firstEpoch.Stamp.Generation&&changed.Stamp.Revision>firstEpoch.Stamp.Revision&&
                    changed.CanDrag("clock",1,display,token)&&!PositionDirty,"same-epoch externally changed entry set is a valid negative fixture, not user consent");
                Click(DesktopPositionLock);await Idle();
                Require(StampFiles().SequenceEqual(forged)&&!ps.Inspect().Base!.Rows.Single(p=>p.Kind=="clock"&&p.Slot==0).Locked,
                    "same-generation higher revision with changed granted identities refuses clean Lock without writes");
            }
            finally{File.WriteAllBytes(sidecar,firstSidecar);}
            Click(DesktopPositionReload);await Idle();
            SelectClock(1);Click(DesktopPositionUnlock);await Idle();
            var both=ps.Read()??throw new InvalidOperationException("WDP second permission not saved");
            Require(both.CanDrag("clock",0,display,token)&&both.CanDrag("clock",1,display,token)&&both.Stamp.Generation!=firstEpoch.Stamp.Generation,"other exact prior clock authorization preserved");
            var moved=ps.TryMove(both.Stamp,"clock",0,display,token,67,81)??throw new InvalidOperationException("WDP first committed synthetic move");
            moved=ps.TryMove(moved.Stamp,"clock",1,display,token,28,47)??throw new InvalidOperationException("WDP second committed synthetic move");
            Require(!moved.BaseLayout.SequenceEqual(moved.EffectiveLayout)&&!PositionDirty,"external mouse-up only changes overlay; Studio draft remains clean");
            SelectClock(0);Click(DesktopPositionLock);await Idle();
            Require(Row(0) is {Locked:true,X:67,Y:81}&&Row(1) is {Locked:false,X:28,Y:47}&&
                ps.Inspect().Base!.Rows.Contains(sibling)&&ps.Read() is { } remaining&&remaining.CanDrag("clock",1,display,token)&&!remaining.CanDrag("clock",0,display,token)&&
                !DesktopPositionLock.IsEnabled&&DesktopPositionUnlock.IsEnabled,"actual lock merges latest positions, persists Locked and preserves sibling and other consent");
            await shot("008-desktop-position-controls");
            Click(DesktopPositionUnlock);await Idle();var reopened=ps.Read()??throw new InvalidOperationException("WDP reopen permission");
            Require(reopened.CanDrag("clock",0,display,token)&&Row(0) is {Locked:false,X:67,Y:81},"explicit unlock has no coordinate jump");
            var committed=ps.TryMove(reopened.Stamp,"clock",0,display,token,54,76)??throw new InvalidOperationException("WDP later synthetic move");
            // A real held file prevents the ordinary base replacement. The
            // old exact overlay must be frozen first, with geometry preserved;
            // no optimistic Locked/permission success is exposed in Studio.
            byte[] preFailureBase=Bytes(DesktopWidgetFile),preFailureMarker=Bytes(marker);
            using(var held=new FileStream(DesktopWidgetFile,FileMode.Open,FileAccess.Read,FileShare.Read))
            {Click(DesktopPositionLock);await Idle();}
            Require(ps.Read() is {Interactive:false} frozen&&frozen.EffectiveLayout.SequenceEqual(committed.EffectiveLayout)&&
                Bytes(DesktopWidgetFile).SequenceEqual(preFailureBase)&&Bytes(marker).SequenceEqual(preFailureMarker)&&
                !Row(0).Locked&&positionLoaded==null&&!DesktopPositionLock.IsEnabled&&!DesktopPositionUnlock.IsEnabled,
                "real base write failure freezes prior geometry, reports no successful lock");
            positionHostedReloadConsent=()=>true;Click(DesktopPositionReload);await Idle();SelectClock(0);
            Require(!PositionDirty&&DesktopPositionUnlock.IsEnabled&&Row(0) is {Locked:false,X:54,Y:76},"explicit reload after partial failure identifies preserved geometry");
            Click(DesktopPositionUnlock);await Idle();var afterFailure=ps.Read()??throw new InvalidOperationException("WDP explicit permission recovery");
            committed=ps.TryMove(afterFailure.Stamp,"clock",0,display,token,55,77)??throw new InvalidOperationException("WDP recovery synthetic move");
            DesktopQuickClockPanel.SelectedIndex=2;await Idle();var dirtyDraft=DesktopWidgetDraft();var before=StampFiles();
            Require(PositionDirty&&!DesktopPositionLock.IsEnabled&&!DesktopPositionUnlock.IsEnabled,"dirty draft cannot rebase or change permission silently");
            Click(DesktopPositionApply);Click(DesktopPositionLock);await Idle();
            Require(StampFiles().SequenceEqual(before)&&SamePositionRows(dirtyDraft,DesktopWidgetDraft())&&ps.Read()?.Stamp==committed.Stamp,"stale dirty Apply and forged Lock refuse without writing");
            positionHostedReloadConsent=()=>false;Click(DesktopPositionReload);await Idle();
            Require(SamePositionRows(dirtyDraft,DesktopWidgetDraft())&&StampFiles().SequenceEqual(before),"declining explicit draft reload preserves all bytes");
            positionHostedReloadConsent=()=>true;Click(DesktopPositionReload);await Idle();SelectClock(0);
            Require(!PositionDirty&&DesktopWidgetDraft().Any(p=>p is {Kind:"clock",Slot:0,X:55,Y:77,Panel:1})&&StampFiles().SequenceEqual(before),"accepted reload uses latest effective coordinates and does not write");
            var afterReload=ps.Read()!;var lastMove=ps.TryMove(afterReload.Stamp,"clock",0,display,token,59,78)??throw new InvalidOperationException("WDP hide fixture move");
            var baseBefore=Bytes(DesktopWidgetFile);Click(DesktopPositionHide);await Idle();
            Require(ps.Read() is {Interactive:false,AuthorityCurrent:false} hidden&&hidden.EffectiveLayout.SequenceEqual(lastMove.EffectiveLayout)&&Bytes(DesktopWidgetFile).SequenceEqual(baseBefore)&&
                DesktopWorkerWidgetSettings.TryRead(root).Length==0,"Hide freezes current positions and disables marker without rewriting base");
            Click(DesktopPositionReload);await Idle();SelectClock(0);
            Require(Row(0) is {X:59,Y:78}&&DesktopWidgetDraft().Any(p=>p is {Kind:"clock",Slot:0,X:59,Y:78})&&!DesktopPositionUnlock.IsEnabled,"hidden geometry survives explicit reload; no authorization");
            var publicRows=DesktopWidgetDraft();LoadMapDraft([..publicRows,new("note",display,10,90)]);DesktopQuickIndependent.IsChecked=true;Click(DesktopPositionApply);await Idle();
            var privateBefore=StampFiles();Require(!DesktopPositionUnlock.IsEnabled&&!DesktopPositionLock.IsEnabled&&ps.Inspect().Base?.Rows.Any(p=>p.Kind=="note")==true&&ps.Read()==null,"private board never has a position grant");
            Click(DesktopPositionUnlock);Click(DesktopPositionLock);Require(StampFiles().SequenceEqual(privateBefore),"forged private-board permission actions are inert");
            LoadMapDraft(publicRows);Click(DesktopPositionApply);await Idle();SelectClock(0);
            // A mismatching token is a legitimate negative synthetic fixture,
            // never a substitute for the real display required above.
            using(var lease=ps.TryAcquireWriter()??throw new InvalidOperationException("WDP fixture lease"))
            {
                var view=ps.Inspect(lease);var wrong=token==new string('A',64)?new string('B',64):new string('A',64);
                if(ps.TryConfigure(lease,view.Base!.Stamp,view.SidecarFile,[new("clock",0,display,wrong)]) is null)throw new InvalidOperationException("WDP mismatched-token fixture");
            }
            Click(DesktopPositionReload);await Idle();SelectClock(0);var mismatched=StampFiles();
            Require(!positionLoadedTargetsCurrent&&!DesktopPositionApply.IsEnabled&&!DesktopPositionUnlock.IsEnabled&&!DesktopPositionLock.IsEnabled,"changed monitor identity blocks coordinate merge/permission");
            Click(DesktopPositionApply);Click(DesktopPositionUnlock);Require(StampFiles().SequenceEqual(mismatched),"wrong target cannot overwrite stored positions");
            Click(DesktopPositionHide);await Idle();Require(ps.Read() is {Interactive:false}&&DesktopWorkerWidgetSettings.TryRead(root).Length==0,"revocation does not require missing old monitor");
            File.WriteAllText(sidecar,"invalid synthetic sidecar");Click(DesktopPositionReload);await Idle();var corrupt=StampFiles();
            Require(positionLoaded==null&&!DesktopPositionApply.IsEnabled&&!DesktopPositionUnlock.IsEnabled,"corrupt sidecar cannot fall through to legacy writer");
            Click(DesktopPositionApply);Click(DesktopPositionUnlock);Require(StampFiles().SequenceEqual(corrupt),"corrupt data preserved exactly");
            Require(!File.Exists(Path.Combine(root,DesktopNoteStore.FileName))&&!File.Exists(Path.Combine(root,DesktopPhotoStore.FileName))&&
                !File.Exists(Path.Combine(root,DesktopTaskProgressStore.FileName)),"no private widget publication, no desktop attachment");
        }
        finally
        {
            positionHostedReloadConsent=null;positionHostedQa=false;
            // These fixed files were absent at fixture entry, and the same
            // owner guard still controls this disposable synthetic profile.
            if(owned())foreach(var path in files)if(File.Exists(path))File.Delete(path);
            LoadDesktopWidgetLayout();DesktopWidgetIndependent.IsChecked=previousWorker;LoadMapDraft(original);RefreshDesktopPositionStudio();
            Click(EditorTab);await Idle();
        }
    }
}
