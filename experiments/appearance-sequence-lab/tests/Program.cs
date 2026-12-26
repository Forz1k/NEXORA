using System.Text;
using Nexora.Core;

var initial = new Preferences { Theme="Light", Accent="#223344", ReduceMotion=true };
var expected = new Preferences { Theme="Dark", Accent="#AABBCC", ReduceMotion=false };
AppearanceSequence sequence = AppearanceSequence.Create("Lab",[AppearanceStep.Parse("preset","games"), AppearanceStep.Parse("accent","#aabbcc"), AppearanceStep.Parse("motion","normal")])!;
var cases = new (string Name,Action Run)[] {
    ("Ordered real preset and partial operations",()=> {
        var p=sequence.Preview(initial); Equal(initial,p.Before); Equal(expected,p.After);
        Equal(ModePresetCatalog.Find("games")!.PreviewOn(initial),p.Stages[0].Result);
        Equal(new Preferences {Theme="Dark",Accent="#AABBCC",ReduceMotion=true},p.Stages[1].Result);
        Equal(expected,p.Stages[2].Result);
        var overwritten=AppearanceSequence.Create("Order",[AppearanceStep.Parse("theme","Dark"),AppearanceStep.Parse("preset","work")])!;
        Equal(ModePresetCatalog.Find("work")!.PreviewOn(initial),overwritten.Preview(initial).After);
    }),
    ("Import export and normalized accent",()=> {
        var imported=AppearanceSequence.Import(sequence.Export())!;
        Equal(sequence.Name,imported.Name); Equal(expected,imported.Preview(initial).After);
        Equal(true,sequence.Export().SequenceEqual(imported.Export()));
    }),
    ("Immutable sequence and preview",()=> {
        AppearanceStep?[] source=[AppearanceStep.Parse("theme","Dark")];
        var immutable=AppearanceSequence.Create("One",source)!; source[0]=AppearanceStep.Parse("theme","System");
        Equal("Dark",immutable.Preview(initial).After.Theme);
        Throws<NotSupportedException>(()=>((IList<AppearanceStep>)immutable.Steps)[0]=source[0]!);
        Throws<NotSupportedException>(()=>((IList<Stage>)immutable.Preview(initial).Stages).Clear());
    }),
    ("Invalid names and bounded steps",()=> {
        foreach(string name in new[]{""," padded ","x\n","x\u202e",new string('x',49),"\uD800"})
            Equal<AppearanceSequence?>(null,AppearanceSequence.Create(name,[AppearanceStep.Parse("theme","Dark")]));
        Equal<AppearanceSequence?>(null,AppearanceSequence.Create("Empty",[]));
        Equal<AppearanceSequence?>(null,AppearanceSequence.Create("Many",Enumerable.Repeat(AppearanceStep.Parse("theme","Dark"),9)));
        Equal(8,AppearanceSequence.Create("Max",Enumerable.Repeat(AppearanceStep.Parse("theme","Dark"),8))!.Steps.Count);
    }),
    ("Malformed hostile JSON denied",()=> {
        foreach(string bad in new[]{
            "{}", "null", "[]", "{\"schema\":2,\"name\":\"X\",\"steps\":[{\"kind\":\"theme\",\"value\":\"Dark\"}]}",
            "{\"schema\":1,\"schema\":1,\"name\":\"X\",\"steps\":[]}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"theme\",\"kind\":\"accent\",\"value\":\"#123456\"}]}",
            "{\"Schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"theme\",\"value\":\"Dark\"}]}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"shell\",\"value\":\"cmd\"}]}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"preset\",\"value\":\"../secret\"}]}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"theme\",\"value\":\"Dark\",\"path\":\"test\"}]}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"motion\",\"value\":\"run\"}]}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"accent\",\"value\":\"#zzzzzz\"}]}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"theme\"}]}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[null]}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"theme\",\"value\":\"Dark\"}],\"approved\":true}",
            "{\"schema\":1,\"name\":\"X\",\"steps\":[{\"kind\":\"theme\",\"value\":false}]}",new string(' ',4097)})
            Equal<AppearanceSequence?>(null,AppearanceSequence.Import(Encoding.UTF8.GetBytes(bad)));
        Equal<AppearanceSequence?>(null,AppearanceSequence.Import([0xff,0xff]));
    }),
    ("Explicit consent and pure preview",()=> WithFixture((store,s,_)=> {
        var before=File.ReadAllBytes(store.FilePath); var p=Offer(s,sequence);
        Equal(true,before.SequenceEqual(File.ReadAllBytes(store.FilePath))); Equal(false,File.Exists(store.FilePath+".bak"));
        Equal(SessionOutcome.Cancelled,s.Commit(p,false,default)); Equal(initial,store.Load().Value);
        Equal(SessionOutcome.NotAuthorized,s.Commit(p,true,default));
    })),
    ("External preview cannot authorize write",()=>WithFixture((store,s,_)=> {
        var forged=sequence.Preview(initial); Offer(s,sequence);
        Equal(SessionOutcome.NotAuthorized,s.Commit(forged,true,default)); Equal(initial,store.Load().Value);
    })),
    ("No preview denies operation",()=>WithFixture((store,s,_)=> {
        Equal(SessionOutcome.NotAuthorized,s.Commit(null,true,default)); Equal(initial,store.Load().Value);
    })),
    ("Expired approval is not reusable",()=>WithFixture((store,s,clock)=> {
        var p=Offer(s,sequence); clock.Now+=60_000;
        Equal(SessionOutcome.Expired,s.Commit(p,true,default)); Equal(initial,store.Load().Value);
        Equal(SessionOutcome.NotAuthorized,s.Commit(p,true,default));
    })),
    ("Regressing approval clock denied",()=>WithFixture((store,s,clock)=> {
        var p=Offer(s,sequence);clock.Now--;
        Equal(SessionOutcome.Expired,s.Commit(p,true,default)); Equal(initial,store.Load().Value);
    })),
    ("One real CAS write and one real rollback",()=>WithFixture((store,s,_)=> {
        var before=File.ReadAllBytes(store.FilePath); var p=Offer(s,sequence);
        Equal(SessionOutcome.Saved,s.Commit(p,true,default)); Equal(expected,store.Load().Value);
        Equal(true,before.SequenceEqual(File.ReadAllBytes(store.FilePath+".bak")));
        Equal(SessionOutcome.NotAuthorized,s.Commit(p,true,default));
        Equal(SessionOutcome.Restored,s.Restore(true,default)); Equal(initial,store.Load().Value);
        Equal(true,before.SequenceEqual(File.ReadAllBytes(store.FilePath)));
        Equal(SessionOutcome.NotAuthorized,s.Restore(true,default));
    })),
    ("No-op writes nothing",()=>WithFixture((store,s,_)=> {
        var unchanged=AppearanceSequence.Create("Noop",[AppearanceStep.Parse("theme","Light")])!;
        var before=File.ReadAllBytes(store.FilePath); Equal(SessionOutcome.Unchanged,s.Commit(Offer(s,unchanged),true,default));
        Equal(true,before.SequenceEqual(File.ReadAllBytes(store.FilePath))); Equal(false,File.Exists(store.FilePath+".bak"));
    })),
    ("Preview drift preserves newer values",()=>WithFixture((store,s,_)=> {
        var p=Offer(s,sequence); var newer=initial with { Accent="#654321" }; store.Save(newer);
        var before=File.ReadAllBytes(store.FilePath); Equal(SessionOutcome.Conflict,s.Commit(p,true,default));
        Equal(newer,store.Load().Value); Equal(true,before.SequenceEqual(File.ReadAllBytes(store.FilePath)));
    })),
    ("Rollback conflict preserves newer values and is not retried",()=>WithFixture((store,s,_)=> {
        Equal(SessionOutcome.Saved,s.Commit(Offer(s,sequence),true,default));
        var newer=expected with { Theme="System" }; store.Save(newer); var before=File.ReadAllBytes(store.FilePath);
        Equal(SessionOutcome.Conflict,s.Restore(true,default)); Equal(true,before.SequenceEqual(File.ReadAllBytes(store.FilePath)));
        Equal(SessionOutcome.NotAuthorized,s.Restore(true,default)); Equal(newer,store.Load().Value);
    })),
    ("Future or corrupt profile not overwritten",()=>WithFixture((store,s,_)=> {
        var p=Offer(s,sequence); var future="{\"schema\":99}"u8.ToArray(); File.WriteAllBytes(store.FilePath,future);
        Equal(SessionOutcome.Unavailable,s.Commit(p,true,default)); Equal(true,future.SequenceEqual(File.ReadAllBytes(store.FilePath)));
    })),
    ("Rollback does not overwrite corrupt current data",()=>WithFixture((store,s,_)=> {
        Equal(SessionOutcome.Saved,s.Commit(Offer(s,sequence),true,default)); var damaged="{broken"u8.ToArray();
        File.WriteAllBytes(store.FilePath,damaged); Equal(SessionOutcome.Unavailable,s.Restore(true,default));
        Equal(true,damaged.SequenceEqual(File.ReadAllBytes(store.FilePath)));
    })),
    ("Missing nonempty profile not recreated",()=>WithFixture((store,s,_)=> {
        var p=Offer(s,sequence); File.Delete(store.FilePath);
        Equal(SessionOutcome.Unavailable,s.Commit(p,true,default)); Equal(false,File.Exists(store.FilePath));
    })),
    ("Cancellation prior to apply",()=>WithFixture((store,s,_)=> {
        var p=Offer(s,sequence); using var cts=new CancellationTokenSource();cts.Cancel();
        Equal(SessionOutcome.Cancelled,s.Commit(p,true,cts.Token)); Equal(initial,store.Load().Value);
    })),
    ("Cancellation prior to undo does not erase applied state",()=>WithFixture((store,s,_)=> {
        Equal(SessionOutcome.Saved,s.Commit(Offer(s,sequence),true,default));using var cts=new CancellationTokenSource();cts.Cancel();
        Equal(SessionOutcome.Cancelled,s.Restore(true,cts.Token));Equal(expected,store.Load().Value);
        Equal(SessionOutcome.NotAuthorized,s.Restore(true,default));
    })),
    ("Concurrent consent consumed once",()=>WithFixture((store,s,_)=> {
        var p=Offer(s,sequence); var results=new SessionOutcome[32]; Parallel.For(0,results.Length,i=>results[i]=s.Commit(p,true,default));
        Equal(1,results.Count(x=>x==SessionOutcome.Saved));Equal(31,results.Count(x=>x==SessionOutcome.NotAuthorized));
        Equal(expected,store.Load().Value);Equal(16,s.History.Length);
    })),
    ("Strict selected-file import and non-overwriting export",()=>WithFixture((store,s,_)=> {
        string path=Path.Combine(store.DirectoryPath,"a"+AppearanceSequenceFiles.Extension);
        try {
            Equal(true,AppearanceSequenceFiles.ExportNew(path,sequence));var bytes=File.ReadAllBytes(path);
            Equal(expected,AppearanceSequenceFiles.Import(path)!.Preview(initial).After);
            Equal(false,AppearanceSequenceFiles.ExportNew(path,sequence));Equal(true,bytes.SequenceEqual(File.ReadAllBytes(path)));
            Equal(false,AppearanceSequenceFiles.ExportNew(Path.Combine(store.DirectoryPath,"settings.json"),sequence));
            Equal<AppearanceSequence?>(null,AppearanceSequenceFiles.Import("relative.nexora-sequence.json"));
            File.WriteAllBytes(path,new byte[AppearanceSequence.MaximumBytes+1]); Equal<AppearanceSequence?>(null,AppearanceSequenceFiles.Import(path));
        } finally {File.Delete(path);}
    })),
    ("Product session may initialize truly default appearance, with semantic undo",()=>WithFixture((store,s,clock)=> {
        File.Delete(store.FilePath);
        Equal(SettingsStatus.Default,store.Load().Status);
        // The lab still denies missing profiles by default; only the trusted WPF path opts in.
        Equal(SessionOutcome.Unavailable,s.Preview(sequence,out _));
        var ui=new AppearanceSession(store,clock,permitInitialDefault:true);var p=Offer(ui,sequence);
        Equal(new Preferences(),p.Before);Equal(SessionOutcome.Saved,ui.Commit(p,true,default));Equal(expected,store.Load().Value);
        Equal(SessionOutcome.Restored,ui.Restore(true,default));Equal(new Preferences(),store.Load().Value);
    })),
    ("Default-to-loaded generation after preview is blocked even at same values",()=>WithFixture((store,s,clock)=> {
        File.Delete(store.FilePath);var ui=new AppearanceSession(store,clock,permitInitialDefault:true);var p=Offer(ui,sequence);
        store.Save(new Preferences());var changed=File.ReadAllBytes(store.FilePath);
        Equal(SessionOutcome.Unavailable,ui.Commit(p,true,default));Equal(true,changed.SequenceEqual(File.ReadAllBytes(store.FilePath)));
    })),
    ("Status-only bounded history",()=>WithFixture((store,s,_)=> {
        var p=Offer(s,sequence); Equal(SessionOutcome.Saved,s.Commit(p,true,default)); Equal(SessionOutcome.Restored,s.Restore(true,default));
        Equal(true,s.History.Select(x=>x.Outcome).SequenceEqual(new[]{"Previewed","Saved","Restored"}));
        for(int i=0;i<32;i++)s.Commit(p,true,default);
        Equal(16,s.History.Length);Equal(true,s.History.All(x=>x.Outcome=="NotAuthorized"));
    }))
};
foreach(var (name,run) in cases){run();Console.WriteLine("PASS: "+name);}Console.WriteLine($"PASS {cases.Length}/{cases.Length}");

void WithFixture(Action<SettingsStore,AppearanceSession,ManualClock> run)
{
    string root=Directory.CreateTempSubdirectory("nexora-appearance-unit-").FullName;
    try { var store=new SettingsStore(root);store.Save(initial);var clock=new ManualClock();run(store,new AppearanceSession(store,clock),clock); }
    finally { foreach(string name in new[]{"settings.json","settings.json.bak","settings.json.damaged"}) File.Delete(Path.Combine(root,name));Directory.Delete(root); }
}
static AppearancePreview Offer(AppearanceSession session, AppearanceSequence sequence)
{ Equal(SessionOutcome.Previewed,session.Preview(sequence,out var p));return p!; }
static void Equal<T>(T expected,T actual)
{ if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new Exception($"Expected {expected}; observed {actual}"); }
static void Throws<T>(Action action) where T:Exception
{ try{action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name); }
sealed class ManualClock:TimeProvider
{
    public long Now=1000;
    public override long TimestampFrequency=>1000;
    public override long GetTimestamp()=>Now;
    public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UnixEpoch.AddMilliseconds(Now);
}
