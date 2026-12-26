using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nexora.Core;

namespace Nexora.AppearanceSequenceLab;

internal enum StepKind { Preset, Theme, Accent, Motion }
internal sealed class AppearanceStep
{
    private AppearanceStep(StepKind kind, string value) => (Kind, Value) = (kind, value);
    internal StepKind Kind { get; }
    internal string Value { get; }
    internal string WireKind => Kind.ToString().ToLowerInvariant();
    internal static AppearanceStep? Parse(string? kind, string? value) => (kind, value) switch
    {
        ("preset", "games" or "work" or "stream" or "night" or "music") => new(StepKind.Preset, value),
        ("theme", "Dark" or "Light" or "System") => new(StepKind.Theme, value),
        ("accent", not null) when Preferences.IsValid(new() { Accent = value }) => new(StepKind.Accent, value.ToUpperInvariant()),
        ("motion", "reduce" or "normal") => new(StepKind.Motion, value),
        _ => null
    };
    internal Preferences Next(Preferences current) => Kind switch
    {
        StepKind.Preset => ModePresetCatalog.Find(Value)?.PreviewOn(current) ?? throw new InvalidDataException("Invalid preset."),
        StepKind.Theme => current with { Theme = Value },
        StepKind.Accent => current with { Accent = Value },
        StepKind.Motion => current with { ReduceMotion = Value == "reduce" },
        _ => throw new InvalidDataException("Invalid step.")
    };
}

// Closed, immutable document: no code, path, time, trigger, process, URL or model.
internal sealed class AppearanceSequence
{
    internal const int MaximumSteps = 8, MaximumBytes = 4096;
    private sealed record StepDocument(string Kind, string Value);
    private sealed record Document(int Schema, string Name, StepDocument[] Steps);
    internal static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 5
    };
    private AppearanceSequence(string name, AppearanceStep[] steps) => (Name, Steps) = (name, Array.AsReadOnly(steps));
    internal string Name { get; }
    internal ReadOnlyCollection<AppearanceStep> Steps { get; }

    internal static AppearanceSequence? Create(string? name, IEnumerable<AppearanceStep?> steps)
    {
        if (name is null || !ModeProfile.IsValid(new() { Name = name })) return null;
        try { if (StrictUtf8.GetByteCount(name) > 192) return null; }
        catch (EncoderFallbackException) { return null; }
        var all = steps.Take(MaximumSteps + 1).ToArray();
        return all.Length is >= 1 and <= MaximumSteps && all.All(s => s is not null)
            ? new(name, all.Select(s => s!).ToArray()) : null;
    }

    internal static AppearanceSequence? Import(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 2 or > MaximumBytes) return null;
        try
        {
            _ = StrictUtf8.GetCharCount(bytes);
            var doc = JsonSerializer.Deserialize<Document>(bytes, Json);
            if (doc is not { Schema: 1, Steps.Length: >= 1 and <= MaximumSteps }) return null;
            return Create(doc.Name, doc.Steps.Select(s => s is null ? null : AppearanceStep.Parse(s.Kind, s.Value)));
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException) { return null; }
    }

    internal byte[] Export() => JsonSerializer.SerializeToUtf8Bytes(new Document(1, Name,
        Steps.Select(s => new StepDocument(s.WireKind, s.Value)).ToArray()), Json);

    internal AppearancePreview Preview(Preferences baseline)
    {
        if (!Preferences.IsValid(baseline)) throw new InvalidDataException("Invalid initial appearance.");
        var current = baseline;
        var stages = new List<Stage>(Steps.Count);
        foreach (var step in Steps)
        {
            var next = step.Next(current);
            if (!Preferences.IsValid(next)) throw new InvalidDataException("Invalid composed appearance.");
            stages.Add(new(step, next));
            current = next;
        }
        return new(Name, baseline, stages.AsReadOnly(), current);
    }
}
internal sealed record Stage(AppearanceStep Step, Preferences Result);
internal sealed class AppearancePreview(string name, Preferences before, ReadOnlyCollection<Stage> stages, Preferences after)
{
    internal string Name { get; } = name;
    internal Preferences Before { get; } = before;
    internal ReadOnlyCollection<Stage> Stages { get; } = stages;
    internal Preferences After { get; } = after;
    internal ModeProfile FinalProfile => new() { Name = Name, Theme = After.Theme, Accent = After.Accent, ReduceMotion = After.ReduceMotion };
}
