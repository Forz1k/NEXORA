using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

// All methods run on the common Desktop Worker STA. One renderer, one scheduler and up to
// ten click-through desktop cards. Explicit clock position editing may add small
// owned grips; only the position-only store may persist a successful drag.
internal sealed class DesktopWorkerWidgets : IDisposable
{
    private readonly string root;
    private readonly DispatcherTimer retry;
    private readonly Func<DesktopWidgetPlacement[], Action, DesktopWidgetHost> create;
    private DesktopWidgetPlacement[] desired = [];
    private DesktopWidgetHost? renderer;
    private readonly bool onlySyntheticSecondary;
    private readonly DesktopWidgetSurfaceCapture? capture;
    private bool held, gaming, disposed;
    private int attempts;

    internal DesktopWorkerWidgets(string profileRoot, bool onlySyntheticSecondary) : this(profileRoot,
        (layout, retired) => new DesktopWidgetHost(layout, retired, onlySyntheticSecondary,
            onlySyntheticSecondary ? DesktopWorkerWidgetSettings.ReadPinnedQaTarget(profileRoot) : null, profileRoot, positionEditing: !onlySyntheticSecondary))
    {
        this.onlySyntheticSecondary = onlySyntheticSecondary;
        if (onlySyntheticSecondary) capture = DesktopWidgetSurfaceCapture.OptIn(profileRoot);
    }

    internal DesktopWorkerWidgets(string profileRoot, Func<DesktopWidgetPlacement[], Action, DesktopWidgetHost> factory)
    {
        root = profileRoot;
        create = factory;
        retry = new DispatcherTimer(DispatcherPriority.Background);
        retry.Tick += Retry;
    }

    internal bool HasConfiguration => !disposed && desired.Length > 0;
    internal static bool PrepareSecondaryQa(string profileRoot, string display) =>
        DesktopWorkerWidgetSettings.PrepareSecondaryQa(profileRoot, display);

    internal bool Attached => renderer != null;
    internal int Count => Attached ? desired.Length : 0;
    private bool MayAttach => !disposed && !held && !gaming && desired.Length > 0;
    internal bool ApplyConfigured()
    {
        if (disposed) return false;
        var next = DesktopWorkerWidgetSettings.TryRead(root);
        if (onlySyntheticSecondary && !DesktopWidgetHost.QaLayoutKinds(next)) next = [];
        if (!next.SequenceEqual(desired)) { Release(); desired = next; }
        retry.Stop();
        attempts = 0;
        if(MayAttach && renderer is null){if(!TryAttach())Schedule();}
        else if(MayAttach && renderer is not null)
        {
            renderer.ReloadPositions();
            renderer?.ReloadPhoto();
        }
        return Attached;
    }

    private bool TryAttach()
    {
        if (!MayAttach || (onlySyntheticSecondary && !DesktopWidgetHost.QaOnlySecondary(desired, DesktopWorkerWidgetSettings.ReadPinnedQaTarget(root)))) return false;
        DesktopWidgetHost? current = null;
        try
        {
            current = create(desired, () =>
            {
                if (current == null || !ReferenceEquals(current, renderer)) return;
                renderer = null;
                attempts = 0;
                Schedule();
            });
            if (capture != null) current.OnIsolatedFrame = capture.Sample;
            current.OnPositionBasisRebased = rows =>
            {
                if (ReferenceEquals(current, renderer)) desired = rows;
            }; // only Host's exact same-board, position/lock-only committed base rebase
            renderer = current;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ArgumentException or IOException)
        { return false; }
    }

    private void Schedule()
    {
        if (!MayAttach || renderer != null || retry.IsEnabled ||
            DesktopWidgetRecovery.NextDelay(attempts) is not { } delay) return;
        attempts++;
        retry.Interval = delay;
        retry.Start();
    }

    private void Retry(object? sender, EventArgs e)
    {
        retry.Stop();
        if (!MayAttach || renderer != null) return;
        // Stops an implicit re-attach if consent or layout changed since the last explicit Apply.
        if (!DesktopWorkerWidgetSettings.TryRead(root).SequenceEqual(desired)) { desired = []; return; }
        if (!TryAttach()) Schedule();
    }

    internal void RefreshTopology()
    {
        if (disposed || !MayAttach) return;
        if (renderer != null) { renderer.RequestGeometryRefresh(); return; }
        if (!retry.IsEnabled) { attempts = 0; Schedule(); }
    }

    internal void SetGaming(bool value) => UpdateHold(ref gaming, value);
    internal void SetHeld(bool value) => UpdateHold(ref held, value);
    internal void SetSessionHeld(bool value) => SetHeld(value);

    private void UpdateHold(ref bool field, bool value)
    {
        if (disposed || field == value) return;
        bool before = held || gaming;
        field = value;
        bool after = held || gaming;
        if (before == after) return;
        if (after) Release();
        else ApplyConfigured();
    }

    private void Release()
    {
        retry.Stop();
        var previous = renderer;
        renderer = null;
        previous?.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Release();
        retry.Tick -= Retry;
        desired = [];
    }
}
