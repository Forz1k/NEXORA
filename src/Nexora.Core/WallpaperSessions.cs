using System.Drawing;

namespace Nexora.Core;

// A reservation exists before asynchronous decoding. Stale callbacks cannot retire
// a newer reservation, even when Windows reuses a display name.
public sealed class WallpaperSessions<T> where T : class
{
    public const int Limit = 8;
    private readonly Dictionary<string, T> sessions = new(StringComparer.Ordinal);

    public bool HasCapacity => sessions.Count < Limit;
    public T? Get(string display) => sessions.GetValueOrDefault(display);
    public bool TryAdd(string display, T session) =>
        !string.IsNullOrWhiteSpace(display) && HasCapacity && sessions.TryAdd(display, session);
    public bool IsCurrent(string display, T session) => ReferenceEquals(Get(display), session);
    public bool Remove(string display, T session) => IsCurrent(display, session) && sessions.Remove(display);
    public KeyValuePair<string, T>[] Snapshot() => sessions.ToArray();
}

public static class WallpaperLayerOccupancy
{
    // Zero denotes a new surface; otherwise require the current surface to still
    // occupy its expected rectangle. A registered sibling may not overlap it.
    public static bool Allows(nint current, Rectangle target, IReadOnlySet<nint> registered,
        IReadOnlyList<(nint Handle, Rectangle Bounds)> observed)
    {
        if (target.Width <= 0 || target.Height <= 0 || observed.Count > WallpaperSessions<object>.Limit) return false;
        var seen = new HashSet<nint>();
        bool found = current == 0;
        foreach (var (handle, bounds) in observed)
        {
            if (handle == 0 || !seen.Add(handle) || !registered.Contains(handle) ||
                bounds.Width <= 0 || bounds.Height <= 0) return false;
            if (handle == current)
            {
                if (bounds != target) return false;
                found = true;
            }
            else if (target.IntersectsWith(bounds)) return false;
        }
        return found;
    }
}
