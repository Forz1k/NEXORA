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
internal sealed partial class DesktopWidgetHost : IDisposable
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
    private readonly Func<DesktopWidgetGeometryStamp, DesktopWidgetPlacement[], Rectangle[]?> readBounds;
    private readonly DesktopWidgetGeometryCadence geometry = new();
    private readonly Func<long> monotonicMilliseconds;
    private readonly bool needsClock, needsCpu, needsMemory, needsUptime, needsGpu, hasLiveMetrics;
    private readonly uint parentThread, parentProcess;
    private bool disposed;
    private System.Threading.Mutex? ownerLease;
    private bool ownsLease;
    private readonly bool onlySyntheticSecondary;
    private readonly string? expectedQaTarget;
    internal Action<DesktopWidgetHost>? OnIsolatedFrame { get; set; }
    internal static bool QaLayoutKinds(DesktopWidgetPlacement[] layout) => layout.Length is >= 5 and <= 6 &&
        layout.All(p => p.Kind is "clock" or "cpu" or "ram" or "gpu" or "vram" or "network") &&
        layout.Select(p => p.Display).Distinct(StringComparer.Ordinal).Count() == 1;
    internal static bool QaOnlySecondary(DesktopWidgetPlacement[] layout, string? pinned)
    {
        if (!QaLayoutKinds(layout) || pinned is not { Length: 64 }) return false;
        try
        {
            var screens = Forms.Screen.AllScreens;
            return screens.Length == 2 && screens.Count(s => s.Primary) == 1 &&
                screens.Any(s => !s.Primary && s.DeviceName == layout[0].Display) &&
                string.Equals(DesktopWorkerWallpaper.DisplayToken(layout[0].Display), pinned, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or
            ExternalException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return false; }
    }


    internal DesktopWidgetHost(DesktopWidgetPlacement[] placements, Action retired, bool onlySyntheticSecondary = false, string? expectedQaTarget = null)
        : this(FindDesktopView(IntPtr.Zero).Visible, placements, retired, ObserveDesktopView,
            production: true, onlySyntheticSecondary: onlySyntheticSecondary, expectedQaTarget: expectedQaTarget) { }

    private DesktopWidgetHost(IntPtr parent, DesktopWidgetPlacement[] placements, Action retired,
        Func<IntPtr, HostVisibility> observeHost,
        Func<DesktopWidgetGeometryStamp, DesktopWidgetPlacement[], Rectangle[]?>? boundsProvider = null,
        Func<long>? clock = null, bool production = false, bool onlySyntheticSecondary = false, string? expectedQaTarget = null)
    {
        this.onlySyntheticSecondary = onlySyntheticSecondary;
        this.expectedQaTarget = expectedQaTarget;
        if (onlySyntheticSecondary && !QaOnlySecondary(placements, expectedQaTarget))
            throw new InvalidOperationException("The selected isolated display is not the unique secondary screen.");
        this.parent = parent;
        this.placements = placements;
        this.retired = retired;
        this.observeHost = observeHost;
        readBounds = boundsProvider ?? ReadBounds;
        monotonicMilliseconds = clock ?? (() => Environment.TickCount64);
        needsClock = placements.Any(x => x.Kind is "clock" or "calendar");
        needsCpu = placements.Any(x => x.Kind is "cpu" or "summary");
        needsMemory = placements.Any(x => x.Kind is "ram" or "summary");
        needsUptime = placements.Any(x => x.Kind == "uptime");
        needsGpu = placements.Any(x => x.Kind is "gpu" or "vram");
        hasLiveMetrics = needsGpu || needsCpu || needsMemory || placements.Any(x => x.Kind == "network");
        if (parent == IntPtr.Zero ||
            (parentThread = GetWindowThreadProcessId(parent, out parentProcess)) == 0 || parentProcess == 0 ||
            observeHost(parent) != HostVisibility.Visible || ReadStamp(parent) is not { } stamp ||
            readBounds(stamp, placements) is not { } initial || initial.Length != placements.Length)
            throw new InvalidOperationException("Desktop icon view or selected display unavailable.");
        rectangles = initial;
        geometry.Record(stamp, monotonicMilliseconds());
        try
        {
            if (production)
            {
                // Both Studio and the independent worker take the same lease. The STA may
                // acquire recursively for atomic layout replacement, never across processes.
                ownerLease = new System.Threading.Mutex(false, "NEXORA.V19.DesktopWidgets.RenderOwner",
                    new System.Threading.NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true });
                try { ownsLease = ownerLease.WaitOne(0); }
                catch (System.Threading.AbandonedMutexException) { ownsLease = true; }
                if (!ownsLease) throw new InvalidOperationException("Another process owns the desktop widget renderer.");
            }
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
            ScheduleNextTick(visible: true);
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
        int retirements = 0, boundsReads = 0;
        long tick = 1000;
        bool geometryAdjusted = false;
        Rectangle[]? TestBounds(DesktopWidgetGeometryStamp stamp, DesktopWidgetPlacement[] placements)
        {
            boundsReads++;
            var bounds = ReadBounds(stamp, placements);
            if (geometryAdjusted && bounds is { Length: > 0 })
                bounds[0].Offset(1, 0); // Assigned to a fixed-size owned window, not the desktop.
            return bounds;
        }
        using (var widgets = new DesktopWidgetHost(owner, layout, () => retirements++, _ => hostState, TestBounds, () => tick))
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

            tick += 1000;
            widgets.CheckAndRefresh(null, EventArgs.Empty);
            if (boundsReads != 1)
                throw new InvalidOperationException("A stable parent repeated the full screen lookup before its deadline.");

            // Only hide our own test parent. Windows handles inherited visibility;
            // the app must neither destroy nor re-show either child during that interval.
            try
            {
                if (!SetWindowPos(owner, IntPtr.Zero, 0, 0, 0, 0, 0x0097))
                    throw new InvalidOperationException("Widget QA could not hide its own parent.");
                hostState = DecideHostVisibility(owner, IntPtr.Zero, true, false);
                widgets.CheckAndRefresh(null, EventArgs.Empty);
                if (hostState != HostVisibility.Hidden || handles.Any(h => !IsWindow(h) || IsWindowVisible(h)) ||
                    retirements != 0 || boundsReads != 1)
                    throw new InvalidOperationException("Temporarily hidden widgets were retired or became visible.");
            }
            finally
            {
                if (!SetWindowPos(owner, IntPtr.Zero, 0, 0, 0, 0, 0x0057))
                    throw new InvalidOperationException("Widget QA could not restore its own parent.");
            }
            hostState = DecideHostVisibility(owner, owner, true, false);
            widgets.CheckAndRefresh(null, EventArgs.Empty);
            if (hostState != HostVisibility.Visible || handles.Any(h => !IsWindowVisible(h)) || retirements != 0 || boundsReads != 2)
                throw new InvalidOperationException("Widget children did not revalidate their original visible parent.");
            geometryAdjusted = true;
            widgets.RequestGeometryRefresh();
            int shiftedFrom = widgets.rectangles[0].X;
            widgets.CheckAndRefresh(null, EventArgs.Empty);
            var shifted = new Point32();
            if (retirements != 0 || !handles.SequenceEqual(widgets.sources.Select(source => source.Handle)) ||
                !ClientToScreen(handles[0], ref shifted) || shifted.X - origin.X != shiftedFrom + 1 ||
                widgets.rectangles[0].X != shiftedFrom + 1 || handles.Any(h => !IsWindowVisible(h)) || boundsReads != 3)
                throw new InvalidOperationException("A verified widget geometry change replaced its window or did not move it.");

            tick += DesktopWidgetGeometryCadence.WorkAreaConfirmationMs;
            widgets.CheckAndRefresh(null, EventArgs.Empty);
            if (boundsReads != 4 || retirements != 0)
                throw new InvalidOperationException("A stable work area was not independently reconfirmed by its deadline.");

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
        using (var quiet = new DesktopWidgetHost(owner, [new("disk", display, 50, 50)], () => retirements++,
            _ => HostVisibility.Visible, clock: () => tick))
        {
            if (quiet.timer.Interval.TotalMilliseconds != DesktopWidgetTickPolicy.QuietMs)
                throw new InvalidOperationException("Disk-only widgets used a live-metric timer.");
            quiet.RequestGeometryRefresh();
            if (quiet.timer.Interval.TotalMilliseconds != DesktopWidgetTickPolicy.MinBoundaryMs)
                throw new InvalidOperationException("Display invalidation failed to advance a quiet widget timer.");
            quiet.CheckAndRefresh(null, EventArgs.Empty);
            if (quiet.timer.Interval.TotalMilliseconds != DesktopWidgetTickPolicy.QuietMs)
                throw new InvalidOperationException("Quiet scheduling did not recover after display revalidation.");
        }
        if (handles.Any(IsWindow) || !IsWindow(owner))
            throw new InvalidOperationException("Widget cleanup changed the parent or left live children.");
    }

    // The test factory may only parent to this process's already visible synthetic window.
    internal static DesktopWidgetHost CreateOwnedQaHost(Window surface, DesktopWidgetPlacement[] items, Action retired)
    {
        var handle = new WindowInteropHelper(surface).Handle;
        if (handle == IntPtr.Zero || !IsWindowVisible(handle) ||
            GetWindowThreadProcessId(handle, out uint pid) == 0 || pid != (uint)Environment.ProcessId)
            throw new InvalidOperationException("Expected an owned visible QA surface.");
        return new DesktopWidgetHost(handle, items, retired, _ => HostVisibility.Visible);
    }

    internal int VerifiedChildren()
    {
        if (disposed) return 0;
        RequireSameParent();
        foreach (var source in sources) VerifyChild(source);
        return sources.Count;
    }

    private void RequireSameParent()
    {
        if (onlySyntheticSecondary && !QaOnlySecondary(placements, expectedQaTarget))
            throw new InvalidOperationException("Isolated secondary display changed.");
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
            "gpu" => "ГРАФИЧЕСКИЙ ПРОЦЕССОР", "vram" => "ВИДЕОПАМЯТЬ",
            "network" => "СКОРОСТЬ СЕТИ", "summary" => "СИСТЕМА", "cpu" => "ПРОЦЕССОР", "ram" => "ПАМЯТЬ", "uptime" => "ВРЕМЯ РАБОТЫ",
            "clock" => "ЧАСЫ", "disk" => "СИСТЕМНЫЙ ДИСК", _ => "КАЛЕНДАРЬ"
        }, FontSize = 11 };
        var value = new TextBlock { FontSize = 28, FontWeight = FontWeights.SemiBold };
        if (kind is "disk" or "summary" or "network" or "vram") value.FontSize = 17;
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
    private WidgetResourceObservation<ProcessLoad.Graphics>? lastGpu;
    private readonly WidgetCpuObservation cpu = new();
    private WidgetNetworkSample? lastNetwork;
    private PassiveNetworkSubscription? networkSubscription;
    private string? subscribedAdapter;
    private long lastNetworkSequence;
    private int networkGeneration;
    private bool networkInFlight;
    private bool networkHidden;

    private void ReleaseNetworkSampling()
    {
        networkGeneration++;
        networkSubscription?.Dispose();
        networkSubscription = null;
        subscribedAdapter = null;
        lastNetwork = null;
        lastNetworkSequence = 0;
    }

    private void RenderNetwork(DesktopNetworkReading? reading, WidgetNetworkRate? rate)
    {
        foreach (var item in labels.Where(x => x.Kind == "network"))
            DesktopNetworkBadge.Render(item.Value, item.Detail, reading, rate);
    }

    private async void RefreshNetwork()
    {
        if (networkInFlight) return;
        int issued = networkGeneration;
        networkInFlight = true;
        try
        {
            // Bound this widget's wait, not the shared route read. If Windows is slow,
            // another refresh still joins the same in-flight route request.
            var adapter = await DesktopNetworkBadge.RequestRoute().WaitAsync(TimeSpan.FromSeconds(2));
            if (disposed || issued != networkGeneration || !IsWindowVisible(parent)) return;
            if (adapter is null)
            {
                if (networkSubscription is not null) ReleaseNetworkSampling();
                RenderNetwork(null, null);
                return;
            }
            if (networkSubscription is null || networkSubscription.IsCompleted || subscribedAdapter != adapter.Id)
            {
                ReleaseNetworkSampling();
                networkSubscription = NetworkSubscriptions.Shared.TrySubscribe(adapter.Id);
                subscribedAdapter = adapter.Id;
                RenderNetwork(null, null);
            }
            if (networkSubscription is null || !networkSubscription.TryRead(out var update))
            {
                if (lastNetwork is { } previous && Environment.TickCount64 - previous.Tick > 7500)
                {
                    lastNetwork = null;
                    RenderNetwork(null, null);
                }
                return;
            }
            var reading = update.Reading is { } current &&
                Environment.TickCount64 - current.MeasuredMilliseconds is >= 0 and <= 7500
                ? DesktopNetworkBadge.ReadBadge(adapter, current) : (DesktopNetworkReading?)null;
            var rate = update.IsAdjacentTo(lastNetworkSequence) && lastNetwork is { } before && reading is { } after
                ? WidgetNetworkRate.FromSamples(before, after.Sample) : null;
            lastNetworkSequence = update.Sequence;
            lastNetwork = reading?.Sample;
            RenderNetwork(reading, rate);
        }
        catch (TimeoutException)
        {
            if (!disposed && issued == networkGeneration)
            {
                ReleaseNetworkSampling();
                if (IsWindowVisible(parent)) RenderNetwork(null, null);
            }
        }
        finally { networkInFlight = false; }
    }


    private static void SetLabel(TextBlock label, string next)
    {
        if (!string.Equals(label.Text, next, StringComparison.Ordinal)) label.Text = next;
    }

    private void RefreshLabels()
    {
        var now = needsClock ? DateTime.Now : default;
        var (time, date) = needsClock ? WidgetClockLabel.Format(now) : ("", "");
        var shared = needsCpu || needsMemory ? NamedRuntimePilot.ReadV14SystemOnDemand() : null;
        double? usage = needsCpu ? cpu.Observe(ReadOnlySystemCounters.Cpu(shared)) : null;
        var memory = needsMemory ? ReadOnlySystemCounters.Memory(shared) : null;
        // Never block the dispatcher or request separate driver reads for the two cards.
        var request = needsGpu ? ProcessLoad.SharedGpu.Read() : null;
        if (request is { IsCompletedSuccessfully: true }) lastGpu = request.Result;
        var gpu = lastGpu is { } recent && Environment.TickCount64 - recent.Tick is >= 0 and < 6000
            ? recent.Value : null;
        foreach (var (value, detail, kind) in labels)
        {
            if (kind == "gpu" || kind == "vram")
            {
                if (kind == "gpu")
                {
                    SetLabel(value, gpu?.Usage is double busy ? $"{busy:F0} %" : "—");
                    SetLabel(detail, gpu?.Usage is null ? "Нет данных NVML" : "Устройство NVIDIA №0");
                }
                else
                {
                    SetLabel(value, gpu is { UsedBytes: ulong used, CapacityBytes: ulong totalBytes }
                        ? $"{used >> 20} / {totalBytes >> 20} МиБ" : "—");
                    SetLabel(detail, gpu?.UsedBytes is null ? "Нет данных NVML" : "Занято / всего · NVIDIA №0");
                }
                continue;
            }
            if (kind == "network")
            {
                if (value.Text.Length == 0) DesktopNetworkBadge.Render(value, detail, null, null);
                continue;
            }
            if (kind == "cpu")
            {
                SetLabel(value, usage.HasValue ? $"{usage:F0} %" : "—");
                SetLabel(detail, "Загрузка CPU");
                continue;
            }
            if (kind == "summary")
            {
                SetLabel(value, usage.HasValue ? $"CPU  {usage:F0} %" : "CPU  —");
                SetLabel(detail, memory is {} both ? $"RAM  {(both.Total-both.Available)/1073741824d:F1} / {both.Total/1073741824d:F1} ГиБ" : "RAM  —");
                continue;
            }
            if (kind == "ram")
            {
                SetLabel(value, memory is {} m ? $"{(m.Total-m.Available)/1073741824d:F1} ГиБ" : "—");
                SetLabel(detail, memory is {} total ? $"Из {total.Total/1073741824d:F1} ГиБ" : "Нет данных");
                continue;
            }
            if (kind == "uptime")
            {
                var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
                SetLabel(value, $"{up.Hours:00}:{up.Minutes:00}");
                SetLabel(detail, $"Полных суток · {up.Days}");
                continue;
            }
            if (kind == "disk")
            {
                if (Environment.TickCount64 >= nextDiskSample)
                {
                    SetLabel(value, MainWindow.ReadSystemDiskLabel());
                    SetLabel(detail, "Свободно / всего");
                    nextDiskSample = Environment.TickCount64 + 30000;
                }
                continue;
            }
            var next = kind == "clock" ? time : now.ToString("dd.MM.yyyy");
            SetLabel(value, next);
            SetLabel(detail, date);
        }
        if (labels.Any(x => x.Kind == "network")) RefreshNetwork();
    }

    // Called on the Studio dispatcher by display-change notifications and explicit refresh.
    internal void RequestGeometryRefresh()
    {
        if (disposed) return;
        geometry.Invalidate();
        // Display notifications are rare. Coalesce them without delaying this
        // recheck on subsequent notifications or activating any owned window.
        var soon = TimeSpan.FromMilliseconds(DesktopWidgetTickPolicy.MinBoundaryMs);
        if (timer.Interval > soon) timer.Interval = soon;
    }

    private void ScheduleNextTick(bool visible)
    {
        var tick = monotonicMilliseconds();
        int? wallMinuteMs = null;
        if (visible && needsClock)
        {
            var now = DateTime.Now;
            wallMinuteMs = now.Second * 1000 + now.Millisecond;
        }
        var delay = DesktopWidgetTickPolicy.Delay(visible, hasLiveMetrics, wallMinuteMs,
            needsUptime ? tick : null, geometry.Remaining(tick));
        var interval = TimeSpan.FromMilliseconds(delay);
        if (timer.Interval != interval) timer.Interval = interval;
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
            if (state != HostVisibility.Visible) geometry.Invalidate();
            if (state == HostVisibility.Hidden)
            {
                // In-flight work is read-only and completes on its worker, but cannot update hidden cards.
                if (!networkHidden)
                {
                    networkHidden = true;
                    ReleaseNetworkSampling();
                    cpu.Reset();
                    foreach (var item in labels.Where(x => x.Kind == "network"))
                        DesktopNetworkBadge.Render(item.Value, item.Detail, null, null);
                }
                ScheduleNextTick(visible: false);
                return;
            }
            networkHidden = false;
            if (ReadStamp(parent) is not { } stamp)
                throw new InvalidOperationException("Desktop parent geometry is unavailable.");
            if (geometry.NeedsWorkArea(stamp, monotonicMilliseconds()))
            {
                ReconcileWorkArea(stamp);
                geometry.Record(stamp, monotonicMilliseconds());
            }
            RefreshLabels();
            if (onlySyntheticSecondary) OnIsolatedFrame?.Invoke(this);
            ScheduleNextTick(visible: true);
        }
        catch (InvalidOperationException)
        {
            Dispose();
            retired();
        }
    }

    private void ReconcileWorkArea(DesktopWidgetGeometryStamp stamp)
    {
        if (readBounds(stamp, placements) is not { } current || current.Length != sources.Count)
            throw new InvalidOperationException("Desktop work area is unavailable.");
        if (rectangles.SequenceEqual(current)) return;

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

    private static DesktopWidgetGeometryStamp? ReadStamp(IntPtr host)
    {
        var origin = new Point32();
        if (!GetClientRect(host, out var client) || !ClientToScreen(host, ref origin) ||
            client.Right <= 0 || client.Bottom <= 0) return null;
        uint dpi = GetDpiForWindow(host);
        return dpi == 0 ? null : new(origin.X, origin.Y, client.Right, client.Bottom, dpi);
    }

    private static Rectangle[]? ReadBounds(DesktopWidgetGeometryStamp stamp, DesktopWidgetPlacement[] placements)
    {
        var hostRect = new Rectangle(stamp.X, stamp.Y, stamp.Width, stamp.Height);
        var screens = Forms.Screen.AllScreens;
        var placed = new List<Rectangle>();
        foreach (var widget in placements)
        {
            double scale = stamp.Dpi / 96d * widget.Scale / 100d;
            int w = (int)Math.Ceiling(210 * scale), h = (int)Math.Ceiling(98 * scale);
            var monitor = screens.FirstOrDefault(x => x.DeviceName == widget.Display);
            if (monitor is null) return null;
            var work = Rectangle.Intersect(monitor.WorkingArea, hostRect);
            if (work.Width < w || work.Height < h) return null;
            int x = work.Left - stamp.X + (int)((work.Width - w) * widget.X / 100d);
            int y = work.Top - stamp.Y + (int)((work.Height - h) * widget.Y / 100d);
            placed.Add(new Rectangle(x, y, w, h));
        }
        return [.. placed];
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
        OnIsolatedFrame = null;
        timer.Stop();
        timer.Tick -= CheckAndRefresh;
        try
        {
            foreach (var source in sources) source.Dispose();
            sources.Clear();
            ReleaseNetworkSampling();
            labels.Clear();
        }
        finally
        {
            if (ownsLease) { ownsLease = false; ownerLease!.ReleaseMutex(); }
            ownerLease?.Dispose();
            ownerLease = null;
        }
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
