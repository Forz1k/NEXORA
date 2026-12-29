using System;
using System.Windows;
using System.Windows.Media;

namespace Nexora.App;

// Scrolling history of measured output peaks. Without measurements it draws quiet dots, never an invented wave.
public sealed class StudioWaveform : FrameworkElement
{
    private const double Step = 5, Bar = 2.6;
    private readonly double[] history = new double[96];
    private int head;

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush),
        typeof(StudioWaveform), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public void Push(double peak)
    {
        history[head] = double.IsFinite(peak) ? Math.Clamp(peak, 0, 1) : 0;
        head = (head + 1) % history.Length;
        InvalidateVisual();
    }

    public void Clear()
    {
        Array.Clear(history);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        int count = Math.Min(history.Length, (int)(ActualWidth / Step));
        for (int i = 0; i < count; i++)
        {
            // Newest on the right; the oldest third fades out as in the reference.
            double value = Math.Sqrt(history[(head - 1 - i + history.Length * 2) % history.Length]);
            double height = Math.Max(Bar, value * ActualHeight);
            double x = ActualWidth - (i + 1) * Step + (Step - Bar) / 2;
            drawingContext.PushOpacity(Math.Clamp(1.35 - 1.1 * i / Math.Max(1, count), .25, 1));
            drawingContext.DrawRoundedRectangle(Fill, null, new Rect(x, (ActualHeight - height) / 2, Bar, height), Bar / 2, Bar / 2);
            drawingContext.Pop();
        }
    }
}
