using Nexora.Core;
internal static class GamingInsightsChecks
{
    public static void Run(string _){
        void Assert(bool b){if(!b)throw new InvalidOperationException("Insight scope or evidence");}
        var id=Guid.NewGuid();var other=Guid.NewGuid();var time=DateTimeOffset.UtcNow;
        HubFrameWindow W(int n,double s,int drops,int h)=>new(Guid.NewGuid(),time,n,s,null,null,null,0,
            Enumerable.Range(1,(int)s).Select(i=>new HubFramePoint(i*1000,s*1000/n)).ToArray(),drops,drops*1.1,h);
        HubFrameWindow a=W(300,10,1,1),b=W(900,20,0,0);
        var frames=new HubFrameReport(id,[a,b]);var ram=new MachineSummary(id,4,12,3072,[new(HubSensor.VramUsedMiB,4,2940,3000,12)]);
        var facts=GamingInsight.From(id,frames,ram)!;
        Assert(facts is {Windows:2,Frames:1200,Seconds:30,PresentFps:40,SustainedDrops:1,HitchClusters:1,QuietObserved:false,BoardPressureSeconds:12});
        string draft=facts.Describe();Assert(!draft.Contains(id.ToString())&&!draft.Contains(time.ToString("O"))&&
            draft.Contains("не доказывают")&&draft.Contains("не расход игры")&&System.Text.Encoding.UTF8.GetByteCount(draft)<=2048);
        Assert(GamingInsight.From(other,frames,ram)==null && GamingInsight.From(id,frames with{Session=other},ram) is {PresentFps:null,BoardPressureSeconds:12});
        Assert(GamingInsight.From(id,null,ram with{HighVramSampledSeconds=11})==null);
        Assert(GamingInsight.From(id,null,ram with{Metrics=[new(HubSensor.VramUsedMiB,4,100,200,12)]})==null);
        Assert(GamingInsight.From(id,new(id,[b,b]),null)==null&&GamingInsight.From(id,new(id,[a with{Seconds=double.NaN}]),null)==null);
        Assert(GamingInsight.From(id,new(id,[b]),null) is {QuietObserved:true,BoardPressureSeconds:null} &&
            GamingInsight.From(id,new(id,[W(150,6,0,0)]),null) is {QuietObserved:false});
    }
}
