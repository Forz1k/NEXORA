using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class DesktopWorkerWallpaper
{
    private readonly DesktopWallpaperPairRecovery pairRecovery=new();
    private DispatcherTimer? pairTimer;
    private bool pairBusy,strictModeRetirement;
    private bool PairGlobalHeld()=>manualHold||gameHold||activity.Held||!InputDesktopIsDefault();
    // FullScreenForeground conservatively reports true for a missing
    // display. Only a confirmed same-token present target can be covered;
    // a disconnected/replaced target is finite topology recovery, not an
    // indefinite synthetic hold. Global/session holds still park recovery.
    private bool PairHeld()
    {
        if(PairGlobalHeld())return true;
        if(pairTarget is not {} target)return false;
        bool available=target.Available();
        return DesktopWallpaperPairRecovery.ShouldHold(false,available,available&&MainWindow.FullScreenForeground(target.Choice.Display));
    }

    internal void ConfigurePair()
    {
        dispatcher.VerifyAccess();
        if(disposed||pairTarget is not {} target||onlySyntheticSecondary||!target.Scope.Authority()||pairTimer!=null)
            throw new InvalidOperationException("Exact paired target required.");
        HasConfiguration=true;requested=target.Choice;Status="pair_configured_start_pending";
        Listen();
        pairTimer=new DispatcherTimer(DispatcherPriority.Background,dispatcher){Interval=TimeSpan.FromSeconds(1)};
        pairTimer.Tick+=PollPair;
        pairTimer.Start();
    }
    private void EndPair()
    {
        if(pairTimer is {} timer){timer.Stop();timer.Tick-=PollPair;pairTimer=null;}
        if(pairTarget!=null){pairRecovery.Fail();HasConfiguration=false;requested=null;}
    }

    private void PairBoundary()
    {
        if(pairTarget!=null&&session is {Opened:false}&&PairHeld())Stop("pair_activation_held");
    }
    private bool PairMayOpen(DesktopWallpaperSelection choice)
    {
        if(pairTarget is not {} target)return true;
        if(!target.Scope.Authority()||target.Choice!=choice)
        {Status="pair_snapshot_changed_reload_required";return false;}
        if(teardownUncertain||pairRecovery.Terminal)
        {Status="pair_retirement_unverified_stop_worker_required";return false;}
        if(PairGlobalHeld()){Status="pair_activation_held";return false;}
        if(!target.Available()){Status="display_changed";return false;}
        if(MainWindow.FullScreenForeground(target.Choice.Display)){Status="pair_activation_held";return false;}
        return true;
    }
    private bool PairMayPresent(Session s)
    {
        if(pairTarget is null||PairMayOpen(s.Choice))return true;
        if(s==session)Stop(Status);
        return false;
    }
    private bool PairMayKeep(Session s)=>pairTarget is not {} target||
        target.Scope.Authority()&&target.Choice==s.Choice&&target.Available();

    private async void PollPair(object? sender,EventArgs e)
    {
        if(pairTarget is not {} target||disposed||pairRecovery.Terminal)return;
        try
        {
            if(!target.Scope.Authority()){Stop("pair_snapshot_changed_reload_required");FailPair();return;}
            if(pairBusy||session!=null)return;
            if(PairGlobalHeld()){Status="pair_held";return;}
            bool available=target.Available();
            if(DesktopWallpaperPairRecovery.ShouldHold(false,available,available&&MainWindow.FullScreenForeground(target.Choice.Display)))
            {Status="pair_target_covered";return;}
            if(!available){pairRecovery.LostTopology();Status="display_changed";}
            if(!pairRecovery.TryBegin(PlaylistNow(),held:false))
            {
                if(pairRecovery.Terminal){Status="pair_topology_recovery_exhausted";FailPair();}
                return;
            }
            pairBusy=true;
            try
            {
                if(await StartAsync(target.Choice))
                {if(session!=null)pairTimer?.Stop();}
                else if(!disposed)ClassifyPairStop(Status);
            }
            finally{pairBusy=false;}
        }
        catch(Exception ex)when(Expected(ex)||ex is TimeoutException)
        {if(!disposed){Stop("pair_failed_reload_required");FailPair();}}
    }

    private void PairStopped(Session s,string reason)
    {
        if(pairTarget is not {} target||disposed||s.Choice!=target.Choice||reason=="starting")return;
        ClassifyPairStop(reason);
    }
    private void ClassifyPairStop(string reason)
    {
        if(pairTarget is not {} target||disposed||pairRecovery.Terminal)return;
        if(!target.Scope.Authority())
        {Status="pair_snapshot_changed_reload_required";FailPair();return;}
        if(reason=="pair_activation_held")
        {pairTimer?.Start();return;}
        if(TopologyLoss(reason))
        {pairRecovery.LostTopology();pairTimer?.Start();return;}
        if(reason=="previous_decoder_not_released"||teardownUncertain)
            target.Scope.Invalidate(); // no additional renderer after uncertain retirement
        FailPair();
    }
    private void FailPair(){pairRecovery.Fail();pairTimer?.Stop();requested=null;HasConfiguration=false;}
    private void PairFrameConfirmed()
    {if(pairTarget!=null)pairRecovery.ConfirmedFrame();}

    // On a mode change require exact old HWND destruction even for the old
    // single mode, without changing its ordinary V19 STOP/evidence behavior.
    internal ValueTask RetireForModeSwitchAsync()
    {strictModeRetirement=true;return DisposeAsync();}
}
