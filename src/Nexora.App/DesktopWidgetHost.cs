using System;
using System.IO;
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
    private readonly List<DesktopMonthCard> monthCards = [];
    private readonly List<DesktopPhotoCard> photoCards=[];
    private DesktopNoteCard? noteCard;
    private HwndSource? noteSource;
    private readonly DesktopNotePoller? notePoller;
    private readonly DesktopPhotoBinding? photoBinding;
    private string? photoStamp;
    private long photoChecked;
    internal int PhotoLoads {get;private set;}
    internal int PhotoHeaderChecks {get;private set;}
    private DateOnly? lastMonthDate;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly IntPtr parent;
    private readonly DesktopWidgetPlacement[] placements;
    private Rectangle[] rectangles;
    private readonly Action retired;
    private readonly Func<IntPtr, HostVisibility> observeHost;
    private readonly Func<DesktopWidgetGeometryStamp, DesktopWidgetPlacement[], Rectangle[]?> readBounds;
    private readonly DesktopWidgetGeometryCadence geometry = new();
    private readonly Func<long> monotonicMilliseconds;
    private readonly Func<DateTime> wallClock;
    private readonly bool needsClock, needsMonth, needsCpu, needsMemory, needsUptime, needsGpu, needsDisk, needsNetwork, needsPower, hasLiveMetrics;
    private readonly Func<WidgetPowerReading?> readPower;
    private readonly DesktopTaskProgressPoller? taskProgress;
    private readonly Func<long> utcMilliseconds;
    private readonly DesktopWidgetCost cost = new();
    private readonly uint parentThread, parentProcess;
    private bool disposed;
    private System.Threading.Mutex? ownerLease;
    private bool ownsLease;
    private readonly bool onlySyntheticSecondary;
    private readonly string? expectedQaTarget;
    internal Action<DesktopWidgetHost>? OnIsolatedFrame { get; set; }
    internal static bool QaLayoutKinds(DesktopWidgetPlacement[] layout) => layout.Length is >= 5 and <= 6 &&
        layout.All(p => p is { Slot: 0, Panel: 0, Font: 0 } &&
            p.Kind is "clock" or "cpu" or "ram" or "gpu" or "vram" or "network") &&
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


    internal DesktopWidgetHost(DesktopWidgetPlacement[] placements, Action retired, bool onlySyntheticSecondary = false, string? expectedQaTarget = null, string? profileRoot = null, bool positionEditing = false)
        : this(FindDesktopView(IntPtr.Zero).Visible, placements, retired, ObserveDesktopView,
            production: true, onlySyntheticSecondary: onlySyntheticSecondary, expectedQaTarget: expectedQaTarget,
            taskReader: ProgressReader(profileRoot,placements),photoSource:DesktopPhotoBinding.Create(profileRoot,placements),
            noteReader: NoteReader(profileRoot,placements), positionRoot: positionEditing && !onlySyntheticSecondary ? profileRoot : null) { }

    private static Func<TaskProgressReading>? ProgressReader(string? profile,DesktopWidgetPlacement[] items)
    {
        if(profile is null||!items.Any(p=>p.Kind=="tasks"))return null;
        var store=new DesktopTaskProgressStore(profile);var layout=DesktopTaskProgressStore.LayoutBytes(items);
        return ()=>store.ReadForLayout(layout);
    }

    private static Func<DesktopNoteReading>? NoteReader(string? profile, DesktopWidgetPlacement[] items)
    {
        if (profile is null || !items.Any(p => p.Kind == "note")) return null;
        var store = new DesktopNoteStore(profile);
        var layout = DesktopTaskProgressStore.LayoutBytes(items);
        return () => store.ReadForLayout(layout);
    }

    private DesktopWidgetHost(IntPtr parent, DesktopWidgetPlacement[] placements, Action retired,
        Func<IntPtr, HostVisibility> observeHost,
        Func<DesktopWidgetGeometryStamp, DesktopWidgetPlacement[], Rectangle[]?>? boundsProvider = null,
        Func<long>? clock = null, bool production = false, bool onlySyntheticSecondary = false, string? expectedQaTarget = null,
        Func<DateTime>? localWallClock = null, Func<WidgetPowerReading?>? powerReader = null,
        Func<TaskProgressReading>? taskReader = null, Func<long>? utcClock = null,DesktopPhotoBinding? photoSource=null,
        Func<DesktopNoteReading>? noteReader = null, string? positionRoot = null, Func<string,string?>? positionToken = null,
        Func<System.Drawing.Point?>? positionPointer = null)
    {
        this.onlySyntheticSecondary = onlySyntheticSecondary;
        photoBinding=photoSource;
        this.expectedQaTarget = expectedQaTarget;
        if (onlySyntheticSecondary && !QaOnlySecondary(placements, expectedQaTarget))
            throw new InvalidOperationException("The selected isolated display is not the unique secondary screen.");
        this.parent = parent;
        this.placements = placements.ToArray();
        InitializePositionEditing(positionRoot, positionToken, positionPointer);
        this.retired = retired;
        this.observeHost = observeHost;
        readBounds = boundsProvider ?? ReadBounds;
        monotonicMilliseconds = clock ?? (() => Environment.TickCount64);
        wallClock = localWallClock ?? (() => DateTime.Now);
        needsClock = placements.Any(x => x.Kind is "clock" or "calendar");
        needsMonth = placements.Any(x => x.Kind == "month");
        needsCpu = placements.Any(x => x.Kind is "cpu" or "summary");
        needsMemory = placements.Any(x => x.Kind is "ram" or "summary");
        needsUptime = placements.Any(x => x.Kind == "uptime");
        needsGpu = placements.Any(x => x.Kind is "gpu" or "vram");
        needsDisk = placements.Any(x => x.Kind == "disk");
        needsNetwork = placements.Any(x => x.Kind == "network");
        needsPower = placements.Any(x => x.Kind == "power");
        readPower = powerReader ?? (() => ReadOnlySystemPower.Get().Value);
        utcMilliseconds=utcClock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if(placements.Any(p=>p.Kind=="tasks"))taskProgress=new(taskReader??(()=>new(TaskProgressStatus.Missing)));
        if(placements.Any(p=>p.Kind=="note"))notePoller=new(noteReader??(()=>new(DesktopNoteStatus.Hidden)),monotonicMilliseconds());
        hasLiveMetrics = needsGpu || needsCpu || needsMemory || needsNetwork;
        if (parent == IntPtr.Zero ||
            (parentThread = GetWindowThreadProcessId(parent, out parentProcess)) == 0 || parentProcess == 0 ||
            observeHost(parent) != HostVisibility.Visible || ReadStamp(parent) is not { } stamp ||
            ReadWorkArea(stamp) is not { } initial || initial.Length != placements.Length)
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
                var card = RenderCard(placements[i]);
                double scale = placements[i].Scale / 100d;
                if (scale != 1)
                {
                    var transform = new ScaleTransform(scale, scale);
                    transform.Freeze();
                    card.LayoutTransform = transform;
                }
                source.RootVisual = card;
                if(placements[i].Kind=="note"){noteSource=source;source.AddHook(NoteVisibilityMessage);}
            }
            ReloadPhoto();
            RefreshLabels();
            foreach (var source in sources)
            {
                RequireSameParent();
                VerifyChild(source);
                if (!SetWindowPos(source.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0053))
                    throw new InvalidOperationException("Desktop widget could not be shown.");
            }
            // Grips are separate verified children; all underlying cards stay click-through.
            SyncPositionGrips(stamp);
            if(disposed) throw new InvalidOperationException("Owned desktop position initialization retired the renderer.");
            // The note source must actually be visible before it may read a snapshot.
            RefreshNoteCard();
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
        // A separate power-only owned surface exercises the actual renderer with
        // known inputs. No Explorer, battery manipulation, real desktop changes or timers added.
        long powerTick = 10_000;
        int powerReads = 0;
        var powerState = HostVisibility.Visible;
        WidgetPowerReading? sample = new(1,8,63);
        var powerCache = new WidgetResourceSnapshot<WidgetPowerReading?>(() => { powerReads++; return sample; },
            () => powerTick, WidgetPowerLabel.SampleIntervalMs);
        IntPtr[] powerHandles;
        using (var power = new DesktopWidgetHost(owner, [new("power",display,0,0), new("power",display,100,100,Slot:1)],
            () => throw new InvalidOperationException("Owned power card retired unexpectedly."), _ => powerState,
            clock: () => powerTick, powerReader: () => powerCache.Get().Value))
        {
            powerHandles = power.sources.Select(source => source.Handle).ToArray();
            if (power.VerifiedChildren() != 2 || powerReads != 1 ||
                power.timer.Interval.TotalMilliseconds != DesktopWidgetTickPolicy.QuietMs ||
                power.labels.Any(x => x.Value.Text != "63 %" || x.Detail.Text != "заряжается"))
                throw new InvalidOperationException("Power cards did not share one quiet read and label pair.");
            powerTick += 29_999;
            power.CheckAndRefresh(null, EventArgs.Empty);
            if (powerReads != 1) throw new InvalidOperationException("Power source exceeded its read cadence.");
            powerState = HostVisibility.Hidden;
            sample = new(1,128,100);
            powerTick++;
            power.CheckAndRefresh(null, EventArgs.Empty);
            if (powerReads != 1) throw new InvalidOperationException("Hidden power widgets kept observing.");
            powerState = HostVisibility.Visible;
            power.CheckAndRefresh(null, EventArgs.Empty);
            if (powerReads != 2 || power.labels.Any(x => x.Value.Text != "От сети" || x.Detail.Text != "батарея не обнаружена"))
                throw new InvalidOperationException("Resumed board invented a battery or retained stale values.");
            sample = null;
            powerTick += WidgetPowerLabel.SampleIntervalMs;
            power.CheckAndRefresh(null, EventArgs.Empty);
            if (powerReads != 3 || power.labels.Any(x => x.Value.Text != "—" || x.Detail.Text != WidgetPowerLabel.Unavailable))
                throw new InvalidOperationException("Power collection failure did not display unavailable.");
        }
        if (powerHandles.Any(IsWindow) || handles.Any(IsWindow) || !IsWindow(owner))
            throw new InvalidOperationException("Widget cleanup changed the parent or left live children.");
    }

    // The test factory may only parent to this process's already visible synthetic window.
    internal static DesktopWidgetHost CreateOwnedQaHost(Window surface, DesktopWidgetPlacement[] items, Action retired,
        Func<DateTime>? localWallClock = null, Func<long>? clock = null, Func<TaskProgressReading>? taskReader=null,Func<long>? utcClock=null,DesktopPhotoBinding? photoSource=null,
        Func<DesktopNoteReading>? noteReader=null,Func<bool>? noteVisibleHost=null,
        string? positionRoot=null,Func<string,string?>? positionToken=null,Func<System.Drawing.Point?>? positionPointer=null)
    {
        var handle = new WindowInteropHelper(surface).Handle;
        if (handle == IntPtr.Zero || !IsWindowVisible(handle) ||
            GetWindowThreadProcessId(handle, out uint pid) == 0 || pid != (uint)Environment.ProcessId)
            throw new InvalidOperationException("Expected an owned visible QA surface.");
        return new DesktopWidgetHost(handle, items, retired, _ => noteVisibleHost?.Invoke() == false ? HostVisibility.Hidden : HostVisibility.Visible, localWallClock: localWallClock, clock: clock, taskReader:taskReader,utcClock:utcClock,photoSource:photoSource,noteReader:noteReader,positionRoot:positionRoot,positionToken:positionToken,positionPointer:positionPointer);
    }

    // Explicit, same-process synthetic HWND only. Validate the actual WPF child
    // cells, highlight, dimensions and shared date observation; never Explorer.
    private void RequireOwnedMonthQa(Window surface)
    {
        if (disposed || new WindowInteropHelper(surface).Handle != parent ||
            !IsWindowVisible(parent) || GetWindowThreadProcessId(parent, out uint pid) == 0 || pid != (uint)Environment.ProcessId)
            throw new InvalidOperationException("Expected the exact live owned month QA parent.");
    }

    internal void TickOwnedMonthQa(Window surface)
    {
        RequireOwnedMonthQa(surface);
        CheckAndRefresh(null, EventArgs.Empty);
    }

    internal IntPtr[] ReadOwnedMonthHandles(Window surface)
    {
        RequireOwnedMonthQa(surface);
        return sources.Select(s => s.Handle).ToArray();
    }

    internal static bool OwnedMonthHandlesGone(IntPtr[] handles) =>
        handles.Length > 0 && handles.Distinct().Count() == handles.Length && handles.All(h => h != IntPtr.Zero && !IsWindow(h));

    internal double VerifyOwnedMonthCards(Window surface, DateOnly date, int count)
    {
        RequireOwnedMonthQa(surface);
        if (count < 1 || monthCards.Count != count || sources.Count != placements.Length ||
            ReadStamp(parent) is not { } stamp || VerifiedChildren() != placements.Length)
            throw new InvalidOperationException("Owned month card count or geometry mismatch.");
        var expected = DesktopMonthCalendar.Build(date);
        var indices = Enumerable.Range(0, placements.Length).Where(i => placements[i].Kind == "month").ToArray();
        if (indices.Length != count || monthCards.Any(c => !ReferenceEquals(c.Reading, monthCards[0].Reading)))
            throw new InvalidOperationException("Copies did not consume one shared actual date model.");
        var origin = new Point32();
        if (!ClientToScreen(parent, ref origin)) throw new InvalidOperationException("Owned month parent origin unavailable.");
        for (int j = 0; j < indices.Length; j++)
        {
            int i = indices[j];
            var source = sources[i]; var card = monthCards[j]; card.UpdateLayout();
            var childOrigin = new Point32();
            var size = DesktopWidgetLayout.CardSize("month"); double scale = stamp.Dpi / 96d * placements[i].Scale / 100d;
            if (!ReferenceEquals(source.RootVisual, card) || !IsWindowVisible(source.Handle) ||
                !ClientToScreen(source.Handle, ref childOrigin) || childOrigin.X - origin.X != rectangles[i].X ||
                childOrigin.Y - origin.Y != rectangles[i].Y ||
                !GetClientRect(source.Handle, out var area) || area.Right != (int)Math.Ceiling(size.Width * scale) ||
                area.Bottom != (int)Math.Ceiling(size.Height * scale) || card.ActualWidth <= 0 || card.ActualHeight <= 0 ||
                card.DayTiles.Any(tile => tile.ActualWidth <= 0 || tile.ActualHeight <= 0) || card.Reading?.Date != date ||
                card.MonthText.Text != expected.Month || card.TodayText.Text != expected.Today ||
                !card.WeekText.Select(t => t.Text).SequenceEqual(expected.Weekdays) ||
                !card.DayText.Select(t => t.Text).SequenceEqual(expected.Days.Select(d => d == 0 ? "" : d.ToString(System.Globalization.CultureInfo.InvariantCulture))) ||
                card.DayTiles.Count(t => t.Background != null) != 1 || card.DayTiles[expected.TodayIndex].Background == null ||
                card.DayText[expected.TodayIndex].FontWeight != FontWeights.SemiBold)
                throw new InvalidOperationException("Actual visible owned month cells, emphasis or bounds differ from the local calendar.");
        }
        return timer.Interval.TotalMilliseconds;
    }

    internal static (DesktopWidgetCostSnapshot Before, DesktopWidgetCostSnapshot After) VerifyStableCost(Window surface,
        string display)
    {
        var owner = new WindowInteropHelper(surface).Handle;
        if (owner == IntPtr.Zero || !IsWindowVisible(owner) ||
            GetWindowThreadProcessId(owner, out uint pid) == 0 || pid != (uint)Environment.ProcessId)
            throw new InvalidOperationException("Widget QA requires its own live parent window.");
        DesktopWidgetPlacement[] fixtures = [new("clock",display,0,0,80), new("clock",display,50,0,80,Slot:1),
            new("clock",display,100,0,80,Slot:2,Panel:1,Font:2), new("clock",display,0,100,80,Slot:3),
            new("calendar",display,100,100,80)];
        using var renderer = new DesktopWidgetHost(owner, fixtures, () => throw new InvalidOperationException("Owned host retired unexpectedly."),
            _ => HostVisibility.Visible, clock: () => 1000, localWallClock: () => new DateTime(2026,12,21,10,3,7));
        const int repeats = 25;
        var before = renderer.ReadCost();
        for (int i = 0; i < repeats; i++) renderer.CheckAndRefresh(null, EventArgs.Empty);
        var after = renderer.ReadCost();
        if (renderer.VerifiedChildren() != fixtures.Length || after.Children != fixtures.Length || after.PixelArea <= 0 ||
            after.Ticks-before.Ticks != repeats || after.SampleCycles-before.SampleCycles != repeats ||
            after.WorkAreaReads != before.WorkAreaReads || after.LabelWrites != before.LabelWrites ||
            after.SharedSystemRequests != 0 || after.GpuRequests != 0 || after.NetworkRequests != 0 ||
            after.ReusedLabelPairs-before.ReusedLabelPairs != repeats * 3)
            throw new InvalidOperationException("Stable desktop tiles scheduled extra sampling, geometry or redraws.");
        return (before,after);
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

    private FrameworkElement RenderCard(DesktopWidgetPlacement placement)
    {
        string kind = placement.Kind;
        if(kind=="photo"){var photo=new DesktopPhotoCard(placement);photoCards.Add(photo);return photo;}
        if(kind=="note")return noteCard=new DesktopNoteCard(placement.Panel,placement.Font);
        if (kind == "month")
        {
            var month = new DesktopMonthCard(placement.Panel, placement.Font);
            monthCards.Add(month);
            labels.Add((month.MonthText, month.TodayText, kind));
            return month;
        }
        double textScale = placement.Font switch { 1 => .9, 2 => 1.12, _ => 1 };
        var title = new TextBlock { Text = kind switch
        {
            "gpu" => "ГРАФИЧЕСКИЙ ПРОЦЕССОР", "vram" => "ВИДЕОПАМЯТЬ",
            "network" => "СКОРОСТЬ СЕТИ", "summary" => "СИСТЕМА", "cpu" => "ПРОЦЕССОР", "ram" => "ПАМЯТЬ", "uptime" => "ВРЕМЯ РАБОТЫ",
            "clock" => "ЧАСЫ", "disk" => "СИСТЕМНЫЙ ДИСК", "power" => "ПИТАНИЕ", "tasks" => "ПРОГРЕСС ЗАДАЧ", _ => "КАЛЕНДАРЬ"
        }, FontSize = 11 * textScale, TextTrimming = TextTrimming.CharacterEllipsis };
        var value = new TextBlock { FontSize = (kind is "disk" or "summary" or "network" or "vram" or "power" ? 17 : 28) * textScale,
            FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var detail = new TextBlock { FontSize = 12 * textScale, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Foreground = DesktopWidgetPalette.Accent;
        value.Foreground = DesktopWidgetPalette.Ink;
        detail.Foreground = DesktopWidgetPalette.Muted;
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
        card.Background = DesktopWidgetPalette.Panel(placement.Panel);
        card.BorderBrush = DesktopWidgetPalette.Divider;
        return card;
    }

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


    private void SetLabel(TextBlock label, string next)
    {
        if (string.Equals(label.Text, next, StringComparison.Ordinal)) return;
        label.Text = next;
        cost.LabelWrites++;
    }

    private Rectangle[]? ReadWorkArea(DesktopWidgetGeometryStamp stamp)
    {
        cost.WorkAreaReads++;
        return readBounds(stamp, placements);
    }

    internal DesktopWidgetCostSnapshot ReadCost() => new(cost.Ticks, cost.SampleCycles, cost.SharedSystemRequests,
        cost.GpuRequests, cost.NetworkRequests, cost.WorkAreaReads, cost.LabelWrites, cost.ReusedLabelPairs,
        rectangles.Sum(r => (long)r.Width * r.Height), sources.Count);

    private void ClearPhotoCards()
    {
        photoStamp=null;
        foreach(var card in photoCards)card.Show(null);
    }
    private void RefreshPhotoConsent()
    {
        if(photoStamp is not {} stamp||photoBinding is null)return;
        long tick=monotonicMilliseconds();
        if(tick>=photoChecked&&tick-photoChecked<5000)return;
        photoChecked=tick;PhotoHeaderChecks++;
        if(!photoBinding.IsCurrent(stamp))ClearPhotoCards();
    }
    internal void ReloadPhoto()
    {
        if(disposed||photoCards.Count==0)return;
        ClearPhotoCards();
        if(photoBinding is null)return;
        PhotoLoads++;
        try
        {
            if(photoBinding.Load() is not {} snapshot)return;
            var bitmap=MainWindow.DecodeWallpaper(snapshot.Png,original:true);
            PhotoHeaderChecks++;
            if(bitmap.PixelWidth!=snapshot.Png.Width||bitmap.PixelHeight!=snapshot.Png.Height||!photoBinding.IsCurrent(snapshot.Stamp))return;
            photoStamp=snapshot.Stamp;photoChecked=monotonicMilliseconds();
            foreach(var card in photoCards)card.Show(bitmap);
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or NotSupportedException or ArgumentException or
            InvalidOperationException or FormatException or System.Runtime.InteropServices.COMException)
        {ClearPhotoCards();}
    }

    // This hook belongs only to our note child, never to Explorer. A hide message
    // clears on both visibility boundaries, even before the periodic parent check.
    private IntPtr NoteVisibilityMessage(IntPtr hwnd,int message,IntPtr wparam,IntPtr lparam,ref bool handled)
    {
        if(!disposed && message==0x0018)ClearNoteCard();
        return IntPtr.Zero;
    }

    private void ClearNoteCard()
    {
        notePoller?.Invalidate(monotonicMilliseconds());
        noteCard?.Update(new(DesktopNoteStatus.Hidden), SetLabel);
    }

    private bool NoteChildVisible => noteSource is { IsDisposed:false } source && IsWindowVisible(parent) && IsWindowVisible(source.Handle);

    private void RefreshNoteCard()
    {
        if(noteCard is null || notePoller is null)return;
        if(!NoteChildVisible){ClearNoteCard();return;}
        noteCard.Update(notePoller.Observe(utcMilliseconds(),monotonicMilliseconds()), SetLabel);
    }

    internal void ReloadNote(bool revokeDisplay = false)
    {
        if(disposed||notePoller is null)return;
        if(revokeDisplay || observeHost(parent)!=HostVisibility.Visible || !NoteChildVisible)
        { ClearNoteCard(); return; }
        try { RequireSameParent(); VerifyChild(noteSource!); }
        catch(InvalidOperationException){ClearNoteCard();return;}
        notePoller.RequestRead();
        RefreshNoteCard();
        ScheduleNextTick(visible:true);
    }

    private readonly Dictionary<string, (string Value, string Detail)> labelPairs = new(StringComparer.Ordinal);
    private void RefreshLabels()
    {
        cost.SampleCycles++;
        RefreshPhotoConsent();
        RefreshNoteCard();
        // Measurements are acquired once per board observation, not once per card.
        // Format a single pair per selected kind even with duplicated widgets.
        labelPairs.Clear();
        var now = needsClock || needsMonth ? wallClock() : default;
        if (needsMonth && lastMonthDate != DateOnly.FromDateTime(now))
        {
            var calendar = DesktopMonthCalendar.Build(DateOnly.FromDateTime(now));
            foreach (var card in monthCards) card.Update(calendar, SetLabel);
            lastMonthDate = calendar.Date;
        }
        if (needsClock && (now.Date != lastWallDate || now.Hour != lastWallHour || now.Minute != lastWallMinute))
        {
            (clockLabel, dateLabel) = WidgetClockLabel.Format(now);
            calendarLabel = now.ToString("dd.MM.yyyy");
            (lastWallDate,lastWallHour,lastWallMinute) = (now.Date,now.Hour,now.Minute);
        }
        var shared = needsCpu || needsMemory ? NamedRuntimePilot.ReadV14SystemOnDemand() : null;
        if (needsCpu || needsMemory) cost.SharedSystemRequests++;
        double? usage = needsCpu ? cpu.Observe(ReadOnlySystemCounters.Cpu(shared)) : null;
        var memory = needsMemory ? ReadOnlySystemCounters.Memory(shared) : null;
        var request = needsGpu ? ProcessLoad.SharedGpu.Read() : null;
        if (needsGpu) cost.GpuRequests++;
        if (request is { IsCompletedSuccessfully: true }) lastGpu = request.Result;
        var gpu = lastGpu is { } recent && Environment.TickCount64 - recent.Tick is >= 0 and < 6000
            ? recent.Value : null;
        if (needsDisk) diskLabel = DesktopWidgetDisk.Shared.Get().Value;
        var power = WidgetPowerLabel.DesktopFields(needsPower ? readPower() : null);
        var tasks=taskProgress?.Observe(utcMilliseconds(),monotonicMilliseconds()).Labels()??new TaskProgressReading(TaskProgressStatus.Missing).Labels();
        (string, string) Format(string kind) => kind switch
        {
            "gpu" => (gpu?.Usage is double busy ? $"{busy:F0} %" : "—",
                gpu?.Usage is null ? "Нет данных NVML" : "Устройство NVIDIA №0"),
            "vram" => (gpu is { UsedBytes: ulong used, CapacityBytes: ulong totalBytes }
                ? $"{used >> 20} / {totalBytes >> 20} МиБ" : "—",
                gpu?.UsedBytes is null ? "Нет данных NVML" : "Занято / всего · NVIDIA №0"),
            "cpu" => (usage.HasValue ? $"{usage:F0} %" : "—", "Загрузка CPU"),
            "summary" => (usage.HasValue ? $"CPU  {usage:F0} %" : "CPU  —",
                memory is {} both ? $"RAM  {(both.Total-both.Available)/1073741824d:F1} / {both.Total/1073741824d:F1} ГиБ" : "RAM  —"),
            "ram" => (memory is {} m ? $"{(m.Total-m.Available)/1073741824d:F1} ГиБ" : "—",
                memory is {} total ? $"Из {total.Total/1073741824d:F1} ГиБ" : "Нет данных"),
            "uptime" => Uptime(),
            "disk" => (diskLabel, "Свободно / всего"),
            "clock" => (clockLabel, dateLabel),
            "power" => power,
            "tasks" => tasks,
            _ => (calendarLabel, dateLabel)
        };
        static (string, string) Uptime()
        {
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            return ($"{up.Hours:00}:{up.Minutes:00}", $"Полных суток · {up.Days}");
        }
        foreach (var (value, detail, kind) in labels)
        {
            if (kind == "month") continue; // date-driven shared calendar grid above
            if (kind == "network")
            {
                if (value.Text.Length == 0) DesktopNetworkBadge.Render(value, detail, null, null);
                continue;
            }
            if (!labelPairs.TryGetValue(kind, out var fields)) labelPairs[kind] = fields = Format(kind);
            else cost.ReusedLabelPairs++;
            SetLabel(value, fields.Value);
            SetLabel(detail, fields.Detail);
        }
        if (needsNetwork) { cost.NetworkRequests++; RefreshNetwork(); }
    }

    private DateTime lastWallDate;
    private int lastWallHour = -1, lastWallMinute = -1;
    private string clockLabel = "", dateLabel = "", calendarLabel = "", diskLabel = WidgetDiskLabel.Unavailable;

    // Called on the Studio dispatcher by display-change notifications and explicit refresh.
    internal void RequestGeometryRefresh()
    {
        if (disposed) return;
        InvalidatePositionGeometry();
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
        if (visible && (needsClock || needsMonth))
        {
            var now = wallClock();
            // Month-only boards retain quiet geometry cadence except an imminent
            // local midnight. No per-second timer or additional source observation.
            if (needsClock || (needsMonth && now.Hour == 23 && now.Minute == 59))
                wallMinuteMs = now.Second * 1000 + now.Millisecond;
        }
        var delay = DesktopWidgetTickPolicy.Delay(visible, hasLiveMetrics, wallMinuteMs,
            needsUptime ? tick : null, geometry.Remaining(tick));
        if(visible && notePoller is not null && notePoller.Remaining(utcMilliseconds(),tick) is > 0 and var remaining)
            delay=(int)Math.Min(delay,Math.Max(1L,remaining));
        var interval = TimeSpan.FromMilliseconds(delay);
        if (timer.Interval != interval) timer.Interval = interval;
    }

    private void CheckAndRefresh(object? sender, EventArgs e)
    {
        if (disposed) return;
        cost.Ticks++;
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
                SuspendPositionGrips();
                if (disposed) return;
                ClearNoteCard();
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
                RefreshPositionAuthority(stamp);
                if (disposed) return;
                ReconcileWorkArea(stamp);
                SyncPositionGrips(stamp);
                if(disposed) return;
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
        if (ReadWorkArea(stamp) is not { } current || current.Length != sources.Count)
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
            var size = DesktopWidgetLayout.CardSize(widget.Kind);
            int w = (int)Math.Ceiling(size.Width * scale), h = (int)Math.Ceiling(size.Height * scale);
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

    // Existing callers share the exact same guarded layer resolver as the Runtime and QA.
    internal static (IntPtr Parent, Rectangle Bounds) WallpaperLayer(IntPtr owned, string? display = null, IReadOnlySet<IntPtr>? registered = null) =>
        DesktopWallpaperLayer.Observe(owned, display, registered).Layer;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ClearPhotoCards();photoCards.Clear();
        ClearNoteCard();noteCard=null;noteSource=null;
        OnIsolatedFrame = null;
        timer.Stop();
        timer.Tick -= CheckAndRefresh;
        try
        {
            DisposePositionGrips();
            foreach (var source in sources) source.Dispose();
            sources.Clear();
            ReleaseNetworkSampling();
            labels.Clear();
            monthCards.Clear();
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
