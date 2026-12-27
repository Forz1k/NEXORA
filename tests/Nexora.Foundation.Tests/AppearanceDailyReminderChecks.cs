using System.Text;
using System.Text.Json;
using Nexora.Core;

internal static class AppearanceDailyReminderChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Daily appearance schedule preserves old catalog until explicit opt-in and bounds schema-2 metadata",Persistence),
        ("Daily appearance schedule skips invalid/ambiguous DST dates and fences zone, lifetime and backwards clock",Calendar),
        ("Daily date claim is exact, durable, one-time and conflict-safe across concurrent sessions/restart",Claim),
        ("Daily date consumption and existing one-shot preview never alter preferences, skip missed days or revive on clock changes",Lifecycle),
        ("Daily reminder is revoked on catalog mutation and fail-closed on uncertain publication",Conflicts)
    ];
    private sealed class Clock(DateTimeOffset now):TimeProvider
    {
        internal DateTimeOffset Wall=now; internal long Ticks;
        public override DateTimeOffset GetUtcNow()=>Wall;
        public override long GetTimestamp()=>Ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        internal void Step(TimeSpan span){Wall+=span;Ticks+=span.Ticks;}
    }
    private static readonly DateTimeOffset Start=new(2027,2,3,11,59,59,TimeSpan.Zero);
    private static readonly TimeOnly Noon=new(12,0);
    private static void Check(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);}
    private static (SettingsStore Store,AppearanceSequenceCatalog Catalog,SequenceCatalogSnapshot Legacy,Guid Id) Setup(string dir)
    {
        var store=new SettingsStore(dir);store.Save(new Preferences{Theme="Dark",Accent="#112233"});
        var c=new AppearanceSequenceCatalog(store);
        var saved=c.SaveNew(c.Load()!,AppearanceSequence.Create("Night",[AppearanceStep.Parse("motion","reduce")])!);
        return (store,c,saved.Snapshot!,saved.EntryId!.Value);
    }
    private static string CatalogPath(SettingsStore store)=>Path.Combine(store.DirectoryPath,AppearanceSequenceCatalog.FileName);
    private static TimeZoneInfo FixtureZone()=>TimeZoneInfo.CreateCustomTimeZone("Fixture",TimeSpan.FromHours(-5),"Fixture","Standard","Daylight",[
        TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2020,1,1),new DateTime(2030,12,31),TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1,1,1,2,0,0),3,2,DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1,1,1,2,0,0),11,1,DayOfWeek.Sunday))]);

    private static void Persistence(string dir)
    {
        var (store,c,legacy,id)=Setup(dir);var path=CatalogPath(store);
        var original=File.ReadAllBytes(path);var prefs=File.ReadAllBytes(store.FilePath);
        Check(c.Load()!.Daily is null&&c.Open(legacy,id).Outcome==CatalogOutcome.Opened&&original.SequenceEqual(File.ReadAllBytes(path)),"legacy read wrote schedule");
        Check(c.EnableDaily(legacy,Guid.NewGuid(),Noon,TimeZoneInfo.Utc,Start).Outcome==CatalogOutcome.Invalid&&
            c.EnableDaily(legacy,id,new TimeOnly(12,0,1),TimeZoneInfo.Utc,Start).Outcome==CatalogOutcome.Invalid&&
            original.SequenceEqual(File.ReadAllBytes(path)),"bad opt-in wrote");
        var enabled=c.EnableDaily(legacy,id,Noon,TimeZoneInfo.Utc,Start);
        Check(enabled.Outcome==CatalogOutcome.Saved&&enabled.Snapshot?.Daily is {Suspended:false},"explicit rule not saved");
        var bytes=File.ReadAllBytes(path);
        var loaded=new AppearanceSequenceCatalog(new SettingsStore(dir)).Load()!;
        Check(loaded.Daily==enabled.Snapshot!.Daily&&loaded.Entries.Count==1&&loaded.Entries[0].Id==id&&
            loaded.Entries[0].Sequence.Export().SequenceEqual(legacy.Entries[0].Sequence.Export()),"restart altered rule or typed sequence");
        using var wire=JsonDocument.Parse(bytes);
        var obj=wire.RootElement;
        string[] fields=["ruleId","entryId","minuteOfDay","zoneId","createdUtc","startedOn","endsBefore","consumedThrough","suspended"];
        Check(obj.GetProperty("schema").GetInt32()==2&&
            obj.GetProperty("daily").EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(fields.Order())&&
            !obj.GetProperty("daily").GetRawText().Contains("Night",StringComparison.Ordinal),"unexpected stored private/duplicate content");
        Check(c.EnableDaily(loaded,id,Noon,TimeZoneInfo.Utc,Start).Outcome==CatalogOutcome.Invalid&&
            bytes.SequenceEqual(File.ReadAllBytes(path)),"implicit replace");
        string valid=Encoding.UTF8.GetString(bytes);
        foreach(var hostile in new[]{
            valid.Replace("\"minuteOfDay\":720","\"minuteOfDay\":1440",StringComparison.Ordinal),
            valid.Replace("\"minuteOfDay\":720","\"minuteOfDay\":720,\"minuteOfDay\":721",StringComparison.Ordinal),
            valid.Replace("\"suspended\":false","\"suspended\":false,\"shell\":\"arbitrary\"",StringComparison.Ordinal),
            valid.Replace("\"zoneId\":\"UTC\"","\"zoneId\":\"\"",StringComparison.Ordinal),
            valid.Replace("\"zoneId\":\"UTC\"","\"zoneId\":\"UTC\\n\"",StringComparison.Ordinal),
            valid.Replace("\"schema\":2","\"schema\":1",StringComparison.Ordinal),
            valid.Replace(id.ToString(),Guid.Empty.ToString(),StringComparison.Ordinal),
            valid.Replace("\"endsBefore\":\"2027-03-05\"","\"endsBefore\":\"2027-03-06\"",StringComparison.Ordinal)
        })
        {
            Check(hostile!=valid,"negative fixture did not change");
            File.WriteAllText(path,hostile);
            Check(c.Load() is null&&c.RevokeDaily(loaded).Outcome==CatalogOutcome.Unavailable&&File.ReadAllText(path)==hostile,"malformed rule rewritten");
        }
        // Restore only the exact synthetic bytes owned by this test fixture.
        File.WriteAllBytes(path,bytes);
        var revoked=c.RevokeDaily(loaded);
        Check(revoked.Outcome==CatalogOutcome.Saved&&revoked.Snapshot!.Daily is null&&
            revoked.Snapshot.Entries[0].Sequence.Export().SequenceEqual(legacy.Entries[0].Sequence.Export())&&
            File.ReadAllText(path).Contains("\"schema\":1",StringComparison.Ordinal)&&prefs.SequenceEqual(File.ReadAllBytes(store.FilePath)),
            "revoke changed sequence/settings or retained schedule schema");
    }

    private static void Calendar(string dir)
    {
        var zone=FixtureZone();var id=Guid.NewGuid();var twoThirty=new TimeOnly(2,30);
        var now=new DateTimeOffset(2027,3,13,12,0,0,TimeSpan.Zero);
        var spring=DailyAppearanceRule.Create(id,twoThirty,zone,now)!;
        Check(spring.Next(zone,now) is {} first&&first.DateTime==new DateTime(2027,3,15,2,30,0)&&first.Offset==TimeSpan.FromHours(-4),"spring gap not skipped");
        now=new DateTimeOffset(2027,11,6,12,0,0,TimeSpan.Zero);
        var fall=DailyAppearanceRule.Create(id,new TimeOnly(1,30),zone,now)!;
        Check(fall.Next(zone,now) is {} next&&next.DateTime==new DateTime(2027,11,8,1,30,0)&&next.Offset==TimeSpan.FromHours(-5),"ambiguous date not skipped");
        Check(fall.Next(TimeZoneInfo.Utc,now)==null&&fall.Next(zone,now.AddDays(-1))==null&&
            fall.Next(zone,now.AddDays(31))==null,"zone/clock/expiry");
        now=Start.AddMinutes(1);var utc=DailyAppearanceRule.Create(id,Noon,TimeZoneInfo.Utc,now)!;
        Check(utc.Next(TimeZoneInfo.Utc,now)?.DateTime==new DateTime(2027,2,4,12,0,0)&&
            utc.ConsumedThrough==new DateOnly(2027,2,3),"past today should not catch up");
        var midnight=DailyAppearanceRule.Create(id,new TimeOnly(23,59),TimeZoneInfo.Utc,Start)!;
        var due=midnight.Next(TimeZoneInfo.Utc,Start)!.Value;
        Check(midnight.InWindow(due,TimeZoneInfo.Utc,due.AddSeconds(59),false)&&
            !midnight.InWindow(due,TimeZoneInfo.Utc,due.AddMinutes(1),false),"midnight should expire");
    }

    private static void Claim(string dir)
    {
        var (store,c,legacy,id)=Setup(dir);var zone=TimeZoneInfo.Utc;var clock=new Clock(Start);
        var rule=c.EnableDaily(legacy,id,Noon,zone,Start).Snapshot!;
        var first=AppearanceReminder.CreateDaily(rule,zone,clock)!;
        Check(first.State==ReminderState.Waiting&&c.ClaimDaily(rule,first.Due,zone,clock).Outcome==CatalogOutcome.Invalid,"early claim");
        clock.Step(TimeSpan.FromSeconds(1));Check(first.Advance(true)==ReminderState.Ready,"not ready");
        Check(c.ClaimDaily(rule,first.Due.ToOffset(TimeSpan.FromHours(1)),zone,clock).Outcome==CatalogOutcome.Invalid&&
            c.ClaimDaily(rule,first.Due.AddDays(1),zone,clock).Outcome==CatalogOutcome.Invalid,"incorrect offset/date");
        using var start=new ManualResetEventSlim(false);
        var a=Task.Run(()=>{start.Wait();return c.ClaimDaily(rule,first.Due,zone,clock);});
        var b=Task.Run(()=>{start.Wait();return new AppearanceSequenceCatalog(new SettingsStore(dir)).ClaimDaily(rule,first.Due,zone,clock);});
        start.Set();Task.WaitAll(a,b);
        var results=new[]{a.Result,b.Result};
        Check(results.Count(x=>x.Outcome==CatalogOutcome.Saved)==1&&results.Count(x=>x.Outcome is CatalogOutcome.Conflict or CatalogOutcome.Unavailable)==1,"competing window claimed twice");
        var consumed=results.Single(x=>x.Outcome==CatalogOutcome.Saved).Snapshot!;
        Check(first.BindClaim(consumed,zone)&&first.ReadForReview(c,true)?.Id==id&&
            first.MarkReviewed(true)&&first.CheckReviewed(c,true),"exact durable claim did not bind to preview");
        var restart=new AppearanceSequenceCatalog(new SettingsStore(dir));var current=restart.Load()!;
        Check(current.Daily!.ConsumedThrough==new DateOnly(2027,2,3)&&
            restart.ClaimDaily(current,first.Due,zone,clock).Outcome==CatalogOutcome.Invalid,"restart repeats date");
        Check(AppearanceReminder.CreateDaily(current,zone,clock)!.Due==first.Due.AddDays(1),"fresh startup catches up");
        clock.Wall=Start; // same day, earlier than previous offer; durable high-water mark prevents replay
        Check(AppearanceReminder.CreateDaily(current,zone,clock)!.Due==first.Due.AddDays(1),"backwards restart repeats date");
        clock.Wall=first.Due.AddDays(1).AddMinutes(2);
        Check(restart.ClaimDaily(current,first.Due.AddDays(1),zone,clock).Outcome==CatalogOutcome.Invalid&&
            AppearanceReminder.CreateDaily(current,zone,clock)!.Due==first.Due.AddDays(2),"late day claim caught up");
    }

    private static void Lifecycle(string dir)
    {
        var (store,c,legacy,id)=Setup(dir);var bytes=File.ReadAllBytes(store.FilePath);var zone=TimeZoneInfo.Utc;var clock=new Clock(Start);
        var snapshot=c.EnableDaily(legacy,id,Noon,zone,Start).Snapshot!;
        var a=AppearanceReminder.CreateDaily(snapshot,zone,clock)!;
        a.Cancel();clock.Step(TimeSpan.FromSeconds(30));
        Check(a.Advance(true)==ReminderState.Cancelled&&AppearanceReminder.CreateDaily(snapshot,zone,clock)!.Due==a.Due.AddDays(1),"held past time replay");
        a=AppearanceReminder.CreateDaily(snapshot,zone,clock)!;
        clock.Step(a.Due-clock.Wall+AppearanceReminder.Grace);
        Check(a.Advance(true)==ReminderState.Expired&&c.ClaimDaily(snapshot,a.Due,zone,clock).Outcome==CatalogOutcome.Invalid,"stalled missed date offered");
        a=AppearanceReminder.CreateDaily(snapshot,zone,clock)!;clock.Wall-=TimeSpan.FromHours(1);
        Check(a.Advance(true)==ReminderState.ClockChanged&&!a.Live,"clock rollback accepted");
        clock.Wall=a.Due;var suspended=c.SuspendDaily(snapshot);
        Check(suspended.Outcome==CatalogOutcome.Saved&&suspended.Snapshot!.Daily!.Suspended&&
            AppearanceReminder.CreateDaily(suspended.Snapshot,zone,clock) is null&&
            new AppearanceSequenceCatalog(new SettingsStore(dir)).Load()!.Daily!.Suspended&&
            bytes.SequenceEqual(File.ReadAllBytes(store.FilePath)),"suspension/persistence/settings");
    }

    private static void Conflicts(string dir)
    {
        var (store,c,legacy,id)=Setup(dir);var zone=TimeZoneInfo.Utc;var clock=new Clock(Start);
        var s=c.EnableDaily(legacy,id,Noon,zone,Start).Snapshot!;
        Check(c.Rename(s,id,"Night").Outcome==CatalogOutcome.Unchanged&&c.Load()!.Daily==s.Daily,"no-op disarmed valid rule");
        var a=AppearanceReminder.CreateDaily(s,zone,clock)!;clock.Step(TimeSpan.FromSeconds(1));a.Advance(true);
        var consumed=c.ClaimDaily(s,a.Due,zone,clock).Snapshot!;
        Check(a.BindClaim(consumed,zone)&&a.MarkReviewed(true),"claim not reviewed");
        var changed=c.Rename(consumed,id,"Changed").Snapshot!;var back=c.Rename(changed,id,"Night").Snapshot!;
        Check(changed.Daily is null&&back.Daily is null&&!a.CheckReviewed(c,true)&&a.State==ReminderState.CatalogChanged,
            "rename ABA retained old authorization");
        var current=c.EnableDaily(back,id,new TimeOnly(12,1),zone,clock.Wall).Snapshot!;
        Check(c.Remove(current,id).Snapshot!.Daily is null,"removed target schedule");

        var newEntry=c.SaveNew(c.Load()!,AppearanceSequence.Create("Fixture",[AppearanceStep.Parse("motion","normal")])!);
        var pending=c.EnableDaily(newEntry.Snapshot!,newEntry.EntryId!.Value,new TimeOnly(12,1),zone,clock.Wall).Snapshot!;
        var next=AppearanceReminder.CreateDaily(pending,zone,clock)!;clock.Step(next.Due-clock.Wall);
        var priorBytes=File.ReadAllBytes(CatalogPath(store));
        var interrupted=new AppearanceSequenceCatalog(store,(stage,destination,backup)=>
        {
            File.Replace(stage,destination,backup);
            throw new IOException("Synthetic uncertain daily claim publication");
        });
        Check(interrupted.ClaimDaily(pending,next.Due,zone,clock).Outcome==CatalogOutcome.RecoveryRequired&&
            c.Load() is null&&c.ClaimDaily(pending,next.Due,zone,clock).Outcome==CatalogOutcome.RecoveryRequired&&
            File.ReadAllBytes(Path.Combine(dir,AppearanceSequenceCatalog.BackupName)).SequenceEqual(priorBytes)&&
            File.Exists(Path.Combine(dir,AppearanceSequenceCatalog.RecoveryName)),"uncertain claim treated as ready/retried");
    }
}
