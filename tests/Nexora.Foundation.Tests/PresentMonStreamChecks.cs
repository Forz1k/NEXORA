using Nexora.Core;
internal static class PresentMonStreamChecks
{
    internal static void Run()
    {
        NextFrameLeaseChecks.Run();
        static void Need(bool b,string e){if(!b)throw new Exception("stream: "+e);}
        const long hz=1_000_000;
        var x=new PresentMonStreamWindow(hz);
        List<double> samples=[];
        long q=1_000_000,next=q;
        x.Frame(new(q,0));int n=18_000;
        for(int i=1;i<=n;i++){
            int us=i%1303==0?55000:i%109==0?21000:4000+i%1500;
            q+=us;
            while(next<=q+100_000){x.Observe(new(next,12));next+=100_000;}
            x.Frame(new(q,us/1000d));samples.Add(us/1000d);
        }
        var view=x.View(next-100_000);Need(view.Current is {} cur && cur.Frames>0 && cur.EndQpc<=next-100_000,
            "fresh measured 1s bucket");
        Need(view.Recent.Length is >40 and <=61 && view.Recent.All(p=>p.EndQpc>=next-100_000-60*hz),"60s ring");
        var stale=x.View(next+2*hz);Need(stale.Current==null,"stalled sampler not live");
        x.Observe(new(next,0));Need(x.View(next).Current==null,"immediate sampled background suppression");
        var end=x.Finish();samples.Sort();
        double Tail(int k){int cnt=(n+k-1)/k;return 1000*cnt/samples.TakeLast(cnt).Sum();}
        Need(end.Frames==n && end.Excluded==0 && Math.Abs(end.CoveredSeconds-samples.Sum()/1000)<1e-8 &&
            Math.Abs(end.AveragePresentFps!.Value-1000*n/samples.Sum())<1e-8 &&
            Math.Abs(end.Low1PresentFps!.Value-Tail(100))<1e-9 &&
            Math.Abs(end.Low01PresentFps!.Value-Tail(1000))<1e-9,"18k-source-frame independent sorted oracle");
        var g=new PresentMonStreamWindow(1000);g.Observe(new(1000,1));g.Observe(new(1100,1));
        g.Frame(new(1000,0));g.Frame(new(1050,50));g.Frame(new(1100,50));
        g.Observe(new(1200,0));g.Frame(new(1200,100));g.Observe(new(1300,2));g.Frame(new(1300,100));
        g.Observe(new(1400,2));g.Frame(new(1400,100));g.Observe(new(2000,2));g.Frame(new(2000,600));
        g.Observe(new(2100,2));g.Frame(new(2100,1));g.Frame(new(2200,100));
        var e=g.Finish();Need(e.Frames==3 && e.Excluded==5 && e.AveragePresentFps==null && e.Low1PresentFps==null,"focus/gap/inconsistent/late exclusions");
        var stall=new PresentMonStreamWindow(1000);stall.Observe(new(1000,1));stall.Frame(new(1000,0));
        for(int tick=1100;tick<=2000;tick+=100){stall.Observe(new(tick,1));stall.Frame(new(tick,100));}
        Need(stall.View(2000).Current!=null,"baseline is real"); // 1s, 10 frames
        for(int tick=2100;tick<=3500;tick+=100)stall.Observe(new(tick,1));
        stall.Frame(new(3500,1500)); // overlong even though the previous window is still <2 seconds old
        Need(stall.View(3500).Current==null && stall.View(3500).Recent.Length==1,"overlong stall cannot masquerade as current FPS");
        for(int tick=3600;tick<=4500;tick+=100){stall.Observe(new(tick,1));stall.Frame(new(tick,100));}
        Need(stall.View(4500).Current is {Frames:10},"fresh window recovers without bridging stall");
        var all=stall.Finish();
        Need(all.Frames==21 && Math.Abs(all.CoveredSeconds-3.5)<1e-8 && all.CompletedWindows==2 &&
             Math.Abs(all.AveragePresentFps!.Value-6)<1e-8,"stall preserved in full raw aggregate");
        var jam=new PresentMonStreamWindow(1000);jam.Observe(new(1000,1));jam.Frame(new(1000,0));
        for(int tick=1100;tick<=2000;tick+=100){jam.Observe(new(tick,1));jam.Frame(new(tick,100));}
        for(int tick=2100;tick<=4200;tick+=100)jam.Observe(new(tick,1));
        Need(jam.View(4200).Current==null,"no FPS held when source is more than two seconds stale");
        for(int tick=4300;tick<=4700;tick+=100)jam.Observe(new(tick,1));
        jam.Frame(new(4700,2700));
        Need(jam.View(4700).Current==null && jam.View(4700).Recent.Length==1,
             "fresh delivery of a captured 2.7s gap cannot restore stale current");
        var jamTotals=jam.Finish();Need(jamTotals.Frames==11 && Math.Abs(jamTotals.CoveredSeconds-3.7)<1e-8,
             "genuine 2.7s interval remains in raw totals");
        var ring=new PresentMonStreamWindow(1000);ring.Observe(new(1000,1));ring.Frame(new(1000,0));ring.Observe(new(1100,1));
        try{ring.Frame(new(999,10));throw new Exception("timestamp accepted");}catch(InvalidDataException){}
    }
}
