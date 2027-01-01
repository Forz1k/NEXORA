using System.Globalization;

namespace Nexora.Core;

// Input is emitted by one hash-locked PresentMon CLI. Input is not a trusted assertion of
// target identity: the adapter separately holds and verifies the live process kernel object.
internal sealed record PresentMonAcceptedInterval(long RelativeQpc, double PresentMs, int Run)
{ public long RelativeStartQpc {get;init;} }
internal sealed record PresentMonPoint(double SecondsFromStart, double Fps, double MeanFrameMs);
internal sealed record PresentMonFrameSummary(double AverageFps, double? Low1Fps, double? Low01Fps,
    double? PeakWindowFps, int Frames, double CoveredSeconds, int ExcludedIntervals,
    IReadOnlyList<PresentMonPoint> Trend,string[] ActualSourceColumns)
{
    internal IReadOnlyList<PresentMonAcceptedInterval> Accepted { get; init; }=[];
    internal long QpcFrequency { get; init; }
    internal long CaptureOriginQpc { get; init; }
}
internal sealed record PresentMonCaptureResult(string Status, PresentMonFrameSummary? Summary);
internal readonly record struct PresentMonFocus(long Tick, nint Window);
internal readonly record struct PresentMonFrame(long Tick,double IntervalMs);

internal sealed class PresentMonFrames
{
    internal const int Limit = 65_536;
    // Both observed stream and post-capture reports use the same approximately one-second window.
    internal static bool ValidMeterWindow(double sourceMs,long start,long end,long hz)=>
        sourceMs is >=1000 and <=1250 && end>start && (end-start)/(double)hz is >=0.95 and <=1.25;
    private readonly string image;
    private readonly int pid;
    private int[]? columns;
    private string[] header=[];
    private int width;
    private ulong chain;
    private readonly List<PresentMonFrame> rows = new(2048);
    private readonly Action<PresentMonFrame>? emit;
    private readonly bool keepRows;
    private long previousTick;
    private int inputRows;
    internal PresentMonFrames(string image, int pid, Action<PresentMonFrame>? emit=null,bool keepRows=true) {
        this.image=image;this.pid=pid;this.emit=emit;this.keepRows=keepRows;
        if(!keepRows && emit==null)throw new ArgumentException("Streaming mode requires a consumer.");
    }
    private static void Require(bool ok, string error) { if (!ok) throw new InvalidDataException(error); }
    private static readonly string[] Required = ["Application","ProcessID","SwapChainAddress","QPCTime","msBetweenPresents"];

    internal void ReadLine(string line)
    {
        Require(line.Length is > 0 and <= 4096, "line-size");
        // Upstream v1 emits unquoted comma-separated fields. Ambiguous executable names fail closed.
        string[] fields=line.Split(',');
        if (columns is null)
        {
            fields[0]=fields[0].TrimStart('\ufeff');
            Require(fields.Length is >=5 and <=64 && fields.Distinct(StringComparer.OrdinalIgnoreCase).Count()==fields.Length &&
                    fields.All(x=>x.Length is >0 and <=48 && x.All(c=>char.IsAsciiLetterOrDigit(c) || c=='_')),"schema");
            columns=Required.Select(key=>Array.FindIndex(fields,x=>string.Equals(x,key,StringComparison.OrdinalIgnoreCase))).ToArray();
            Require(columns.All(x=>x>=0),"schema");width=fields.Length;header=fields;return;
        }
        Require(fields.Length==width && inputRows<(keepRows?Limit:PresentMonStreamWindow.MaxFrames+1), "row-count-or-width");
        Require(string.Equals(image,fields[columns[0]],StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(fields[columns[1]], NumberStyles.None, CultureInfo.InvariantCulture,out int observed) && observed==pid,"target");
        string addr=fields[columns[2]];
        Require(addr.Length is >=3 and <=18 && addr.StartsWith("0x", StringComparison.OrdinalIgnoreCase),"chain");
        Require(ulong.TryParse(addr.AsSpan(2), NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out ulong selected) && selected!=0,"chain");
        Require(chain==0 || selected==chain,"ambiguous-swapchain");chain=selected;
        Require(long.TryParse(fields[columns[3]],NumberStyles.None,CultureInfo.InvariantCulture,out long tick) && tick>0 &&
                (inputRows==0 || tick>previousTick),"timestamp");
        Require(double.TryParse(fields[columns[4]], NumberStyles.Float,CultureInfo.InvariantCulture,out double ms) &&
                double.IsFinite(ms) && ms>=0 && ms<=86_400_000 && (inputRows==0 || ms>=0.001),"interval");
        var frame=new PresentMonFrame(tick,ms);previousTick=tick;inputRows++;
        if(keepRows)rows.Add(frame);emit?.Invoke(frame);
    }

    internal PresentMonFrameSummary Finish(IReadOnlyList<PresentMonFocus> focus,long frequency)
    {
        Require(frequency>0 && focus.Count is >=2 and <=600,"focus-coverage");
        var accepted=new List<PresentMonAcceptedInterval>(rows.Count);
        // Endpoints bracket actual frame timestamps, not the later arrival of buffered stdout.
        // No bridging Alt+Tab, unobserved/stalled sampler, or a switch between game windows.
        var runs=new List<(long Start,long End)>();
        for(int i=1;i<focus.Count;i++)
        {
            var a=focus[i-1];var b=focus[i];Require(a.Tick>=0 && b.Tick>a.Tick,"focus-order");
            if(a.Window==0 || a.Window!=b.Window || (b.Tick-a.Tick)/(double)frequency>0.250)continue;
            if(runs.Count>0 && runs[^1].End==a.Tick)runs[^1]=(runs[^1].Start,b.Tick);
            else runs.Add((a.Tick,b.Tick));
        }
        var values=new List<double>(rows.Count);var trend=new List<PresentMonPoint>();
        double total=0,bucketMs=0;long bucketStart=0;int bucketFrames=0,run=0,lastRun=-1;
        for(int i=1;i<rows.Count;i++)
        {
            var a=rows[i-1];var b=rows[i];
            double wallMs=(b.Tick-a.Tick)*1000d/frequency;
            Require(Math.Abs(wallMs-b.IntervalMs)<=0.25,"missing-or-inconsistent-interval");
            while(run<runs.Count && runs[run].End<b.Tick)run++;
            if(run==runs.Count || a.Tick<runs[run].Start)continue;
            if(run!=lastRun){bucketMs=0;bucketFrames=0;lastRun=run;}
            accepted.Add(new(b.Tick-focus[0].Tick,b.IntervalMs,run){RelativeStartQpc=a.Tick-focus[0].Tick});
            if(bucketFrames==0)bucketStart=a.Tick;
            total+=b.IntervalMs;values.Add(b.IntervalMs);bucketMs+=b.IntervalMs;bucketFrames++;
            if(bucketMs>=1000)
            {
                if(ValidMeterWindow(bucketMs,bucketStart,b.Tick,frequency))
                    trend.Add(new((b.Tick-focus[0].Tick)/(double)frequency,1000*bucketFrames/bucketMs,bucketMs/bucketFrames));
                bucketMs=0;bucketFrames=0;
            }
        }
        Require(values.Count>=2 && total>=1000,"insufficient-foreground");
        values.Sort();
        double? Tail(int divisor)
        {
            if(values.Count<(divisor==1000?5000:300))return null; // V16 precision gate for 0.1%; at least three 1% samples
            int n=(values.Count+divisor-1)/divisor;double sum=0;
            for(int i=values.Count-n;i<values.Count;i++)sum+=values[i];
            return 1000*n/sum;
        }
        return new(1000*values.Count/total,Tail(100),Tail(1000),trend.Count==0?null:trend.Max(x=>x.Fps),
            values.Count,total/1000,rows.Count-1-values.Count,trend,header){Accepted=accepted,QpcFrequency=frequency,CaptureOriginQpc=focus[0].Tick};
    }
}
