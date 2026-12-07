namespace Nexora.Core;

public static class EffectsPreviewMotion
{
    public const int FramesPerSecond = 20;
    public const int FrameIntervalMilliseconds = 1_000 / FramesPerSecond;
    public const int CycleMilliseconds = 12_000;

    public static bool Allows(bool visible, bool minimized, bool reduceMotion, bool systemAnimation,
        bool highContrast, bool safeMode, bool readOnly) =>
        visible && !minimized && !reduceMotion && systemAnimation && !highContrast && !safeMode && !readOnly;

    public static double GradientCenter(long elapsedMilliseconds)
    {
        double phase = (Math.Max(0, elapsedMilliseconds) % CycleMilliseconds) * (2 * Math.PI / CycleMilliseconds);
        return 0.50 + Math.Sin(phase) * 0.16;
    }
}
