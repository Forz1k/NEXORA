namespace Nexora.Core;

// A positive end stops sampling. It does NOT grant collection, renew authority or license the result.
// Unknown or losing the old grant while draining is terminal: no result may be retained.
internal enum LeaseSignal { Continue=0, Background, Exited, Deadline, Denied }
internal sealed class GamingLeaseTermination
{
    internal sealed record End(LeaseSignal Signal,long At);
    private End? end;
    internal End? Pending=>Volatile.Read(ref end);
    internal void Signal(LeaseSignal signal,long now){
        if(signal==LeaseSignal.Continue)return;
        var next=new End(signal,now);
        if(signal==LeaseSignal.Denied)Interlocked.Exchange(ref end,next);
        else Interlocked.CompareExchange(ref end,next,null);
    }
    internal bool Clean(long now)=>Pending is {Signal:not LeaseSignal.Denied} e && now>=e.At && now-e.At<=8500;

    // Called only after collection authority has stopped at positively observed focus loss.
    // Window destruction may precede process teardown. An exact held-handle signal in the
    // bounded close window distinguishes that exit from a target that actually survived.
    // This does not renew or replace Pending; a denial continues to override the result.
    internal const uint ForegroundCloseWaitMs=250;
    internal static LeaseSignal ResolveForegroundClose(bool exactGeneration,uint heldWait)=>
        !exactGeneration?LeaseSignal.Denied:heldWait switch{0=>LeaseSignal.Exited,258=>LeaseSignal.Background,_=>LeaseSignal.Denied};

    // Project the same exact consented profile from the latest complete probe. Unknown siblings,
    // replacements, duplicate records, missed observations and changed paths are all a hard stop.
    internal static LeaseSignal Classify(NextFrameLeasePolicy.Ticket t,NextFrameLeasePolicy.Grant g,IReadOnlyList<HubLive> live,
        IReadOnlyList<GameProfileObservation> all,bool recent,bool consecutive,bool fresh,long now){
        if(!recent||!consecutive||!fresh||t.GrantId!=g.Id||t.Session==Guid.Empty||!t.Target.IsVerified||now<t.Started||
           live.Count>1||live.Any(v=>v.Id!=t.Session||v.Generation!=t.Target)) return LeaseSignal.Denied;
        GameProfileObservation? own=null;
        foreach(var s in all){
            if(!s.Profile.RecordSessions||s.Profile.WorkerGrant!=Guid.Empty||!GamingHubSessions.IsSupported(s.Profile))continue;
            if(s.HubAmbiguous||s.Presence==GamePresence.Unknown)return LeaseSignal.Denied;
            if(!s.Profile.Executable.Equals(g.ExactImage,StringComparison.OrdinalIgnoreCase)){
                if(s.Presence!=GamePresence.NotRunning)return LeaseSignal.Denied;
                continue;
            }
            if(own.HasValue)return LeaseSignal.Denied;own=s;
        }
        if(own is not {} p)return LeaseSignal.Denied;
        if(p.Presence==GamePresence.NotRunning)return LeaseSignal.Exited; // still needs confirmation via held kernel handle
        if(live.Count!=1||p.Presence!=GamePresence.Running||p.Generation!=t.Target||
           !string.Equals(p.MatchedExecutable,g.ExactImage,StringComparison.OrdinalIgnoreCase)||
           !string.Equals(live[0].MatchedExecutable,g.ExactImage,StringComparison.OrdinalIgnoreCase))return LeaseSignal.Denied;
        if(p.Focus==GameFocusState.Background&&live[0].Focus==GameFocusState.Background)return LeaseSignal.Background;
        if(p.Focus!=GameFocusState.Foreground||live[0].Focus!=GameFocusState.Foreground)return LeaseSignal.Denied;
        return now>=t.Deadline?LeaseSignal.Deadline:LeaseSignal.Continue;
    }
}
