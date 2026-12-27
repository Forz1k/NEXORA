namespace Nexora.Core;

// A Studio-window-owned reminder, never a permission to execute a sequence. No persistence or background service.
internal enum ReminderState { Waiting, Ready, Reviewed, Finished, Expired, Cancelled, ClockChanged, CatalogChanged }
internal sealed class AppearanceReminder
{
    internal static readonly TimeSpan Horizon = TimeSpan.FromDays(1), Grace = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(30);
    private readonly TimeProvider clock;
    private readonly DateTimeOffset started;
    private readonly long timestamp;
    internal SequenceCatalogSnapshot Snapshot { get; private set; }
    internal Guid EntryId { get; }
    internal string Name { get; }
    internal DateTimeOffset Due { get; }
    internal ReminderState State { get; private set; } = ReminderState.Waiting;
    private AppearanceReminder(SequenceCatalogSnapshot snapshot,SavedAppearanceSequence entry,DateTimeOffset due,TimeProvider clock,DateTimeOffset now,long ticks)
    {Snapshot=snapshot; EntryId=entry.Id; Name=entry.Sequence.Name; Due=due; this.clock=clock; started=now; timestamp=ticks;}

    internal static AppearanceReminder? Create(SequenceCatalogSnapshot snapshot,Guid id,DateTime local,TimeZoneInfo zone,TimeProvider clock)
    {
        if(snapshot.Entries.SingleOrDefault(x=>x.Id==id) is not {} entry || local.Kind!=DateTimeKind.Unspecified ||
            zone.IsInvalidTime(local)||zone.IsAmbiguousTime(local))return null;
        var ticks=clock.GetTimestamp();var now=clock.GetUtcNow();
        DateTimeOffset due;
        try {due=new DateTimeOffset(local,zone.GetUtcOffset(local));} catch(ArgumentException){return null;}
        var delay=due-now;
        return delay>TimeSpan.Zero && delay<=Horizon ? new(snapshot,entry,due,clock,now,ticks) : null;
    }

    // Reuses the one-time monotonic/expiry machinery for the next eligible
    // date. No 24h restriction here: a DST gap/overlap can skip a whole date.
    internal static AppearanceReminder? CreateDaily(SequenceCatalogSnapshot snapshot,TimeZoneInfo zone,TimeProvider clock)
    {
        var ticks=clock.GetTimestamp();var now=clock.GetUtcNow();
        if(snapshot.Daily is not {} rule||rule.Next(zone,now) is not {} due||
            snapshot.Entries.SingleOrDefault(x=>x.Id==rule.EntryId) is not {} entry)return null;
        return new(snapshot,entry,due,clock,now,ticks);
    }

    // The persistent rule's claim must succeed and bind this exact same day
    // before showing the offer. Its new catalog revision fences review/apply.
    internal bool BindClaim(SequenceCatalogSnapshot snapshot,TimeZoneInfo zone)
    {
        if(State!=ReminderState.Ready||Snapshot.Daily is not {} prior||
           snapshot.Scope!=Snapshot.Scope||snapshot.Stamp==Snapshot.Stamp||
           snapshot.Daily is not {} rule||rule!=prior with {ConsumedThrough=DateOnly.FromDateTime(Due.DateTime)}||
           !rule.InWindow(Due,zone,clock.GetUtcNow(),claimed:true))return false;
        Snapshot=snapshot;return true;
    }

    internal bool Live => State is ReminderState.Waiting or ReminderState.Ready or ReminderState.Reviewed;
    internal void Finish(){if(State==ReminderState.Reviewed)State=ReminderState.Finished;}
    internal void Cancel(){if(Live)State=ReminderState.Cancelled;}
    internal void InvalidateCatalog(){if(Live)State=ReminderState.CatalogChanged;}
    internal ReminderState Advance(bool permitted)
    {
        if(!Live)return State;
        if(!permitted){Cancel();return State;}
        var now=clock.GetUtcNow();var elapsed=clock.GetElapsedTime(timestamp);
        var drift=(now-started)-elapsed;
        if(elapsed<TimeSpan.Zero || drift>ClockTolerance || drift< -ClockTolerance)State=ReminderState.ClockChanged;
        else if(now-Due>=Grace || elapsed-(Due-started)>=Grace)State=ReminderState.Expired;
        else if(State==ReminderState.Waiting && now>=Due && elapsed>=Due-started)State=ReminderState.Ready;
        return State;
    }
    // One deadline callback, then at most one expiry callback in the normal case.
    internal TimeSpan NextDelay()
    {
        var remaining=State==ReminderState.Waiting
            ? TimeSpan.FromTicks(Math.Max((Due-clock.GetUtcNow()).Ticks,((Due-started)-clock.GetElapsedTime(timestamp)).Ticks))
            : TimeSpan.FromTicks(Math.Min((Due-clock.GetUtcNow()+Grace).Ticks,((Due-started)+Grace-clock.GetElapsedTime(timestamp)).Ticks));
        return remaining<TimeSpan.FromMilliseconds(20)?TimeSpan.FromMilliseconds(20):remaining;
    }
    internal SavedAppearanceSequence? ReadForReview(AppearanceSequenceCatalog catalog,bool permitted)
    {
        if(Advance(permitted)!=ReminderState.Ready)return null;
        var read=catalog.Open(Snapshot,EntryId);
        if(read.Outcome!=CatalogOutcome.Opened || read.Snapshot?.Entries.SingleOrDefault(x=>x.Id==EntryId) is not {} entry)
        {InvalidateCatalog();return null;}
        return entry;
    }
    internal bool MarkReviewed(bool permitted)
    {if(Advance(permitted)!=ReminderState.Ready)return false; State=ReminderState.Reviewed;return true;}
    internal bool CheckReviewed(AppearanceSequenceCatalog catalog,bool permitted)
    {
        if(Advance(permitted)!=ReminderState.Reviewed)return false;
        if(catalog.Open(Snapshot,EntryId).Outcome==CatalogOutcome.Opened)return true;
        InvalidateCatalog();return false;
    }
}
