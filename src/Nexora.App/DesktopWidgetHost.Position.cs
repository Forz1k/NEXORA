using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;
using Rectangle = System.Drawing.Rectangle;

namespace Nexora.App;

internal sealed partial class DesktopWidgetHost
{
    // Explicit, local, position-only permission. Neither a legacy unlocked row nor
    // a file's existence authorizes input. The original widget HWNDs always keep
    // their click-through style. Only narrow, sacrificial grips receive messages.
    private string? positionRoot;
    private DesktopWidgetPlacement[]? positionBasis;
    private DesktopWidgetPositionStore? positionStore;
    private Func<string,string?>? positionToken;
    private Func<System.Drawing.Point?>? positionQaPointer;
    private DesktopWidgetPositionSnapshot? positionSaved, positionAuthority;
    internal Action<DesktopWidgetPlacement[]>? OnPositionBasisRebased { get; set; }
    private readonly Dictionary<int, HwndSource> positionGrips = [];
    private readonly Dictionary<int, DesktopWidgetPositionEntry> positionAuthorized = [];
    private PositionGesture? positionGesture;
    private bool positionGripUnavailable;
    private DispatcherTimer? positionDragTimer;
    private const int PositionDragIdleMs=8000, PositionDragLimitMs=60_000, PositionDragCheckMs=250;
    private const int PositionAuthorityIntervalMs=250;

    private sealed class PositionGesture(int index, HwndSource grip, DesktopWidgetPositionStamp stamp,
        DesktopWidgetPlacement origin, string token, DesktopWidgetGeometryStamp geometry, Rectangle work, Point32 pointer, uint gripDpi, uint cardDpi, long started)
    {
        internal int Index { get; } = index;
        internal HwndSource Grip { get; } = grip;
        internal DesktopWidgetPositionStamp Stamp { get; } = stamp;
        internal DesktopWidgetPlacement Origin { get; } = origin;
        internal string Token { get; } = token;
        internal DesktopWidgetGeometryStamp Geometry { get; } = geometry;
        internal Rectangle Work { get; } = work;
        internal Point32 Pointer { get; } = pointer;
        internal uint GripDpi { get; } = gripDpi;
        internal uint CardDpi { get; } = cardDpi;
        internal int X { get; set; } = origin.X;
        internal int Y { get; set; } = origin.Y;
        internal long LastPreview { get; set; } = long.MinValue;
        internal long Started { get; } = started;
        internal long LastInput { get; set; } = started;
        internal long LastAuthority { get; set; } = started;
    }

    private void InitializePositionEditing(string? root, Func<string,string?>? token,Func<System.Drawing.Point?>? qaPointer)
    {
        if (root is null || onlySyntheticSecondary || !placements.Any(p => p.Kind == "clock") ||
            placements.Any(p => p.Kind is "note" or "photo" or "tasks")) return;
        positionRoot = root;
        positionBasis = placements.ToArray();
        positionToken = token ?? DesktopWorkerWallpaper.DisplayToken;
        positionQaPointer=qaPointer; // only the separately validated same-process synthetic factory supplies it
        OpenPositionStore();
        ReadPositionProjection(allowLiveRebase:false); // initial projection before any child HWND is shown
    }

    private void OpenPositionStore()
    {
        // Legacy boards do not read sidecar contents while absent. File.Exists is only
        // a skip-read optimization, never a proof of permission or valid absence.
        if (positionStore is null && positionRoot is { } root &&
            File.Exists(Path.Combine(root, DesktopWidgetPositionStore.FileName)))
            positionStore = new(root);
    }

    private string? LivePositionToken(string display)
    {
        try { return positionToken?.Invoke(display); }
        catch (Exception ex) when (DesktopWorkerWallpaper.Expected(ex)) { return null; }
    }

    private void ReadPositionProjection(bool allowLiveRebase)
    {
        if (positionStore is null || positionBasis is null) return;
        positionAuthority = null;
        positionAuthorized.Clear();
        var inspected = positionStore.Inspect();
        if(allowLiveRebase)TryRebaseOwnedPositionBasis(inspected);
        if (inspected.Snapshot is { } snapshot && snapshot.BaseLayout.SequenceEqual(positionBasis))
        {
            positionSaved = snapshot;
            if (snapshot.Interactive && snapshot.AuthorityCurrent) positionAuthority = snapshot;
        }
        else if(inspected.Status!=DesktopWidgetPositionStatus.Unavailable)
            positionSaved=null; // a verified missing/different base identity, even same logical rows, invalidates the old projection
        // Transient unavailable read cannot enable any grip. Keep only the
        // last exact projection for this existing renderer until a valid receipt
        // resolves it. A changed marker on the SAME exact base revokes input
        // but preserves geometry as specified. A different live display or
        // a verified replaced base falls back to ordinary base; no migration.
        Array.Copy(positionBasis, placements, placements.Length);
        if (positionSaved is not { } saved) return;
        var tokens = new Dictionary<string,string?>(StringComparer.Ordinal);
        for (int i = 0; i < placements.Length; i++)
        {
            var row = placements[i];
            if (saved.Entries.FirstOrDefault(e => e.Kind == row.Kind && e.Slot == row.Slot && e.Display == row.Display) is not { } entry) continue;
            if (!tokens.TryGetValue(row.Display, out string? live)) tokens[row.Display] = live = LivePositionToken(row.Display);
            if (live != entry.TargetToken) continue;
            placements[i] = row with { X = entry.X, Y = entry.Y };
            if (positionAuthority?.CanDrag(row.Kind, row.Slot, row.Display, entry.TargetToken) == true)
                positionAuthorized.Add(i, entry);
        }
    }

    private void TryRebaseOwnedPositionBasis(DesktopWidgetPositionInspection inspected)
    {
        // No general reload/implicit attachment. A live Worker may adopt only
        // the already committed geometry of its exact existing public cards
        // when Studio binds a new ordinary base (e.g. locks after a mouse-up).
        // The current receipt has to be bound, not a half-written/disabled
        // marker. New cards, style, monitor, scale and arbitrary coordinates
        // remain subject to the preexisting explicit Apply/Tray Reload path.
        if(positionBasis is not { } oldBase || inspected.Status==DesktopWidgetPositionStatus.Unavailable ||
            inspected.Base is not { Stamp.WorkerEnabled:true } newBase || newBase.Stamp.Marker is null ||
            newBase.Rows.SequenceEqual(oldBase) || newBase.Rows.Length!=oldBase.Length ||
            !DesktopWidgetPositionPolicy.PublicBoard(newBase.Rows) || sources.Count!=oldBase.Length ||
            observeHost(parent)!=HostVisibility.Visible || !IsWindowVisible(parent))return;
        var prior=positionSaved;
        if(prior is not null && (!prior.BaseLayout.SequenceEqual(oldBase)||prior.Entries.Any(e=>LivePositionToken(e.Display)!=e.TargetToken)))return;
        var durable=prior?.EffectiveLayout.ToArray()??oldBase;
        for(int i=0;i<oldBase.Length;i++)
        {
            var before=oldBase[i];var after=newBase.Rows[i];var saved=durable[i];
            if(after.Kind!=before.Kind||after.Slot!=before.Slot||after.Display!=before.Display||after.Scale!=before.Scale||
                after.Panel!=before.Panel||after.Font!=before.Font||after.X!=saved.X||after.Y!=saved.Y||
                (before.Kind!="clock"&&after.Locked!=before.Locked))return;
            if(before.Locked&&!after.Locked)
            {
                // A raw legacy unlocked flag is not an edit grant. Only an
                // actual fresh explicit Ready generation for this live token
                // can drive an in-place unlock without separate tray reload.
                if(inspected.Snapshot is not {Interactive:true,AuthorityCurrent:true} enabled||enabled.Stamp.Generation==prior?.Stamp.Generation||
                    LivePositionToken(after.Display) is not { } token||!enabled.CanDrag(after.Kind,after.Slot,after.Display,token))return;
            }
        }
        RequireSameParent();
        foreach(var source in sources){VerifyChild(source);if(!IsWindowVisible(source.Handle))return;}
        // Commit no settings and spawn nothing: these raw rows already have
        // the exact current Worker marker and equal the old durable geometry.
        // Future existing hold/retry still verifies the newly adopted rows.
        positionBasis=newBase.Rows.ToArray();
        positionSaved=null;
        OnPositionBasisRebased?.Invoke(positionBasis.ToArray());
    }

    private void RefreshPositionAuthority(DesktopWidgetGeometryStamp stamp)
    {
        OpenPositionStore(); // one metadata existence check at existing 5s geometry boundary; absent => no sidecar IO
        if (positionStore is null) return;
        ReadPositionProjection(allowLiveRebase:true);
        if (positionGesture is { } active && (positionAuthority?.Stamp != active.Stamp ||
            !positionAuthorized.TryGetValue(active.Index, out var entry) || entry.TargetToken != active.Token ||
            stamp != active.Geometry || ReadPositionWork(stamp, active.Origin.Display) != active.Work ||
            !DesktopWorkerWallpaper.InputDesktopIsDefault() || !PositionDpiCurrent(active) || GetCapture() != active.Grip.Handle))
            CancelPositionDrag(restore: true);
    }

    internal void ReloadPositions()
    {
        if (disposed || positionRoot is null) return;
        try
        {
            OpenPositionStore();
            if (positionStore is null) return;
            RequireSameParent();
            SuspendPositionGrips();
            if (disposed) return;
            positionGripUnavailable = false;
            if (observeHost(parent) != HostVisibility.Visible || ReadStamp(parent) is not { } stamp) return;
            RefreshPositionAuthority(stamp);
            if (disposed) return;
            ReconcileWorkArea(stamp);
            SyncPositionGrips(stamp);
            geometry.Record(stamp, monotonicMilliseconds());
        }
        catch (Exception ex) when (DesktopWorkerWallpaper.Expected(ex)) { RetirePositionRenderer(); }
    }

    private static Rectangle? ReadPositionWork(DesktopWidgetGeometryStamp stamp, string display)
    {
        try
        {
            var screens = Forms.Screen.AllScreens.Where(x => x.DeviceName == display).Take(2).ToArray();
            if (screens.Length != 1) return null;
            var work = Rectangle.Intersect(screens[0].WorkingArea, new(stamp.X, stamp.Y, stamp.Width, stamp.Height));
            if (work.Width <= 0 || work.Height <= 0) return null;
            return new(work.Left - stamp.X, work.Top - stamp.Y, work.Width, work.Height);
        }
        catch (Exception ex) when (DesktopWorkerWallpaper.Expected(ex)) { return null; }
    }

    private static Rectangle BoundsAt(Rectangle work, Rectangle tile, int x, int y) =>
        new(work.Left + (int)((work.Width - tile.Width) * x / 100d),
            work.Top + (int)((work.Height - tile.Height) * y / 100d), tile.Width, tile.Height);

    private static Rectangle GripBounds(Rectangle tile, uint dpi)
    {
        int edge = Math.Min(Math.Min(tile.Width, tile.Height), (int)Math.Ceiling(24 * dpi / 96d));
        int inset = Math.Min((tile.Width - edge) / 2, (int)Math.Ceiling(5 * dpi / 96d));
        return new(tile.Right - edge - inset, tile.Top + Math.Min(inset, tile.Height - edge), edge, edge);
    }

    private void VerifyPositionGrip(HwndSource source)
    {
        var handle = source.IsDisposed ? IntPtr.Zero : source.Handle;
        const int required = Layered | NoActivate;
        if (handle == IntPtr.Zero || GetWindowThreadProcessId(handle, out uint process) != GetCurrentThreadId() ||
            process != (uint)Environment.ProcessId || GetParent(handle) != parent ||
            (GetWindowLong(handle, -16) & Child) == 0 ||
            (GetWindowLong(handle, -20) & (required | Transparent | 8)) != required)
            throw new InvalidOperationException("Owned desktop grip identity or style changed.");
    }

    private void SyncPositionGrips(DesktopWidgetGeometryStamp stamp)
    {
        if (positionStore is null || disposed) return;
        try
        {
            if (positionGripUnavailable || positionAuthority is null || !DesktopWorkerWallpaper.InputDesktopIsDefault())
            { SuspendPositionGrips(); return; }
            foreach (int i in positionGrips.Keys.Where(i => !positionAuthorized.ContainsKey(i)).ToArray()) RemovePositionGrip(i);
            foreach (int i in positionAuthorized.Keys.ToArray())
            {
                if (disposed) return;
                RequireSameParent(); VerifyChild(sources[i]);
                if (!IsWindowVisible(sources[i].Handle)) { RemovePositionGrip(i); continue; }
                if (positionGesture?.Index == i) continue;
                var bounds = GripBounds(rectangles[i], stamp.Dpi);
                if (bounds.Width < 12 || bounds.Height < 12) { RemovePositionGrip(i); continue; }
                if (!positionGrips.TryGetValue(i, out var grip))
                {
                    var p = new HwndSourceParameters("NEXORA Desktop Widget Move Handle", bounds.Width, bounds.Height)
                    {
                        ParentWindow = parent, PositionX = bounds.X, PositionY = bounds.Y, WindowStyle = Child,
                        ExtendedWindowStyle = NoActivate, UsesPerPixelTransparency = true, AcquireHwndFocusInMenuMode = false
                    };
                    grip = new HwndSource(p);
                    positionGrips.Add(i, grip); // dispose on every later failure
                    VerifyPositionGrip(grip);
                    var icon = new TextBlock { Text = "✥", FontSize = 16, Foreground = SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                    var visual = new Border { Background = SystemParameters.HighContrast ? SystemColors.HighlightBrush : new SolidColorBrush(Color.FromRgb(105, 66, 174)),
                        BorderBrush = SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : DesktopWidgetPalette.Accent,
                        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Child = icon,
                        Cursor = Cursors.SizeAll, Focusable = false };
                    AutomationProperties.SetName(visual, "Переместить часы на рабочем столе");
                    grip.RootVisual = visual;
                    grip.AddHook(PositionGripMessage);
                    VerifyPositionGrip(grip);
                    if (!SetWindowPos(grip.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0053)) throw new InvalidOperationException("Desktop move handle not shown.");
                }
                MovePositionGrip(grip, bounds, stamp);
            }
        }
        catch (Exception ex) when (DesktopWorkerWallpaper.Expected(ex))
        {
            // A system that cannot provide the verified narrow child keeps the
            // ordinary click-through board. No transparent-to-interactive flip,
            // top-level fallback, hook on Explorer, or periodic create storm.
            positionGripUnavailable = true;
            SuspendPositionGrips();
        }
    }

    private void MovePositionGrip(HwndSource grip, Rectangle rect, DesktopWidgetGeometryStamp stamp)
    {
        RequireSameParent(); VerifyPositionGrip(grip);
        if (!ActualPositionBounds(grip.Handle, rect, stamp) &&
            !SetWindowPos(grip.Handle, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height, 0x0214))
            throw new InvalidOperationException("Desktop grip geometry failed.");
        VerifyPositionGrip(grip);
        if (!ActualPositionBounds(grip.Handle, rect, stamp)) throw new InvalidOperationException("Desktop grip geometry not confirmed.");
    }

    private static bool ActualPositionBounds(IntPtr hwnd, Rectangle rect, DesktopWidgetGeometryStamp stamp)
    {
        var origin = new Point32();
        return ClientToScreen(hwnd, ref origin) && GetClientRect(hwnd, out var area) &&
            origin.X == stamp.X + rect.X && origin.Y == stamp.Y + rect.Y && area.Right == rect.Width && area.Bottom == rect.Height;
    }

    private void MovePositionVisual(int index, HwndSource grip, Rectangle rect, DesktopWidgetGeometryStamp stamp)
    {
        RequireSameParent(); VerifyChild(sources[index]); VerifyPositionGrip(grip);
        var handle = sources[index].Handle;
        if (!ActualPositionBounds(handle, rect, stamp) && !SetWindowPos(handle, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height, 0x0214))
            throw new InvalidOperationException("Owned widget preview placement failed.");
        VerifyChild(sources[index]);
        if (!ActualPositionBounds(handle, rect, stamp)) throw new InvalidOperationException("Owned widget preview placement not confirmed.");
        MovePositionGrip(grip, GripBounds(rect, stamp.Dpi), stamp);
    }

    private void RemovePositionGrip(int index)
    {
        if (!positionGrips.ContainsKey(index)) return;
        if (positionGesture?.Index == index) CancelPositionDrag(restore: true);
        // A failed rollback may have retired/disposed the entire owned host.
        if (!positionGrips.Remove(index, out var grip)) return;
        if (!grip.IsDisposed) { grip.RemoveHook(PositionGripMessage); grip.Dispose(); }
    }

    private void SuspendPositionGrips()
    {
        CancelPositionDrag(restore: true);
        foreach (int i in positionGrips.Keys.ToArray()) RemovePositionGrip(i);
    }

    private void InvalidatePositionGeometry()
    {
        // A display/geometry notification may be delivered during the drag.
        // Restore only the old own HWNDs; do not write against a changed topology.
        SuspendPositionGrips();
        positionGripUnavailable = false;
    }

    private void DisposePositionGrips()
    {
        CancelPositionDrag(restore: false);
        foreach (int i in positionGrips.Keys.ToArray()) RemovePositionGrip(i);
        positionAuthorized.Clear();
        if (positionDragTimer is { } deadline) { deadline.Stop(); deadline.Tick -= CheckPositionDragDeadline; positionDragTimer = null; }
        positionAuthority = positionSaved = null;
        OnPositionBasisRebased=null;
    }

    private void CancelPositionDrag(bool restore)
    {
        if (positionGesture is not { } active) return;
        positionGesture = null; // before ReleaseCapture's synchronous notification
        positionDragTimer?.Stop();
        try
        {
            if (!active.Grip.IsDisposed && GetCapture() == active.Grip.Handle)
            {
                _=ReleaseCapture();
                if(!active.Grip.IsDisposed && GetCapture()==active.Grip.Handle) throw new InvalidOperationException("Owned capture did not release.");
            }
            if (!restore || disposed) return;
            if (ReadStamp(parent) is not { } stamp || stamp != active.Geometry || ReadPositionWork(stamp,active.Origin.Display) != active.Work ||
                LivePositionToken(active.Origin.Display) != active.Token || !PositionDpiCurrent(active)) throw new InvalidOperationException("Move parent or display changed before rollback.");
            // No writes; rollback to the last durable bounds via verified owned HWND only.
            MovePositionVisual(active.Index, active.Grip, rectangles[active.Index], stamp);
        }
        catch (Exception ex) when (DesktopWorkerWallpaper.Expected(ex))
        {
            // Caller cannot continue interacting with unconfirmed rollback geometry.
            positionGripUnavailable = true;
            RetirePositionRenderer();
        }
    }

    private IntPtr PositionGripMessage(IntPtr hwnd,int message,IntPtr wparam,IntPtr lparam,ref bool handled)
    {
        if (message == 0x0021) { handled = true; return new IntPtr(3); } // MA_NOACTIVATE
        if (message is not (0x0201 or 0x0200 or 0x0202 or 0x0204 or 0x0215 or 0x001F or 0x0018 or 0x02E0 or 0x02E2 or 0x02E3)) return IntPtr.Zero;
        // WM_LBUTTONDOWN/MOVE/UP, RIGHTDOWN, CAPTURECHANGED, CANCELMODE,
        // SHOWWINDOW, DPICHANGED; all messages belong only to our own small grip.
        if (disposed) return IntPtr.Zero;
        var pair = positionGrips.FirstOrDefault(g => !g.Value.IsDisposed && g.Value.Handle == hwnd);
        if (pair.Value is not { } grip) return IntPtr.Zero;
        handled = message is 0x0201 or 0x0200 or 0x0202 or 0x0204;
        try
        {
            if (message is 0x0204 or 0x0215 or 0x001F or 0x02E0 or 0x02E2 or 0x02E3 || (message == 0x0018 && wparam == IntPtr.Zero))
            {
                if (positionGesture?.Grip == grip) CancelPositionDrag(restore: true);
                if(message is 0x02E0 or 0x02E2 or 0x02E3) geometry.Invalidate();
                return IntPtr.Zero;
            }
            if (message == 0x0018) return IntPtr.Zero;
            RequireSameParent(); VerifyPositionGrip(grip);
            if (!IsWindowVisible(hwnd)) { CancelPositionDrag(restore: true); return IntPtr.Zero; }
            if (message == 0x0201)
            {
                var origin=new Point32();
                if ((wparam.ToInt64() & 1) == 0 || !GetClientRect(hwnd,out var area) || !ClientToScreen(hwnd,ref origin) ||
                    !ReadPositionPointer(out var point) || point.X<origin.X || point.Y<origin.Y ||
                    (long)point.X-origin.X>=area.Right || (long)point.Y-origin.Y>=area.Bottom) return IntPtr.Zero;
                BeginPositionDrag(pair.Key, grip, point);
            }
            else if (positionGesture is { } drag && drag.Grip == grip)
            {
                if (message == 0x0200 && (wparam.ToInt64() & 1) == 0 || GetCapture()!=hwnd) { CancelPositionDrag(restore:true); return IntPtr.Zero; }
                // WM client coordinates may have been queued before a previous
                // preview moved this very HWND. Never accumulate its changing
                // origin: sample screen-space pointer on this captured event only.
                if (!ReadPositionPointer(out var point)) CancelPositionDrag(restore: true);
                else ContinuePositionDrag(drag, point, commit: message == 0x0202);
            }
        }
        catch (Exception ex) when (DesktopWorkerWallpaper.Expected(ex))
        {
            CancelPositionDrag(restore: true);
            // An unconfirmed HWND/style cannot retain an interactive handle.
            if (!disposed) { positionGripUnavailable = true; SuspendPositionGrips(); }
        }
        return IntPtr.Zero;
    }

    private bool ReadPositionPointer(out Point32 point)
    {
        point=default;
        if(positionQaPointer is null)return GetCursorPos(out point); // no background pointer poll
        if(positionQaPointer() is not { } supplied)return false;
        point=new(){X=supplied.X,Y=supplied.Y};return true;
    }

    private bool PositionGestureContext(int index, HwndSource grip, string token, out DesktopWidgetGeometryStamp stamp, out Rectangle work)
    {
        stamp = default; work = default;
        if (disposed || grip.IsDisposed || index<0 || index>=sources.Count || positionGripUnavailable || observeHost(parent) != HostVisibility.Visible ||
            !DesktopWorkerWallpaper.InputDesktopIsDefault() || !IsWindowVisible(grip.Handle) ||
            !IsWindowVisible(sources[index].Handle) || ReadStamp(parent) is not { } current ||
            LivePositionToken(placements[index].Display) != token || ReadPositionWork(current, placements[index].Display) is not { } area ||
            area.Width < rectangles[index].Width || area.Height < rectangles[index].Height) return false;
        RequireSameParent(); VerifyChild(sources[index]); VerifyPositionGrip(grip);
        stamp = current; work = area; return true;
    }

    private void BeginPositionDrag(int index, HwndSource grip, Point32 pointer)
    {
        if (positionGesture is not null || !CanBeginPositionCapture() || positionStore is null ||
            !positionAuthorized.TryGetValue(index,out var entry) || positionAuthority is not { } previous) return;
        var now = positionStore.Read(); // exact authority immediately before capture
        if (now?.Stamp != previous.Stamp || !now.CanDrag(entry.Kind, entry.Slot, entry.Display, entry.TargetToken) ||
            !PositionGestureContext(index,grip,entry.TargetToken,out var stamp,out var work) ||
            !ActualPositionBounds(sources[index].Handle, rectangles[index], stamp) ||
            !ActualPositionBounds(grip.Handle, GripBounds(rectangles[index],stamp.Dpi), stamp))
        { SuspendPositionGrips(); geometry.Invalidate(); return; }
        // Do not take a capture belonging to our UI thread or the current foreground thread.
        if (!CanBeginPositionCapture()) return;
        IntPtr handle=grip.Handle;
        uint gripDpi=GetDpiForWindow(handle),cardDpi=GetDpiForWindow(sources[index].Handle);
        if(gripDpi==0||cardDpi==0)return;
        _ = SetCapture(handle); // no foreground/activation calls
        if (GetCapture() != handle) return;
        if (disposed || grip.IsDisposed || !positionGrips.TryGetValue(index,out var still) || !ReferenceEquals(still,grip))
        {
            if (!grip.IsDisposed && GetCapture()==handle)
            { _=ReleaseCapture(); if(GetCapture()==handle) RetirePositionRenderer(); }
            return;
        }
        positionGesture = new(index, grip, now.Stamp, placements[index], entry.TargetToken, stamp, work, pointer, gripDpi, cardDpi, monotonicMilliseconds());
        if (positionDragTimer is null)
        {
            positionDragTimer=new(DispatcherPriority.Input) { Interval=TimeSpan.FromMilliseconds(PositionDragCheckMs) };
            positionDragTimer.Tick+=CheckPositionDragDeadline;
        }
        positionDragTimer.Start();
    }

    private void ContinuePositionDrag(PositionGesture drag, Point32 pointer, bool commit)
    {
        if (!ReferenceEquals(positionGesture,drag) || drag.Grip.IsDisposed || GetCapture() != drag.Grip.Handle) { CancelPositionDrag(restore:true); return; }
        long now = monotonicMilliseconds();
        if (PositionDragExpired(drag,now)) { CancelPositionDrag(restore:true); return; }
        drag.LastInput=now;
        if (!commit && drag.LastPreview != long.MinValue && now >= drag.LastPreview && now-drag.LastPreview < 33) return;
        // Coalesced pointer events only; no permanent high-rate input timer.
        // Recheck actual topology on every accepted preview and again at release.
        if (!PositionGestureContext(drag.Index,drag.Grip,drag.Token,out var stamp,out var work) || stamp != drag.Geometry || work != drag.Work ||
            !PositionDpiCurrent(drag) || positionAuthority?.Stamp != drag.Stamp || ((commit || now < drag.LastAuthority || now-drag.LastAuthority>=PositionAuthorityIntervalMs) &&
            !PositionAuthorityCurrent(drag,now)))
        { SuspendPositionGrips(); geometry.Invalidate(); return; }
        var tile = rectangles[drag.Index];
        int? x=WidgetMapGeometry.Drag(drag.Origin.X,(long)pointer.X-drag.Pointer.X,work.Width,tile.Width,false);
        int? y=WidgetMapGeometry.Drag(drag.Origin.Y,(long)pointer.Y-drag.Pointer.Y,work.Height,tile.Height,false);
        if (x is null || y is null) { CancelPositionDrag(restore:true); return; }
        var next = BoundsAt(work,tile,x.Value,y.Value);
        MovePositionVisual(drag.Index,drag.Grip,next,stamp);
        if(disposed||!ReferenceEquals(positionGesture,drag))return; // synchronous native move can cancel the gesture
        if(drag.Grip.IsDisposed||GetCapture()!=drag.Grip.Handle){CancelPositionDrag(restore:true);return;}
        drag.X=x.Value; drag.Y=y.Value; drag.LastPreview=now;
        if (!commit) return;
        if (drag.X == drag.Origin.X && drag.Y == drag.Origin.Y) { CancelPositionDrag(restore:true); return; }
        // One release, one CAS. A competing Studio lock/apply wins by exact
        // marker/base/generation/revision. No write on a failed or stale drag.
        if (GetCapture()!=drag.Grip.Handle || !PositionGestureContext(drag.Index,drag.Grip,drag.Token,out var finalStamp,out var finalWork) ||
            finalStamp!=drag.Geometry || finalWork!=drag.Work || !PositionDpiCurrent(drag) || PositionDragExpired(drag,monotonicMilliseconds()) || !ReferenceEquals(positionGesture,drag))
        { SuspendPositionGrips(); geometry.Invalidate(); return; }
        var saved=positionStore?.TryMove(drag.Stamp,drag.Origin.Kind,drag.Origin.Slot,drag.Origin.Display,drag.Token,drag.X,drag.Y);
        if (saved is null) { SuspendPositionGrips(); geometry.Invalidate(); return; }
        positionSaved=positionAuthority=saved;
        placements[drag.Index]=drag.Origin with { X=drag.X,Y=drag.Y };
        rectangles[drag.Index]=next;
        CancelPositionDrag(restore:false);
    }

    private void RetirePositionRenderer()
    {
        if (disposed) return;
        Dispose(); retired();
    }

    private bool PositionDpiCurrent(PositionGesture drag) => !drag.Grip.IsDisposed && drag.Index>=0 && drag.Index<sources.Count &&
        !sources[drag.Index].IsDisposed && GetDpiForWindow(drag.Grip.Handle)==drag.GripDpi &&
        GetDpiForWindow(sources[drag.Index].Handle)==drag.CardDpi;

    private static bool PositionDragExpired(PositionGesture drag,long now) => now<drag.Started || now<drag.LastInput ||
        now-drag.Started>=PositionDragLimitMs || now-drag.LastInput>=PositionDragIdleMs;

    private bool PositionAuthorityCurrent(PositionGesture drag,long now)
    {
        if(positionStore?.Read() is not { } current || current.Stamp!=drag.Stamp ||
            !current.CanDrag(drag.Origin.Kind,drag.Origin.Slot,drag.Origin.Display,drag.Token)) return false;
        drag.LastAuthority=now; return true;
    }

    private void CheckPositionDragDeadline(object? sender,EventArgs e)
    {
        if (disposed || positionGesture is not { } active) { positionDragTimer?.Stop(); return; }
        try
        {
            long now=monotonicMilliseconds();
            if (PositionDragExpired(active,now) || active.Grip.IsDisposed || GetCapture()!=active.Grip.Handle)
            { CancelPositionDrag(restore:true); return; }
            // Only while an owned gesture is active; no global mouse/keyboard
            // observation or button-state poll. Background capture can lose
            // the up message; idle/deadline rollback never commits a preview.
            if (!PositionGestureContext(active.Index,active.Grip,active.Token,out var stamp,out var work) ||
                stamp!=active.Geometry || work!=active.Work || !PositionDpiCurrent(active) || !PositionAuthorityCurrent(active,now))
            { SuspendPositionGrips(); geometry.Invalidate(); }
        }
        catch (Exception ex) when(DesktopWorkerWallpaper.Expected(ex)) { RetirePositionRenderer(); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct PositionGuiInfo
    {
        internal uint Size,Flags;
        internal IntPtr Active,Focus,Capture,MenuOwner,MoveSize,Caret;
        internal Rect32 CaretRectangle;
    }
    private static bool CanBeginPositionCapture()
    {
        if(GetCapture()!=IntPtr.Zero) return false;
        var info=new PositionGuiInfo { Size=(uint)Marshal.SizeOf<PositionGuiInfo>() };
        return GetGUIThreadInfo(0,ref info)&&info.Capture==IntPtr.Zero;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint threadId,ref PositionGuiInfo info);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point32 point);
    [DllImport("user32.dll")] private static extern IntPtr GetCapture();
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
