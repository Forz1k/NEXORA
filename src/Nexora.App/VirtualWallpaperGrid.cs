using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Nexora.App;

// Pixel-scrolled, fixed-size wrapping tiles. Keeps one row of overscan on each
// side and leaves a focused tile alive until focus moves, even if it scrolls out.
public sealed class VirtualWallpaperGrid : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty TileWidthProperty = DependencyProperty.Register(
        nameof(TileWidth), typeof(double), typeof(VirtualWallpaperGrid),
        new FrameworkPropertyMetadata(156d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty TileHeightProperty = DependencyProperty.Register(
        nameof(TileHeight), typeof(double), typeof(VirtualWallpaperGrid),
        new FrameworkPropertyMetadata(130d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double TileWidth { get => (double)GetValue(TileWidthProperty); set => SetValue(TileWidthProperty, value); }
    public double TileHeight { get => (double)GetValue(TileHeightProperty); set => SetValue(TileHeightProperty, value); }
    private double width = 156, height = 130, offset;
    private Size viewport, extent;
    private bool resetContainers;
    internal int Columns { get; private set; } = 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (ItemsControl.GetItemsOwner(this) is not { } owner) return default;
        // The gallery is hosted in a bounded viewport. Still never realize all rows if
        // a template or design tool transiently asks for an unbounded dimension.
        var next = new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : 620,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 480);
        var count = owner.Items.Count;
        int anchor = (int)Math.Floor(offset / height) * Columns;
        var fraction = (offset % height) / height;
        var priorHeight = height;
        var priorColumns = Columns;
        width = Math.Clamp(double.IsFinite(TileWidth) ? TileWidth : 156, 1, 2000);
        height = Math.Clamp(double.IsFinite(TileHeight) ? TileHeight : 130, 1, 2000);
        Columns = Math.Clamp((int)(next.Width / width), 1, 7);
        var nextExtent = new Size(next.Width, Math.Ceiling(count / (double)Columns) * height);
        var nextOffset = priorHeight != height || priorColumns != Columns
            ? ((anchor / Columns) + fraction) * height : offset;
        nextOffset = Math.Clamp(nextOffset, 0, Math.Max(0, nextExtent.Height - next.Height));
        if (next != viewport || nextExtent != extent || nextOffset != offset)
        {
            viewport = next;
            extent = nextExtent;
            offset = nextOffset;
            ScrollOwner?.InvalidateScrollInfo();
        }

        // Reading InternalChildren initializes the generator before the first use.
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        if (resetContainers)
        {
            resetContainers = false;
            generator.RemoveAll();
            if (children.Count > 0) RemoveInternalChildRange(0, children.Count);
        }
        int start = Math.Max(0, (int)Math.Floor(offset / height) - 1) * Columns;
        int end = Math.Min(count, ((int)Math.Ceiling((offset + viewport.Height) / height) + 1) * Columns);
        for (int child = children.Count - 1; child >= 0; child--)
        {
            int index = owner.ItemContainerGenerator.IndexFromContainer(children[child]);
            if ((index >= start && index < end) || (index >= 0 && children[child].IsKeyboardFocusWithin)) continue;
            if (index >= 0) generator.Remove(generator.GeneratorPositionFromIndex(index), 1);
            RemoveInternalChildRange(child, 1);
        }

        if (start >= end) return next;
        var first = generator.GeneratorPositionFromIndex(start);
        using (generator.StartAt(first, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
        {
            for (int index = start; index < end; index++)
            {
                if (generator.GenerateNext(out bool realized) is not UIElement tile) break;
                if (VisualTreeHelper.GetParent(tile) != this)
                {
                    int destination = 0;
                    while (destination < children.Count &&
                        owner.ItemContainerGenerator.IndexFromContainer(children[destination]) < index)
                        destination++;
                    if (destination == children.Count) AddInternalChild(tile);
                    else InsertInternalChild(destination, tile);
                    realized = true;
                }
                if (realized) generator.PrepareItemContainer(tile);
                tile.Measure(new Size(width, height));
            }
        }
        return next;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (ItemsControl.GetItemsOwner(this) is not { } owner) return finalSize;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int index = owner.ItemContainerGenerator.IndexFromContainer(InternalChildren[i]);
            if (index >= 0)
                InternalChildren[i].Arrange(new Rect(index % Columns * width, index / Columns * height - offset, width, height));
        }
        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        // Reconcile after all generator changes have completed.
        resetContainers = true;
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        if (ItemsControl.GetItemsOwner(this) is not { } owner || index < 0 || index >= owner.Items.Count) return;
        Reveal(index / Columns * height, height);
        // When ListBox navigation asks for a container, it expects one immediately.
        InvalidateMeasure();
        UpdateLayout();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (rectangle.IsEmpty || visual == this || !IsAncestorOf(visual)) return Rect.Empty;
        var local = visual.TransformToAncestor(this).TransformBounds(rectangle);
        var old = offset;
        Reveal(local.Y + old, local.Height);
        local.Offset(0, old - offset);
        local.Intersect(new Rect(viewport));
        return local;
    }

    private void Reveal(double top, double size)
    {
        if (top < offset || size >= viewport.Height) SetVerticalOffset(top);
        else if (top + size > offset + viewport.Height) SetVerticalOffset(top + size - viewport.Height);
    }

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public ScrollViewer? ScrollOwner { get; set; }
    public double ExtentWidth => extent.Width;
    public double ExtentHeight => extent.Height;
    public double ViewportWidth => viewport.Width;
    public double ViewportHeight => viewport.Height;
    public double VerticalOffset => offset;
    public double HorizontalOffset => 0;
    public void SetVerticalOffset(double value)
    {
        if (double.IsNaN(value)) return;
        double next = Math.Clamp(value, 0, Math.Max(0, extent.Height - viewport.Height));
        if (next == offset) return;
        offset = next;
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public void LineUp() => SetVerticalOffset(offset - 18);
    public void LineDown() => SetVerticalOffset(offset + 18);
    public void PageUp() => SetVerticalOffset(offset - viewport.Height);
    public void PageDown() => SetVerticalOffset(offset + viewport.Height);
    public void MouseWheelUp() => Wheel(-1);
    public void MouseWheelDown() => Wheel(1);
    private void Wheel(int direction)
    {
        int lines = SystemParameters.WheelScrollLines;
        SetVerticalOffset(offset + direction * (lines < 0 ? viewport.Height : lines * 18));
    }
    public void SetHorizontalOffset(double value) { }
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
}
