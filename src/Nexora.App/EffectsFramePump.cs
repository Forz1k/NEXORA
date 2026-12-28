using System;
using System.Threading;
using System.Windows.Threading;

namespace Nexora.App;

// One opted-in scene, one managed one-shot, at most one queued owner-Dispatcher operation.
// A late UI frame never produces a burst: the monotonic EffectsFrameClock skips missed slots.
internal sealed class EffectsFramePump(Dispatcher owner,Action onTick) : IDisposable
{
    private readonly object gate=new();
    private Timer? timer;
    private DispatcherOperation? pending;
    private long generation,pulses,posts,dispatches;
    private bool disposed;
    internal TimeSpan Interval{get;set;}=TimeSpan.FromMilliseconds(50); // UI thread only
    internal bool IsEnabled{get{lock(gate)return timer!=null;}}
    internal (long Pulses,long Posts,long Dispatches,bool Pending) Snapshot(){lock(gate)return(pulses,posts,dispatches,pending!=null);}
    private int Delay()=>Math.Clamp((int)Math.Ceiling(Interval.TotalMilliseconds),1,1000);
    internal void Start()
    {
        owner.VerifyAccess();lock(gate){ObjectDisposedException.ThrowIf(disposed,this);if(timer!=null)return;
            long id=++generation;timer=new Timer(_=>Pulse(id),null,Timeout.Infinite,Timeout.Infinite);timer.Change(Delay(),Timeout.Infinite);}
    }
    private void Pulse(long id)
    {
        // Never read a window, preference or renderer on this thread. Schedule only the one owner operation.
        lock(gate){if(timer==null||generation!=id||pending!=null)return;pulses++;
            if(owner.HasShutdownStarted||owner.HasShutdownFinished){ReleaseTimer();return;}
            try{pending=owner.BeginInvoke(DispatcherPriority.Render,new Action(()=>Deliver(id)));}
            catch(InvalidOperationException){pending=null;ReleaseTimer();return;} // a rejecting/shutting-down dispatcher must never fault a timer thread
            if(pending.Status==DispatcherOperationStatus.Aborted){pending=null;ReleaseTimer();return;}posts++;}
    }
    private void Deliver(long id)
    {
        owner.VerifyAccess();lock(gate){if(timer==null||generation!=id)return;pending=null;dispatches++;}
        try{onTick();}catch{Stop();throw;}
        // Re-arm only after the actual WPF turn, using the next deadline chosen by the scene. The callback may have stopped/restarted it.
        lock(gate){if(timer!=null&&generation==id)timer.Change(Delay(),Timeout.Infinite);}
    }
    // Must run under gate. Disposing never waits for a producer that might need the same lock.
    private void ReleaseTimer(){generation++;timer?.Dispose();timer=null;}
    internal void Stop()
    {
        owner.VerifyAccess();DispatcherOperation? remove;lock(gate){ReleaseTimer();remove=pending;pending=null;}
        remove?.Abort();
    }
    public void Dispose(){owner.VerifyAccess();if(disposed)return;Stop();disposed=true;}
}
