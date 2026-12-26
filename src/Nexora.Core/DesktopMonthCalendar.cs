using System.Globalization;

namespace Nexora.Core;

/// <summary>Local Gregorian month, Monday-first; no appointments, account, network or stored data.</summary>
public sealed record DesktopMonthCalendar(DateOnly Date, string Month, string Today, string[] Weekdays, int[] Days, int TodayIndex)
{
    public static DesktopMonthCalendar Build(DateOnly date)
    {
        var culture = CultureInfo.GetCultureInfo("ru-RU"); // same locale as the existing desktop renderer
        string[] labels = ["Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс"];
        int offset = ((int)new DateOnly(date.Year, date.Month, 1).DayOfWeek + 6) % 7;
        int count = DateTime.DaysInMonth(date.Year, date.Month);
        var days = new int[42]; // six stable, Monday-first rows, blank outside this month
        for (int day = 1; day <= count; day++) days[offset + day - 1] = day;
        string title = date.ToString("MMMM yyyy", culture);
        // Calendar labels show local date only; the month is always Gregorian.
        title = culture.TextInfo.ToTitleCase(title);
        return new(date, title, "Сегодня · " + date.ToString("dd.MM.yyyy", culture), labels, days, offset + date.Day - 1);
    }
}
