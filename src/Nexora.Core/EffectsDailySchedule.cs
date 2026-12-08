namespace Nexora.Core;

public static class EffectsDailySchedule
{
    // Match the fixed scene order: twilight, lagoon, warm light, winter night, garland.
    public static int PresetForHour(int localHour) => localHour switch
    {
        >= 0 and < 6 => 3,
        >= 6 and < 12 => 1,
        >= 12 and < 18 => 2,
        >= 18 and < 24 => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(localHour))
    };
}
