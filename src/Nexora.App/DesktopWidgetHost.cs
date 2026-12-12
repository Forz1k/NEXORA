using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;
using Rectangle = System.Drawing.Rectangle;

namespace Nexora.App;

// Child HWNDs of the actual desktop icon view, never top-level fallback windows.
// No Explorer messages, injection, subclassing, reparenting, or wallpaper changes.
internal sealed class DesktopWidgetHost : IDisposable
{
    private const int Child = 0x40000000;
    private const int Transparent = 0x20, Layered = 0x80000, NoActivate = 0x08000000;
    private readonly List<HwndSource> sources = [];
    private readonly List<(TextBlock Value, TextBlock Detail, string Kind)> labels = [];
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly IntPtr parent;
    private readonly DesktopWidgetPlacement[] placements;
    private readonly Rectangle[] rectangles;
    private readonly Action retired;
    private bool disposed;

    internal DesktopWidgetHost(DesktopWidgetPlacement[] placements, Action retired)
        : this(FindDesktopView(), placements, retired) { }

    private DesktopWidgetHost(IntPtr parent, DesktopWidgetPlacement[] placements, Action retired)
    {
        this.parent = parent;
        this.placements = placements;
        this.retired = retired;
        if (parent == IntPtr.Zero || !TryBounds(parent, placements, out var initial))
            throw new InvalidOperationException("Desktop icon view or selected display unavailable.");
        rectangles = initial;
        try
        {
            for (int i = 0; i < placements.Length; i++)
            {
                var bounds = rectangles[i];
                var p = new HwndSourceParameters("NEXORA Desktop Widget", bounds.Width, bounds.Height)
                {
                    ParentWindow = parent,
                    PositionX = bounds.Left,
                    PositionY = bounds.Top,
                    WindowStyle = Child,
                    ExtendedWindowStyle = Transparent | NoActivate,
                    UsesPerPixelTransparency = true,
                    AcquireHwndFocusInMenuMode = false
                };
                var source = new HwndSource(p);
                sources.Add(source);
                VerifyChild(source);
                source.RootVisual = RenderCard(placements[i].Kind);
            }
            RefreshLabels();
            foreach (var source in sources)
            {
                VerifyChild(source);
                if (!SetWindowPos(source.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0053))
                    throw new InvalidOperationException("Desktop widget could not be shown.");
            }
            timer.Tick += CheckAndRefresh;
            timer.Start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static void VerifyHostedChildWindows(Window testWindow)
    {
        var owner = new WindowInteropHelper(testWindow).Handle;
        if (owner == IntPtr.Zero || GetWindowThreadProcessId(owner, out uint pid) == 0 ||
            pid != (uint)Environment.ProcessId)
            throw new InvalidOperationException("Widget QA requires its own live parent window.");
        var display = Forms.Screen.FromHandle(owner).DeviceName;
        DesktopWidgetPlacement[] layout = [new("clock", display, 0, 0), new("calendar", display, 100, 100)];
        IntPtr[] handles;
        using (var widgets = new DesktopWidgetHost(owner, layout, () => { }))
        {
            handles = widgets.sources.Select(source => source.Handle).ToArray();
            if (handles.Length != 2 || handles[0] == handles[1])
                throw new InvalidOperationException("Expected two distinct child windows.");
            var origin = new Point32();
            if (!ClientToScreen(owner, ref origin)) throw new InvalidOperationException("Parent origin unavailable.");
            for (int i = 0; i < handles.Length; i++)
            {
                widgets.VerifyChild(widgets.sources[i]);
                var childOrigin = new Point32();
                var expected = widgets.rectangles[i];
                if (!IsWindowVisible(handles[i]) || !ClientToScreen(handles[i], ref childOrigin) ||
                    !GetClientRect(handles[i], out var area) ||
                    childOrigin.X - origin.X != expected.X || childOrigin.Y - origin.Y != expected.Y ||
                    area.Right != expected.Width || area.Bottom != expected.Height ||
                    widgets.labels[i].Value.Text.Length == 0)
                    throw new InvalidOperationException("Visible child placement or label differs from the layout.");
            }
        }
        if (handles.Any(IsWindow) || !IsWindow(owner))
            throw new InvalidOperationException("Widget cleanup changed the parent or left live children.");
    }

    private void VerifyChild(HwndSource source)
    {
        var handle = source.Handle;
        const int required = Transparent | Layered | NoActivate;
        if (handle == IntPtr.Zero || GetParent(handle) != parent ||
            (GetWindowLong(handle, -16) & Child) == 0 ||
            (GetWindowLong(handle, -20) & (required | 8)) != required)
            throw new InvalidOperationException("Desktop widget child or click-through style not available.");
    }

    private FrameworkElement RenderCard(string kind)
    {
        var title = new TextBlock { Text = kind == "clock" ? "ЧАСЫ" : "КАЛЕНДАРЬ", FontSize = 11 };
        var value = new TextBlock { FontSize = 28, FontWeight = FontWeights.SemiBold };
        var detail = new TextBlock { FontSize = 12 };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        value.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        detail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        labels.Add((value, detail, kind));
        var panel = new StackPanel();
        panel.Children.Add(title);
        panel.Children.Add(value);
        panel.Children.Add(detail);
        var card = new Border
        {
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 8, 14, 8), Child = panel, IsHitTestVisible = false
        };
        card.SetResourceReference(Border.BackgroundProperty, "Panel");
        card.SetResourceReference(Border.BorderBrushProperty, "Divider");
        return card;
    }

    private void RefreshLabels()
    {
        var now = DateTime.Now;
        var (time, date) = WidgetClockLabel.Format(now);
        foreach (var (value, detail, kind) in labels)
        {
            var next = kind == "clock" ? time : now.ToString("dd.MM.yyyy");
            if (value.Text != next) value.Text = next;
            if (detail.Text != date) detail.Text = date;
        }
    }

    private void CheckAndRefresh(object? sender, EventArgs e)
    {
        try
        {
            if (FindDesktopView() != parent || !TryBounds(parent, placements, out var current) ||
                !rectangles.SequenceEqual(current))
                throw new InvalidOperationException("Desktop host or geometry changed.");
            foreach (var source in sources) VerifyChild(source);
            RefreshLabels();
        }
        catch (InvalidOperationException)
        {
            Dispose();
            retired();
        }
    }

    private static bool TryBounds(IntPtr host, DesktopWidgetPlacement[] placements, out Rectangle[] result)
    {
        result = [];
        var origin = new Point32();
        if (!GetClientRect(host, out var client) || !ClientToScreen(host, ref origin)) return false;
        uint dpi = GetDpiForWindow(host);
        if (dpi == 0) return false;
        int w = (int)Math.Ceiling(210 * dpi / 96d), h = (int)Math.Ceiling(98 * dpi / 96d);
        var hostRect = new Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
        var screens = Forms.Screen.AllScreens;
        var placed = new List<Rectangle>();
        foreach (var widget in placements)
        {
            var monitor = screens.FirstOrDefault(x => x.DeviceName == widget.Display);
            if (monitor is null) return false;
            var work = Rectangle.Intersect(monitor.WorkingArea, hostRect);
            if (work.Width < w || work.Height < h) return false;
            int x = work.Left - origin.X + (int)((work.Width - w) * widget.X / 100d);
            int y = work.Top - origin.Y + (int)((work.Height - h) * widget.Y / 100d);
            placed.Add(new Rectangle(x, y, w, h));
        }
        result = [.. placed];
        return true;
    }

    private static IntPtr FindDesktopView()
    {
        var shell = GetShellWindow();
        if (shell == IntPtr.Zero || Environment.OSVersion.Version is not { Major: 10, Build: 19045 })
            return IntPtr.Zero;
        _ = GetWindowThreadProcessId(shell, out uint shellProcess);
        if (shellProcess == 0) return IntPtr.Zero;
        var result = IntPtr.Zero;
        bool ambiguous = false;
        EnumWindows((root, data) =>
        {
            _ = GetWindowThreadProcessId(root, out uint process);
            if (process != shellProcess || !IsWindowVisible(root)) return true;
            if (root != shell)
            {
                var buffer = new System.Text.StringBuilder(48);
                if (GetClassName(root, buffer, buffer.Capacity) == 0 || !string.Equals(buffer.ToString(), "WorkerW", StringComparison.Ordinal))
                    return true;
            }
            var view = FindWindowEx(root, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view == IntPtr.Zero || !IsWindowVisible(view) ||
                FindWindowEx(view, IntPtr.Zero, "SysListView32", "FolderView") == IntPtr.Zero)
                return true;
            if (result != IntPtr.Zero) { ambiguous = true; return false; }
            result = view;
            return true;
        }, IntPtr.Zero);
        return ambiguous ? IntPtr.Zero : result;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        foreach (var source in sources) source.Dispose();
        sources.Clear();
        labels.Clear();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect32 { public int Left, Top, Right, Bottom; }
    private delegate bool EnumProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect32 rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point32 point);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
