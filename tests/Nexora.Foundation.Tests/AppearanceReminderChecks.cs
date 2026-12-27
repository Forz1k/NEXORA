using Nexora.Core;

internal static class AppearanceReminderChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("One-time Studio reminder validates IDs, 24-hour limit, DST ambiguity and timestamp offsets",TimeInput),
        ("Studio reminder never fires early or replays after cancellation, missed time or clock jump",Deadlines),
        ("Reminder reviews exactly one version and never writes settings or revives stale catalog offers",Binding)
    ];
    private sealed class Clock(DateTimeOffset now):TimeProvider
    {
        internal DateTimeOffset Wall=now; internal long Ticks;
        public override DateTimeOffset GetUtcNow()=>Wall;
        public override long GetTimestamp()=>Ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        internal void Step(TimeSpan delta){Wall+=delta;Ticks+=delta.Ticks;}
    }
    private static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    private static (AppearanceSequenceCatalog Catalog,SequenceCatalogSnapshot Initial,Guid Id) Setup(string dir)
    {
        var c=new AppearanceSequenceCatalog(new SettingsStore(dir));
        var s=c.SaveNew(c.Load()!,AppearanceSequence.Create("Night",[AppearanceStep.Parse("motion","reduce")])!);
        return (c,s.Snapshot!,s.EntryId!.Value);
    }
    private static void TimeInput(string dir)
    {
        var (_,s,id)=Setup(dir);var c=new Clock(new DateTimeOffset(2027,3,14,5,0,0,TimeSpan.Zero));var hr=TimeSpan.FromHours(1);
        var zone=TimeZoneInfo.CreateCustomTimeZone("Fixture",TimeSpan.FromHours(-5),"Fixture","Standard","Daylight",[
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2020,1,1),new DateTime(2030,12,31),hr,
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1,1,1,2,0,0),3,2,DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1,1,1,2,0,0),11,1,DayOfWeek.Sunday))]);
        var now=c.Wall.DateTime;
        Check(AppearanceReminder.Create(s,id,now,TimeZoneInfo.Utc,c)==null&&AppearanceReminder.Create(s,id,now.AddDays(1).AddTicks(1),TimeZoneInfo.Utc,c)==null,"horizon");
        Check(AppearanceReminder.Create(s,id,now.AddDays(1),TimeZoneInfo.Utc,c)!=null&&AppearanceReminder.Create(s,Guid.Empty,now.AddHours(1),TimeZoneInfo.Utc,c)==null,"boundary/identity");
        Check(AppearanceReminder.Create(s,id,DateTime.SpecifyKind(now.AddHours(1),DateTimeKind.Utc),zone,c)==null,"only local wall time");
        Check(AppearanceReminder.Create(s,id,new DateTime(2027,3,14,2,30,0),zone,c)==null,"spring gap");
        var pinned=AppearanceReminder.Create(s,id,new DateTime(2027,3,14,3,5,0),zone,c)!;
        Check(pinned.Due.Offset==TimeSpan.FromHours(-4)&&pinned.Due.UtcDateTime.Hour==7,"wrong DST offset");
        c.Wall=new DateTimeOffset(2027,11,7,3,0,0,TimeSpan.Zero);
        Check(AppearanceReminder.Create(s,id,new DateTime(2027,11,7,1,30,0),zone,c)==null,"repeated hour");
    }
    private static void Deadlines(string dir)
    {
        var (_,s,id)=Setup(dir);var clock=new Clock(DateTimeOffset.UnixEpoch);
        AppearanceReminder Arm()=>AppearanceReminder.Create(s,id,clock.Wall.DateTime.AddMinutes(1),TimeZoneInfo.Utc,clock)!;
        var a=Arm();Check(a.NextDelay()==TimeSpan.FromMinutes(1),"no polling needed");
        clock.Wall+=TimeSpan.FromMinutes(1);clock.Ticks+=TimeSpan.FromSeconds(55).Ticks;
        Check(a.Advance(true)==ReminderState.Waiting&&a.NextDelay()==TimeSpan.FromSeconds(5),"wall alone insufficient");
        clock.Ticks+=TimeSpan.FromSeconds(5).Ticks;
        Check(a.Advance(true)==ReminderState.Ready&&a.NextDelay()==TimeSpan.FromMinutes(2),"ready, one grace deadline");
        clock.Step(AppearanceReminder.Grace);Check(a.Advance(true)==ReminderState.Expired&&!a.MarkReviewed(true),"exact missed boundary");
        a=Arm();clock.Step(TimeSpan.FromMinutes(15));Check(a.Advance(true)==ReminderState.Expired,"stall");
        a=Arm();clock.Wall+=TimeSpan.FromHours(2);Check(a.Advance(true)==ReminderState.ClockChanged,"forward jump");
        a=Arm();clock.Wall-=TimeSpan.FromMinutes(1);Check(a.Advance(true)==ReminderState.ClockChanged,"backward jump");
        a=Arm();Check(a.Advance(false)==ReminderState.Cancelled,"blocked lifecycle");clock.Step(TimeSpan.FromMinutes(1));
        Check(a.Advance(true)==ReminderState.Cancelled&&!a.MarkReviewed(true),"no replay");
    }
    private static void Binding(string dir)
    {
        var (catalog,s,id)=Setup(dir);string path=Path.Combine(dir,AppearanceSequenceCatalog.FileName);
        var store=new SettingsStore(dir);store.Save(new Preferences{Accent="#123456"});var prefs=File.ReadAllBytes(store.FilePath);
        var clock=new Clock(DateTimeOffset.UnixEpoch);
        AppearanceReminder Ready(){var a=AppearanceReminder.Create(s,id,clock.Wall.DateTime.AddSeconds(1),TimeZoneInfo.Utc,clock)!;clock.Step(TimeSpan.FromSeconds(1));return a;}
        var before=File.ReadAllBytes(path);var a=Ready();
        Check(a.ReadForReview(catalog,true)?.Id==id&&a.MarkReviewed(true)&&!a.MarkReviewed(true)&&a.CheckReviewed(catalog,true),"one proposal");
        a.Finish();Check(!a.CheckReviewed(catalog,true)&&a.State==ReminderState.Finished,"consumed");
        Check(before.SequenceEqual(File.ReadAllBytes(path))&&prefs.SequenceEqual(File.ReadAllBytes(store.FilePath)),"unexpected write");
        a=Ready();var b=Ready();Check(b.ReadForReview(catalog,true)!=null&&b.MarkReviewed(true),"review before external edit");
        var renamed=catalog.Rename(s,id,"Revised");var back=catalog.Rename(renamed.Snapshot!,id,"Night");
        Check(a.ReadForReview(catalog,true)==null&&a.State==ReminderState.CatalogChanged&&!b.CheckReviewed(catalog,true),"stale ABA preview");
        s=back.Snapshot!;a=Ready();catalog.Remove(s,id);Check(a.ReadForReview(catalog,true)==null&&!a.Live,"removed target");
        Check(prefs.SequenceEqual(File.ReadAllBytes(store.FilePath)),"settings changed");
    }
}
