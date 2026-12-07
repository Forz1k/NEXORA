using System.Globalization;

namespace Nexora.Core;

public static class WidgetDiskLabel
{
    public const string Unavailable = "Нет данных";

    public static string Format(long total, long available)
    {
        if (total <= 0 || available < 0 || available > total) return Unavailable;
        const double gib = 1024d * 1024 * 1024;
        return string.Format(CultureInfo.GetCultureInfo("ru-RU"), "{0:F1} / {1:F1} ГиБ",
            available / gib, total / gib);
    }
}
