using System.Globalization;

namespace Nexora.Core;

public static class WidgetPowerLabel
{
    public const string Unavailable = "Нет данных";

    public static string Format(byte acLine, byte batteryFlags, byte batteryPercent)
    {
        string? source = acLine switch { 0 => "Без сети", 1 => "От сети", _ => null };
        if (batteryFlags == 255) return source is null ? Unavailable : source + " · заряд неизвестен";
        if ((batteryFlags & 128) != 0) return source is null ? "Батарея не обнаружена" : source + " · батарея не обнаружена";
        if ((batteryFlags & ~15) != 0 || batteryPercent > 100)
            return source is null ? Unavailable : source + " · заряд неизвестен";

        string result = batteryPercent.ToString(CultureInfo.InvariantCulture) + " %";
        if ((batteryFlags & 8) != 0 && acLine != 0) return result + " · заряжается";
        return source is null ? result : result + " · " + source.ToLowerInvariant();
    }
}
