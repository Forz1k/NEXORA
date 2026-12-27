using Nexora.Core;
using System.Text.Json;

internal static class DesktopTaskProgressChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Desktop task progress uses only bounded opt-in count snapshots, exact layout and explicit revoke",Publication),
        ("Task progress rejects invalid values, unknown JSON, wrong paths and unavailable layouts",Invalid),
        ("Task progress uses existing cadence with stale/clock expiry, no synthetic current values",Cadence)
    ];
    private static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    private static byte[] Setup(string dir)
    {
        Directory.CreateDirectory(dir);
        DesktopWidgetPlacement[] rows=[new("tasks","QA",0,10,80),new("tasks","QA",100,80,Slot:1)];
        Check(DesktopWidgetLayout.IsValid(rows)&&DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(rows)).SequenceEqual(rows),"typed optional kind");
        byte[] bytes=DesktopTaskProgressStore.LayoutBytes(rows);
        Check(!DesktopWidgetRollback.IsV19Readable(bytes),"wrong old rollback acceptance");
        File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),bytes);return bytes;
    }
    private static void Publication(string dir)
    {
        var layout=Setup(dir);var store=new DesktopTaskProgressStore(dir);
        var path=Path.Combine(dir,DesktopTaskProgressStore.FileName);
        Check(store.ReadForLayout(layout).Status==TaskProgressStatus.Missing&&!File.Exists(path),"read created file");
        store.Publish(layout,2,7,10000,3000);
        var data=store.ReadForLayout(layout).Data!;
        Check(data is {Completed:2,Total:7}&&!Directory.Exists(Path.Combine(dir,"widgets")),"worker must not read board");
        using var json=JsonDocument.Parse(File.ReadAllBytes(path));
        Check(json.RootElement.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(new[]{"Completed","IssuedTick","IssuedUnixMs","LayoutSha256","Schema","Total"}),"unexpected serialized field");
        File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),"[]"u8.ToArray());
        Check(store.ReadForLayout(layout).Status==TaskProgressStatus.Stale,"changed layout");
        store.Revoke();File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),layout);
        Check(store.ReadForLayout(layout).Status==TaskProgressStatus.Missing,"old hash replay after revoke");
        store.Publish(layout,0,0,11000,4000);
        Check(store.ReadForLayout(layout).Data is {Total:0,Completed:0},"empty valid checklist aggregate");
    }
    private static void Invalid(string dir)
    {
        var layout=Setup(dir);var store=new DesktopTaskProgressStore(dir);
        string file=Path.Combine(dir,DesktopTaskProgressStore.FileName);store.Publish(layout,1,1,10000,3000);
        byte[] old=File.ReadAllBytes(file);
        void Refuse(Action write){try{write();}catch(Exception ex) when(ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException){return;}throw new InvalidOperationException("Accepted invalid snapshot.");}
        Refuse(()=>store.Publish(layout,2,1,10000,3000));Refuse(()=>store.Publish(layout,-1,1,10000,3000));
        Refuse(()=>store.Publish(layout,0,13,10000,3000));Refuse(()=>store.Publish(layout,0,1,-1,3000));
        Check(old.SequenceEqual(File.ReadAllBytes(file)),"invalid publication rewrote old bytes");
        foreach(string value in new[]{"{}","{\"Schema\":1,\"Note\":\"not allowed\"}","{","[]",new string('x',513)})
        {File.WriteAllText(file,value);Check(store.ReadForLayout(layout).Status==TaskProgressStatus.Unavailable,"invalid data presented");}
        File.Delete(file);Directory.CreateDirectory(file);Check(store.ReadForLayout(layout).Status==TaskProgressStatus.Unavailable,"directory presented");
        Refuse(()=>store.Publish(layout,1,1,10000,3000));Check(Directory.Exists(file),"occupied path replaced");
    }
    private static void Cadence(string dir)
    {
        var layout=Setup(dir);var store=new DesktopTaskProgressStore(dir);long utc=1_780_000_000_000,tick=50_000;
        store.Publish(layout,3,5,utc,tick);
        var p=new DesktopTaskProgressPoller(()=>store.ReadForLayout(layout));
        Check(p.Observe(utc,tick).Labels().Value=="3 / 5"&&p.Reads==1,"actual count snapshot");
        for(int i=1;i<5000;i+=1000)Check(p.Observe(utc+i,tick+i).Status==TaskProgressStatus.Snapshot,"premature expiry");
        Check(p.Reads==1,"per-tick disk access");
        store.Revoke();Check(p.Observe(utc+5000,tick+5000).Status==TaskProgressStatus.Missing&&p.Reads==2,"revocation at next read");
        store.Publish(layout,3,5,utc+5001,tick+5001);utc+=5001;tick+=5001;
        Check(p.Observe(utc+5000,tick+5000).Status==TaskProgressStatus.Snapshot,"explicit republish");
        Check(p.Observe(utc+300000,tick+300000).Status==TaskProgressStatus.Stale,"exact expiry");
        Check(store.ReadForLayout(layout).At(utc-1,tick).Status==TaskProgressStatus.Stale&&
            store.ReadForLayout(layout).At(utc+1,tick-1).Status==TaskProgressStatus.Stale&&
            store.ReadForLayout(layout).At(utc+60_000,tick).Status==TaskProgressStatus.Stale,"clock discontinuity");
    }
}
