namespace Nexora.Core;

public readonly record struct RainStroke(double X, double Y, double Length, double Opacity, int Depth);
public readonly record struct RainRipple(double X, double Y, double Radius, double Opacity);

public static class RainSceneMotion
{
    public const int DropCount = 48;
    public const int RippleCount = 5;

    public static RainStroke Drop(int index, long elapsedMilliseconds)
    {
        if ((uint)index >= DropCount) throw new ArgumentOutOfRangeException(nameof(index));
        int depth = index % 3;
        int period = 2_500 - 500 * depth;
        double phase = Fraction(index * 0.6180339887498949 + (Math.Max(0, elapsedMilliseconds) % period) / (double)period);
        double x = 0.03 + 0.88 * Fraction(index * 0.4142135623730950 + 0.17) + phase * (0.025 + 0.012 * depth);
        double edge = Math.Min(1, Math.Min(phase * 9, (1 - phase) * 9));
        return new(x, phase * 1.07 - 0.07, 0.035 + depth * 0.023, edge * (0.22 + 0.12 * depth), depth);
    }

    public static RainRipple Ripple(int index, long elapsedMilliseconds)
    {
        if ((uint)index >= RippleCount) throw new ArgumentOutOfRangeException(nameof(index));
        int period = 3_600 + index * 190;
        double t = Fraction(index * 0.37 + (Math.Max(0, elapsedMilliseconds) % period) / (double)period);
        double x = 0.125 + index * 0.18;
        return new(x, 0.77 + Fraction(index * 0.59) * 0.16, 0.01 + 0.078 * t,
            Math.Min(t * 9, 1) * (1 - t) * 0.45);
    }

    private static double Fraction(double value) => value - Math.Floor(value);
}
