namespace Nexora.Core;

/// <summary>One read-only local-time and Windows power observation; never supplies fullscreen input.</summary>
public readonly record struct ModeConditionSnapshot(TimeOnly LocalTime, bool? OnBattery)
{
    public static ModeConditionSnapshot FromWindowsPower(TimeOnly time, bool succeeded, byte acStatus, byte batteryFlags)
    {
        if (!succeeded) return new(time, null);
        // Keep unknown or inconsistent readings out of the rule engine.
        bool? battery = acStatus switch
        {
            1 => false,
            0 when batteryFlags != 255 && (batteryFlags & 128) == 0 => true,
            _ => null
        };
        return new(time, battery);
    }

    public ModeProfile? SuggestedMode => ModePresetCatalog.Simulate(new(null, OnBattery, LocalTime));
}
