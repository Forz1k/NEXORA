using System;
using System.Windows;
using System.Windows.Media;

namespace Nexora.App;

// A read-only ring. NaN means "no measurement" and draws the empty track only, never a zero reading.
public sealed class StudioArcGauge : FrameworkElement
{
    private const double StartAngle = 135, SweepAngle = 270;

    public static readonly DependencyProperty ReadingProperty = DependencyProperty.Register(nameof(Reading), typeof(double),
        typeof(StudioArcGauge), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush),
        typeof(StudioArcGauge), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush),
        typeof(StudioArcGauge), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(nameof(Thickness), typeof(double),
        typeof(StudioArcGauge), new FrameworkPropertyMetadata(5d, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Reading { get => (double)GetValue(ReadingProperty); set => SetValue(ReadingProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    protected override void OnRender(DrawingContext drawingContext)
    {
        double radius = Math.Min(ActualWidth, ActualHeight) / 2 - Thickness * 1.25;
        if (radius <= 1) return;
        var centre = new Point(ActualWidth / 2, ActualHeight / 2);
        DrawArc(drawingContext, centre, radius, SweepAngle, Track);
        if (double.IsNaN(Reading)) return;
        double part = Math.Clamp(Reading, 0, 100) / 100;
        if (part <= 0) return;
        // Two wide translucent strokes read as a soft halo without a bitmap effect.
        drawingContext.PushOpacity(.10); DrawArc(drawingContext, centre, radius, SweepAngle * part, Fill, 2.4); drawingContext.Pop();
        drawingContext.PushOpacity(.18); DrawArc(drawingContext, centre, radius, SweepAngle * part, Fill, 1.7); drawingContext.Pop();
        DrawArc(drawingContext, centre, radius, SweepAngle * part, Fill);
    }

    private void DrawArc(DrawingContext context, Point centre, double radius, double sweep, Brush? brush, double scale = 1)
    {
        if (brush is null) return;
        Point At(double degrees)
        {
            double angle = degrees * Math.PI / 180;
            return new Point(centre.X + radius * Math.Cos(angle), centre.Y + radius * Math.Sin(angle));
        }
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(At(StartAngle), false, false);
            path.ArcTo(At(StartAngle + sweep), new Size(radius, radius), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        var pen = new Pen(brush, Thickness * scale) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (pen.CanFreeze) pen.Freeze();
        context.DrawGeometry(null, pen, geometry);
    }
}
