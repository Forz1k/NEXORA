using System.Globalization;

namespace Nexora.Core;

public readonly record struct WidgetPowerReading(byte AcLine, byte BatteryFlags, byte BatteryPercent);

public static class WidgetPowerLabel
{
    public const string Unavailable = "Нет данных";
    public const int SampleIntervalMs = 30_000;

    private static (string? Value, string? Detail) Parts(byte acLine, byte batteryFlags, byte batteryPercent)
    {
        string? source = acLine switch { 0 => "Без сети", 1 => "От сети", _ => null };
        if (batteryFlags == 255) return source is null ? (null, null) : (source, "заряд неизвестен");
        if ((batteryFlags & 128) != 0) return source is null ? (null, "Батарея не обнаружена") : (source, "батарея не обнаружена");
        if ((batteryFlags & ~15) != 0 || batteryPercent > 100)
            return source is null ? (null, null) : (source, "заряд неизвестен");
        string result = batteryPercent.ToString(CultureInfo.InvariantCulture) + " %";
        if ((batteryFlags & 8) != 0 && acLine != 0) return (result, "заряжается");
        return (result, source?.ToLowerInvariant());
    }

    // Preserve the existing Studio's single-line label exactly.
    public static string Format(byte acLine, byte batteryFlags, byte batteryPercent)
    {
        var (value, detail) = Parts(acLine, batteryFlags, batteryPercent);
        return value is null ? detail ?? Unavailable : detail is null ? value : value + " · " + detail;
    }

    // The click-through desktop renderer has separate bounded value/detail lines.
    // Never invent a battery percentage, including on an ordinary desktop PC.
    public static (string Value, string Detail) DesktopFields(WidgetPowerReading? reading)
    {
        if (reading is not { } r) return ("—", Unavailable);
        var (value, detail) = Parts(r.AcLine, r.BatteryFlags, r.BatteryPercent);
        return (value ?? "—", detail ?? (value is null ? Unavailable : "Источник питания неизвестен"));
    }
}
