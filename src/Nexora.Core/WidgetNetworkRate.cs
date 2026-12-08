using System.Globalization;

namespace Nexora.Core;

public readonly record struct WidgetNetworkCounters(long Received, long Sent);

public readonly record struct WidgetNetworkRate(double ReceiveBytesPerSecond, double SendBytesPerSecond)
{
    public static WidgetNetworkRate? Between(
        IReadOnlyDictionary<string, WidgetNetworkCounters> before,
        IReadOnlyDictionary<string, WidgetNetworkCounters> after,
        double seconds)
    {
        if (!double.IsFinite(seconds) || seconds is < 1 or > 20 || before.Count == 0 || before.Count != after.Count)
            return null;
        double received = 0, sent = 0;
        foreach (var (id, current) in after)
        {
            if (!before.TryGetValue(id, out var previous) || previous.Received < 0 || previous.Sent < 0 ||
                current.Received < previous.Received || current.Sent < previous.Sent)
                return null;
            received += current.Received - previous.Received;
            sent += current.Sent - previous.Sent;
        }
        return new(received / seconds, sent / seconds);
    }

    public string Format()
    {
        string FormatRate(double bytes) => bytes >= 1024 * 1024
            ? (bytes / (1024 * 1024)).ToString("0.#", Russian) + " МиБ/с"
            : bytes >= 1024
                ? (bytes / 1024).ToString("0.#", Russian) + " КиБ/с"
                : bytes.ToString("0.#", Russian) + " Б/с";
        return $"Приём {FormatRate(ReceiveBytesPerSecond)} · Отправка {FormatRate(SendBytesPerSecond)}";
    }

    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
}
