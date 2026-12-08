using System;
using System.Windows;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class EffectAtmosphere
{
    private static readonly Brush RainNightGlow = Mist(0x417EB7, 180);
    private static readonly Brush RainLampHalo = Mist(0xFFC36E, 168);
    private static readonly Brush RainWaterGlow = Mist(0x67C3D0, 153);
    private static readonly Brush RainShadow = Dot(0x101D2D, 223);
    private static readonly Brush RainLamp = Dot(0xFFE2A4, 225);
    private static readonly Pen RainSurface = Thread(Dot(0x90C8D6, 105), 1.0);
    private static readonly Pen RainRing = Thread(Dot(0xA7E6F6, 206), 1.15);
    private static readonly Pen[] RainStreaks =
        [Thread(Dot(0xB6CFED, 172), 0.85), Thread(Dot(0xC2E8FA, 217), 1.10), Thread(Dot(0xDCF3FF, 240), 1.30)];

    private void DrawRainScene(DrawingContext dc, double w, double h, long elapsed)
    {
        double cycle = (Math.Max(0, elapsed) % 12_000) * (2 * Math.PI / 12_000);
        dc.DrawEllipse(RainNightGlow, null, new Point(w * 0.26, h * 0.26), w * 0.56, h * 0.67);
        var pavement = new Rect(0, h * 0.67, w, h * 0.33);
        dc.DrawRectangle(RainShadow, null, pavement);
        dc.DrawLine(RainSurface, new Point(0, h * 0.67), new Point(w, h * 0.67));
        double lampSize = Math.Clamp(h * 0.009, 1.4, 4.5);
        for (int lamp = 0; lamp < 5; lamp++)
        {
            double x = w * (0.14 + lamp * 0.18);
            double y = h * (0.53 - (lamp % 3) * 0.047);
            double glow = 0.86 + 0.10 * Math.Sin(cycle + lamp * 0.9);
            dc.PushOpacity(glow);
            dc.DrawEllipse(lamp % 3 == 2 ? RainWaterGlow : RainLampHalo, null, new Point(x, y), w * 0.10, h * 0.24);
            dc.DrawEllipse(RainLamp, null, new Point(x, y), lampSize, lampSize);
            dc.DrawEllipse(lamp % 3 == 2 ? RainWaterGlow : RainLampHalo, null, new Point(x + 7, h * 0.84), w * 0.11, h * 0.09);
            dc.Pop();
        }

        bool economy = Quality.UpdateLimit == 15;
        int droplets = economy ? RainSceneMotion.DropCount / 2 : RainSceneMotion.DropCount;
        int ripples = economy ? 3 : RainSceneMotion.RippleCount;
        for (int row = 0; row < droplets; row++)
        {
            int i = EffectsQuality.SampleIndex(row, droplets, RainSceneMotion.DropCount);
            var rain = RainSceneMotion.Drop(i, elapsed);
            double parallax = EffectsParallax.Amplitude(rain.Depth);
            double x = w * rain.X + pointerOffset.X * parallax;
            double y = h * rain.Y + pointerOffset.Y * parallax;
            double length = h * rain.Length;
            dc.PushOpacity(rain.Opacity);
            dc.DrawLine(RainStreaks[rain.Depth], new Point(x, y), new Point(x + length * 0.27, y + length));
            dc.Pop();
        }
        for (int i = 0; i < ripples; i++)
        {
            var ring = RainSceneMotion.Ripple(i, elapsed);
            dc.PushOpacity(ring.Opacity);
            dc.DrawEllipse(null, RainRing, new Point(w * ring.X, h * ring.Y), w * ring.Radius * 0.72, h * ring.Radius * 0.64);
            dc.Pop();
        }
    }
}
