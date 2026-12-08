namespace Nexora.Core;

public readonly record struct EffectsTrailGlow(double X, double Y, double Strength);

/// <summary>Short-lived points from inside one preview; does not sample the OS pointer.</summary>
public sealed class EffectsCursorTrail
{
    public const int Capacity = 12;
    public const long LifetimeMilliseconds = 420;
    private const long MinimumSpacingMilliseconds = 28;
    private readonly (double X, double Y, long Time)[] points = new (double, double, long)[Capacity];
    private int next;
    private int count;

    public void Add(double x, double y, double width, double height, long now)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height) ||
            width <= 0 || height <= 0 || x < 0 || y < 0 || x > width || y > height || now < 0) return;
        if (count > 0)
        {
            var previous = points[(next + Capacity - 1) % Capacity];
            if (now < previous.Time) Clear();
            else if (now - previous.Time < MinimumSpacingMilliseconds) return;
        }
        points[next] = (x / width, y / height, now);
        next = (next + 1) % Capacity;
        count = Math.Min(count + 1, Capacity);
    }

    public int CopyVisible(long now, Span<EffectsTrailGlow> destination)
    {
        if (now < 0) return 0;
        while (count > 0)
        {
            var oldest = points[(next + Capacity - count) % Capacity];
            if (now < oldest.Time) return 0;
            if (now - oldest.Time < LifetimeMilliseconds) break;
            count--;
        }
        int length = Math.Min(count, destination.Length);
        int written = 0;
        for (int i = 0; i < length; i++)
        {
            var p = points[(next + Capacity - length + i) % Capacity];
            if (p.Time > now) break;
            double strength = 1d - (now - p.Time) / (double)LifetimeMilliseconds;
            destination[written++] = new(p.X, p.Y, strength * strength);
        }
        return written;
    }

    public void Clear()
    {
        Array.Clear(points);
        next = count = 0;
    }
}
