namespace Nexora.Core;

public readonly record struct EffectsOffset(double X, double Y);

public static class EffectsParallax
{
    public static EffectsOffset Pointer(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height) ||
            width <= 0 || height <= 0 || x < 0 || y < 0 || x > width || y > height)
            return default;
        return new(2 * (x / width) - 1, 2 * (y / height) - 1);
    }

    public static EffectsOffset Step(EffectsOffset current, EffectsOffset target) => Step(current,target,1000d/30);
    public static EffectsOffset Step(EffectsOffset current, EffectsOffset target,double elapsedMilliseconds)
    {
        // Preserve the established 0.22 response per 30-Hz frame without depending on how
        // many frames a busy dispatcher, or the selected quality preset, was able to deliver.
        double elapsed=double.IsFinite(elapsedMilliseconds)?Math.Max(0,elapsedMilliseconds):0;
        double fraction=1-Math.Pow(0.78,elapsed*0.03);
        static double Axis(double value,double next,double fraction)
        {
            value=double.IsFinite(value)?Math.Clamp(value,-1,1):0;
            next=double.IsFinite(next)?Math.Clamp(next,-1,1):0;
            if(fraction<=0)return value;
            return Math.Abs(next-value)<0.002?next:value+(next-value)*fraction;
        }
        return new(Axis(current.X,target.X,fraction),Axis(current.Y,target.Y,fraction));
    }

    public static double Amplitude(int depth) => depth switch { 0 => 4, 1 => 8, 2 => 14, _ => 0 };
}
