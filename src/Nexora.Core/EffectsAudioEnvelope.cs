namespace Nexora.Core;

/// <summary>Attack and release for a scalar output peak, independent of scene frame rate.</summary>
public static class EffectsAudioEnvelope
{
    public static double Step(double level, double peak, long deltaMilliseconds)
    {
        level = double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        peak = double.IsFinite(peak) ? Math.Clamp(peak, 0, 1) : 0;
        double target = Math.Sqrt(Math.Max(0, (peak - 0.02) / 0.98));
        double interval = Math.Clamp(deltaMilliseconds, 0, 250);
        double timeConstant = target > level ? 95 : 310;
        double result = target + (level - target) * Math.Exp(-interval / timeConstant);
        return target == 0 && result < 0.005 ? 0 : result;
    }
}
