using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

// The optional fields are omitted for a legacy layout. Layouts describe only local
// display identifiers and built-in cards, never paths, URLs, scripts, or note text.
public sealed record DesktopWidgetPlacement(string Kind, string Display, int X, int Y, int Scale = 100,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Locked = false,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Slot = 0,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Panel = 0,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Font = 0);

public static class DesktopWidgetLayout
{
    public const int MaxCards = 10;
    public const int MaxBytes = 4096;
    public static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    // Expanded cards have their own footprint; existing geometry does not move.
    public static (int Width, int Height) CardSize(string kind) => kind switch { "month" => (240,218), "photo" => (240,168), "note" => (240,192), _ => (210,98) };

    private sealed record Exchange(int Schema, DesktopWidgetPlacement[] Cards);
    public static bool IsValid(DesktopWidgetPlacement[] items) =>
        items.Length <= MaxCards &&
        items.All(p => p is not null &&
            p.Kind is ("clock" or "calendar" or "month" or "disk" or "cpu" or "ram" or "uptime" or "summary" or "network" or "gpu" or "vram" or "power" or "tasks" or "photo" or "note") &&
            (p.Kind != "note" || p.Slot == 0) &&
            p.Scale is (80 or 100 or 125) && p.Slot is >= 0 and < MaxCards &&
            p.Panel is >= 0 and <= 2 && p.Font is >= 0 and <= 2 &&
            p.Display is { Length: > 0 and <= 128 } && !p.Display.Any(char.IsControl) &&
            p.X is >= 0 and <= 100 && p.Y is >= 0 and <= 100) &&
        items.Select(p => (p.Kind, p.Slot)).Distinct().Count() == items.Length;

    public static byte[] Export(DesktopWidgetPlacement[] rows)
    {
        if (!IsValid(rows) || rows.Length == 0) throw new InvalidDataException("A valid desktop board is required.");
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Exchange(1, rows), Json);
        if (payload.Length > MaxBytes) throw new InvalidDataException("Desktop layout file exceeds limit.");
        return payload;
    }

    public static DesktopWidgetPlacement[] Import(ReadOnlySpan<byte> payload)
    {
        if (payload.Length is 0 or > MaxBytes) throw new InvalidDataException("Invalid desktop layout file size.");
        var data = JsonSerializer.Deserialize<Exchange>(payload, Json);
        if (data is not { Schema: 1, Cards.Length: > 0 } || !IsValid(data.Cards))
            throw new InvalidDataException("Unsupported desktop layout.");
        return data.Cards;
    }
}
