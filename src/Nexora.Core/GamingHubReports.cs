using System.Text.Json;

namespace Nexora.Core;

// Summaries of individual user-authorized acquisition windows, never whole-game FPS.
// No paths, timestamps of individual frames, PID, HWND or network identifiers are written.
internal sealed record HubFramePoint(int EndMs,double MeanMs);
internal sealed record HubFrameMark(int AtMs,FrameIncident Kind);

internal sealed record HubFrameWindow(Guid Key,DateTimeOffset EndUtc,int Frames,double Seconds,double? Low1,
    double? Low01,double? Max1s,int Excluded,HubFramePoint[] Trend,int SlowRuns,double SlowSeconds,int RepeatedHitches)
{
    internal double MeanFps=>Frames/Seconds;
    // Not serialized into the established v1 report. A separate bounded optional index holds only measured event offsets.
    internal HubFrameMark[]? Marks {get;init;}
    internal int? ObservedEndMs {get;init;}

}
internal sealed record HubFrameReport(Guid Session,HubFrameWindow[] Windows);
internal static class HubFrameAnalysis
{
    internal const int PerSession=4;
    internal static HubFrameWindow From(PresentMonFrameSummary s,DateTimeOffset utc)
    {
        if(s.Frames<2 || s.Accepted.Count!=s.Frames || s.QpcFrequency<=0)throw new InvalidDataException("frame provenance");
        var points=s.Trend.Select(p=>new HubFramePoint((int)Math.Round(p.SecondsFromStart*1000),p.MeanFrameMs)).ToArray();
        var meter=new GamingFrameIncidentMeter(s.QpcFrequency);
        var marks=new List<HubFrameMark>();
        foreach(var frame in s.Accepted){
            var incident=meter.Feed(frame);
            if(incident.Kind!=FrameIncident.None)marks.Add(new(checked((int)Math.Round(frame.RelativeQpc*1000d/s.QpcFrequency)),incident.Kind));
        }
        var incidents=meter.Counts;
        var result=new HubFrameWindow(Guid.NewGuid(),utc,s.Frames,s.CoveredSeconds,s.Low1Fps,s.Low01Fps,s.PeakWindowFps,s.ExcludedIntervals,
            points,incidents.SlowRuns,incidents.SlowSeconds,incidents.HitchClusters){Marks=marks.ToArray(),ObservedEndMs=checked((int)Math.Round(s.Accepted[^1].RelativeQpc*1000d/s.QpcFrequency))};
        if(!Valid(result))throw new InvalidDataException("invalid frame window");return result;
    }
    private static bool Positive(double x)=>double.IsFinite(x)&&x>0;
    internal static bool Valid(HubFrameWindow? x)
    {
        if(x==null || x.Key==Guid.Empty || x.EndUtc==default || x.Frames is <2 or >65536 ||
           !Positive(x.Seconds) || x.Seconds is <1 or >60 || x.Excluded is <0 or >65536 ||
           x.SlowRuns is <0 or >20 || x.RepeatedHitches is <0 or >10 || !double.IsFinite(x.SlowSeconds) ||
           x.SlowSeconds<0 || x.SlowSeconds>x.Seconds+0.001 || x.Trend==null || x.Trend.Length>60)return false;
        if(x.Marks is {} marks && !CoherentMarks(x,marks,x.ObservedEndMs))return false;
        if(!new[]{x.Low1,x.Low01,x.Max1s}.All(f=>f==null||Positive(f.Value)))return false;
        if(x.Frames<300 && x.Low1!=null || x.Frames<5000 && x.Low01!=null)return false;
        int previous=0;foreach(var p in x.Trend){if(p==null||p.EndMs<=previous||p.EndMs>60000||!Positive(p.MeanMs))return false;previous=p.EndMs;}
        return true;
    }
    internal static bool CoherentMarks(HubFrameWindow w,HubFrameMark[] marks,int? end)
    {
        if(end is not (>=0 and <=60000)||!ValidMarks(marks) || marks.Any(m=>m.AtMs>end) ||
           w.Trend.Any(p=>p.EndMs>end) || w.Seconds*1000>end+2d ||
           marks.Count(m=>m.Kind.HasFlag(FrameIncident.SlowBegan))!=w.SlowRuns ||
           marks.Count(m=>m.Kind.HasFlag(FrameIncident.HitchCluster))!=w.RepeatedHitches)return false;
        bool active=false;foreach(var m in marks){
            if(m.Kind.HasFlag(FrameIncident.SlowBegan))active=true; // Focus gap may silently end prior run.
            if(m.Kind.HasFlag(FrameIncident.SlowEnded)){if(!active)return false;active=false;}
        }
        return true;
    }
    internal static bool ValidMarks(HubFrameMark[] a)
    {
        if(a.Length>48)return false;int last=-1;
        foreach(var m in a){if(m==null||m.AtMs<=last||m.AtMs>60000||m.Kind==FrameIncident.None||
            (m.Kind&~(FrameIncident.SlowBegan|FrameIncident.SlowEnded|FrameIncident.HitchCluster))!=0||
            m.Kind.HasFlag(FrameIncident.SlowBegan)&&m.Kind.HasFlag(FrameIncident.SlowEnded))return false;last=m.AtMs;}return true;
    }
    internal static (double Mean,double Seconds) Weighted(IEnumerable<HubFrameWindow> windows)
    {
        double seconds=0;long frames=0;foreach(var w in windows){frames+=w.Frames;seconds+=w.Seconds;}
        if(frames<=0 || seconds<=0)throw new InvalidDataException("no measured interval");
        return(frames/seconds,seconds);
    }
}
public sealed partial class GameLibraryStore
{
    private sealed record FrameIndex(int Schema,HubFrameReport[] Reports);
    private string FrameReportPath=>Path.Combine(Path.GetDirectoryName(path)!,"gaming-hub-frame-windows-v1.json");
    internal HubFrameReport[] LoadFrameReports()
    {
        string file=FrameReportPath;WallpaperLibrary.RequireLocal(file,false);
        try{
            using var f=File.OpenRead(file);if(f.Length is <=0 or >FileLimit)throw new InvalidDataException("report size");
            var d=JsonSerializer.Deserialize<FrameIndex>(f,ReadJournal);
            if(d is not{Schema:1} || !ValidFrameReports(d.Reports))throw new InvalidDataException("report schema");
            return WithMarks(d.Reports);
        }catch(FileNotFoundException){return [];}catch(DirectoryNotFoundException){return [];}
    }
    private static bool ValidFrameReports(HubFrameReport[]? rows)=>rows!=null && rows.Length<=GameLibraryData.HistoryLimit &&
        rows.All(x=>x!=null && x.Session!=Guid.Empty && x.Windows is {Length:>0 and <=HubFrameAnalysis.PerSession}
            && x.Windows.All(HubFrameAnalysis.Valid)) && rows.Select(r=>r.Session).Distinct().Count()==rows.Length &&
        rows.SelectMany(x=>x.Windows).Select(x=>x.Key).Distinct().Count()==rows.Sum(r=>r.Windows.Length);
    internal HubFrameReport[] SaveFrameReports(HubFrameReport[] rows)
    {
        if(!ValidFrameReports(rows))throw new InvalidDataException("report values");
        // Hard byte and row budgets. Keep newest receipt groups; never truncate or invent a frame observation.
        for(int n=rows.Length;n>=0;n--){
            var limited=rows[..n];var b=JsonSerializer.SerializeToUtf8Bytes(new FrameIndex(1,limited));
            if(b.Length>FileLimit)continue;
            // Stage relative marks first. Orphans after a partial commit are inert and pruned on retry.
            SaveMarks(limited);WriteAtomic(FrameReportPath,b);return limited;
        }
        throw new InvalidDataException("report budget");
    }
}
