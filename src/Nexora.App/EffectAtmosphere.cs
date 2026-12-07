using System;
using System.Windows;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class EffectAtmosphere : FrameworkElement
{
    private static readonly Brush[][] Palettes =
    [
        [Mist(0xB75DDF, 136), Mist(0xF9A3BE, 114), Mist(0x779EFF, 100), Dot(0xCFCAFC, 100), Dot(0xDBDDFF, 160), Dot(0xFFF0E8, 205)],
        [Mist(0x2BB9B1, 150), Mist(0x8FFFE8, 114), Mist(0x3B80DD, 110), Dot(0xA7E9E8, 105), Dot(0xC0FAF5, 159), Dot(0xE2FFF2, 205)],
        [Mist(0xD43B68, 122), Mist(0xFFE0A6, 116), Mist(0xF79563, 99), Dot(0xF1AAB5, 104), Dot(0xFFE0B5, 158), Dot(0xFFF5CE, 203)]
    ];
    private static readonly Brush[] CursorGlows =
        [Mist(0xE5C5FF, 185), Mist(0x9EFFEF, 185), Mist(0xFFE0AE, 185),
         Mist(0xCCE8FF, 185), Mist(0xFFE2A4, 185), Mist(0xBCE7FF, 185)];
    private EffectsCursorTrail? cursorTrail;
    internal double AudioGlow { get; private set; }
    private int palette;
    private long elapsed;
    private EffectsOffset pointerOffset;
    private RectangleGeometry? sceneClip;
    internal EffectsQuality Quality { get; private set; } = EffectsQuality.FromSelection(1);

    internal void Update(int preset, long milliseconds, EffectsOffset offset, EffectsQuality quality, EffectsCursorTrail? trail = null, double audioGlow = 0)
    {
        palette = preset is >= 0 and <= 5 ? preset : 0;
        elapsed = milliseconds;
        pointerOffset = offset;
        Quality = quality;
        cursorTrail = trail;
        AudioGlow = audioGlow;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w <= 1 || h <= 1) return;
        // Clip the soft light fields and specks to the preview, never the desktop.
        var bounds = new Rect(0, 0, w, h);
        if (sceneClip is null || sceneClip.Rect != bounds)
        {
            sceneClip = new RectangleGeometry(bounds, 11, 11);
            sceneClip.Freeze();
        }
        dc.PushClip(sceneClip);
        if (palette >= 3)
        {
            if (palette == 3) DrawSnowScene(dc, w, h, elapsed);
            else if (palette == 4) DrawGarlandScene(dc, w, h, elapsed);
            else DrawRainScene(dc, w, h, elapsed);
        }
        else DrawAtmosphere(dc, w, h);
        DrawAudioGlow(dc, w, h);
        DrawCursorTrail(dc, w, h);
        dc.Pop();
    }

    private void DrawAtmosphere(DrawingContext dc, double w, double h)
    {
        var brushes = Palettes[palette];
        Point DepthShift(Point at, int depth)
        {
            double amount = EffectsParallax.Amplitude(depth);
            return new(at.X + pointerOffset.X * amount, at.Y + pointerOffset.Y * amount);
        }
        double t = (Math.Max(0, elapsed) % 24_000) * (2 * Math.PI / 24_000);
        dc.DrawEllipse(brushes[0], null, DepthShift(new Point(w * (0.32 + 0.15 * Math.Sin(t)), h * (0.34 + 0.11 * Math.Cos(t))), 0),
            w * 0.52, h * 0.75);
        dc.DrawEllipse(brushes[1], null, DepthShift(new Point(w * (0.72 + 0.12 * Math.Cos(t)), h * (0.67 + 0.14 * Math.Sin(t))), 1),
            w * 0.45, h * 0.85);
        dc.DrawEllipse(brushes[2], null, DepthShift(new Point(w * (0.65 + 0.12 * Math.Sin(t + 1.1)), h * (0.10 + 0.16 * Math.Cos(t))), 2),
            w * 0.37, h * 0.64);
        for (int row = 0; row < Quality.AtmosphereParticles; row++)
        {
            int i = EffectsQuality.SampleIndex(row, Quality.AtmosphereParticles, EffectsAtmosphere.ParticleCount);
            var dot = EffectsAtmosphere.Particle(i, elapsed);
            var position = DepthShift(new Point(w * dot.X, h * dot.Y), dot.Depth);
            if (i % 9 == 6)
                dc.DrawEllipse(brushes[dot.Depth], null, position, dot.Radius * 2.6, dot.Radius * 2.6);
            dc.DrawEllipse(brushes[3 + dot.Depth], null, position, dot.Radius, dot.Radius);
        }
    }

    internal int VisibleCursorGlows
    {
        get
        {
            Span<EffectsTrailGlow> points = stackalloc EffectsTrailGlow[EffectsCursorTrail.Capacity];
            return cursorTrail?.CopyVisible(elapsed, points) ?? 0;
        }
    }

    private void DrawAudioGlow(DrawingContext dc, double w, double h)
    {
        if (AudioGlow <= 0) return;
        dc.PushOpacity(0.65 * AudioGlow);
        dc.DrawEllipse(CursorGlows[palette], null, new Point(w / 2, h * 0.96),
            w * (0.32 + 0.25 * AudioGlow), h * (0.12 + 0.24 * AudioGlow));
        dc.Pop();
    }

    private void DrawCursorTrail(DrawingContext dc, double w, double h)
    {
        if (cursorTrail is null) return;
        Span<EffectsTrailGlow> points = stackalloc EffectsTrailGlow[EffectsCursorTrail.Capacity];
        int count = cursorTrail.CopyVisible(elapsed, points);
        int start = Quality.UpdateLimit == 15 ? Math.Max(0, count - 6) : 0;
        for (int i = start; i < count; i++)
        {
            var p = points[i];
            double radius = 3 + 18 * p.Strength;
            dc.PushOpacity(0.7 * p.Strength);
            dc.DrawEllipse(CursorGlows[palette], null, new Point(w * p.X, h * p.Y), radius, radius);
            dc.Pop();
        }
    }

    private static Color Hue(uint rgb, byte alpha) => Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Brush Mist(uint rgb, byte alpha)
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop(Hue(rgb, alpha), 0));
        brush.GradientStops.Add(new GradientStop(Hue(rgb, (byte)(alpha / 3)), 0.57));
        brush.GradientStops.Add(new GradientStop(Hue(rgb, 0), 1));
        brush.Freeze();
        return brush;
    }

    private static Brush Dot(uint rgb, byte alpha)
    {
        var brush = new SolidColorBrush(Hue(rgb, alpha));
        brush.Freeze();
        return brush;
    }
}
