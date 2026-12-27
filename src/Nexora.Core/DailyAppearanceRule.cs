namespace Nexora.Core;

// A bounded, explicitly opted-in reminder definition, not an action schedule.
// Only a date high-water mark is persisted, never a list of visits/executions.
internal sealed record DailyAppearanceRule(Guid RuleId, Guid EntryId, int MinuteOfDay, string ZoneId,
    DateTimeOffset CreatedUtc, DateOnly StartedOn, DateOnly EndsBefore, DateOnly ConsumedThrough, bool Suspended)
{
    internal const int LifetimeDays = 30;
    internal TimeOnly Time => new(MinuteOfDay / 60, MinuteOfDay % 60);

    internal static DailyAppearanceRule? Create(Guid entry, TimeOnly time, TimeZoneInfo zone, DateTimeOffset now)
    {
        if(entry==Guid.Empty || time.Ticks%TimeSpan.TicksPerMinute!=0 || !ValidZoneId(zone.Id))return null;
        try
        {
            now=now.ToUniversalTime();
            var local=TimeZoneInfo.ConvertTime(now,zone);
            var day=DateOnly.FromDateTime(local.DateTime);
            var rule=new DailyAppearanceRule(Guid.NewGuid(),entry,time.Hour*60+time.Minute,zone.Id,
                now,day,day.AddDays(LifetimeDays),day.AddDays(-1),false);
            // The initially eligible date must itself be strictly in the future.
            // A rollback/restart before today's already-passed time must not revive it.
            if(rule.Next(zone,now) is not {} first)return null;
            return rule with {ConsumedThrough=DateOnly.FromDateTime(first.DateTime).AddDays(-1)};
        }
        catch(ArgumentException){return null;}
    }

    private static bool ValidZoneId(string? id)=>!string.IsNullOrWhiteSpace(id)&&id.Length<=128&&
        !id.Any(char.IsControl);
    internal bool IsValid=>RuleId!=Guid.Empty&&EntryId!=Guid.Empty&&MinuteOfDay is >=0 and <1440 &&
        ValidZoneId(ZoneId)&&CreatedUtc.Offset==TimeSpan.Zero&&StartedOn> DateOnly.MinValue &&
        EndsBefore.DayNumber-StartedOn.DayNumber==LifetimeDays&&
        ConsumedThrough.DayNumber>=StartedOn.DayNumber-1&&ConsumedThrough<EndsBefore&&
        Math.Abs(DateOnly.FromDateTime(CreatedUtc.DateTime).DayNumber-StartedOn.DayNumber)<=1;

    internal bool ClockCompatible(TimeZoneInfo zone,DateTimeOffset now)=>IsValid&&
        string.Equals(zone.Id,ZoneId,StringComparison.Ordinal)&&now>=CreatedUtc&&
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,zone).DateTime)>=StartedOn;

    // Never adjust or duplicate a wall time in a DST gap/overlap: skip that date.
    private DateTimeOffset? DueOn(DateOnly day,TimeZoneInfo zone)
    {
        var local=day.ToDateTime(Time,DateTimeKind.Unspecified);
        if(zone.IsInvalidTime(local)||zone.IsAmbiguousTime(local))return null;
        try{return new DateTimeOffset(local,zone.GetUtcOffset(local));}
        catch(ArgumentException){return null;}
    }

    internal DateTimeOffset? Next(TimeZoneInfo zone,DateTimeOffset now)
    {
        if(Suspended||!ClockCompatible(zone,now))return null;
        var localDay=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,zone).DateTime);
        int start=Math.Max(localDay.DayNumber,ConsumedThrough.DayNumber+1);
        for(int number=start;number<EndsBefore.DayNumber;number++)
        {
            var day=DateOnly.FromDayNumber(number);
            if(DueOn(day,zone) is {} due&&due>now)return due;
        }
        return null;
    }

    internal bool DueMatches(DateTimeOffset due,TimeZoneInfo zone)=>
        DueOn(DateOnly.FromDateTime(due.DateTime),zone) is {} exact&&exact.EqualsExact(due);

    // Exact local date/offset/time and grace. No catch-up after returning from
    // sleep/hide/closed Studio, no revival on DST overlap or another zone.
    internal bool InWindow(DateTimeOffset due,TimeZoneInfo zone,DateTimeOffset now,bool claimed)
    {
        if(Suspended||!ClockCompatible(zone,now)||now<due||now-due>=AppearanceReminder.Grace)return false;
        var day=DateOnly.FromDateTime(due.DateTime);
        if(day<StartedOn||day>=EndsBefore||day!=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,zone).DateTime)||
           (claimed?day!=ConsumedThrough:day<=ConsumedThrough))return false;
        return DueMatches(due,zone);
    }
}
