using System.Buffers.Binary;
namespace Nexora.Core;

// Fixed V3: V2 semantics at 0..55, bounded cumulative-window stats and at most 60 complete,
// source-clocked bins. End offsets are relative to the CURRENT meter tick (not pipe delivery).
internal sealed record GamingWireChart(uint Frames,uint CoveredMs,ushort Average10,ushort? Low1,ushort? Low01,GamingWireBin[] Bins) {internal bool ProfileLease {get;init;}}
internal readonly record struct GamingWireBin(ushort EndAge,ushort Span,ushort Fps10,uint Mean100,bool Joined);
internal static partial class GamingIslandWire
{
    internal const int ChartBytes=80+60*10;
    private static ushort? Rate(double? rate)=>rate is >=0.1 and <6553.45?(ushort)Math.Round(rate.Value*10,MidpointRounding.AwayFromZero):null;
    internal static GamingWireChart? MakeChart(StreamFrameView view,long hz,bool profileLease=false)
    {
        if(hz<1 || !view.Active || view.Current is not {} last || view.ChartTotals is not {} totals ||
            Rate(totals.AveragePresentFps) is not {} avg || totals.Frames is <=0 or >1_000_000 ||
            (!double.IsFinite(totals.CoveredSeconds)||totals.CoveredSeconds<0.95||totals.CoveredSeconds>(profileLease?600:31)) || view.Recent.Length>61)return null;
        var points=new List<GamingWireBin>(view.Recent.Length);StreamFramePoint? prev=null;
        foreach(var p in view.Recent){
            if(p.StartQpc<0||p.EndQpc<=p.StartQpc||p.EndQpc>last.EndQpc)return null;
            int Age(long t)=>(int)Math.Min(int.MaxValue,Math.Round((last.EndQpc-t)*1000d/hz));
            int end=Age(p.EndQpc),start=Age(p.StartQpc);
            if(start>60_000)continue;
            if(start-end is <949 or >1251 || (prev is {} prior && p.StartQpc<prior.EndQpc) ||
               Rate(p.PresentFps) is not {} fps || p.MeanMs is not (>=0.01 and <=1250))return null;
            var mean=(uint)Math.Round(p.MeanMs*100,MidpointRounding.AwayFromZero);
            if(!CompatibleMeter(fps,mean))return null;
            points.Add(new((ushort)end,(ushort)(start-end),fps,mean,
                prev is {} lastPt && lastPt.EndQpc==p.StartQpc && lastPt.Run==p.Run));prev=p;
        }
        if(points.Count is <1 or >60 || prev!=last)return null;
        return new((uint)totals.Frames,(uint)Math.Round(totals.CoveredSeconds*1000),avg,Rate(totals.Low1PresentFps),Rate(totals.Low01PresentFps),points.ToArray()){ProfileLease=profileLease};
    }
    private static bool CompatibleMeter(ushort f,uint mean){
        ulong a=f*2UL,b=mean*2UL;
        return f is >0 and <ushort.MaxValue && mean is >0 and <=125000 &&
            (a-1)*(b-1)<=4_000_000 && (a+1)*(b+1)>4_000_000;
    }
    internal static byte[] EncodeChart(ulong sequence,ulong tickMs,int elapsed,GamingWireDetails value,GamingWireChart graph)
    {
        const ushort missing=ushort.MaxValue;
        if(value.Meter is not {} meter || graph.Bins.Length is <1 or >60 ||
           graph.Frames is <1 or >1_000_000 || graph.Frames<graph.Bins.Length || (long)graph.CoveredMs+1<1000L*graph.Bins.Length || graph.CoveredMs<949 || graph.CoveredMs>(graph.ProfileLease?600_000:31_000) ||
           !CompatibleAverage(graph.Frames,graph.CoveredMs,graph.Average10) ||
           graph.Low1 is 0 or missing || graph.Low01 is 0 or missing ||
           (graph.Frames<300 && graph.Low1!=null) || (graph.Frames<5000 && graph.Low01!=null) ||
           (graph.Low1 is {} l && l>graph.Average10+1) || (graph.Low01 is {} t && (graph.Low1==null || t>graph.Low1+1)))
            throw new ArgumentOutOfRangeException(nameof(graph));
        byte[] b=new byte[ChartBytes];EncodeDetails(sequence,tickMs,elapsed,value).CopyTo(b,0);b[4]=graph.ProfileLease?(byte)6:(byte)3;
        b[56]=(byte)graph.Bins.Length; Put32(60,graph.Frames);Put32(64,graph.CoveredMs);Put16(68,graph.Average10);
        Put16(70,graph.Low1??missing);Put16(72,graph.Low01??missing);
        int prior=60001,i=0;
        foreach(var p in graph.Bins){
            int start=p.EndAge+p.Span;
            if(start>60_000 || start>prior || p.Span is <949 or >1251 || !CompatibleMeter(p.Fps10,p.Mean100) ||
               (p.Joined && (i==0 || start!=prior)))throw new ArgumentOutOfRangeException(nameof(graph));
            int n=80+10*i++;Put16(n,p.EndAge);Put16(n+2,(ushort)(p.Span|(p.Joined?0x8000:0)));
            Put16(n+4,p.Fps10);Put32(n+6,p.Mean100);prior=p.EndAge;
        }
        var end=graph.Bins[^1];
        if(end.EndAge!=0||end.Fps10!=meter.Fps10||end.Mean100!=meter.MeanMs100)throw new ArgumentOutOfRangeException(nameof(graph));
        return b;
        void Put16(int i,ushort n)=>BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(i),n);
        void Put32(int i,uint n)=>BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i),n);
    }
    private static bool CompatibleAverage(uint count,uint ms,ushort avg){
        // Tolerances only for independently rounded milliseconds and tenths of a frame per second.
        ulong a=2UL*avg,b=2UL*ms,want=40_000UL*count;
        return avg is >0 and <ushort.MaxValue && (a-1)*(b-1)<=want && (a+1)*(b+1)>=want;
    }
}
