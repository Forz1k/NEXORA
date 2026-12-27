using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ModeProfile
{
    [JsonRequired] public int Schema { get; init; } = 1;
    [JsonRequired] public string Name { get; init; } = "";
    [JsonRequired] public string Theme { get; init; } = "System";
    [JsonRequired] public string Accent { get; init; } = "#9D87FF";
    [JsonRequired] public bool ReduceMotion { get; init; }

    public static bool IsValid(ModeProfile? profile) =>
        profile is { Schema: 1, Name: { Length: > 0 and <= 48 } name } &&
        name == name.Trim() && name.All(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format) &&
        Preferences.IsValid(new() { Theme = profile.Theme, Accent = profile.Accent, ReduceMotion = profile.ReduceMotion });

    public Preferences? PreviewOn(Preferences current) => IsValid(this) && Preferences.IsValid(current)
        ? current with { Theme = Theme, Accent = Accent, ReduceMotion = ReduceMotion } : null;
}

public static class ModeProfileDocument
{
    public const int MaximumBytes = 4096;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // Canonical exchange bytes across Windows and Unix; the JSON schema and parser remain unchanged.
        NewLine = "\n",
        PropertyNameCaseInsensitive = false
    };

    public static ModeProfile? Read(ReadOnlyMemory<byte> data)
    {
        if (data.Length is < 2 or > MaximumBytes) return null;
        try
        {
            _ = StrictUtf8.GetCharCount(data.Span);
            using var json = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 3 });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in json.RootElement.EnumerateObject())
                if (!names.Add(property.Name)) return null;
            var profile = json.RootElement.Deserialize<ModeProfile>(Options);
            return ModeProfile.IsValid(profile) ? profile : null;
        }
        catch (JsonException) { return null; }
        catch (DecoderFallbackException) { return null; }
    }

    public static byte[]? Write(ModeProfile profile) =>
        ModeProfile.IsValid(profile) ? JsonSerializer.SerializeToUtf8Bytes(profile, Options) : null;
}
