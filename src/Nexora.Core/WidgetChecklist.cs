using System.Text;
using System.Text.Json.Serialization;

namespace Nexora.Core;

public sealed record WidgetTask([property:JsonRequired] Guid Id, [property:JsonRequired] string Text, [property:JsonRequired] bool Completed);

/// <summary>Bounded, local-only checklist. Structural equality keeps the board's stale-write comparison meaningful.</summary>
public sealed class WidgetChecklist : IEquatable<WidgetChecklist>
{
    public const int MaximumItems = 12;
    public const int MaximumTextLength = 160;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    public IReadOnlyList<WidgetTask> Items { get; }

    [JsonConstructor]
    public WidgetChecklist(IReadOnlyList<WidgetTask> items)
    {
        if (items is null || items.Count > MaximumItems || items.Any(t => t is null || t.Id == Guid.Empty || !ValidText(t.Text)) ||
            items.Select(t => t.Id).Distinct().Count() != items.Count)
            throw new InvalidDataException("Invalid widget checklist.");
        Items = Array.AsReadOnly(items.ToArray());
    }
    public static WidgetChecklist Empty { get; } = new(Array.AsReadOnly(Array.Empty<WidgetTask>()));
    private static bool ValidText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumTextLength || value.Any(char.IsControl)) return false;
        try { _ = StrictUtf8.GetByteCount(value); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    // Operations return a detached snapshot; no disk writes or mutation of the loaded snapshot.
    internal WidgetChecklist? Add(string text)
    {
        var normalized = text.Trim();
        if (Items.Count >= MaximumItems || !ValidText(normalized)) return null;
        return new(Array.AsReadOnly(Items.Append(new WidgetTask(Guid.NewGuid(),normalized,false)).ToArray()));
    }
    internal WidgetChecklist? Toggle(Guid id)
    {
        if (!Items.Any(t=>t.Id==id))return null;
        return new(Array.AsReadOnly(Items.Select(t=>t.Id==id?t with {Completed=!t.Completed}:t).ToArray()));
    }
    internal WidgetChecklist? Remove(Guid id)
    {
        if (!Items.Any(t=>t.Id==id))return null;
        return new(Array.AsReadOnly(Items.Where(t=>t.Id!=id).ToArray()));
    }
    public bool Equals(WidgetChecklist? other) => other is not null && Items.SequenceEqual(other.Items);
    public override bool Equals(object? obj) => obj is WidgetChecklist checklist && Equals(checklist);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var task in Items) hash.Add(task);
        return hash.ToHashCode();
    }
}
