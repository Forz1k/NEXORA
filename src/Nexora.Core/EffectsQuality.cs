namespace Nexora.Core;

public readonly record struct EffectsQuality(int UpdateLimit, int AtmosphereParticles, int Snowflakes, int GarlandSpecks)
{
    public TimeSpan Interval => TimeSpan.FromTicks((TimeSpan.TicksPerSecond + UpdateLimit - 1) / UpdateLimit);

    public static EffectsQuality FromSelection(int index) => index switch
    {
        0 => new(15, 18, 27, 7),
        2 => new(30, EffectsAtmosphere.ParticleCount, HolidayEffectsMotion.SnowCount, 13),
        _ => new(20, EffectsAtmosphere.ParticleCount, HolidayEffectsMotion.SnowCount, 13)
    };

    // Preserve a spread of the original deterministic particle seeds at lower quality.
    public static int SampleIndex(int visibleIndex, int visibleCount, int maximum) =>
        visibleIndex * maximum / visibleCount;
}
