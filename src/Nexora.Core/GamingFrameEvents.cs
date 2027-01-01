namespace Nexora.Core;

// No titles, process access, timers, storage or UI here. Consume accepted inter-Present-call
// intervals from one source clock; the caller must establish foreground/focus/generation first.
[Flags]
internal enum FrameIncident { None=0, SlowBegan=1, SlowEnded=2, HitchCluster=4 }
internal readonly record struct FrameSignal(FrameIncident Kind,double BaselineMs,double ObservedMs,double DurationSeconds);
internal readonly record struct FrameIncidentCounts(int SlowRuns,double SlowSeconds,int HitchClusters);
internal sealed class GamingFrameIncidentMeter
{
    internal const int Warm=6, StableCapacity=8;
    private readonly double[] baseline=new double[StableCapacity];
    private readonly long[] hitchTimes=new long[3];
    private readonly long hz;
    private int baselineCount,baselineAt,hitchCount,hitchAt,run=-1,inBucket,poorWindows,recoveryWindows;
    private int slowRuns,hitchClusters;
    private long previous=-1,cooldown=-1;
    private double median,reference,bucket,poorMs,activeMs,recoveryMs,finishedSlowMs;
    private bool active;

    internal GamingFrameIncidentMeter(long frequency){
        if(frequency is <=0 or >10_000_000_000)throw new ArgumentOutOfRangeException(nameof(frequency));hz=frequency;
    }
    internal FrameIncidentCounts Counts=>new(slowRuns,(finishedSlowMs+(active?activeMs:0))/1000,hitchClusters);
    internal bool IsSlow=>active;
    internal void BreakRun(){
        if(active)finishedSlowMs+=activeMs;
        active=false;run=-1;previous=-1;cooldown=-1;baselineCount=0;baselineAt=0;hitchCount=0;hitchAt=0;
        inBucket=0;poorWindows=0;recoveryWindows=0;median=0;reference=0;bucket=0;poorMs=0;activeMs=0;recoveryMs=0;
    }
    private void Stable(double ms){
        baseline[baselineAt]=ms;baselineAt=(baselineAt+1)%StableCapacity;baselineCount=Math.Min(StableCapacity,baselineCount+1);
        Span<double> sorted=stackalloc double[StableCapacity];
        baseline.AsSpan(0,baselineCount).CopyTo(sorted);sorted=sorted[..baselineCount];sorted.Sort();
        median=(sorted[(baselineCount-1)/2]+sorted[baselineCount/2])/2;
    }
    internal FrameSignal Feed(PresentMonAcceptedInterval f){
        if(f.Run<0 || f.RelativeQpc<0 || !double.IsFinite(f.PresentMs) || f.PresentMs is <0.001 or >86_400_000){
            BreakRun();throw new InvalidDataException("frame-event-source");
        }
        if(run>=0 && f.Run<run){BreakRun();throw new InvalidDataException("frame-event-run-order");}
        if(run!=f.Run){BreakRun();run=f.Run;}
        long end=f.RelativeQpc;
        if(previous>=0 && (end<=previous || Math.Abs((end-previous)*1000d/hz-f.PresentMs)>0.25)){
            BreakRun();throw new InvalidDataException("frame-event-gap");
        }
        previous=end; FrameIncident flags=FrameIncident.None;
        double before=active?reference:median,observed=f.PresentMs,duration=0;
        if(baselineCount>=Warm && f.PresentMs>=Math.Max(60,3*before)){
            hitchTimes[hitchAt]=end;hitchAt=(hitchAt+1)%3;hitchCount=Math.Min(3,hitchCount+1);
            if(hitchCount==3 && (end-hitchTimes[hitchAt])/(double)hz<=10 &&
               (cooldown<0 || (end-cooldown)/(double)hz>=10)){
                flags|=FrameIncident.HitchCluster;duration=(end-hitchTimes[hitchAt])/(double)hz;
                hitchAt=0;hitchCount=0;cooldown=end;hitchClusters=Math.Min(int.MaxValue-1,hitchClusters)+1;
            }
        }
        bucket+=f.PresentMs;inBucket++;
        if(bucket>=1000){
            double dt=bucket,mean=dt/inBucket;bucket=0;inBucket=0;
            if(dt>1250){
                // One 3-second stall is not three observed one-second reductions. Keep that raw sample
                // in the parent report's means/tails (and possibly the hitch cluster), not in this detector.
                if(active)finishedSlowMs+=activeMs;
                active=false;reference=0;poorWindows=0;recoveryWindows=0;poorMs=0;activeMs=0;recoveryMs=0;
            }else if(active){
                activeMs+=dt;
                if(mean<=reference*1.2){recoveryWindows++;recoveryMs+=dt;}else{recoveryWindows=0;recoveryMs=0;}
                if(recoveryWindows>=2){
                    flags|=FrameIncident.SlowEnded;before=reference;observed=mean;
                    duration=Math.Max(0,activeMs-recoveryMs)/1000;finishedSlowMs+=duration*1000;
                    active=false;poorMs=0;activeMs=0;recoveryMs=0;recoveryWindows=0;poorWindows=0;
                    Stable(mean);
                }
            }else if(baselineCount>=Warm && mean>=Math.Max(1.7*median,median+5)){
                poorWindows++;poorMs+=dt;
                if(poorWindows>=3 && poorMs>=3000){
                    active=true;reference=median;activeMs=poorMs;slowRuns=Math.Min(int.MaxValue-1,slowRuns)+1;
                    flags|=FrameIncident.SlowBegan;before=reference;observed=mean;duration=poorMs/1000;
                }
            }else{poorWindows=0;poorMs=0;Stable(mean);}
        }
        return new(flags,before,observed,duration);
    }
}

internal readonly record struct GamingEventScope(Guid Session,GameProcessGeneration Generation)
{
    internal bool Valid=>Session!=Guid.Empty && Generation.IsVerified;
}
internal enum GamingNoticeKind { SustainedPresentSlowdown, PresentCadenceRecovered, RepeatedLongPresentIntervals }
internal readonly record struct GamingFrameNotice(GamingNoticeKind Kind,long SourceTick,double BaselineMs,
    double ObservedMs,double ObservedSeconds,int Coalesced=1);

// Presentation gate only. No cause inference, GPU-load-as-fault, network data, unverified play session
// or producer task launch. Each instance has one active scope and no more than one pending advisory.
internal sealed class GamingFrameEvents(long frequency)
{
    private readonly GamingFrameIncidentMeter meter=new(frequency);
    private GamingEventScope? scope;
    private long arm=-1,lastSource=-1,lastNow=-1,lastPublish=-1;
    private int run=-1;
    private readonly long[] lastKind=[-1,-1,-1];
    private GamingFrameNotice? pending;
    private bool announced;
    private void ClearPresentation(){
        lastSource=-1;run=-1;lastPublish=-1;announced=false;pending=null;Array.Fill(lastKind,-1);
        meter.BreakRun();
    }
    internal void Revoke(){scope=null;arm=-1;lastNow=-1;ClearPresentation();}
    internal void SetScope(GamingEventScope? next,bool consent,GameFocusState focus,long now){
        if(!consent || focus!=GameFocusState.Foreground || next is not {Valid:true} || now<0 ||
           (lastNow>=0 && now<lastNow)){Revoke();return;}
        if(next!=scope){Revoke();scope=next;arm=now;}lastNow=now;
    }
    internal void SourceLost(){Revoke();}
    private bool AcceptClock(GamingEventScope expected,long now){
        if(scope!=expected || !expected.Valid)return false; // a stale producer must not retire the new scope
        if(now<lastNow || now<arm){Revoke();return false;}
        lastNow=now;return true;
    }
    private void Offer(GamingFrameNotice n){
        if(n.Kind==GamingNoticeKind.PresentCadenceRecovered && !announced){
            if(pending?.Kind==GamingNoticeKind.SustainedPresentSlowdown)pending=null;
            return;
        }
        if(pending is {} p){
            if(p.Kind==n.Kind)n=n with{Coalesced=Math.Min(999,p.Coalesced+1)};
            else if(n.Kind==GamingNoticeKind.RepeatedLongPresentIntervals)return; // active/recovery takes priority
        }
        pending=n;
    }
    internal GamingFrameNotice? Observe(GamingEventScope expected,PresentMonAcceptedInterval frame,long now){
        if(!AcceptClock(expected,now))return null;
        if(frame.RelativeQpc<0 || frame.RelativeQpc>now || (now-frame.RelativeQpc)/(double)frequency>=2 ||
           !double.IsFinite(frame.PresentMs) || frame.PresentMs is <0.001 or >86_400_000 || frame.Run<0){Revoke();return null;}
        double fromArm=(frame.RelativeQpc-arm)*1000d/frequency;
        if(fromArm<frame.PresentMs-0.25)return null; // pre-consent or crosses renewal; cannot establish a baseline
        if(lastSource>=0 && frame.RelativeQpc<=lastSource){Revoke();return null;}
        if(lastSource>=0 && (now-lastSource)/(double)frequency>=2){
            // Treat a prolonged gap in live delivery as unknown even when Poll wasn't called.
            // A newly delivered long interval cannot recover or extend a stale warning.
            ClearPresentation();arm=now;return null;
        }
        if(run>=0 && frame.Run<run){Revoke();return null;}
        if(run!=frame.Run){ClearPresentation();run=frame.Run;}
        FrameSignal signal;
        try{signal=meter.Feed(frame);}catch(InvalidDataException){Revoke();return null;}
        lastSource=frame.RelativeQpc;
        if((signal.Kind&FrameIncident.SlowBegan)!=0)Offer(new(GamingNoticeKind.SustainedPresentSlowdown,lastSource,signal.BaselineMs,signal.ObservedMs,signal.DurationSeconds));
        else if((signal.Kind&FrameIncident.SlowEnded)!=0)Offer(new(GamingNoticeKind.PresentCadenceRecovered,lastSource,signal.BaselineMs,signal.ObservedMs,signal.DurationSeconds));
        else if((signal.Kind&FrameIncident.HitchCluster)!=0)Offer(new(GamingNoticeKind.RepeatedLongPresentIntervals,lastSource,signal.BaselineMs,signal.ObservedMs,signal.DurationSeconds));
        if(!meter.IsSlow && signal.Kind!=FrameIncident.SlowEnded && pending?.Kind==GamingNoticeKind.SustainedPresentSlowdown)pending=null;
        if(!meter.IsSlow && signal.Kind==FrameIncident.None && announced && pending?.Kind!=GamingNoticeKind.PresentCadenceRecovered)
            announced=false; // discontinuity/overlong bin is unknown, never an invented recovery
        return Poll(expected,now);
    }
    internal GamingFrameNotice? Poll(GamingEventScope expected,long now){
        if(!AcceptClock(expected,now))return null;
        if(lastSource<0)return null;
        if((now-lastSource)/(double)frequency>=2){Revoke();return null;}
        if(pending is not {} p)return null;
        if((now-p.SourceTick)/(double)frequency>6){pending=null;return null;}
        if(lastPublish>=0 && (now-lastPublish)/(double)frequency<4)return null;
        var k=(int)p.Kind;if(lastKind[k]>=0 && (now-lastKind[k])/(double)frequency<10)return null;
        pending=null;lastPublish=now;lastKind[k]=now;
        if(p.Kind==GamingNoticeKind.SustainedPresentSlowdown)announced=true;
        if(p.Kind==GamingNoticeKind.PresentCadenceRecovered)announced=false;
        return p;
    }
}
