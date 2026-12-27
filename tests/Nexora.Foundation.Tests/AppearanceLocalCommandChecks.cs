using Nexora.Core;

internal static class AppearanceLocalCommandChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Local sequence command resolves unique exact NFC/case/space name and fails closed on malformed or ambiguous input",Matching),
        ("Local command tickets preserve exact catalog/ID across ABA, cancellation and profile scope without writes",Binding),
        ("Local command ticket has one monotonic 60 second budget including first confirmation",Expiry)
    ];
    private sealed class Clock:TimeProvider
    {
        internal long Ticks;
        public override long GetTimestamp()=>Ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UnixEpoch;
        internal void Step(TimeSpan t)=>Ticks+=t.Ticks;
    }
    private static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    private static AppearanceSequence Named(string name)=>AppearanceSequence.Create(name,[AppearanceStep.Parse("motion","reduce")])!;
    private static (AppearanceSequenceCatalog Catalog,SequenceCatalogSnapshot Snapshot,Guid Id) Setup(string dir)
    {
        var disk=new AppearanceSequenceCatalog(new SettingsStore(dir));
        var s=disk.SaveNew(disk.Load()!,Named("Café вечер"));
        Check(s.Outcome==CatalogOutcome.Saved&&s.EntryId.HasValue,"catalog save");
        return(disk,s.Snapshot!,s.EntryId!.Value);
    }
    private static void Matching(string dir)
    {
        var (disk,s,id)=Setup(dir);
        foreach(var phrase in new[]{"CAFÉ ВЕЧЕР","Cafe\u0301\u00a0вечер","  café\u2003\u2003вечер  "})
            Check(AppearanceLocalCommand.Match(s,phrase,out var hit)==LocalAppearanceMatch.Matched&&hit==id,"normalization");
        foreach(var phrase in new[]{"Café","Café вечер!","запусти Café вечер","Сafé вечер","Café вечер второй"})
            Check(AppearanceLocalCommand.Match(s,phrase,out var hit)==LocalAppearanceMatch.Unknown&&hit==Guid.Empty,"no fuzzy/partial/shell");
        foreach(string? invalid in new string?[]{null,"","  \u00a0","Café\nвечер","Café\tвечер","Café\u2028вечер","Café\u200dвечер","\ud800",new('x',129),"Café\U000e0001вечер"})
            Check(AppearanceLocalCommand.Match(s,invalid,out var hit)==LocalAppearanceMatch.Invalid&&hit==Guid.Empty,"reject malformed/control");
        var second=disk.SaveNew(s,Named("Café  вечер"));Check(second.Outcome==CatalogOutcome.Saved,"legacy name distinction");
        Check(AppearanceLocalCommand.Match(second.Snapshot!,"Café вечер",out var ambiguous)==LocalAppearanceMatch.Ambiguous&&ambiguous==Guid.Empty,"never select ambiguous");
        Check(second.Snapshot!.Entries.Count==2,"no implicit migration");
    }
    private static void Binding(string dir)
    {
        var (disk,s,id)=Setup(dir);var profile=new SettingsStore(dir);profile.Save(new Preferences{Accent="#123456"});
        byte[] settings=File.ReadAllBytes(profile.FilePath),catalog=File.ReadAllBytes(Path.Combine(dir,AppearanceSequenceCatalog.FileName));
        var clock=new Clock();var ticket=new LocalAppearanceCommandTicket(s,id,clock);
        Check(ticket.Read(disk,true)?.Id==id&&ticket.Read(disk,true)?.Sequence.Name=="Café вечер","exact ticket read");
        Check(settings.SequenceEqual(File.ReadAllBytes(profile.FilePath))&&catalog.SequenceEqual(File.ReadAllBytes(Path.Combine(dir,AppearanceSequenceCatalog.FileName))),"read wrote");
        ticket.Cancel();Check(ticket.Read(disk,true)==null,"cancel replay");
        ticket=new(s,id,clock);Check(ticket.Read(disk,false)==null&&ticket.State==LocalAppearanceCommandState.Cancelled&&ticket.Remaining(true)==TimeSpan.Zero&&ticket.Read(disk,true)==null,"protected scope");
        ticket=new(s,id,clock);var changed=disk.Rename(s,id,"Revised");
        var back=disk.Rename(changed.Snapshot!,id,"Café вечер");Check(back.Snapshot!.Stamp!=s.Stamp,"ABA revision");
        Check(ticket.Read(disk,true)==null&&ticket.State==LocalAppearanceCommandState.CatalogChanged&&ticket.Read(disk,true)==null,"ABA denied");
        var latest=back.Snapshot!;
        var foreign=new AppearanceSequenceCatalog(new SettingsStore(Path.Combine(dir,"foreign")));
        Check(new LocalAppearanceCommandTicket(latest,id,clock).Read(foreign,true)==null&&!Directory.Exists(Path.Combine(dir,"foreign")),"cross profile denied");
        ticket=new(latest,id,clock);disk.Remove(latest,id);
        Check(ticket.Read(disk,true)==null&&settings.SequenceEqual(File.ReadAllBytes(profile.FilePath)),"deleted record and no prefs write");
    }
    private static void Expiry(string dir)
    {
        var(disk,s,id)=Setup(dir);var clock=new Clock();long start=clock.GetTimestamp();clock.Step(TimeSpan.FromSeconds(55));
        var ticket=new LocalAppearanceCommandTicket(s,id,clock,start);
        Check(ticket.Read(disk,true)!=null&&ticket.Remaining(true)==TimeSpan.FromSeconds(5),"lookup budget no reset");
        clock.Step(TimeSpan.FromSeconds(5));Check(ticket.Read(disk,true)==null&&ticket.State==LocalAppearanceCommandState.Expired,"exact expiry");
        clock.Step(TimeSpan.FromSeconds(-60));Check(ticket.Read(disk,true)==null,"expired cannot revive");
        var skew=new LocalAppearanceCommandTicket(s,id,clock);clock.Step(TimeSpan.FromTicks(-1));
        Check(skew.Read(disk,true)==null&&skew.State==LocalAppearanceCommandState.Expired,"regressed monotonic clock");
        var mid=new LocalAppearanceCommandTicket(s,id,clock);clock.Step(TimeSpan.FromSeconds(30));
        Check(mid.Read(disk,true)!=null,"middle of lease");clock.Step(TimeSpan.FromSeconds(-1));
        Check(mid.Read(disk,true)==null&&mid.State==LocalAppearanceCommandState.Expired,"in-window rollback cannot extend lease");
    }
}
