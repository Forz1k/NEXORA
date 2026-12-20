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
    private Rectangle[] rectangles;
    private readonly Action retired;
    private readonly Func<IntPtr, HostVisibility> observeHost;
    private readonly Func<IntPtr, DesktopWidgetPlacement[], Rectangle[]?> readBounds;
    private readonly uint parentThread, parentProcess;
    private bool disposed;

    internal DesktopWidgetHost(DesktopWidgetPlacement[] placements, Action retired)
        : this(FindDesktopView(IntPtr.Zero).Visible, placements, retired, ObserveDesktopView) { }

    private DesktopWidgetHost(IntPtr parent, DesktopWidgetPlacement[] placements, Action retired,
        Func<IntPtr, HostVisibility> observeHost,
        Func<IntPtr, DesktopWidgetPlacement[], Rectangle[]?>? boundsProvider = null)
    {
        this.parent = parent;
        this.placements = placements;
        this.retired = retired;
        this.observeHost = observeHost;
        readBounds = boundsProvider ?? ReadBounds;
        if (parent == IntPtr.Zero ||
            (parentThread = GetWindowThreadProcessId(parent, out parentProcess)) == 0 || parentProcess == 0 ||
            observeHost(parent) != HostVisibility.Visible || readBounds(parent, placements) is not { } initial || initial.Length != placements.Length)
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
                var card = RenderCard(placements[i].Kind);
                double scale = placements[i].Scale / 100d;
                card.LayoutTransform = new ScaleTransform(scale, scale);
                source.RootVisual = card;
            }
            RefreshLabels();
            foreach (var source in sources)
            {
                RequireSameParent();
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
        DesktopWidgetPlacement[] layout = [new("clock", display, 0, 0), new("calendar", display, 100, 100), new("summary", display, 50, 50, 80), new("network", display, 100, 0)];
        IntPtr[] handles;
        var hostState = HostVisibility.Visible;
        int retirements = 0;
        bool geometryAdjusted = false;
        Rectangle[]? TestBounds(IntPtr parent, DesktopWidgetPlacement[] placements)
        {
            var bounds = ReadBounds(parent, placements);
            if (geometryAdjusted && bounds is { Length: > 0 })
                bounds[0].Offset(1, 0); // Assigned to a fixed-size owned window, not the desktop.
            return bounds;
        }
        using (var widgets = new DesktopWidgetHost(owner, layout, () => retirements++, _ => hostState, TestBounds))
        {
            handles = widgets.sources.Select(source => source.Handle).ToArray();
            if (handles.Length != layout.Length || handles.Distinct().Count() != layout.Length)
                throw new InvalidOperationException("Expected four distinct child windows.");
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

            var network = widgets.labels.Single(x => x.Kind == "network");
            if (network.Value.Text != "↓ —" || string.IsNullOrEmpty(network.Detail.Text))
                throw new InvalidOperationException("An unsampled network card must show unavailable, not zero.");

            // Only hide our own test parent. Windows handles inherited visibility;
            // the app must neither destroy nor re-show either child during that interval.
            try
            {
                if (!SetWindowPos(owner, IntPtr.Zero, 0, 0, 0, 0, 0x0097))
                    throw new InvalidOperationException("Widget QA could not hide its own parent.");
                hostState = DecideHostVisibility(owner, IntPtr.Zero, true, false);
                widgets.CheckAndRefresh(null, EventArgs.Empty);
                if (hostState != HostVisibility.Hidden || handles.Any(h => !IsWindow(h) || IsWindowVisible(h)) || retirements != 0)
                    throw new InvalidOperationException("Temporarily hidden widgets were retired or became visible.");
            }
            finally
            {
                if (!SetWindowPos(owner, IntPtr.Zero, 0, 0, 0, 0, 0x0057))
                    throw new InvalidOperationException("Widget QA could not restore its own parent.");
            }
            hostState = DecideHostVisibility(owner, owner, true, false);
            widgets.CheckAndRefresh(null, EventArgs.Empty);
            if (hostState != HostVisibility.Visible || handles.Any(h => !IsWindowVisible(h)) || retirements != 0)
                throw new InvalidOperationException("Widget children did not follow their original visible parent.");
            geometryAdjusted = true;
            int shiftedFrom = widgets.rectangles[0].X;
            widgets.CheckAndRefresh(null, EventArgs.Empty);
            var shifted = new Point32();
            if (retirements != 0 || !handles.SequenceEqual(widgets.sources.Select(source => source.Handle)) ||
                !ClientToScreen(handles[0], ref shifted) || shifted.X - origin.X != shiftedFrom + 1 ||
                widgets.rectangles[0].X != shiftedFrom + 1 || handles.Any(h => !IsWindowVisible(h)))
                throw new InvalidOperationException("A verified widget geometry change replaced its window or did not move it.");

            if (DecideHostVisibility(owner, IntPtr.Zero, true, true) != HostVisibility.Invalid ||
                DecideHostVisibility(owner, owner, false, false) != HostVisibility.Invalid)
                throw new InvalidOperationException("Ambiguous or missing desktop hosts did not fail closed.");

            hostState = DecideHostVisibility(owner, handles[0], true, false);
            widgets.CheckAndRefresh(null, EventArgs.Empty);
            if (hostState != HostVisibility.Invalid || retirements != 1)
                throw new InvalidOperationException("A replaced desktop host did not retire the widgets.");
            widgets.CheckAndRefresh(null, EventArgs.Empty); // A queued dispatcher tick from the old host.
            if (retirements != 1)
                throw new InvalidOperationException("A stale tick re-retired the widget host.");
        }
        if (handles.Any(IsWindow) || !IsWindow(owner))
            throw new InvalidOperationException("Widget cleanup changed the parent or left live children.");
    }

    private void RequireSameParent()
    {
        if (GetWindowThreadProcessId(parent, out uint process) != parentThread || process != parentProcess)
            throw new InvalidOperationException("Desktop host identity changed.");
    }

    private void VerifyChild(HwndSource source)
    {
        var handle = source.IsDisposed ? IntPtr.Zero : source.Handle;
        const int required = Transparent | Layered | NoActivate;
        if (handle == IntPtr.Zero || GetWindowThreadProcessId(handle, out uint process) == 0 ||
            process != (uint)Environment.ProcessId || GetParent(handle) != parent ||
            (GetWindowLong(handle, -16) & Child) == 0 ||
            (GetWindowLong(handle, -20) & (required | 8)) != required)
            throw new InvalidOperationException("Desktop widget child or click-through style not available.");
    }

    private FrameworkElement RenderCard(string kind)
    {
        var title = new TextBlock { Text = kind switch
        {
            "network" => "СКОРОСТЬ СЕТИ", "summary" => "СИСТЕМА", "cpu" => "ПРОЦЕССОР", "ram" => "ПАМЯТЬ", "uptime" => "ВРЕМЯ РАБОТЫ",
            "clock" => "ЧАСЫ", "disk" => "СИСТЕМНЫЙ ДИСК", _ => "КАЛЕНДАРЬ"
        }, FontSize = 11 };
        var value = new TextBlock { FontSize = 28, FontWeight = FontWeights.SemiBold };
        if (kind is "disk" or "summary" or "network") value.FontSize = 17;
        var detail = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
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

    private long nextDiskSample;
    private readonly WidgetCpuObservation cpu = new();
    private WidgetNetworkSample? lastNetwork;
    private int networkGeneration;
    private bool networkInFlight;
    private bool networkHidden;

    private async void RefreshNetwork(TextBlock value, TextBlock detail)
    {
        if (networkInFlight) return;
        int issued = networkGeneration;
        networkInFlight = true;
        try
        {
            var reading = await DesktopNetworkBadge.RequestSample();
            if (disposed || issued != networkGeneration || !IsWindowVisible(parent)) return;
            // Another consumer can reuse this snapshot; it must not reset an already shown rate.
            if (lastNetwork is { } previous && reading?.Sample == previous) return;
            var rate = lastNetwork is { } before && reading is { } after
                ? WidgetNetworkRate.FromSamples(before, after.Sample) : null;
            lastNetwork = reading?.Sample;
            DesktopNetworkBadge.Render(value, detail, reading, rate);
        }
        finally { networkInFlight = false; }
    }


    private void RefreshLabels()
    {
        var now = DateTime.Now;
        var (time, date) = WidgetClockLabel.Format(now);
        double? usage = labels.Any(x => x.Kind is "cpu" or "summary")
            ? cpu.Observe(ReadOnlySystemCounters.Cpu()) : null;
        var memory = labels.Any(x => x.Kind is "ram" or "summary") ? ReadOnlySystemCounters.Memory() : null;
        foreach (var (value, detail, kind) in labels)
        {
            if (kind == "network")
            {
                if (value.Text.Length == 0) DesktopNetworkBadge.Render(value, detail, null, null);
                RefreshNetwork(value, detail);
                continue;
            }
            if (kind == "cpu")
            {
                value.Text = usage.HasValue ? $"{usage:F0} %" : "—";
                detail.Text = "Загрузка CPU";
                continue;
            }
            if (kind == "summary")
            {
                value.Text = usage.HasValue ? $"CPU  {usage:F0} %" : "CPU  —";
                detail.Text = memory is {} both ? $"RAM  {(both.Total-both.Available)/1073741824d:F1} / {both.Total/1073741824d:F1} ГиБ" : "RAM  —";
                continue;
            }
            if (kind == "ram")
            {
                value.Text = memory is {} m ? $"{(m.Total-m.Available)/1073741824d:F1} ГиБ" : "—";
                detail.Text = memory is {} total ? $"Из {total.Total/1073741824d:F1} ГиБ" : "Нет данных";
                continue;
            }
            if (kind == "uptime")
            {
                var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
                value.Text = $"{up.Hours:00}:{up.Minutes:00}";
                detail.Text = $"Полных суток · {up.Days}";
                continue;
            }
            if (kind == "disk")
            {
                if (Environment.TickCount64 >= nextDiskSample)
                {
                    value.Text = MainWindow.ReadSystemDiskLabel();
                    detail.Text = "Свободно / всего";
                    nextDiskSample = Environment.TickCount64 + 30000;
                }
                continue;
            }
            var next = kind == "clock" ? time : now.ToString("dd.MM.yyyy");
            if (value.Text != next) value.Text = next;
            if (detail.Text != date) detail.Text = date;
        }
    }

    private void CheckAndRefresh(object? sender, EventArgs e)
    {
        if (disposed) return;
        try
        {
            RequireSameParent();
            var state = observeHost(parent);
            if (state == HostVisibility.Invalid)
                throw new InvalidOperationException("Desktop host changed.");
            foreach (var source in sources) VerifyChild(source);
            if (state == HostVisibility.Hidden)
            {
                // In-flight work is read-only and completes on its worker, but cannot update hidden cards.
                if (!networkHidden)
                {
                    networkHidden = true;
                    networkGeneration++;
                    lastNetwork = null;
                    cpu.Reset();
                    foreach (var item in labels.Where(x => x.Kind == "network"))
                        DesktopNetworkBadge.Render(item.Value, item.Detail, null, null);
                }
                return;
            }
            networkHidden = false;
            if (readBounds(parent, placements) is not { } current || current.Length != sources.Count)
                throw new InvalidOperationException("Desktop geometry is unavailable.");
            if (!rectangles.SequenceEqual(current))
            {
                // Move only verified windows owned by NEXORA. Never mutate the parent or activate a child.
                for (int i = 0; i < current.Length; i++)
                {
                    if (current[i] == rectangles[i]) continue;
                    RequireSameParent();
                    VerifyChild(sources[i]);
                    var rect = current[i];
                    if (!SetWindowPos(sources[i].Handle, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height, 0x0214))
                        throw new InvalidOperationException("Owned widget geometry update failed.");
                    VerifyChild(sources[i]);
                }
                rectangles = current;
            }
            RefreshLabels();
        }
        catch (InvalidOperationException)
        {
            Dispose();
            retired();
        }
    }

    private static Rectangle[]? ReadBounds(IntPtr host, DesktopWidgetPlacement[] placements) =>
        TryBounds(host, placements, out var result) ? result : null;

    private static bool TryBounds(IntPtr host, DesktopWidgetPlacement[] placements, out Rectangle[] result)
    {
        result = [];
        var origin = new Point32();
        if (!GetClientRect(host, out var client) || !ClientToScreen(host, ref origin)) return false;
        uint dpi = GetDpiForWindow(host);
        if (dpi == 0) return false;
        var hostRect = new Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
        var screens = Forms.Screen.AllScreens;
        var placed = new List<Rectangle>();
        foreach (var widget in placements)
        {
            double scale = dpi / 96d * widget.Scale / 100d;
            int w = (int)Math.Ceiling(210 * scale), h = (int)Math.Ceiling(98 * scale);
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

    private enum HostVisibility { Invalid, Hidden, Visible }

    private static HostVisibility ObserveDesktopView(IntPtr parent)
    {
        var (visible, expectedFound, ambiguous) = FindDesktopView(parent);
        return DecideHostVisibility(parent, visible, expectedFound, ambiguous);
    }

    private static HostVisibility DecideHostVisibility(IntPtr parent, IntPtr visible, bool expectedFound, bool ambiguous) =>
        !expectedFound || ambiguous ? HostVisibility.Invalid :
        visible == parent ? HostVisibility.Visible :
        visible == IntPtr.Zero ? HostVisibility.Hidden : HostVisibility.Invalid;

    private static (IntPtr Visible, bool ExpectedFound, bool Ambiguous) FindDesktopView(IntPtr expected)
    {
        var shell = GetShellWindow();
        if (shell == IntPtr.Zero || Environment.OSVersion.Version is not { Major: 10, Build: 19045 })
            return default;
        _ = GetWindowThreadProcessId(shell, out uint shellProcess);
        if (shellProcess == 0) return default;
        var result = IntPtr.Zero;
        bool ambiguous = false, expectedFound = false;
        bool enumerated = EnumWindows((root, data) =>
        {
            _ = GetWindowThreadProcessId(root, out uint process);
            if (process != shellProcess) return true;
            if (root != shell)
            {
                var buffer = new System.Text.StringBuilder(48);
                if (GetClassName(root, buffer, buffer.Capacity) == 0 || !string.Equals(buffer.ToString(), "WorkerW", StringComparison.Ordinal))
                    return true;
            }
            var view = FindWindowEx(root, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view == IntPtr.Zero || FindWindowEx(view, IntPtr.Zero, "SysListView32", "FolderView") == IntPtr.Zero ||
                GetWindowThreadProcessId(view, out uint viewProcess) == 0 || viewProcess != shellProcess)
                return true;
            if (view == expected) expectedFound = true;
            if (!IsWindowVisible(view)) return true;
            if (result != IntPtr.Zero) { ambiguous = true; return false; }
            result = view;
            return true;
        }, IntPtr.Zero);
        return !enumerated || ambiguous ? (IntPtr.Zero, false, true) : (result, expectedFound, false);
    }

    internal static IntPtr IconRoot() => GetParent(FindDesktopView(IntPtr.Zero).Visible);

    // A pre-existing shell-owned layer below the icon root only. Never ask Explorer
    // to create one or take over another renderer's child window.
    internal static (IntPtr Parent, Rectangle Bounds) WallpaperLayer(IntPtr owned, string? display = null, IReadOnlySet<IntPtr>? registered = null)
    {
        var view = FindDesktopView(IntPtr.Zero).Visible;
        var screen = display == null ? Forms.Screen.PrimaryScreen :
            Forms.Screen.AllScreens.FirstOrDefault(x => x.DeviceName == display);
        if (view == IntPtr.Zero || screen == null) return default;
        var root = GetParent(view);
        if (root == IntPtr.Zero || GetWindowThreadProcessId(view, out uint shell) == 0) return default;
        var layer = FindWindowEx(IntPtr.Zero, root, "WorkerW", null);
        if (layer == IntPtr.Zero || !IsWindowVisible(layer) ||
            GetWindowThreadProcessId(layer, out uint pid) == 0 || pid != shell)
            return default;
        if (registered is null)
        {
            if (FindWindowEx(layer, IntPtr.Zero, null, null) != owned ||
                (owned != IntPtr.Zero && (GetParent(owned) != layer || FindWindowEx(layer, owned, null, null) != IntPtr.Zero)))
                return default;
        }
        else
        {
            var children = new List<(IntPtr Handle, Rectangle Bounds)>();
            var currentProcess = (uint)Environment.ProcessId;
            for (var child = FindWindowEx(layer, IntPtr.Zero, null, null); child != IntPtr.Zero;
                child = FindWindowEx(layer, child, null, null))
            {
                if (children.Count >= WallpaperSessions<object>.Limit || !registered.Contains(child) ||
                    GetParent(child) != layer || GetWindowThreadProcessId(child, out uint owner) == 0 ||
                    owner != currentProcess || !GetWindowRect(child, out var rect)) return default;
                children.Add((child, Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)));
            }
            if (!WallpaperLayerOccupancy.Allows(owned, screen.Bounds, registered, children)) return default;
        }
        Point32 origin = default;
        if (!ClientToScreen(layer, ref origin) || !GetClientRect(layer, out var area)) return default;
        var bounds = screen.Bounds;
        bounds.Offset(-origin.X, -origin.Y);
        return new Rectangle(0, 0, area.Right, area.Bottom).Contains(bounds) ? (layer, bounds) : default;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= CheckAndRefresh;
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect32 rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point32 point);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
