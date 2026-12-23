namespace Nexora.Core;

public readonly record struct DesktopPixelRect(int Left, int Top, int Right, int Bottom)
{
    public bool Valid => Right > Left && Bottom > Top;
    public bool Contains(DesktopPixelRect other) => Valid && other.Valid && other.Left >= Left && other.Top >= Top &&
        other.Right <= Right && other.Bottom <= Bottom;
}

public readonly record struct DesktopMonitorLayout(string Name, DesktopPixelRect Bounds, DesktopPixelRect WorkArea, bool Primary);

/// <summary>One opt-in fixes the complete original topology; never falls back to another monitor.</summary>
public sealed class DesktopEffectDisplayAnchor
{
    private readonly DesktopMonitorLayout[] baseline;
    public DesktopMonitorLayout Selected { get; }

    private DesktopEffectDisplayAnchor(DesktopMonitorLayout[] baseline, DesktopMonitorLayout selected)
    {
        this.baseline = baseline;
        Selected = selected;
    }

    public static DesktopEffectDisplayAnchor? TryCreate(string selected, IReadOnlyList<DesktopMonitorLayout> layout)
    {
        if (string.IsNullOrWhiteSpace(selected) || layout.Count == 0) return null;
        var copy = new DesktopMonitorLayout[layout.Count];
        DesktopMonitorLayout? match = null;
        int primaries = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < layout.Count; i++)
        {
            var screen = layout[i];
            if (string.IsNullOrWhiteSpace(screen.Name) || !names.Add(screen.Name) || !screen.Bounds.Contains(screen.WorkArea))
                return null;
            if (screen.Primary) primaries++;
            if (screen.Name == selected) match = screen;
            copy[i] = screen;
        }
        return primaries == 1 && match is { } monitor ? new(copy, monitor) : null;
    }

    public bool Matches(IReadOnlyList<DesktopMonitorLayout> observed)
    {
        if (baseline.Length != observed.Count) return false;
        foreach (var original in baseline)
        {
            bool found = false;
            for (int i = 0; i < observed.Count; i++)
                if (observed[i] == original) { found = true; break; }
            if (!found) return false;
        }
        return true;
    }

    public static DesktopPixelRect? Placement(DesktopPixelRect work)
    {
        const int margin = 20;
        if (!work.Valid) return null;
        int width = (int)Math.Min(420, (long)work.Right - work.Left - 2 * margin);
        int height = (int)Math.Min(150, (long)work.Bottom - work.Top - 2 * margin);
        if (width < 180 || height < 90) return null;
        return new(work.Right - margin - width, work.Bottom - margin - height, work.Right - margin, work.Bottom - margin);
    }
}
