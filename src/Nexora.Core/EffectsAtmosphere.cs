namespace Nexora.Core;

public readonly record struct AtmospherePoint(double X, double Y, double Radius, int Depth);

public static class EffectsAtmosphere
{
    public const int ParticleCount = 36;
    private const int Duration = 24_000;
    private const double Tau = 2 * Math.PI;

    public static AtmospherePoint Particle(int index, long elapsedMilliseconds)
    {
        if ((uint)index >= ParticleCount) throw new ArgumentOutOfRangeException(nameof(index));
        int depth = index % 3;
        double phase = Tau * (Math.Max(0, elapsedMilliseconds) % Duration) / Duration;
        static double Fraction(double value) => value - Math.Floor(value);
        double x = 0.075 + 0.85 * Fraction(index * 0.6180339887498949 + 0.29);
        double y = 0.11 + 0.78 * Fraction(index * 0.4142135623730950 + 0.17);
        double orbit = 0.012 + depth * 0.011;
        return new(x + Math.Sin(phase * (depth + 1) + index * 1.71) * orbit,
            y + Math.Cos(phase * (depth + 1) - index * 0.91) * (orbit * 1.3),
            0.65 + depth * 0.36 + 0.22 * Fraction(index * 0.342), depth);
    }
}
