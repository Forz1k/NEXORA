using System.Text.Json;
namespace Nexora.Core;
internal sealed record GameScopeReceipt(Guid Session,Guid Scope);
internal sealed record ComparableWindows(double Current,double Previous,double Seconds,double EarlierSeconds)
{
    internal double DifferencePct=>100d*(Current/Previous-1d);
}
internal static class GamingSessionComparison{
    internal static ComparableWindows? Compare(HubRecord now,HubRecord then,GameScopeReceipt[] receipts,HubFrameReport a,HubFrameReport b,bool sameConditions){
        Guid? id=receipts.FirstOrDefault(x=>x.Session==now.Id)?.Scope;
        if(!sameConditions||id==null||id==Guid.Empty||receipts.Count(x=>x.Session==now.Id)!=1||
           receipts.Count(x=>x.Session==then.Id)!=1||receipts.First(x=>x.Session==then.Id).Scope!=id||now.Id==then.Id||
           now.StartUtc<=then.StartUtc||a.Session!=now.Id||b.Session!=then.Id||a.Windows.Length!=b.Windows.Length)return null;
        static (double Fps,double Seconds)? Qualified(HubRecord row,HubFrameReport r){
            if(row.End!=HubEnd.NoLongerRunning||row.ElapsedSeconds<20||row.ForegroundSeconds<.8*row.ElapsedSeconds||
                r.Windows.Length is <1 or >HubFrameAnalysis.PerSession)return null;
            // Each interval must fit inside the observed session and not overlap another capture.
            double previousEnd=0;
            foreach(var w in r.Windows.OrderBy(w=>w.EndUtc)){
                double end=(w.EndUtc-row.StartUtc).TotalSeconds;
                if(!double.IsFinite(w.Seconds)||w.Seconds is <10 or >35||w.Frames<300||w.Excluded<0||
                    w.Excluded>.05*((double)w.Frames+w.Excluded)||end-w.Seconds+1e-6<previousEnd||end>row.ElapsedSeconds+1d)return null;
                previousEnd=end;
            }
            var v=HubFrameAnalysis.Weighted(r.Windows);
            return v.Item2>=.80*row.ElapsedSeconds&&v.Item2<=row.ElapsedSeconds+1&&v.Item1>0&&double.IsFinite(v.Item1)?v:null;
        }
        var x=Qualified(now,a);var y=Qualified(then,b);
        return x is {} u && y is {} v && Math.Min(u.Seconds,v.Seconds)>=.9*Math.Max(u.Seconds,v.Seconds)?
            new(u.Fps,v.Fps,u.Seconds,v.Seconds):null;
    }
}
public sealed partial class GameLibraryStore{
    private sealed record ScopeIndex(int Schema,GameScopeReceipt[] Rows);
    private string ScopePath=>Path.Combine(Path.GetDirectoryName(path)!,"gaming-hub-comparison-v1.json");
    internal GameScopeReceipt[] LoadComparisonScopes(){
        WallpaperLibrary.RequireLocal(ScopePath,false);
        try{
            using var f=File.OpenRead(ScopePath);
            if(f.Length is <=0 or >FileLimit)throw new InvalidDataException("comparison size");
            var d=JsonSerializer.Deserialize<ScopeIndex>(f,ReadJournal);
            if(d is not {Schema:1}||d.Rows==null||d.Rows.Length>GameLibraryData.HistoryLimit||
                d.Rows.Any(x=>x==null||x.Session==Guid.Empty||x.Scope==Guid.Empty)||
                d.Rows.DistinctBy(x=>x.Session).Count()!=d.Rows.Length)throw new InvalidDataException("comparison data");
            return d.Rows;
        }catch(FileNotFoundException){return [];}catch(DirectoryNotFoundException){return [];}
    }
    internal GameScopeReceipt[] SyncComparisonScopes(HubRecord[] history,IEnumerable<GameScopeReceipt> added){
        var old=LoadComparisonScopes();var keep=history.Select(x=>x.Id).ToHashSet();
        var rows=old.Concat(added).Where(x=>keep.Contains(x.Session)&&x.Scope!=Guid.Empty)
            .GroupBy(x=>x.Session).Where(g=>g.All(x=>x==g.First())).Select(g=>g.First()).ToArray();
        if(!rows.SequenceEqual(old))WriteAtomic(ScopePath,JsonSerializer.SerializeToUtf8Bytes(new ScopeIndex(1,rows)));
        return rows;
    }
}
