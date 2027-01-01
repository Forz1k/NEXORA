#if NEXORA_PM_V2_QA
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
namespace Nexora.App;

// Only the owned, non-generated WARP fixture. No general-purpose or product v2 decoder.
internal sealed class PresentV2Fixture(int pid)
{
    internal const string Header="Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,FrameType,CPUStartQPC,FrameTime,CPUBusy,CPUWait,DisplayLatency,DisplayedTime,AnimationError,AnimationTime,MsFlipDelay";
    private ulong chain;
    private long previous;
    internal string? ObservedHeader {get;private set;}
    internal bool SawHeader {get;private set;}
    internal int CompleteLines {get;private set;}
    internal sealed record Row(long Qpc,string Type,double FrameMs,double BusyMs,double WaitMs,double? ToDisplayMs,double? DisplayedMs);
    internal List<Row> Rows {get;}=[];
    internal (long Tick, bool Foreground)[] Focus {get;private set;}=[];
    private static double ParseMs(string s){
        if(!double.TryParse(s,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double v) ||
            !double.IsFinite(v) || v is <0 or >60000)throw new InvalidDataException("source-duration");
        return v;
    }
    internal void Add(string line){
        CompleteLines++;
        if(!SawHeader){
            string names=line.TrimStart('\uFEFF');
            var fields=names.Split(',');
            // A schema-only receipt is safe even if this SDK release changed field names. No unknown line is logged.
            if(fields.Length is >=5 and <=64 && fields.All(x=>x.Length is >=1 and <=40 && x.All(char.IsAsciiLetterOrDigit)))
                ObservedHeader=names;
            if(ObservedHeader!=Header)throw new InvalidDataException("v2-schema");SawHeader=true;return;
        }
        var p=line.Split(',');
        if(p.Length!=18 || Rows.Count>=8192 || !string.Equals(p[0],"NexoraSyntheticPresent.exe",StringComparison.OrdinalIgnoreCase) ||
           !int.TryParse(p[1],NumberStyles.None,CultureInfo.InvariantCulture,out var actual) || actual!=pid ||
           p[3]!="DXGI" || p[4]!="0" || p[8] is not ("Application" or "Intel XeSS-FG" or "AMD AFMF" or "Unknown"))
            throw new InvalidDataException("v2-target-or-frame-schema");
        if(!p[2].StartsWith("0x",StringComparison.OrdinalIgnoreCase) || p[2].Length is <3 or >18 ||
            !ulong.TryParse(p[2].AsSpan(2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out ulong address) ||
            address==0 || (chain!=0 && chain!=address))throw new InvalidDataException("v2-swapchain");
        chain=address;
        if(!long.TryParse(p[9],NumberStyles.None,CultureInfo.InvariantCulture,out long tick) || tick<=0 || tick<=previous)
            throw new InvalidDataException("v2-cpu-qpc");previous=tick;
        double frame=ParseMs(p[10]),busy=ParseMs(p[11]),wait=ParseMs(p[12]);
        if(Math.Abs(frame-busy-wait)>.00022)throw new InvalidDataException("v2-source-equation");
        double? latency=p[13]=="NA"?null:ParseMs(p[13]),duration=p[14]=="NA"?null:ParseMs(p[14]);
        if(latency.HasValue!=duration.HasValue || duration==0)throw new InvalidDataException("v2-display-status");
        Rows.Add(new(tick,p[8],frame,busy,wait,latency,duration));
    }
    internal void Complete(IEnumerable<(long Tick,bool Foreground)> points){
        Focus=points.Take(602).ToArray();
        if(!SawHeader)throw new InvalidDataException(CompleteLines==0?"v2-stdout-empty-at-clean-eof":"v2-no-valid-header");
        if(Rows.Count<100)throw new InvalidDataException("v2-insufficient-real-rows");
        if(Focus.Length is <20 or >600)throw new InvalidDataException("v2-focus-count-outside-bounds");
        if(Focus.Any(x=>x.Tick<=0)||Focus.Zip(Focus.Skip(1),(a,b)=>a.Tick>=b.Tick).Any(x=>x))
            throw new InvalidDataException("v2-focus-clock-invalid");
    }
}
#endif
