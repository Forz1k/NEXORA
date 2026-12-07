using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

// Experimental isolated surface: owned HWND only, never reparent or call Explorer.
internal sealed class DesktopEffectSurface : IDisposable
{
    private const int ExStyle = -20;
    private const long Transparent = 0x20, Layered = 0x80000, NoActivate = 0x08000000, Topmost = 0x8;
    private const uint NoZOrderOrActivation = 0x0014;
    private readonly Window overlay;
    private readonly EffectAtmosphere visual;
    private readonly string displayName;
    private readonly DesktopEffectDisplayAnchor? displayAnchor;
    private readonly Func<DesktopMonitorLayout[]> captureLayout;
    private HwndSource? messageSource;
    private bool displayInvalidated;
    private uint originalDpi;
    private readonly DispatcherTimer timer;
    private readonly Stopwatch motion = new();
    private readonly Func<DesktopEffectGateResult> evaluate;
    private readonly IntPtr handle;
    private bool disposed;

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out uint data, uint size);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect bounds);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    internal static (IntPtr Handle, bool Known, bool Exact, bool SameProcess, string Kind) ReadShellForeground()
    {
        var shell = GetShellWindow();
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return (foreground, false, false, false, "none");
        bool exact = shell != IntPtr.Zero && shell == foreground;
        uint owner = 0;
        if (shell != IntPtr.Zero) _ = GetWindowThreadProcessId(shell, out owner);
        _ = GetWindowThreadProcessId(foreground, out uint active);
        var name = new StringBuilder(96);
        _ = GetClassName(foreground, name, name.Capacity);
        string kind = name.ToString() switch
        {
            "Progman" => "program-manager",
            "WorkerW" => "worker-window",
            "Shell_TrayWnd" => "taskbar",
            "CabinetWClass" => "file-explorer",
            _ => "other"
        };
        return (foreground, owner != 0 && active != 0, exact, owner != 0 && owner == active, kind);
    }

    internal static DesktopEffectGateResult ReadNativeGate(bool optedIn, string selectedDisplay) =>
        ReadObservedNativeFocus(optedIn, selectedDisplay, SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast);

    // In a disposable hosted fixture only, motion capability can be simulated independently of real focus.
    internal static DesktopEffectGateResult ReadObservedNativeFocus(bool optedIn, string selectedDisplay, bool motionAllowed)
    {
        bool exists = Forms.Screen.AllScreens.Any(s => s.DeviceName == selectedDisplay);
        long shell = GetShellWindow().ToInt64();
        long foreground = GetForegroundWindow().ToInt64();
        bool interrupted = optedIn && motionAllowed && exists && shell != 0 && shell == foreground &&
            !DesktopEffectInterruption.ShellPermitsEffects();
        return DesktopEffectGate.Evaluate(optedIn, motionAllowed, shell, foreground, exists, interrupted);
    }

    internal static DesktopMonitorLayout[] CaptureDesktopLayout() => Forms.Screen.AllScreens.Select(screen =>
        new DesktopMonitorLayout(screen.DeviceName, ToPixelRect(screen.Bounds), ToPixelRect(screen.WorkingArea), screen.Primary)).ToArray();

    private static DesktopPixelRect ToPixelRect(System.Drawing.Rectangle rect) => new(rect.Left, rect.Top, rect.Right, rect.Bottom);

    internal DesktopEffectSurface(string displayName, Func<DesktopEffectGateResult> evaluate,
        Func<DesktopMonitorLayout[]>? layoutFixture = null)
    {
        this.displayName = displayName;
        this.evaluate = evaluate;
        captureLayout = layoutFixture ?? CaptureDesktopLayout;
        displayAnchor = DesktopEffectDisplayAnchor.TryCreate(displayName, captureLayout());
        visual = new EffectAtmosphere { IsHitTestVisible = false };
        overlay = new Window
        {
            Title = "NEXORA · тестовый слой эффектов",
            WindowStyle = WindowStyle.None,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = false,
            IsHitTestVisible = false,
            Width = 420, Height = 142,
            Content = visual
        };
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(66) };
        timer.Tick += (_, _) => Apply();

        try
        {
            handle = new WindowInteropHelper(overlay).EnsureHandle();
            if (handle == IntPtr.Zero) throw new InvalidOperationException("No owned preview window.");
            long current = GetWindowLongPtr(handle, ExStyle).ToInt64();
            Marshal.SetLastPInvokeError(0);
            if (SetWindowLongPtr(handle, ExStyle, new IntPtr(current | Transparent | NoActivate)) == IntPtr.Zero &&
                Marshal.GetLastPInvokeError() != 0)
                throw new InvalidOperationException("Could not make preview nonactivating and click-through.");
            if (!HasSafeStyle) throw new InvalidOperationException("Owned preview window did not keep layered safety styles.");
            messageSource = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("No owned display message source.");
            messageSource.AddHook(WatchDisplayMessages);
        }
        catch
        {
            messageSource?.RemoveHook(WatchDisplayMessages);
            overlay.Close();
            throw;
        }
    }

    private IntPtr WatchDisplayMessages(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!disposed && !displayInvalidated &&
            (message == 0x007E /* WM_DISPLAYCHANGE */ || (message == 0x02E0 /* WM_DPICHANGED */ && originalDpi != 0)))
        {
            displayInvalidated = true;
            // Do not call WPF Close synchronously from a native window notification.
            overlay.Dispatcher.BeginInvoke(DispatcherPriority.Send, (Action)Dispose);
        }
        return IntPtr.Zero;
    }

    private bool CanRemainOnOriginalDisplay() =>
        !displayInvalidated && displayAnchor is not null && displayAnchor.Matches(captureLayout()) &&
        (originalDpi == 0 || GetDpiForWindow(handle) == originalDpi);

    internal bool IsDisplayed => !disposed && overlay.IsVisible && IsWindowVisible(handle);
    internal bool IsCompositedVisible => IsDisplayed &&
        DwmGetWindowAttribute(handle, 14 /* DWMWA_CLOAKED */, out uint hiddenFlags, sizeof(uint)) == 0 && hiddenFlags == 0;
    internal bool HasSafeStyle =>
        (GetWindowLongPtr(handle, ExStyle).ToInt64() & (Transparent | Layered | NoActivate | Topmost)) ==
            (Transparent | Layered | NoActivate) && !overlay.ShowInTaskbar && !overlay.IsActive;

    internal void Start()
    {
        if (disposed || timer.IsEnabled) return;
        Apply();
        if (!disposed) timer.Start();
    }

    internal void Apply()
    {
        if (disposed) return;
        if (!CanRemainOnOriginalDisplay()) { Dispose(); return; }
        var state = evaluate();
        if (state == DesktopEffectGateResult.Retire) { Dispose(); return; }
        if (state != DesktopEffectGateResult.Visible || !HasSafeStyle)
        {
            overlay.Hide();
            motion.Reset();
            return;
        }

        var work = displayAnchor!.Selected.WorkArea;
        if (IsDisplayed && !WithinWorkArea(work)) { Dispose(); return; }

        if (!IsDisplayed)
        {
            if (DesktopEffectDisplayAnchor.Placement(work) is not { } target ||
                !SetWindowPos(handle, IntPtr.Zero, target.Left, target.Top, target.Right - target.Left,
                    target.Bottom - target.Top, NoZOrderOrActivation))
            { Dispose(); return; }

            overlay.Show();
            if (!CanRemainOnOriginalDisplay() || evaluate() != DesktopEffectGateResult.Visible || !HasSafeStyle ||
                !WithinWorkArea(work))
            { Dispose(); return; }
            originalDpi = GetDpiForWindow(handle);
            if (originalDpi == 0) { Dispose(); return; }
            motion.Restart();
        }
        visual.Update(3, motion.ElapsedMilliseconds, default, EffectsQuality.FromSelection(0));
    }

    private bool WithinWorkArea(DesktopPixelRect work) =>
        GetWindowRect(handle, out var actual) && work.Contains(new(actual.Left, actual.Top, actual.Right, actual.Bottom)) &&
            Forms.Screen.FromHandle(handle).DeviceName == displayName;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        motion.Stop();
        messageSource?.RemoveHook(WatchDisplayMessages);
        messageSource = null;
        overlay.Close();
    }
}
