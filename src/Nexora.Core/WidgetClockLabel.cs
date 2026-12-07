using System.Globalization;

namespace Nexora.Core;

/// <summary>Keep the clock labels consistent with the currently Russian widget interface.</summary>
public static class WidgetClockLabel
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    public static (string Time, string Date) Format(DateTime localNow) =>
        (localNow.ToString("HH:mm", Russian), localNow.ToString("dddd, d MMMM", Russian));
}
