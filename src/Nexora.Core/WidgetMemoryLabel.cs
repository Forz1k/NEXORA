using System.Globalization;

namespace Nexora.Core;

public static class WidgetMemoryLabel
{
    public const string Unavailable = "Нет данных";

    public static string Format(ulong total, ulong available, CultureInfo? culture = null)
    {
        if (total == 0 || available > total) return Unavailable;
        const double gib = 1024d * 1024 * 1024;
        return string.Format(culture ?? CultureInfo.CurrentCulture, "{0:F1} / {1:F1} ГиБ", (total - available) / gib, total / gib);
    }
}
