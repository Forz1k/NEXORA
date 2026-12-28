using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Nexora.Core;
using Forms = System.Windows.Forms;
using Rectangle = System.Drawing.Rectangle;

namespace Nexora.App;

internal sealed partial class DesktopWidgetHost
{
    // Exact synthetic parent, actual owned child HWNDs and Win32 capture.
    // Pointer messages are sent only to our grip; no global mouse/input injection,
    // Explorer parent, screen capture, real user profile or physical claim.
    internal static void VerifyOwnedPositionEditing(Window surface,string root,Action<string> proof)
    {
        IntPtr owner=new WindowInteropHelper(surface).Handle;
        if(owner==IntPtr.Zero||!IsWindowVisible(owner)||GetWindowThreadProcessId(owner,out uint pid)!=GetCurrentThreadId()||pid!=Environment.ProcessId)
            throw new InvalidOperationException("owned_position_parent");
        string display=Forms.Screen.FromHandle(owner).DeviceName;
        string token=new('A',64), liveToken=token;
        long tick=1000;
        System.Drawing.Point? syntheticPointer=null;
        var clockRow=new DesktopWidgetPlacement("clock",display,0,0,80,Panel:1,Font:2);
        DesktopWidgetPlacement[] rows=[clockRow];
        string layout=Path.Combine(root,DesktopWorkerWidgetSettings.Layout),marker=Path.Combine(root,DesktopWorkerWidgetSettings.Marker),sidecar=Path.Combine(root,DesktopWidgetPositionStore.FileName);
        byte[] baseBytes=JsonSerializer.SerializeToUtf8Bytes(rows,DesktopWidgetLayout.Json);
        using(var f=new FileStream(layout,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(baseBytes);f.Flush(true);}
        DesktopWorkerWidgetSettings.Save(root,baseBytes);
        byte[] markerBytes=File.ReadAllBytes(marker);
        var store=new DesktopWidgetPositionStore(root);
        DesktopWidgetHost? lastHost=null;
        int creates=0;
        using var worker=new DesktopWorkerWidgets(root,(items,retired)=>
        {
            creates++;
            return lastHost=CreateOwnedQaHost(surface,items,retired,clock:()=>tick,positionRoot:root,positionToken:d=>d==display?liveToken:null,positionPointer:()=>syntheticPointer);
        });
        DesktopWidgetHost Host()=>lastHost??throw new InvalidOperationException("owned_position_host_missing");
        HwndSource Grip(){var h=Host();Check(h.positionGrips.Count==1&&h.positionGrips.TryGetValue(0,out _),"one_exact_grip");return h.positionGrips[0];}
        Point32 Center(HwndSource grip)
        {
            var p=new Point32();Check(GetClientRect(grip.Handle,out var rect)&&ClientToScreen(grip.Handle,ref p),"grip_client");
            p.X+=rect.Right/2;p.Y+=rect.Bottom/2;return p;
        }
        void Pointer(HwndSource grip,int msg,Point32 screen,bool left,Point32? oldClientOrigin=null)
        {
            Host().RequireSameParent();Host().VerifyPositionGrip(grip);
            var origin=new Point32();Check(ClientToScreen(grip.Handle,ref origin),"grip_origin");
            if(oldClientOrigin.HasValue)origin=oldClientOrigin.Value;
            int x=screen.X-origin.X,y=screen.Y-origin.Y;
            Check(x is >=short.MinValue and <=short.MaxValue&&y is >=short.MinValue and <=short.MaxValue,"pointer_range");
            var lp=new IntPtr(unchecked((int)((ushort)(short)x|((uint)(ushort)(short)y<<16))));
            syntheticPointer=new(screen.X,screen.Y);
            try{_=PositionQaSendMessage(grip.Handle,msg,left?new IntPtr(1):IntPtr.Zero,lp);}
            finally{syntheticPointer=null;}
        }
        Point32 Begin(HwndSource grip)
        {
            var start=Center(grip);Pointer(grip,0x0201,start,true);
            Check(Host().positionGesture is not null&&GetCapture()==grip.Handle&&Host().positionDragTimer?.IsEnabled==true,"real_owned_mouse_capture");
            return start;
        }
        void RequirePosition(Rectangle rect)
        {
            var h=Host();var stamp=ReadStamp(owner)??throw new InvalidOperationException("owned_position_stamp");
            Check(h.VerifiedChildren()==1&&ActualPositionBounds(h.sources[0].Handle,rect,stamp),"actual_widget_rect");
            if(h.positionGrips.TryGetValue(0,out var grip))Check(ActualPositionBounds(grip.Handle,GripBounds(rect,stamp.Dpi),stamp),"actual_grip_rect");
        }
        DesktopWidgetPositionSnapshot Read()=>store.Read()??throw new InvalidOperationException("owned_position_receipt");
        void Unchanged(DesktopWidgetPositionStamp expected)=>Check(Read().Stamp==expected&&File.ReadAllBytes(layout).SequenceEqual(baseBytes)&&File.ReadAllBytes(marker).SequenceEqual(markerBytes),"position_only_no_write");
        void NoCapture()=>Check(Host().positionGesture is null&&GetCapture()==IntPtr.Zero&&Host().positionDragTimer?.IsEnabled!=true,"capture_and_deadline_released");
        Check(store.ProbeSupport()==DesktopWidgetPositionSupport.Supported&&worker.ApplyConfigured()&&creates==1&&Host().VerifiedChildren()==1&&
            Host().positionGrips.Count==0&&Host().positionStore is null&&!File.Exists(sidecar),"legacy_unlocked_clickthrough_only");
        var legacyHandle=Host().sources[0].Handle;
        DesktopWidgetPositionSnapshot initial;
        using(var lease=store.TryAcquireWriter()??throw new InvalidOperationException("owned_position_lease"))
        {
            var inspected=store.Inspect(lease);
            initial=store.TryConfigure(lease,inspected.Base?.Stamp??throw new InvalidOperationException("owned_position_base"),inspected.SidecarFile,[new("clock",0,display,token)])??throw new InvalidOperationException("owned_position_explicit_opt_in");
        }
        tick+=DesktopWidgetGeometryCadence.WorkAreaConfirmationMs;Host().CheckAndRefresh(null,EventArgs.Empty);
        Check(worker.Attached&&creates==1&&Host().sources[0].Handle==legacyHandle,"new_explicit_sidecar_without_manual_reload");
        var grip=Grip();Host().VerifyPositionGrip(grip);Host().VerifyChild(Host().sources[0]);
        Check(IsWindowVisible(grip.Handle)&&GetParent(grip.Handle)==owner&&grip.Handle!=legacyHandle&&
            PositionQaSendMessage(grip.Handle,0x0021,IntPtr.Zero,IntPtr.Zero)==new IntPtr(3),"actual_grip_styles_noactivate");
        var foreground=PositionQaForegroundWindow();
        var stamp=ReadStamp(owner)??throw new InvalidOperationException("owned_position_geometry");
        var work=ReadPositionWork(stamp,display)??throw new InvalidOperationException("owned_position_workarea");
        Rectangle prior=Host().rectangles[0];
        Check(work.Width-prior.Width>=120&&work.Height-prior.Height>=90,"owned_position_travel");
        RequirePosition(prior);
        var gripCenter=Center(grip);
        var gripHit=new Point32{X=gripCenter.X-stamp.X,Y=gripCenter.Y-stamp.Y};
        var bodyHit=new Point32{X=prior.X+prior.Width/2,Y=prior.Y+prior.Height/2};
        // Child hit-test is confined to our own test parent; the transparent
        // body cannot become a broad input target just because a grip exists.
        var gripAt=PositionQaChildFromPoint(owner,gripHit,7);
        var bodyAt=PositionQaChildFromPoint(owner,bodyHit,7);
        Check(gripAt==grip.Handle&&bodyAt!=grip.Handle&&bodyAt!=legacyHandle,"native_child_hit_membership");
        proof("clock_position_legacy_and_styles_verified");

        // Actual capture on the same owned parent is never stolen by the grip.
        Check(CanBeginPositionCapture(),"owned_position_capture_initial_context");
        _=SetCapture(owner);
        try
        {
            Check(GetCapture()==owner,"owned_position_competing_capture");
            Pointer(grip,0x0201,Center(grip),true);
            Check(Host().positionGesture is null&&GetCapture()==owner,"owned_position_capture_not_stolen");
        }
        finally { if(GetCapture()==owner)_=ReleaseCapture(); }
        Unchanged(initial.Stamp);
        proof("clock_position_competing_capture_verified");

        // A no-op release is not a revision. Then move the true child windows;
        // raw base and marker hashes are immutable through the successful CAS.
        var start=Begin(grip);Pointer(grip,0x0202,start,false);NoCapture();Unchanged(initial.Stamp);
        start=Begin(grip);
        var originalGripOrigin=new Point32();Check(ClientToScreen(grip.Handle,ref originalGripOrigin),"original_grip_origin");
        int dx=(work.Width-prior.Width)/2,dy=(work.Height-prior.Height)/3;
        var target=new Point32{X=start.X+dx,Y=start.Y+dy};
        int expectedX=(int)Math.Round(dx*100d/(work.Width-prior.Width),MidpointRounding.AwayFromZero);
        int expectedY=(int)Math.Round(dy*100d/(work.Height-prior.Height),MidpointRounding.AwayFromZero);
        var expectedRect=BoundsAt(work,prior,expectedX,expectedY);
        Pointer(grip,0x0200,target,true);
        RequirePosition(expectedRect);Unchanged(initial.Stamp);
        // Deliberately replay a queued pre-preview client-relative coordinate.
        // Screen-space pointer stays fixed; the preview must not compound.
        tick+=34;Pointer(grip,0x0200,target,true,originalGripOrigin);
        RequirePosition(expectedRect);Unchanged(initial.Stamp);
        Pointer(grip,0x0202,target,false,originalGripOrigin);
        NoCapture();RequirePosition(expectedRect);
        var moved=Read();Check(moved.Stamp.Generation==initial.Stamp.Generation&&moved.Stamp.Revision==1&&moved.EffectiveLayout.SequenceEqual(new[]{clockRow with{X=expectedX,Y=expectedY}}),"exact_single_position_commit");
        Unchanged(moved.Stamp);
        Check(PositionQaForegroundWindow()==foreground,"grip_did_not_activate_parent");
        prior=Host().rectangles[0];
        proof("clock_position_preview_and_single_release_verified");

        // Cancel, real capture loss and bounded inactivity all discard a visible
        // preview. No mouse-up is fabricated for the inactivity test.
        Point32 Inward(Point32 p)=>new(){X=p.X-60,Y=p.Y-40};
        start=Begin(grip);Pointer(grip,0x0200,Inward(start),true);
        Check(!ActualPositionBounds(Host().sources[0].Handle,prior,stamp),"cancel_preview_visible");
        _=PositionQaSendMessage(grip.Handle,0x001F,IntPtr.Zero,IntPtr.Zero);
        NoCapture();RequirePosition(prior);Unchanged(moved.Stamp);
        start=Begin(grip);Pointer(grip,0x0200,Inward(start),true);
        Check(ReleaseCapture(),"actual_capture_loss");
        NoCapture();RequirePosition(prior);Unchanged(moved.Stamp);
        start=Begin(grip);Pointer(grip,0x0200,Inward(start),true);
        tick+=PositionDragIdleMs;
        Host().CheckPositionDragDeadline(null,EventArgs.Empty);
        NoCapture();RequirePosition(prior);Unchanged(moved.Stamp);
        proof("clock_position_cancel_capture_loss_deadline_verified");

        // An independent worker release/recreate uses the durable overlay before
        // showing its clock. Hold cancels an active preview and destroys only
        // the actual owned widget/handle; no automatic move on resume.
        start=Begin(grip);Pointer(grip,0x0200,Inward(start),true);
        IntPtr oldGrip=grip.Handle,oldCard=Host().sources[0].Handle;
        worker.SetGaming(true);Check(!worker.Attached&&!IsWindow(oldGrip)&&!IsWindow(oldCard)&&GetCapture()==IntPtr.Zero,"gaming_hold_drops_owned_capture");
        Unchanged(moved.Stamp);worker.SetGaming(false);
        Check(worker.Attached&&creates==2,"worker_recreates_once");grip=Grip();RequirePosition(prior);Unchanged(moved.Stamp);
        proof("clock_position_worker_hold_resume_verified");

        // A lost display token during active preview retires the original
        // owned host rather than projecting the old rectangle onto another
        // monitor. Next explicit configuration uses base geometry, no grip.
        start=Begin(grip);Pointer(grip,0x0200,Inward(start),true);
        oldGrip=grip.Handle;oldCard=Host().sources[0].Handle;
        liveToken=new string('B',64);worker.RefreshTopology();
        Check(!worker.Attached&&!IsWindow(oldGrip)&&!IsWindow(oldCard)&&GetCapture()==IntPtr.Zero,"changed_display_retires_preview");
        Unchanged(moved.Stamp);Check(worker.ApplyConfigured()&&creates==3&&Host().positionGrips.Count==0,"reused_display_has_no_grip");
        RequirePosition(BoundsAt(work,prior,clockRow.X,clockRow.Y));
        liveToken=token;worker.RefreshTopology();Host().CheckAndRefresh(null,EventArgs.Empty);grip=Grip();RequirePosition(prior);Unchanged(moved.Stamp);
        proof("clock_position_live_display_token_failclosed_verified");

        // A concurrent Studio-side revoke wins even before Worker reload. Send
        // release to the old capture while exact prior committed geometry stays.
        start=Begin(grip);Pointer(grip,0x0200,Inward(start),true);
        DesktopWidgetPositionSnapshot disabled;
        using(var lease=store.TryAcquireWriter()??throw new InvalidOperationException("owned_disable_lease"))
            disabled=store.TryDisable(lease,moved.Stamp)??throw new InvalidOperationException("owned_disable_receipt");
        oldGrip=grip.Handle;Pointer(grip,0x0202,Inward(start),false);
        NoCapture();Check(!IsWindow(oldGrip)&&Host().positionGrips.Count==0&&disabled.Stamp.Generation!=moved.Stamp.Generation,"lock_stale_release_refused");
        RequirePosition(prior);Unchanged(disabled.Stamp);
        Check(worker.ApplyConfigured()&&Host().positionGrips.Count==0,"disabled_reload_no_grip");RequirePosition(prior);
        proof("clock_position_revocation_preserves_geometry_verified");

        // The subsequent Studio lock merges the current effective coordinates
        // into the ordinary base. This fixture models that exact store boundary;
        // P1 separately proves the actual Studio UI/transaction that requests it.
        var locked=clockRow with{X=expectedX,Y=expectedY,Locked=true};
        byte[] lockedBytes=JsonSerializer.SerializeToUtf8Bytes(new[]{locked},DesktopWidgetLayout.Json);
        using(var lease=store.TryAcquireWriter()??throw new InvalidOperationException("owned_lock_lease"))
        {
            string tmp=layout+".owned-qa";File.WriteAllBytes(tmp,lockedBytes);File.Move(tmp,layout,true);
            DesktopWorkerWidgetSettings.Save(root,lockedBytes);
        }
        IntPtr beforeLockCard=Host().sources[0].Handle;
        tick+=DesktopWidgetGeometryCadence.WorkAreaConfirmationMs;Host().CheckAndRefresh(null,EventArgs.Empty);
        Check(worker.Attached&&creates==3&&Host().sources[0].Handle==beforeLockCard&&Host().positionGrips.Count==0&&
            Host().positionBasis!.SequenceEqual(new[]{locked})&&Host().placements.SequenceEqual(new[]{locked}),"direct_lock_rebases_same_live_card_no_reload");
        RequirePosition(prior);
        Check(store.Inspect().Status==DesktopWidgetPositionStatus.Stale,"locked_sidecar_stale");
        proof("clock_position_live_lock_without_reload_verified");
        // Explicit new ordinary base with identical semantic rows and bytes
        // must not preserve the old overlay forever just because the renderer
        // stayed in place. Use a fresh authorized fixture and its actual CAS.
        var unlocked=locked with{Locked=false};
        var unlockBytes=JsonSerializer.SerializeToUtf8Bytes(new[]{unlocked},DesktopWidgetLayout.Json);
        DesktopWidgetPositionSnapshot again;
        using(var lease=store.TryAcquireWriter()??throw new InvalidOperationException("owned_replacement_lease"))
        {
            string tmp=layout+".owned-qa";File.WriteAllBytes(tmp,unlockBytes);File.Move(tmp,layout,true);
            DesktopWorkerWidgetSettings.Save(root,unlockBytes);
        }
        tick+=DesktopWidgetGeometryCadence.WorkAreaConfirmationMs;Host().CheckAndRefresh(null,EventArgs.Empty);
        Check(worker.Attached&&creates==3&&Host().positionBasis!.SequenceEqual(new[]{locked})&&Host().positionGrips.Count==0&&Host().positionAuthority is null,"raw_unlock_without_explicit_epoch_inert");
        RequirePosition(prior);
        using(var lease=store.TryAcquireWriter()??throw new InvalidOperationException("owned_explicit_unlock_lease"))
        {
            var view=store.Inspect(lease);
            again=store.TryConfigure(lease,view.Base?.Stamp??throw new InvalidOperationException("owned_replacement_base"),view.SidecarFile,[new("clock",0,display,token)])??throw new InvalidOperationException("owned_replacement_opt_in");
        }
        tick+=DesktopWidgetGeometryCadence.WorkAreaConfirmationMs;Host().CheckAndRefresh(null,EventArgs.Empty);
        Check(worker.Attached&&creates==3&&Host().sources[0].Handle==beforeLockCard&&Host().positionBasis!.SequenceEqual(new[]{unlocked})&&
            Host().positionAuthority?.Stamp==again.Stamp&&Host().positionGrips.Count==1,"direct_unlock_new_explicit_generation_without_reload");
        RequirePosition(prior);proof("clock_position_live_unlock_without_reload_verified");
        var current=store.TryMove(again.Stamp,"clock",0,display,token,Math.Min(100,expectedX+15),expectedY)??throw new InvalidOperationException("owned_replacement_prior_move");
        tick+=DesktopWidgetGeometryCadence.WorkAreaConfirmationMs;Host().CheckAndRefresh(null,EventArgs.Empty);
        Check(worker.Attached&&creates==3&&Host().positionSaved?.Stamp==current.Stamp,"new_projection_loaded");
        RequirePosition(BoundsAt(work,prior,Math.Min(100,expectedX+15),expectedY));
        var beforeReplace=File.ReadAllBytes(sidecar);var sameMarker=File.ReadAllBytes(marker);
        using(var lease=store.TryAcquireWriter()??throw new InvalidOperationException("owned_same_row_lease"))
        {
            string tmp=layout+".owned-qa";File.WriteAllBytes(tmp,unlockBytes);File.Move(tmp,layout,true);
            tmp=marker+".owned-qa";File.WriteAllBytes(tmp,sameMarker);File.Move(tmp,marker,true);
        }
        tick+=DesktopWidgetGeometryCadence.WorkAreaConfirmationMs;Host().CheckAndRefresh(null,EventArgs.Empty);
        Check(worker.Attached&&creates==3&&Host().sources[0].Handle==beforeLockCard&&Host().positionSaved is null&&Host().positionGrips.Count==0&&
            store.Inspect().Status==DesktopWidgetPositionStatus.Stale&&File.ReadAllBytes(sidecar).SequenceEqual(beforeReplace),"same_rows_new_base_identity_clears_projection");
        RequirePosition(prior);
        proof("clock_position_explicit_base_replacement_verified");
        // Existing explicit Reload of an already adopted position/lock-only
        // base must not recreate its card, while a different board still uses
        // the ordinary prior lifecycle.
        Check(worker.ApplyConfigured()&&creates==3&&Host().sources[0].Handle==beforeLockCard,"adopted_raw_desired_no_recreate");
        // Existing live placement does not become an automatic general layout
        // watcher: unrelated coordinates, style or added cards need explicit
        // Apply/Reload (as before), even if the new raw marker is valid.
        foreach(var changed in new DesktopWidgetPlacement[][]
        {
            new[]{unlocked with{X=Math.Max(0,expectedX-20)}},
            new[]{unlocked with{Panel=0}},
            new[]{unlocked,new DesktopWidgetPlacement("calendar",display,5,5)}
        })
        {
            byte[] data=JsonSerializer.SerializeToUtf8Bytes(changed,DesktopWidgetLayout.Json);
            using(var lease=store.TryAcquireWriter()??throw new InvalidOperationException("owned_unrelated_layout_lease"))
            {
                string tmp=layout+".owned-qa";File.WriteAllBytes(tmp,data);File.Move(tmp,layout,true);
                DesktopWorkerWidgetSettings.Save(root,data);
            }
            tick+=DesktopWidgetGeometryCadence.WorkAreaConfirmationMs;Host().CheckAndRefresh(null,EventArgs.Empty);
            Check(worker.Attached&&creates==3&&Host().sources[0].Handle==beforeLockCard&&Host().VerifiedChildren()==1&&
                Host().positionBasis!.SequenceEqual(new[]{unlocked})&&Host().positionGrips.Count==0,"unrelated_layout_not_adopted");
            RequirePosition(prior);
        }
        proof("clock_position_non_position_config_requires_reload_verified");
        worker.Dispose();Check(Host().VerifiedChildren()==0&&Host().positionGrips.Count==0&&GetCapture()==IntPtr.Zero&&IsWindowVisible(owner),"all_owned_children_gone_parent_preserved");
        proof("clock_position_lock_and_cleanup_verified");

        // A private board must not even create a position store or grip.
        using(var privateBoard=CreateOwnedQaHost(surface,[clockRow,new("note",display,60,30)],()=>throw new InvalidOperationException("unexpected_private_fixture_retirement"),
            positionRoot:root,positionToken:_=>token))
            Check(privateBoard.VerifiedChildren()==2&&privateBoard.positionStore is null&&privateBoard.positionRoot is null&&privateBoard.positionGrips.Count==0,"private_board_position_boundary");
        Check(IsWindowVisible(owner)&&PositionQaForegroundWindow()==foreground,"fixture_parent_not_activated");
        proof("clock_position_private_board_refused_verified");

        static void Check(bool condition,string id){if(!condition)throw new InvalidOperationException(id);}
    }

    [DllImport("user32.dll",EntryPoint="ChildWindowFromPointEx")] private static extern IntPtr PositionQaChildFromPoint(IntPtr parent,Point32 point,uint flags);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern IntPtr PositionQaSendMessage(IntPtr hwnd,int message,IntPtr wparam,IntPtr lparam);
    [DllImport("user32.dll",EntryPoint="GetForegroundWindow")] private static extern IntPtr PositionQaForegroundWindow();
}
