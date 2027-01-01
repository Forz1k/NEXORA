using Nexora.Core;
internal static class PresentMonStreamChecks
{
    internal static void Run()
    {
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
        var ring=new PresentMonStreamWindow(1000);ring.Observe(new(1000,1));ring.Frame(new(1000,0));ring.Observe(new(1100,1));
        try{ring.Frame(new(999,10));throw new Exception("timestamp accepted");}catch(InvalidDataException){}
    }
}
