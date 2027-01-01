using Nexora.Core;
using System.Globalization;

internal static class PresentMonGamingChecks
{
    internal static void Run(string _)
    {
        PresentMonStreamChecks.Run();
        const string header="Application,ProcessID,SwapChainAddress,QPCTime,msBetweenPresents";
        static string Row(long tick,double ms,string chain="0x1",string name="game.exe",int pid=42)=>
            FormattableString.Invariant($"{name},{pid},{chain},{tick},{ms}");
        static PresentMonFrames Set(int intervals,int ms=10)
        {
            var c=new PresentMonFrames("game.exe",42);c.ReadLine(header);long q=1000;c.ReadLine(Row(q,0));
            for(int i=1;i<=intervals;i++){q+=ms;c.ReadLine(Row(q,ms));}return c;
        }
        static List<PresentMonFocus> Focus(int end,Func<int,nint>? window=null)
        { var f=new List<PresentMonFocus>();for(int t=1000;t<=1000+end;t+=100)f.Add(new(t,window?.Invoke(t)??1));return f;}
        static void Fail(Action work,string reason)
        {try{work();}catch(InvalidDataException ex) when(ex.Message==reason){return;}throw new Exception("Expected: "+reason);}
        static void Check(bool value,string label){if(!value)throw new Exception("PresentMon QA: "+label);}
        var simple=Set(1000).Finish(Focus(10000),1000);
        Check(simple.Frames==1000 && simple.AverageFps==100 && simple.PeakWindowFps==100 && simple.Low01Fps==null && simple.ActualSourceColumns.Contains("QPCTime") &&
            simple.Low1Fps==100 && simple.Trend.Count==10 && simple.ExcludedIntervals==0,"constant cadence");
        // Long, real foreground stalls remain genuine raw intervals, but cannot be projected as ~1 s peak bins.
        var stall=Set(5000,2);stall.ReadLine(Row(13750,2750));var stalled=stall.Finish(Focus(12800),1000);
        Check(stalled.Frames==5001 && stalled.CoveredSeconds==12.75 && stalled.Trend.Count==10 && stalled.PeakWindowFps==500 &&
            Math.Abs(stalled.AverageFps-5001000d/12750)<1e-10 && Math.Abs(stalled.Low1Fps!.Value-51000d/2850)<1e-10 &&
            Math.Abs(stalled.Low01Fps!.Value-6000d/2760)<1e-10,"stall in weighted mean and both raw tails, not in new peak/trend");
        var only=Set(2,2500).Finish(Focus(5000),1000);
        Check(only.Frames==2 && only.CoveredSeconds==5 && only.AverageFps==.4 && only.PeakWindowFps==null && only.Trend.Count==0,
            "no valid one-second exposure => unavailable peak rather than 0 or a 2.5s peak");
        var fewer=Set(99,20).Finish(Focus(2000),1000);
        Check(fewer.Low1Fps==null && fewer.Low01Fps==null && fewer.Frames==99,"short tails unavailable, not zero");
        var noPermille=Set(999).Finish(Focus(10000),1000);
        Check(noPermille.Low01Fps==null && noPermille.Low1Fps==100,"0.1% gate below 5000");
        var varied=new PresentMonFrames("game.exe",42);varied.ReadLine(header);long at=1000;varied.ReadLine(Row(at,0));
        for(int i=0;i<1000;i++){int ms=i==999?200:i>=990?20:10;at+=ms;varied.ReadLine(Row(at,ms));}
        var tails=varied.Finish(Focus(11000),1000);
        Check(Math.Abs(tails.AverageFps-1000000d/10280)<.001 && Math.Abs(tails.Low1Fps!.Value-10000d/380)<.001 &&
            tails.Low01Fps==null,"unequal cadence weighted by actual complete inter-present intervals, raw slow-tail means");
        var deep=new PresentMonFrames("game.exe",42);deep.ReadLine(header);long q=1000;deep.ReadLine(Row(q,0));
        for(int i=0;i<5000;i++){int ms=i>=4995?20:5;q+=ms;deep.ReadLine(Row(q,ms));}
        Check(deep.Finish(Focus(25200),1000).Low01Fps==50,"V16 at least five genuine slowest intervals");
        Check(Set(4999,5).Finish(Focus(25000),1000).Low01Fps==null,"4999 is still insufficient");
        Check(Set(299,10).Finish(Focus(3000),1000).Low1Fps==null,"1% requires 300 intervals");
        var filtered=Set(1000).Finish(Focus(10000,t=>t>=4000&&t<6000?0:1),1000);
        Check(filtered.Frames==790 && filtered.ExcludedIntervals==210 && filtered.CoveredSeconds==7.9,"focus loss/reentry/endpoints");
        var stale=Focus(10000);stale.RemoveAll(f=>f.Tick>4000&&f.Tick<5000);
        Check(Set(1000).Finish(stale,1000).Frames==900,"missed foreground observations");
        Fail(()=>Set(1).ReadLine(Row(1020,10,"0x2")),"ambiguous-swapchain");
        Fail(()=>Set(1).ReadLine(Row(1020,10,name:"other.exe")),"target");
        Fail(()=>Set(1).ReadLine(Row(1020,10,pid:44)),"target");
        Fail(()=>Set(1).ReadLine(Row(1010,10)),"timestamp");
        Fail(()=>Set(1).ReadLine(Row(1020,double.NaN)),"interval");
        Fail(()=>Set(1).ReadLine(Row(1020,10,"0x0")),"chain");
        Fail(()=>{var c=Set(101);c.ReadLine(Row(9000,10));c.Finish(Focus(10000),1000);},"missing-or-inconsistent-interval");
        Fail(()=>Set(100).Finish(Focus(1000,t=>0),1000),"insufficient-foreground");
        Fail(()=>{var c=Set(1);c.ReadLine(new string('x',4097));},"line-size");
        Fail(()=>{var c=new PresentMonFrames("game.exe",42);c.ReadLine(header+",ProcessID");},"schema");
    }
}
