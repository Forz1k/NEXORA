namespace Nexora.Core;

// Relative time is based on source QPC, not stdout delivery. No PID, HWND, path, or game name leaves this type.
// Each point is one completed contiguous ≈1 second observed-focus window; missing time stays missing.
internal readonly record struct StreamFramePoint(long StartQpc,long EndQpc,int Frames,double PresentFps,double MeanMs,int Run);
internal sealed record StreamFrameView(long SourceQpc,StreamFramePoint? Current,StreamFramePoint[] Recent,long Frames,
    long Excluded,double CoveredSeconds,bool Active)
{ internal GamingFrameNotice? Alert {get;init;} internal StreamFrameTotals? ChartTotals {get;init;} }
internal sealed record StreamFrameTotals(long Frames,long Excluded,double CoveredSeconds,double? AveragePresentFps,
    double? Low1PresentFps,double? Low01PresentFps,double? MaxWindowPresentFps,int CompletedWindows);

// One serial consumer. Caller may alternate sampled foreground observations and late/batched true ETW frame rows.
// Only frames fully bracketed by the same nonzero window at <=250 ms cadence belong to measurement. This is
// sampled focus, not a proof of every instantaneous focus change. Background/unknown never become zero FPS.
internal sealed class PresentMonStreamWindow
{
    internal const int MaxFrames=1_000_000;
    private const int PendingLimit=16_384;
    private readonly long hz;
    private readonly List<PresentMonFocus> focus=new(160);
    private readonly Queue<(long Start,PresentMonFrame End)> pending=new();
    private readonly Queue<StreamFramePoint> recent=new(62);
    // Exact largest ceil(MaxFrames/100); enough for both worst tails, without keeping an unbounded full trace.
    private readonly PriorityQueue<double,double> slow=new();
    // A long chart may query tails every second. Reuse one <=80kB sort scratch rather than
    // materialising fresh 10k-entry LINQ sort arrays on each completed meter bucket.
    private double[]? tailScratch;
    private PresentMonFrame? rawPrevious;
    private long blockStart,blockEnd,runEnd,latestEnd,seen,count,excluded;
    private int inBlock,run,windows;
    private double blockMs,totalMs,maxFps;
    private bool finished;
    private readonly GamingFrameEvents? advisories;
    private readonly GamingEventScope? alertScope;
    private readonly CancellationToken alertAuthority;
    private long chartEnd;private StreamFrameTotals? chart;
    private GamingFrameNotice? notice;
    internal PresentMonStreamWindow(long frequency,GamingEventScope? scope=null,CancellationToken alertPermission=default)
    {
        if(frequency is <=0 or >10_000_000_000L)throw new ArgumentOutOfRangeException(nameof(frequency));
        hz=frequency;
        if(scope is {Valid:true} && alertPermission.CanBeCanceled && !alertPermission.IsCancellationRequested){
            alertScope=scope;alertAuthority=alertPermission;advisories=new(frequency);
        }
    }
    private void CheckOpen(){if(finished)throw new InvalidOperationException("closed-stream");}
    internal void Observe(PresentMonFocus f)
    {
        CheckOpen();
        if(f.Tick<0 || (focus.Count>0 && f.Tick<=focus[^1].Tick))throw new InvalidDataException("focus-order");
        if(advisories!=null){
            if(f.Window==0 || alertAuthority.IsCancellationRequested ||
               (focus.Count>0 && (focus[^1].Window!=f.Window || (f.Tick-focus[^1].Tick)/(double)hz>0.25))){
                advisories.SourceLost();notice=null;
            }
            advisories.SetScope(alertScope,!alertAuthority.IsCancellationRequested,
                f.Window==0?GameFocusState.Background:GameFocusState.Foreground,f.Tick);
        }
        focus.Add(f);
        // Keep 12 s to absorb service/stdio delivery lag; never interpolate across forgotten observations.
        int remove=0;while(remove+1<focus.Count && (focus[remove+1].Tick < f.Tick-12*hz || focus.Count-remove>160))remove++;
        if(remove!=0)focus.RemoveRange(0,remove);
        Drain();
    }
    internal void Frame(PresentMonFrame f)
    {
        CheckOpen();
        if(++seen>MaxFrames+1)throw new InvalidDataException("stream-frame-cap");
        if(f.Tick<=0 || !double.IsFinite(f.IntervalMs) || f.IntervalMs<0 || f.IntervalMs>86_400_000 ||
           (rawPrevious is {} q && (f.Tick<=q.Tick || f.IntervalMs<0.001)))throw new InvalidDataException("frame-order-or-interval");
        if(rawPrevious is {} prior){
            if(pending.Count>=PendingLimit)throw new InvalidDataException("stream-backlog");
            pending.Enqueue((prior.Tick,f));
        }
        rawPrevious=f;Drain();
    }
    private void Drain()
    {
        if(focus.Count<2)return;
        while(pending.TryPeek(out var pair) && pair.End.Tick<=focus[^1].Tick){
            pending.Dequeue();var (a,b)=pair;
            if(a<focus[0].Tick || Math.Abs((b.Tick-a)*1000d/hz-b.IntervalMs)>0.25 || !Bracket(a,b.Tick)){
                Discontinuity();advisories?.SourceLost();notice=null;excluded++;continue;
            }
            if(runEnd!=a){Discontinuity();run++;}
            if(latestEnd>0 && (b.Tick-latestEnd)/(double)hz>=2)notice=null;
            runEnd=b.Tick;latestEnd=b.Tick;
            if(advisories!=null && alertScope is {} scope && !alertAuthority.IsCancellationRequested && focus[^1].Window!=0){
                var n=advisories.Observe(scope,new(b.Tick,b.IntervalMs,run),focus[^1].Tick);
                if(n!=null)notice=n;
            }
            if(inBlock==0)blockStart=a;
            inBlock++;blockMs+=b.IntervalMs;blockEnd=b.Tick;
            count++;totalMs+=b.IntervalMs;
            if(slow.Count<MaxFrames/100)slow.Enqueue(b.IntervalMs,b.IntervalMs);
            else if(slow.Peek()<b.IntervalMs)slow.DequeueEnqueue(b.IntervalMs,b.IntervalMs);
            if(blockMs>=1000){
                // A genuine multi-second stall still counts in averages/tails. It is not a recent
                // one-second sample; do not extend the preceding high FPS through that discontinuity.
                if(PresentMonFrames.ValidMeterWindow(blockMs,blockStart,blockEnd,hz)){
                    var p=new StreamFramePoint(blockStart,blockEnd,inBlock,1000*inBlock/blockMs,blockMs/inBlock,run);
                    recent.Enqueue(p);windows++;maxFps=Math.Max(maxFps,p.PresentFps);Trim(b.Tick);
                }else{run++;}
                inBlock=0;blockMs=0;
            }
        }
    }
    // Binary seek for a delayed interval, then verify every sampled boundary it crosses.
    private bool Bracket(long a,long b)
    {
        int lo=0,hi=focus.Count-1;
        while(lo<hi){int mid=(lo+hi+1)/2;if(focus[mid].Tick<=a)lo=mid;else hi=mid-1;}
        var w=focus[lo].Window;if(w==0)return false;
        while(lo+1<focus.Count && focus[lo].Tick<b){
            var n=focus[lo+1];
            if(n.Window!=w || n.Tick-focus[lo].Tick>hz*0.25)return false;
            lo++;
        }
        return focus[lo].Tick>=b;
    }
    private void Discontinuity(){runEnd=-1;inBlock=0;blockMs=0;}
    private void Trim(long now){while(recent.TryPeek(out var p) && (p.EndQpc<now-60*hz || recent.Count>61))recent.Dequeue();}
    internal StreamFrameView View(long now,bool includeChart=false)
    {
        Trim(now);var trend=recent.ToArray();StreamFramePoint? current=null;
        if(!finished && focus.Count>=2 && focus[^1].Window!=0 && now>=focus[^1].Tick && now-focus[^1].Tick<=hz*0.25 &&
           trend.Length>0 && trend[^1] is var p && p.Run==run && runEnd>=0 && now>=p.EndQpc && now-p.EndQpc<2*hz &&
           Bracket(p.EndQpc,focus[^1].Tick))current=p;
        bool fresh=!finished && focus.Count>=2 && focus[^1].Window!=0 && runEnd>=0 && latestEnd>0 && now>=latestEnd &&
            now-latestEnd<2*hz && now>=focus[^1].Tick && now-focus[^1].Tick<=0.25*hz && !alertAuthority.IsCancellationRequested;
        if(!fresh || (notice is {} n && (now<n.SourceTick || now-n.SourceTick>=4*hz)))notice=null;
        // At most once per distinct completed source bin and only for an explicitly enabled chart.
        // Tails use accepted raw intervals, never rolling averages; cached totals are an as-of snapshot.
        if(includeChart && current is {} end && chartEnd!=end.EndQpc){
            chart=Totals();chartEnd=end.EndQpc;
        }
        return new(latestEnd,current,trend,count,excluded,totalMs/1000,!finished){Alert=notice,ChartTotals=includeChart && current!=null?chart:null};
    }
    internal StreamFrameTotals Finish()
    {
        CheckOpen();Drain();excluded+=pending.Count;pending.Clear();finished=true;advisories?.SourceLost();notice=null;focus.Clear();recent.Clear();
        var totals=Totals();slow.Clear();tailScratch=null;chart=null;return totals;
    }
    private StreamFrameTotals Totals()
    {
        if(count<300)return new(count,excluded,totalMs/1000,totalMs>=1000?1000*count/totalMs:null,null,null,windows>0?maxFps:null,windows);
        var worst=tailScratch??=new double[MaxFrames/100];
        int used=0;foreach(var slot in slow.UnorderedItems)worst[used++]=slot.Element;
        Array.Sort(worst,0,used);
        double? Tail(int divisor,int min){if(count<min)return null;
            int k=checked((int)((count+divisor-1)/divisor));double sum=0;
            for(int i=used-1;i>=used-k;i--)sum+=worst[i];
            return 1000*k/sum;}
        return new(count,excluded,totalMs/1000,totalMs>=1000?1000*count/totalMs:null,Tail(100,300),Tail(1000,5000),
            windows>0?maxFps:null,windows);
    }
}
