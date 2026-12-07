namespace Nexora.Core;

public readonly record struct SnowSample(double X, double Y, double Radius, double Opacity);

public static class HolidayEffectsMotion
{
    public const int SnowCount = 54;
    public const int BulbCount = 11;

    public static SnowSample Snowflake(int index, long elapsedMilliseconds)
    {
        if ((uint)index >= SnowCount) throw new ArgumentOutOfRangeException(nameof(index));
        int depth = index % 3;
        int period = depth switch { 0 => 35_000, 1 => 24_000, _ => 16_000 };
        double elapsed = (Math.Max(0, elapsedMilliseconds) % period) / (double)period;
        double phase = Fraction(index * 0.6180339887498949 + elapsed);
        double x = 0.05 + 0.9 * Fraction(index * 0.4142135623730950 + 0.3) +
            (0.008 + depth * 0.007) * Math.Sin(phase * 2 * Math.PI + index * 1.17);
        double edge = Math.Min(1, Math.Min(phase * 10, (1 - phase) * 10));
        return new(x, phase, 0.65 + 0.65 * depth, edge * (0.42 + 0.16 * depth));
    }

    public static double GarlandGlow(int index, long elapsedMilliseconds)
    {
        if ((uint)index >= BulbCount) throw new ArgumentOutOfRangeException(nameof(index));
        const int cycle = 5_600;
        double phase = (Math.Max(0, elapsedMilliseconds) % cycle) * (2 * Math.PI / cycle);
        return 0.79 + 0.15 * Math.Sin(phase + index * 0.79);
    }

    private static double Fraction(double value) => value - Math.Floor(value);
}
