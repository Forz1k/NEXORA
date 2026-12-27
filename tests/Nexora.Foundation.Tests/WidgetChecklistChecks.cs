using Nexora.Core;
using System.Text.Json;

internal static class WidgetChecklistChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Optional local checklist preserves legacy board, task identities, state and geometry through reload",Lifecycle),
        ("Checklist rejects corrupt, mixed, duplicate, over-limit and unknown payloads without overwriting",Invalid),
        ("Checklist structural snapshots detect changed task content and support geometry-only template undo",Snapshots)
    ];
    private static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    private static WidgetTile Tile(WidgetChecklist data)=>new(Guid.NewGuid(),"checklist",0,10,12,5,Checklist:data);
    private static void Lifecycle(string dir)
    {
        var store=new WidgetBoardStore(dir);
        var note=new WidgetTile(Guid.NewGuid(),"note",0,2,12,4,"note");
        var legacy=new WidgetBoard(1,[note]);store.Save(legacy);
        var path=Path.Combine(dir,"widget-board.json");
        var oldBytes=File.ReadAllBytes(path);
        Check(store.Load().Tiles.SequenceEqual(legacy.Tiles) && !File.ReadAllText(path).Contains("Checklist") &&
            oldBytes.SequenceEqual(File.ReadAllBytes(path)),"no forced migration");
        var a=WidgetChecklist.Empty.Add("  Утро 😀  ")!;var id=a.Items.Single().Id;
        Check(a.Items.Single().Text=="Утро 😀"&&!a.Items.Single().Completed,"normalized input");
        var tile=Tile(a);store.Save(new(1,[note,tile]));
        var loaded=new WidgetBoardStore(dir).Load();
        Check(loaded.Tiles.SequenceEqual([note,tile]),"legacy note and exact task reload");
        var done=loaded.Tiles[1].Checklist!.Toggle(id)!;
        Check(done.Items.Single().Completed&&!a.Items.Single().Completed,"immutable completion");
        var undone=done.Toggle(id)!;
        Check(undone.Equals(a)&&undone.GetHashCode()==a.GetHashCode(),"reopen stable ID");
        var b=done.Add("Next")!;
        store.Save(new(1,[note,tile with{Checklist=b}]));
        var removed=new WidgetBoardStore(dir).Load().Tiles[1].Checklist!.Remove(id)!;
        store.Save(new(1,[note,tile with{Checklist=removed}]));
        Check(store.Load().Tiles[1].Checklist!.Items.Single().Text=="Next"&&
            removed.Remove(id) is null && removed.Toggle(id) is null && removed.Items.Count==1,"only selected existing item removed");
        Check(WidgetChecklist.Empty.Items.Count==0,"empty singleton mutated");
    }
    private static void Invalid(string dir)
    {
        var store=new WidgetBoardStore(dir);
        var path=Path.Combine(dir,"widget-board.json");
        var valid=WidgetChecklist.Empty.Add("First")!;
        var tile=Tile(valid);var board=new WidgetBoard(1,[tile]);
        store.Save(board);byte[] original=File.ReadAllBytes(path);
        void Refuse(Action action)
        {try{action();}catch(Exception e)when(e is JsonException or InvalidDataException){return;}throw new InvalidOperationException("Accepted invalid checklist.");}
        Refuse(()=>store.Save(new(1,[tile with{Checklist=null}])));
        Refuse(()=>store.Save(new(1,[tile with{Kind="note",Note="x"}])));
        Refuse(()=>store.Save(new(1,[tile with{Note="mixed"}])));
        Check(original.SequenceEqual(File.ReadAllBytes(path)),"invalid write replaced board");
        var full=valid;
        for(int i=1;i<WidgetChecklist.MaximumItems;i++)full=full.Add("Line "+i)!;
        Check(full.Items.Count==12&&full.Add("13")==null&&valid.Add("   ")==null&&valid.Add("abc\ndef")==null&&
            valid.Add(new string('x',161))==null&&valid.Add("\ud800")==null,"task bounds");
        var duplicate=valid.Items[0];
        Refuse(()=>new WidgetChecklist([duplicate,duplicate]));
        Refuse(()=>new WidgetChecklist([new(Guid.Empty,"x",false)]));
        foreach(var json in new[]{
            "{\"Items\":null}", "{\"Items\":[null]}", "{\"Items\":[{\"Id\":\"00000000-0000-0000-0000-000000000000\",\"Text\":\"x\",\"Completed\":true}]}",
            "{\"Items\":[],\"Command\":\"noop\"}"})
        {
            string damaged=System.Text.Encoding.UTF8.GetString(original).Replace(JsonSerializer.Serialize(valid),json);
            Check(damaged!=System.Text.Encoding.UTF8.GetString(original),"fixture not patched");
            File.WriteAllText(path,damaged);
            var damagedBytes=File.ReadAllBytes(path);
            Refuse(()=>store.Load());Refuse(()=>store.Save(board));
            Check(damagedBytes.SequenceEqual(File.ReadAllBytes(path)),"corrupt file rewritten");
            File.WriteAllBytes(path,original);
        }
    }
    private static void Snapshots(string dir)
    {
        var store=new WidgetBoardStore(dir);var task=WidgetChecklist.Empty.Add("private")!;
        var tile=Tile(task);var old=new WidgetBoard(1,[tile]);store.Save(old);
        Check(store.Load().Tiles.SequenceEqual(old.Tiles),"loaded snapshot uses structural equality");
        var moved=tile with{Row=20,Checklist=null};
        var layout=WidgetLayout.ApplyTemplate(old,[moved]);
        Check(layout.Tiles.Single().Checklist==task&&layout.Tiles.Single().Row==20,"geometry only");
        var newTask=task.Toggle(task.Items[0].Id)!;
        var changed=new WidgetBoard(1,[layout.Tiles.Single() with { Checklist=newTask }]);
        store.Save(changed);
        Check(!store.Load().Tiles.SequenceEqual(layout.Tiles),"same geometry different task state must conflict");
        var restored=WidgetLayout.ApplyTemplate(changed,[tile with {Checklist=null}]);
        Check(restored.Tiles.Single().Row==tile.Row && restored.Tiles.Single().Checklist!.Items.Single().Completed,"undo geometry does not rewind private content");
    }
}
