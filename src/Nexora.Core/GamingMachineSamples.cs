using System.Text.Json;
namespace Nexora.Core;

// Records machine observations in one already-verified game foreground, not measurements of game hardware usage.
internal enum HubSensor { CpuPercent,RamUsedMiB,GpuBusyPercent,GpuTemperatureC,GraphicsMHz,BoardWatts,VramUsedMiB }
internal sealed record SensorSummary(HubSensor Sensor,int Samples,double Minimum,double Maximum,double SampledSeconds);
internal sealed record MachineSummary(Guid Session,int HighVramSamples,double HighVramSampledSeconds,double? BoardCapacityMiB,SensorSummary[] Metrics);
internal sealed class MachineCapture(long firstAllowedTick)
{
    private sealed class Slot {internal long Tick=-1;internal object? Source;internal int Count;internal double Lo=double.MaxValue,Hi=-double.MaxValue,Ms;internal bool Linked;}
    private readonly Dictionary<HubSensor,Slot> metrics=[];
    private int nearCount;private double nearMs;private double? capacity;private long nearTick=-1,lastVramTick=-1;private bool wasNear,capacityChanged;
    private long since=firstAllowedTick, gpuSince=firstAllowedTick;
    private readonly WidgetCpuObservation cpuPair=new();
    private bool suspended,gpuSuspended;
    internal void Suspend(long tick){since=Math.Max(since,tick);suspended=true;cpuPair.Reset();foreach(var slot in metrics.Values)slot.Linked=false;SuspendGpu(tick);}
    internal void Resume(long tick){if(suspended){since=Math.Max(since,tick);suspended=false;}}
    internal void SuspendGpu(long tick){gpuSince=Math.Max(gpuSince,tick);gpuSuspended=true;nearTick=-1;wasNear=false;
        foreach(var p in metrics)if(IsGpu(p.Key))p.Value.Linked=false;}
    internal void ResumeGpu(long tick){if(gpuSuspended){gpuSince=Math.Max(gpuSince,tick);gpuSuspended=false;}}
    private static bool IsGpu(HubSensor s)=>s!=HubSensor.CpuPercent && s!=HubSensor.RamUsedMiB;
    private bool Allows(HubSensor s,long stamp,long now)=>!suspended && stamp>=since && (!IsGpu(s)||(!gpuSuspended&&stamp>=gpuSince))&& stamp>=0&&stamp<=now&&now-stamp<=5000;
    internal void ObserveCpu(WidgetResourceObservation<SystemCpuCounters?> observation,long now){
        if(!Allows(HubSensor.CpuPercent,observation.Tick,now)){cpuPair.Reset();Read(HubSensor.CpuPercent,null,observation.Tick,now,null);return;}
        var value=cpuPair.Observe(observation);
        Read(HubSensor.CpuPercent,value,observation.Tick,now,(observation.FromNativeRuntime,observation.ProcessGeneration));
    }
    internal static double Limit(HubSensor m)=>m switch{HubSensor.CpuPercent or HubSensor.GpuBusyPercent=>100,HubSensor.GpuTemperatureC=>175,
        HubSensor.GraphicsMHz=>20000,HubSensor.BoardWatts=>5000,HubSensor.RamUsedMiB=>1L<<35,HubSensor.VramUsedMiB=>1L<<24,_=>-1};
    internal void Read(HubSensor key,double? value,long stamp,long now,object? source)
    {
        if(!Enum.IsDefined(key))return;
        if(!metrics.TryGetValue(key,out var s))metrics[key]=s=new();
        if(value is not {} v || !double.IsFinite(v)||v<0||v>Limit(key)||!Allows(key,stamp,now)){
            s.Linked=false;return;
        }
        // Duplicate broker read is not a second observation. Reversed clocks cut coverage.
        if(s.Tick>=0 && stamp<=s.Tick){if(stamp<s.Tick||!Equals(s.Source,source))s.Linked=false;return;}
        if(s.Linked&&Equals(s.Source,source)&&stamp-s.Tick<=9000)s.Ms+=stamp-s.Tick;
        s.Tick=stamp;s.Source=source;s.Linked=true;s.Count=Math.Min(int.MaxValue-1,s.Count)+1;s.Lo=Math.Min(s.Lo,v);s.Hi=Math.Max(s.Hi,v);
    }
    internal void GpuMemory(ulong? used,ulong? total,long stamp,long now)
    {
        bool valid=used!=null&&total is >0&&used<=total&&total<=((ulong)1<<44)&&Allows(HubSensor.VramUsedMiB,stamp,now);
        Read(HubSensor.VramUsedMiB,valid?used!/1048576d:null,stamp,now,0);
        if(!valid){nearTick=-1;wasNear=false;return;}
        if(stamp<=lastVramTick){if(stamp<lastVramTick){nearTick=-1;wasNear=false;}return;}
        lastVramTick=stamp;double cap=total!.Value/1048576d;
        if(capacity!=null&&capacity!=cap){capacityChanged=true;nearCount=0;nearMs=0;nearTick=-1;wasNear=false;}
        capacity=cap;if(capacityChanged)return; // ordinal alone does not establish a stable physical identity
        if(nearTick>=stamp)return;
        bool near=used!.Value/(double)total.Value>=0.95;
        if(near){nearCount=Math.Min(int.MaxValue-1,nearCount)+1;if(wasNear&&nearTick>=0&&stamp-nearTick<=9000)nearMs+=stamp-nearTick;}
        nearTick=stamp;wasNear=near;
    }
    internal MachineSummary ToSummary(Guid id)=>new(id,nearCount,nearMs/1000,capacityChanged?null:capacity,metrics.Where(p=>p.Value.Count>0)
        .OrderBy(p=>p.Key).Select(p=>new SensorSummary(p.Key,p.Value.Count,p.Value.Lo,p.Value.Hi,p.Value.Ms/1000)).ToArray());
    internal static bool Valid(MachineSummary? s)=>s!=null&&s.Session!=Guid.Empty&&s.Metrics is {Length:>0 and <=7}&&s.HighVramSamples>=0&&
        double.IsFinite(s.HighVramSampledSeconds)&&s.HighVramSampledSeconds is >=0 and <=31_536_000&&
        (s.BoardCapacityMiB==null||double.IsFinite(s.BoardCapacityMiB.Value)&&s.BoardCapacityMiB is >0 and <=16777216)&&
        s.Metrics.All(x=>x!=null&&Enum.IsDefined(x.Sensor)&&x.Samples>0&&double.IsFinite(x.Minimum)&&double.IsFinite(x.Maximum)&&
            x.Minimum>=0&&x.Maximum>=x.Minimum&&x.Maximum<=Limit(x.Sensor)&&double.IsFinite(x.SampledSeconds)&&x.SampledSeconds is >=0 and <=31536000&&x.SampledSeconds<=9d*(x.Samples-1))&&
        s.Metrics.Select(x=>x.Sensor).Distinct().Count()==s.Metrics.Length&&
        (s.HighVramSamples==0?s.HighVramSampledSeconds==0:s.BoardCapacityMiB!=null&&s.HighVramSampledSeconds<=9d*(s.HighVramSamples-1)&&s.Metrics.Any(m=>m.Sensor==HubSensor.VramUsedMiB&&s.HighVramSamples<=m.Samples&&s.HighVramSampledSeconds<=m.SampledSeconds&&m.Maximum<=s.BoardCapacityMiB));
}
public sealed partial class GameLibraryStore
{
    private sealed record MachineDocument(int Schema,MachineSummary[] Sessions);
    private string MachinePath=>Path.Combine(Path.GetDirectoryName(path)!,"gaming-hub-machine-v1.json");
    internal MachineSummary[] LoadMachineHistory()
    {
        WallpaperLibrary.RequireLocal(MachinePath,false);
        try{
            using var f=File.OpenRead(MachinePath);if(f.Length is <=0 or >FileLimit)throw new InvalidDataException("Hardware history bound");
            var d=JsonSerializer.Deserialize<MachineDocument>(f,ReadJournal);
            if(d is not{Schema:1,Sessions:not null}||d.Sessions.Length>GameLibraryData.HistoryLimit||!d.Sessions.All(MachineCapture.Valid)||
                d.Sessions.Select(x=>x.Session).Distinct().Count()!=d.Sessions.Length)throw new InvalidDataException("Hardware summary schema");return d.Sessions;
        }catch(FileNotFoundException){return [];}catch(DirectoryNotFoundException){return [];}
    }
    internal void SaveMachineHistory(MachineSummary[] incoming,HubRecord[] records)
    {
        if(!ValidHub(records)||incoming.Length>GameLibraryData.HistoryLimit||!incoming.All(MachineCapture.Valid)||incoming.Select(x=>x.Session).Distinct().Count()!=incoming.Length)throw new InvalidDataException("Invalid hardware summary");
        var old=LoadMachineHistory();var all=incoming.Concat(old).DistinctBy(x=>x.Session).ToDictionary(x=>x.Session);
        var next=records.Where(r=>all.ContainsKey(r.Id)).Select(r=>all[r.Id]).Take(GameLibraryData.HistoryLimit).ToArray();
        if(next.Length==0&&old.Length==0)return;
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new MachineDocument(1,next));if(bytes.Length>FileLimit)throw new InvalidDataException("Hardware history cap");WriteAtomic(MachinePath,bytes);
    }
}
