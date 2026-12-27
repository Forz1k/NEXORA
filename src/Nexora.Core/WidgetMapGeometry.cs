namespace Nexora.Core;

public static class WidgetMapGeometry
{
    // Use the available travel distance, not the full map width (100% keeps the whole card visible).
    public static int? Percent(double origin, double extent, double tile, bool snap)
    {
        if (!double.IsFinite(origin) || !double.IsFinite(extent) || !double.IsFinite(tile) || tile <= 0 || extent <= tile)
            return null;
        int step = snap ? 5 : 1;
        double travel=extent-tile,clamped=Math.Clamp(origin,0d,travel),factor=100d/travel;
        // Preserve the established rounding for ordinary dimensions. The
        // ratio fallback avoids overflow for subnormal positive travel.
        double normalized=double.IsFinite(factor)?clamped*factor:clamped/travel*100d;
        return (int)(Math.Round(normalized/step,MidpointRounding.AwayFromZero)*step);
    }

    // A keyboard move on the grid reaches the next (or preceding) actual
    // grid line, even from a legacy/off-grid coordinate. Fine movement is 1%.
    internal static int? Move(int current,int direction,bool snap,double extent,double tile)
    {
        if(current is <0 or >100 || direction is <-1 or >1 || !ValidAxis(extent,tile))return null;
        if(direction==0 || extent==tile)return current;
        int step=snap?5:1;
        return direction>0?Math.Min(100,(current/step+1)*step):
            Math.Max(0,((current+step-1)/step-1)*step);
    }

    // Delta is measured against the original fixed drag handle, not the
    // already snapped/moved visual. Do not quantize an untouched axis.
    internal static int? Drag(int current,double delta,double extent,double tile,bool snap)
    {
        if(current is <0 or >100 || !double.IsFinite(delta) || !ValidAxis(extent,tile))return null;
        if(delta==0 || extent==tile)return current;
        var origin=(extent-tile)*current/100d+delta;
        return Percent(origin,extent,tile,snap);
    }

    internal static int? Scale(int current,int direction) => (current,direction) switch
    {
        (80,-1 or 0) => 80, (80,1)=>100,
        (100,-1)=>80, (100,0)=>100, (100,1)=>125,
        (125,-1)=>100, (125,0 or 1)=>125,
        _=>null
    };

    internal static bool ValidAxis(double extent,double tile) =>
        double.IsFinite(extent)&&double.IsFinite(tile)&&tile>0&&extent>=tile;
}
