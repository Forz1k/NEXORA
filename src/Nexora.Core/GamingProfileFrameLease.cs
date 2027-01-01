namespace Nexora.Core;

// One selected local profile may arm one future verified foreground launch. The package guard and collector
// recheck the held process and focus before ResumeThread; evidence here alone does not grant system access.
internal sealed class NextFrameLeasePolicy
{
    internal sealed record Grant(Guid Id,string ExactImage);
    internal sealed record Ticket(Guid GrantId,Guid Session,GameProcessGeneration Target,long Epoch,long Started,long Deadline);
    internal enum Action { Hold, Arm, Stop }
    internal readonly record struct Decision(Action Action,Ticket? Ticket=null);
    private Grant? grant;private Ticket? lease;private GameProcessGeneration lastTarget;
    private (Guid Id,GameProcessGeneration Target)? candidate;
    private long epoch,last=-1,emptyCheck=-1,candidateAt;
    private int empty;
    private bool ready,stopping,fault,consumed;
    internal bool Fault=>fault;
    private static bool ValidGrant(Grant? g)=>g!=null&&g.Id!=Guid.Empty&&g.ExactImage is {Length:>6 and <=350} p&&
        char.IsAsciiLetter(p[0])&&p.AsSpan(1).StartsWith(@":\")&&p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&
        !p.AsSpan(2).Contains(':')&&!p.Contains('/')&&!p.Contains(@"\\")&&p.Split('\\').Skip(1).All(s=>s.Length>0&&s!="."&&s!=".."&&s.All(c=>!char.IsControl(c)));
    private void ResetEvidence(){ready=false;candidate=null;empty=0;emptyCheck=-1;}
    private Decision StopOrHold(){ResetEvidence();if(lease==null||stopping)return new(Action.Hold);stopping=true;return new(Action.Stop,lease);}

    // One coordinator for the one qualified process slot (not one timer/process per metric).
    // completeAbsent means a verified NotRunning observation, NOT a missing list, inaccessible process or Alt+Tab.
    // now/actualForegroundCheck use the same local monotonic milliseconds. No wall-clock inference.
    internal Decision Observe(Grant? g,IReadOnlyList<HubLive> observed,bool completeAbsent,
        GameProcessGeneration verifiedForeground,long actualForegroundCheck,long now,bool providerAvailable,bool slotFree,bool pendingExactFirstObservation=false)
    {
        if(fault)return new(Action.Hold);
        if(now<0 || now<last){fault=true;return StopOrHold();}
        bool historyGap=last>=0&&now-last>6000;last=now;
        if(!ValidGrant(g))g=null;
        if(g!=grant){grant=g;return StopOrHold();}
        if(grant==null||stopping||historyGap)return StopOrHold();
        var v=observed.Count==1?observed[0]:null;
        bool fresh=now>=actualForegroundCheck&&actualForegroundCheck>=0&&now-actualForegroundCheck<=250;
        bool one=v!=null&&v.Id!=Guid.Empty&&v.Generation.IsVerified&&v.Focus==GameFocusState.Foreground&&
            v.Generation==verifiedForeground&&fresh&&string.Equals(v.MatchedExecutable,grant.ExactImage,StringComparison.OrdinalIgnoreCase)&&!completeAbsent;
        if(lease!=null){
            if(!one||!providerAvailable||now>=lease.Deadline||v!.Id!=lease.Session||v.Generation!=lease.Target)return StopOrHold();
            return new(Action.Hold);
        }
        if(observed.Count==0&&completeAbsent){
            candidate=null;
            // Do not allow duplicate observations in the same scan to manufacture absent evidence.
            if(emptyCheck<0||now-emptyCheck>=250){empty=Math.Min(2,empty+1);emptyCheck=now;ready=empty==2;}
            return new(Action.Hold);
        }
        // The existing Hub reducer deliberately waits a second scan before assigning a session GUID.
        // Preserve the absence evidence only for a positively observed exact next target during that scan.
        if(observed.Count==0 && !completeAbsent && ready && candidate==null && pendingExactFirstObservation &&
            providerAvailable&&slotFree&&verifiedForeground.IsVerified&&fresh){empty=0;emptyCheck=-1;return new(Action.Hold);}
        empty=0;emptyCheck=-1;
        if(!one||!ready||!providerAvailable||!slotFree||v!.Generation==lastTarget){ResetEvidence();return new(Action.Hold);}
        var key=(v.Id,v.Generation);
        if(candidate==null){candidate=key;candidateAt=now;return new(Action.Hold);}
        if(candidate!=key){ResetEvidence();return new(Action.Hold);}
        if(now-candidateAt<250)return new(Action.Hold);
        if(now>long.MaxValue-600000 || epoch==long.MaxValue){fault=true;return StopOrHold();}
        lease=new(grant.Id,v.Id,v.Generation,++epoch,now,now+600000);lastTarget=v.Generation;consumed=false;ResetEvidence();
        return new(Action.Arm,lease);
    }
    // A held ticket cannot be used later or for a different scope. A future host must check again
    // under the same exact process handle immediately before launching the authenticated collector.
    internal bool TryTakeStart(Ticket t,long now,GameProcessGeneration verifiedForeground)
    {
        if(fault||stopping||consumed||lease!=t)return false;
        // A missed acquisition or stale handle spends this offer too. There is no deferred retry.
        consumed=true;
        return now>=last&&now>=t.Started&&now-t.Started<=250&&t.Target==verifiedForeground;
    }
    internal Decision EndByUser()=>StopOrHold();
    // An unsolicited/stale completion cannot release a newer generation. Never retry a failed cleanup.
    internal void Quiesced(Ticket ticket,bool childAndTraceProvenAbsent)
    {
        if(lease!=ticket)return;
        lease=null;stopping=false;fault|=!childAndTraceProvenAbsent;ResetEvidence();
    }
}
