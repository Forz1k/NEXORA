namespace Nexora.Core;

public enum WorkshopSampleKind { All, Effects, Appearance, Widgets }
public sealed record WorkshopSample(string Title, WorkshopSampleKind Kind, string Description, Version MinimumApp);
public readonly record struct WorkshopSampleMatch(WorkshopSample Sample, bool Compatible);

public static class WorkshopOfflineCatalog
{
    // Baked-in sample cards only, with no asset URLs, installers or downloaded entries.
    private static readonly WorkshopSample[] Samples =
    [
        new("Северное сияние", WorkshopSampleKind.Effects, "Холодные световые полосы на тёмном фоне.", new(0, 8, 0)),
        new("Морозный вечер", WorkshopSampleKind.Appearance, "Тёмная палитра и мягкие голубые акценты.", new(0, 8, 0)),
        new("Спокойный стол", WorkshopSampleKind.Widgets, "Пример набора часов и локальных заметок.", new(0, 9, 0))
    ];

    public static IReadOnlyList<WorkshopSampleMatch> Search(string? input, WorkshopSampleKind kind, bool compatibleOnly, Version app)
    {
        if ((uint)kind > (uint)WorkshopSampleKind.Widgets || input is { Length: > 80 }) return [];
        var query = (input ?? "").Trim();
        return Array.AsReadOnly(Samples
            .Where(s => (kind == WorkshopSampleKind.All || s.Kind == kind) &&
                (query.Length == 0 || s.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 s.Description.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Select(s => new WorkshopSampleMatch(s, app.CompareTo(s.MinimumApp) >= 0))
            .Where(s => !compatibleOnly || s.Compatible).ToArray());
    }
}
