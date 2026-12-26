using Nexora.Core;
using System.Text.Json;

internal static class DesktopMonthCalendarChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    internal static void Calendar(string _)
    {
        var leap = DesktopMonthCalendar.Build(new DateOnly(2024, 2, 29));
        Check(leap.Days.Length == 42 && leap.Weekdays.SequenceEqual(new[] { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" }), "The calendar must be six Monday-first weeks.");
        Check(leap.Days.Take(3).All(d => d == 0) && leap.Days.Skip(3).Take(29).SequenceEqual(Enumerable.Range(1, 29)) && leap.TodayIndex == 31 && leap.Days[leap.TodayIndex] == 29,
            "Leap-month placement/highlight is wrong.");
        var normal = DesktopMonthCalendar.Build(new DateOnly(2023, 2, 28));
        Check(normal.Month == "Февраль 2023" && normal.Weekdays[0] == "Пн" && normal.Days.Count(d => d != 0) == 28 && normal.Days[normal.TodayIndex] == 28, "Non-leap/Russian date wrong.");
        var monday = DesktopMonthCalendar.Build(new DateOnly(2024, 4, 1));
        var sunday = DesktopMonthCalendar.Build(new DateOnly(2025, 6, 1));
        Check(monday.TodayIndex == 0 && sunday.TodayIndex == 6 && sunday.Days.Take(6).All(d => d == 0), "First day alignment is wrong.");
        foreach (var date in new[] { DateOnly.MinValue, DateOnly.MaxValue, new DateOnly(1900, 2, 28), new DateOnly(2000, 2, 29), new DateOnly(2024, 12, 31), new DateOnly(2025, 1, 1) })
        {
            var m = DesktopMonthCalendar.Build(date);
            Check(m.Days.Where(d => d != 0).SequenceEqual(Enumerable.Range(1, DateTime.DaysInMonth(date.Year, date.Month))) &&
                m.TodayIndex is >= 0 and < 42 && m.Days[m.TodayIndex] == date.Day, "A local Gregorian boundary was not representable.");
        }
    }

    internal static void Layout(string root)
    {
        var old = new DesktopWidgetPlacement[] { new("calendar", "qa-display", 90, 32, 80) };
        byte[] oldBytes = JsonSerializer.SerializeToUtf8Bytes(old);
        Check(DesktopWidgetLayout.IsValid(old) && DesktopWidgetRollback.IsV19Readable(oldBytes), "Old date card became incompatible.");
        DesktopWidgetPlacement[] rows = [old[0], new("month", "qa-display", 90, 64, 125, true, Panel: 1, Font: 2), new("month", "qa-display2", 0, 0, 80, Slot: 1)];
        Check(DesktopWidgetLayout.IsValid(rows) && DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(rows)).SequenceEqual(rows), "Month and independent copy did not round-trip.");
        Check(!DesktopWidgetLayout.IsValid([.. rows, rows[1] with { Display = "other" }]) &&
            !DesktopWidgetLayout.IsValid([rows[1] with { Slot = 10 }]) &&
            !DesktopWidgetLayout.IsValid([rows[1] with { Kind = "arbitrary-calendar-service" }]), "Duplicate or invalid month accepted.");
        string profile = Path.Combine(root, "month-rollback"); Directory.CreateDirectory(profile);
        string live = Path.Combine(profile, DesktopWidgetRollback.LayoutName);
        File.WriteAllBytes(live, oldBytes);
        byte[] next = JsonSerializer.SerializeToUtf8Bytes(rows);
        Check(!DesktopWidgetRollback.IsV19Readable(next), "An older version cannot read new month kind.");
        DesktopWidgetRollback.PreserveBeforeWrite(profile, oldBytes, next);
        Check(File.ReadAllBytes(live).SequenceEqual(oldBytes), "Backup touched active legacy layout.");
        File.WriteAllBytes(live, next);
        var snapshot = DesktopWidgetRollback.ReadExportCopy(profile);
        Check(snapshot is { Source: DesktopWidgetRollback.CopySource.FrozenRollback } && snapshot.Bytes.SequenceEqual(oldBytes), "Legacy date layout not preserved exact.");
    }

    internal static void SizeAndCadence(string _)
    {
        foreach (string kind in new[] { "clock", "calendar", "disk", "power", "network" })
            Check(DesktopWidgetLayout.CardSize(kind) == (210, 98), "Existing widget changed size.");
        Check(DesktopWidgetLayout.CardSize("month") == (240, 218), "Month grid extent is wrong.");
        Check(DesktopWidgetTickPolicy.Delay(true, false, null, null, 5000) == DesktopWidgetTickPolicy.QuietMs &&
            DesktopWidgetTickPolicy.Delay(true, false, 59950, null, 5000) == DesktopWidgetTickPolicy.MinBoundaryMs &&
            DesktopWidgetTickPolicy.Delay(false, false, 59999, null, 0) == DesktopWidgetTickPolicy.QuietMs, "Quiet or local-midnight cadence changed.");
    }
}
