using Nexora.Core;
using System.Buffers.Binary;
internal static class GamingChartChecks
{
    internal static void Run()
    {
        static void Check(bool test){if(!test)throw new Exception("gaming graph contract");}
        var engine=new PresentMonStreamWindow(1000);
        engine.Observe(new(1000,1));engine.Frame(new(1000,0));
        for(long t=1001;t<=15000;t++){
            if(t%100==0)engine.Observe(new(t,t is >=7000 and <=7800?0:1));
            engine.Frame(new(t,1));
        }
        var view=engine.View(15000,true);Check(engine.View(15001).ChartTotals==null);
        var chart=GamingIslandWire.MakeChart(view,1000)!;
        Check(chart.Bins.Length>=11 && chart.Bins.Count(p=>!p.Joined)==2 && chart.Bins[^1].EndAge==0);
        Check(chart.Bins.All(b=>b.Fps10==10000 && b.Mean100==100));
        Check(chart.Frames>=5000 && chart.Low1==10000 && chart.Low01==10000);
        GamingWireDetails d=new(new(70000,10000,100),null);
        var b=GamingIslandWire.EncodeChart(99,69990,14,d,chart);
        Check(b.Length==680 && b[4]==3 && b[56]==chart.Bins.Length && BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(60))==chart.Frames);
        Check(GamingIslandWire.MakeChart(engine.View(19000,true),1000)==null);
        var longChart=chart with{Frames=592000,CoveredMs=592000,ProfileLease=true};
        var c=GamingIslandWire.EncodeChart(100,69990,592,d,longChart);
        Check(c.Length==680 && c[4]==6 && BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(64))==592000 &&
            GamingCompactProfile.Wrap(c,GamingCompactProfile.Pack([1,2]))[7]==6);
        foreach(var wrong in new[]{longChart with{ProfileLease=false},longChart with{Frames=600001,CoveredMs=600001}}){
            try{GamingIslandWire.EncodeChart(101,69990,600,d,wrong);throw new Exception("long frame scope widened");}catch(ArgumentOutOfRangeException){}
        }
        var badBin=chart.Bins[0] with{Joined=true};var bins=chart.Bins.ToArray();bins[0]=badBin;
        foreach(var bad in new[]{chart with{Frames=1},chart with{Average10=15000},chart with{Bins=bins},
            chart with{Low1=0},chart with{Low01=11000},chart with{CoveredMs=32000},chart with{Bins=[]}}){
            try{GamingIslandWire.EncodeChart(99,69990,14,d,bad);throw new Exception("bad chart accepted");}catch(ArgumentOutOfRangeException){}
        }
    }
}
