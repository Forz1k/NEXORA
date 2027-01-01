using System.Text.Json;
namespace Nexora.Core;
public sealed partial class GameLibraryStore
{
    private sealed record MarkRow(Guid Window,int ConfirmedEndMs,HubFrameMark[] Events);
    private sealed record MarkDocument(int Schema,MarkRow[] Windows);
    private string MarkerPath=>Path.Combine(Path.GetDirectoryName(path)!,"gaming-hub-frame-events-v1.json");
    private MarkRow[] ReadMarks()
    {
        var file=MarkerPath;WallpaperLibrary.RequireLocal(file,false);
        try{
            using var f=File.OpenRead(file);if(f.Length is <=0 or >FileLimit)throw new InvalidDataException("Event timeline length");
            var d=JsonSerializer.Deserialize<MarkDocument>(f,ReadJournal);
            if(d is not {Schema:1,Windows:not null}||d.Windows.Length>GameLibraryData.HistoryLimit*HubFrameAnalysis.PerSession||
                d.Windows.Any(w=>w is null||w.Window==Guid.Empty||w.ConfirmedEndMs is <0 or >60000||w.Events==null||!HubFrameAnalysis.ValidMarks(w.Events))||
                d.Windows.Select(w=>w.Window).Distinct().Count()!=d.Windows.Length)throw new InvalidDataException("Event timeline schema");
            return d.Windows;
        }catch(FileNotFoundException){return [];}catch(DirectoryNotFoundException){return [];}
    }
    private HubFrameReport[] WithMarks(HubFrameReport[] rows)
    {
        // Old reports remain readable; damaged optional metadata can never manufacture an event.
        Dictionary<Guid,MarkRow> map;
        try{map=ReadMarks().ToDictionary(x=>x.Window,x=>x);}
        catch(Exception e)when(e is InvalidDataException or IOException or UnauthorizedAccessException or JsonException){return rows;}
        return rows.Select(r=>r with{Windows=r.Windows.Select(w=>map.TryGetValue(w.Key,out var m)&&HubFrameAnalysis.CoherentMarks(w,m.Events,m.ConfirmedEndMs)?w with{Marks=m.Events,ObservedEndMs=m.ConfirmedEndMs}:w).ToArray()}).ToArray();
    }
    private void SaveMarks(HubFrameReport[] rows)
    {
        var prior=ReadMarks();var old=prior.ToDictionary(x=>x.Window,x=>x);
        var next=rows.SelectMany(r=>r.Windows).Select(w=>w.Marks!=null&&w.ObservedEndMs is {} end?new MarkRow(w.Key,end,w.Marks):
                old.TryGetValue(w.Key,out var m)&&HubFrameAnalysis.CoherentMarks(w,m.Events,m.ConfirmedEndMs)?m:null)
            .OfType<MarkRow>().ToArray();
        if(next.Length==0&&prior.Length==0)return;
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new MarkDocument(1,next));if(bytes.Length>FileLimit)throw new InvalidDataException("Timeline storage bound");
        WriteAtomic(MarkerPath,bytes);
    }
}
