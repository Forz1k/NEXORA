using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class EffectAtmosphere
{
    private static readonly Brush MoonHalo = Mist(0x87BFF5, 146);
    private static readonly Brush Moon = Dot(0xEBF8FF, 245);
    private static readonly Brush[] SnowTints = CreateSnowTints();
    private static readonly Brush FarFirs = Dot(0x183D54, 203);
    private static readonly Brush NearFirs = Dot(0x112A3F, 248);
    private static readonly Brush WinterBank = Dot(0x0F2639, 250);
    private static readonly Geometry FarTreeline = Firs(0.94, 0.17, 0.046, 13);
    private static readonly Geometry NearTreeline = Firs(1.02, 0.24, 0.068, 10);
    private static readonly Pen GarlandWire = Thread(Dot(0xB8925A, 180), 1.4);
    private static readonly Brush GarlandBackdrop = Mist(0xF5AE4F, 104);
    private static readonly Brush[] BulbHalos = [Mist(0xFFD369, 190), Mist(0xFC807C, 164), Mist(0xA9E0B8, 160)];
    private static readonly Brush[] Bulbs = [Dot(0xFFF0B0, 255), Dot(0xFFB4A6, 255), Dot(0xDEFFE2, 255)];
    private static readonly Brush[] Cores = [Dot(0xFFFCDF, 245), Dot(0xFFE6D9, 245), Dot(0xF0FFEF, 245)];

    private StreamGeometry? garlandCable;
    private Size garlandCableSize;
    private RenderTargetBitmap? winterBackdrop;
    private (double Width, double Height, double DpiX, double DpiY) winterKey;
    internal int WinterBackdropBuilds { get; private set; }
    internal bool HostedWinterReference { get; set; }

    private void DrawWinterBackdrop(DrawingContext dc, double w, double h)
    {
        dc.DrawEllipse(MoonHalo, null, new Point(w * 0.73, h * 0.28), w * 0.38, h * 0.76);
        double moonRadius = Math.Min(w * 0.046, h * 0.115);
        dc.DrawEllipse(Moon, null, new Point(w * 0.75, h * 0.30), moonRadius, moonRadius);

        dc.PushTransform(new ScaleTransform(w, h));
        dc.DrawGeometry(FarFirs, null, FarTreeline);
        dc.DrawEllipse(WinterBank, null, new Point(0.54, 1.06), 0.78, 0.19);
        dc.DrawGeometry(NearFirs, null, NearTreeline);
        dc.Pop();
    }

    private void DrawSnowScene(DrawingContext dc, double w, double h, long elapsed)
    {
        if (HostedWinterReference)
        {
            DrawWinterBackdrop(dc, w, h);
            DrawSnowReference(dc, w, h, elapsed);
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        var key = (w, h, dpi.DpiScaleX, dpi.DpiScaleY);
        if (key != winterKey)
        {
            winterKey = key;
            winterBackdrop = null;
            if (WinterBackdropBudget.PixelSize(w, h, dpi.DpiScaleX, dpi.DpiScaleY) is { } pixels)
            {
                var image = new RenderTargetBitmap(pixels.Width, pixels.Height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                var drawing = new DrawingVisual();
                using (var buffer = drawing.RenderOpen()) DrawWinterBackdrop(buffer, w, h);
                image.Render(drawing);
                image.Freeze();
                winterBackdrop = image;
                WinterBackdropBuilds++;
            }
        }
        if (winterBackdrop is not null)
        {
            // Preserve its natural DIP dimensions; the rounded extra pixel is clipped by the scene.
            dc.DrawImage(winterBackdrop, new Rect(0, 0, winterBackdrop.Width, winterBackdrop.Height));
        }
        else DrawWinterBackdrop(dc, w, h);

        for (int row = 0; row < Quality.Snowflakes; row++)
        {
            int i = EffectsQuality.SampleIndex(row, Quality.Snowflakes, HolidayEffectsMotion.SnowCount);
            var flake = HolidayEffectsMotion.Snowflake(i, elapsed);
            int shade = WinterBackdropBudget.OpacityIndex(flake.Opacity);
            if (shade == 0) continue;
            double depth = flake.Radius * 5;
            dc.DrawEllipse(SnowTints[shade], null, new Point(w * flake.X + pointerOffset.X * depth, h * flake.Y + pointerOffset.Y * depth),
                flake.Radius, flake.Radius);
        }
    }

    private void DrawSnowReference(DrawingContext dc, double w, double h, long elapsed)
    {
        for (int row = 0; row < Quality.Snowflakes; row++)
        {
            int i = EffectsQuality.SampleIndex(row, Quality.Snowflakes, HolidayEffectsMotion.SnowCount);
            var flake = HolidayEffectsMotion.Snowflake(i, elapsed);
            dc.PushOpacity(flake.Opacity);
            double depth = flake.Radius * 5;
            dc.DrawEllipse(SnowTints[^1], null, new Point(w * flake.X + pointerOffset.X * depth, h * flake.Y + pointerOffset.Y * depth),
                flake.Radius, flake.Radius);
            dc.Pop();
        }
    }

    private static Brush[] CreateSnowTints()
    {
        var result = new Brush[WinterBackdropBudget.SnowOpacitySteps];
        for (int i = 0; i < result.Length; i++)
            result[i] = Dot(0xEDF9FF, (byte)Math.Round(245d * i / (result.Length - 1)));
        return result;
    }

    private void DrawGarlandScene(DrawingContext dc, double w, double h, long elapsed)
    {
        dc.DrawEllipse(GarlandBackdrop, null, new Point(w * 0.57, h * 0.42), w * 0.65, h * 0.67);
        var sizeOfCable = new Size(w, h);
        if (garlandCable is null || garlandCableSize != sizeOfCable)
        {
            var cable = new StreamGeometry();
            using (var points = cable.Open())
            {
                points.BeginFigure(new Point(0, h * 0.10), false, false);
                points.QuadraticBezierTo(new Point(w * 0.50, h * 0.64), new Point(w, h * 0.10), true, false);
            }
            cable.Freeze();
            garlandCable = cable;
            garlandCableSize = sizeOfCable;
        }
        dc.DrawGeometry(null, GarlandWire, garlandCable);
        for (int i = 0; i < HolidayEffectsMotion.BulbCount; i++)
        {
            double x = 0.065 + 0.87 * i / (HolidayEffectsMotion.BulbCount - 1);
            double cableY = h * (0.10 + 1.08 * x * (1 - x));
            double stem = h * (i % 2 == 0 ? 0.090 : 0.061);
            double bulbSize = Math.Clamp(h * 0.025, 3.2, 8.5);
            var position = new Point(w * x, cableY + stem + bulbSize * 0.60);
            int tint = i % Bulbs.Length;
            dc.DrawLine(GarlandWire, new Point(position.X, cableY), new Point(position.X, cableY + stem));
            dc.PushOpacity(HolidayEffectsMotion.GarlandGlow(i, elapsed));
            dc.DrawEllipse(BulbHalos[tint], null, position, bulbSize * 5.2, bulbSize * 5.9);
            dc.DrawEllipse(Bulbs[tint], null, position, bulbSize * 0.79, bulbSize * 1.04);
            dc.DrawEllipse(Cores[tint], null, new Point(position.X - bulbSize * 0.18, position.Y - bulbSize * 0.20),
                bulbSize * 0.33, bulbSize * 0.42);
            dc.Pop();
        }

        for (int row = 0; row < Quality.GarlandSpecks; row++)
        {
            int i = EffectsQuality.SampleIndex(row, Quality.GarlandSpecks, 13);
            var dot = EffectsAtmosphere.Particle(i, elapsed);
            double size = dot.Radius * 1.6;
            dc.PushOpacity(0.24);
            double amount = EffectsParallax.Amplitude(dot.Depth);
            dc.DrawEllipse(BulbHalos[i % 3], null, new Point(w * dot.X + pointerOffset.X * amount,
                h * (0.53 + 0.43 * dot.Y) + pointerOffset.Y * amount), size * 4, size * 4);
            dc.Pop();
        }
    }

    private static Pen Thread(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    private static Geometry Firs(double ground, double height, double width, int count)
    {
        var shape = new StreamGeometry();
        using (var line = shape.Open())
        {
            for (int i = 0; i < count; i++)
            {
                double x = (i - 0.12) / (count - 1.2);
                double trunk = height * (0.70 + (i * 13 % 9) * 0.07);
                double half = width * (0.54 + (i * 7 % 5) * 0.09);
                double top = ground - trunk;
                line.BeginFigure(new Point(x, top), true, true);
                line.PolyLineTo(new Point[]
                {
                    new(x + half * 0.52, top + trunk * 0.40), new(x + half * 0.28, top + trunk * 0.37),
                    new(x + half * 0.78, top + trunk * 0.66), new(x + half * 0.52, top + trunk * 0.62),
                    new(x + half, ground), new(x - half, ground),
                    new(x - half * 0.52, top + trunk * 0.62), new(x - half * 0.78, top + trunk * 0.66),
                    new(x - half * 0.28, top + trunk * 0.37), new(x - half * 0.52, top + trunk * 0.40)
                }, true, false);
            }
        }
        shape.Freeze();
        return shape;
    }
}
