using System.Globalization;
using System.Text.Json;
namespace Nexora.Core;

// Measurements of a single foreground-only profile lease. No PID/path, absolute event times,
// raw intervals, name, executable hash, endpoints, whole-game estimate or cross-window tail.
internal enum LongEnd { ForegroundLost=1,TargetExited,LeaseCeiling }
internal sealed record LongFrameReceipt(Guid Session,LongEnd End,bool ObservedPrefix,int Frames,int Excluded,double Seconds,
    double? Low1,double? Low01,double? MaxWindow,int MeterWindows)
{
    internal double Mean=>Frames/Seconds;
    internal static LongFrameReceipt? From(Guid session,StreamFrameTotals t,string reason){
        bool prefix=reason.EndsWith("-observed-prefix",StringComparison.Ordinal);if(prefix)reason=reason[..^"-observed-prefix".Length];
        LongEnd end=reason switch{"foreground-ended"=>LongEnd.ForegroundLost,"target-exited"=>LongEnd.TargetExited,"lease-limit"=>LongEnd.LeaseCeiling,_=>0};
        if(!Enum.IsDefined(end)||t.Frames is <2 or >1_000_000||t.Excluded is <0 or >1_000_000||
            !double.IsFinite(t.CoveredSeconds)||t.CoveredSeconds<1||t.AveragePresentFps is not {} avg||!double.IsFinite(avg)||
            Math.Abs(avg - t.Frames/t.CoveredSeconds)>1e-8*Math.Max(1,avg))return null;
        var r=new LongFrameReceipt(session,end,prefix,(int)t.Frames,(int)t.Excluded,t.CoveredSeconds,t.Low1PresentFps,t.Low01PresentFps,t.MaxWindowPresentFps,t.CompletedWindows);
        return Valid(r)?r:null;
    }
    internal static bool Valid(LongFrameReceipt? r){
        if(r==null||r.Session==Guid.Empty||!Enum.IsDefined(r.End)||r.Frames is <2 or >1_000_000||r.Excluded<0||
           (long)r.Excluded+r.Frames>1_000_000 || !double.IsFinite(r.Seconds)||r.Seconds is <1 or >600.01 ||
           r.MeterWindows<0||r.MeterWindows>Math.Min(r.Frames,Math.Floor(r.Seconds+0.001)) ||
           (r.MeterWindows==0)!=(r.MaxWindow==null))return false;
        static bool Rate(double? v)=>v==null||double.IsFinite(v.Value)&&v is >0 and <=1_000_000;
        return Rate(r.Mean)&&Rate(r.Low1)&&Rate(r.Low01)&&Rate(r.MaxWindow)&&
            (r.Frames>=300)==r.Low1.HasValue&&(r.Frames>=5000)==r.Low01.HasValue &&
            !(r.Low1>r.Mean*(1+1e-9)) && !(r.Low01>r.Low1*(1+1e-9));
    }
    internal static string Csv(LongFrameReceipt? r){
        static string Num(double? x)=>x?.ToString("0.######",CultureInfo.InvariantCulture)??"";
        if(r==null)return ",,,,,,,,";
        return string.Join(",",r.Frames,Num(r.Seconds),Num(r.Mean),Num(r.Low1),Num(r.Low01),Num(r.MaxWindow),r.Excluded,r.End,r.ObservedPrefix?"1":"0");
    }
}
public sealed partial class GameLibraryStore{
    private sealed record LongJournal(int Schema,LongFrameReceipt[] Windows);
    private string LongPath=>Path.Combine(Path.GetDirectoryName(path)!,"gaming-hub-profile-frames-v1.json");
    private static bool ValidLong(LongFrameReceipt[]? rows)=>rows!=null&&rows.Length<=GameLibraryData.HistoryLimit&&
        rows.All(LongFrameReceipt.Valid)&&rows.Select(x=>x.Session).Distinct().Count()==rows.Length;
    internal LongFrameReceipt[] ReadLongFrames(){
        WallpaperLibrary.RequireLocal(LongPath,false);
        try{
            using var f=File.OpenRead(LongPath);if(f.Length is <=0 or >FileLimit)throw new InvalidDataException("long history size");
            var d=JsonSerializer.Deserialize<LongJournal>(f,ReadJournal);
            if(d is not {Schema:1}||!ValidLong(d.Windows))throw new InvalidDataException("long history schema");
            return d.Windows;
        }catch(FileNotFoundException){return [];}catch(DirectoryNotFoundException){return [];}
    }
    // Same local atomic replace as the established Hub history. A sidecar is optional on upgrades.
    // Unknown/corrupt formats are never replaced. Future schemas need a distinct migration.
    internal LongFrameReceipt[] ReconcileLongFrames(LongFrameReceipt[] add,HubRecord[] keep,HubRecord[]? expectedHistory=null){
        if(!ValidHub(keep)||!ValidLong(add))throw new InvalidDataException("invalid long history request");
        using var owner=LockWorker("gaming-hub-profile-frames-v1.lock");
        var expected=expectedHistory??keep;
        if(!ValidHub(expected)||!LoadHubHistory().SequenceEqual(expected)||keep.Any(r=>!expected.Contains(r)))
            throw new IOException("confirmed session history changed");
        var old=ReadLongFrames();var wanted=keep.Select(x=>x.Id).ToHashSet();
        if(add.Any(r=>!wanted.Contains(r.Session)))throw new InvalidDataException("unconfirmed long session");
        var next=old.ToDictionary(x=>x.Session);
        foreach(var r in add){
            if(next.TryGetValue(r.Session,out var prev)&&prev!=r)throw new InvalidDataException("conflicting second long receipt");
            next[r.Session]=r;
        }
        var rows=keep.Where(x=>next.ContainsKey(x.Id)).Select(x=>next[x.Id]).ToArray();
        if(!old.SequenceEqual(rows))WriteAtomic(LongPath,JsonSerializer.SerializeToUtf8Bytes(new LongJournal(1,rows)));
        return rows;
    }
}
