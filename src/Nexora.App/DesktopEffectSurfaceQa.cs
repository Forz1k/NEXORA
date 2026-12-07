using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    [DllImport("user32.dll", EntryPoint = "SetWindowPos", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaceFullscreenFixture(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    internal async Task RunDesktopEffectSurfaceSmokeAsync(string directory)
    {
        var screen = Forms.Screen.PrimaryScreen ?? throw new InvalidOperationException("No test monitor.");
        string display = screen.DeviceName;
        IntPtr origin = DesktopEffectSurface.GetForegroundWindow();
        if (origin == IntPtr.Zero) throw new InvalidOperationException("No foreground window for non-activation guard.");

        // Render an actual separate layered HWND on the disposable hosted PC.
        // Signals are explicit fixtures; they are not evidence of native desktop focus.
        long foregroundFixture = 84;
        bool optedIn = false, monitorExists = true;
        IntPtr coverageFixture = IntPtr.Zero;
        var readOnlyNativeStatus = DesktopEffectSurface.ReadNativeGate(false, display);
        if (readOnlyNativeStatus != DesktopEffectGateResult.Hidden)
            throw new InvalidOperationException("Native desktop gate did not default to hidden.");
        using var sample = new DesktopEffectSurface(display, () =>
            DesktopEffectGate.Evaluate(optedIn, motionAllowed: true, shell: 42, foregroundFixture, monitorExists,
                DesktopEffectInterruption.CoversMonitor(coverageFixture, screen)));
        sample.Start();
        if (sample.IsDisplayed) throw new InvalidOperationException("Desktop effect started without consent.");
        optedIn = true;
        sample.Apply();
        if (sample.IsDisplayed) throw new InvalidOperationException("Desktop effect appeared over a non-desktop fixture.");

        foregroundFixture = 42;
        sample.Apply();
        await Task.Delay(250);
        if (!sample.IsDisplayed || !sample.HasSafeStyle || DesktopEffectSurface.GetForegroundWindow() != origin)
            throw new InvalidOperationException("Owned surface did not show without activation.");

        foregroundFixture = 85;
        await Task.Delay(250);
        if (sample.IsDisplayed || DesktopEffectSurface.GetForegroundWindow() != origin)
            throw new InvalidOperationException("The owning application did not hide the surface after foreground changed.");

        foregroundFixture = 42;
        sample.Apply();
        if (!sample.IsDisplayed) throw new InvalidOperationException("Desktop fixture did not reopen.");
        var fullscreenWindow = new Window
        {
            Title = "NEXORA · тест полноэкранного окна",
            WindowStyle = WindowStyle.None,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = false,
            ShowInTaskbar = false,
            Background = Brushes.Black,
            Width = 260,
            Height = 145
        };
        try
        {
            coverageFixture = new WindowInteropHelper(fullscreenWindow).EnsureHandle();
            if (coverageFixture == IntPtr.Zero) throw new InvalidOperationException("No fullscreen fixture handle.");
            fullscreenWindow.Show();
            var bounds = screen.Bounds;
            void Place(int width, int height)
            {
                if (!PlaceFullscreenFixture(coverageFixture, IntPtr.Zero, bounds.Left, bounds.Top, width, height, 0x0014))
                    throw new InvalidOperationException("Could not place the owned fullscreen fixture.");
            }
            Place(260, 145);
            await Task.Delay(170);
            if (DesktopEffectInterruption.CoversMonitor(coverageFixture, screen) || !sample.IsDisplayed)
                throw new InvalidOperationException("An ordinary owned window was mistaken for a fullscreen window.");
            Place(bounds.Width, bounds.Height);
            await Task.Delay(250);
            if (!DesktopEffectInterruption.CoversMonitor(coverageFixture, screen) || sample.IsDisplayed ||
                DesktopEffectSurface.GetForegroundWindow() != origin)
                throw new InvalidOperationException("A monitor-sized owned window did not hide the surface without activation.");
            Place(260, 145);
            await Task.Delay(250);
            if (DesktopEffectInterruption.CoversMonitor(coverageFixture, screen) || !sample.IsDisplayed)
                throw new InvalidOperationException("The test layer did not return after a normal-size window was restored.");
        }
        finally
        {
            fullscreenWindow.Close();
            coverageFixture = IntPtr.Zero;
        }
        monitorExists = false;
        sample.Apply();
        monitorExists = true;
        sample.Apply();
        if (sample.IsDisplayed || DesktopEffectSurface.GetForegroundWindow() != origin)
            throw new InvalidOperationException("A retired monitor surface reopened.");

        var originalTopology = DesktopEffectSurface.CaptureDesktopLayout();
        var changedTopology = originalTopology.Select(x => x.Name == display
            ? x with { WorkArea = x.WorkArea with { Left = x.WorkArea.Left + 8 } } : x).ToArray();
        bool layoutChanged = false;
        using var anchored = new DesktopEffectSurface(display, () => DesktopEffectGateResult.Visible,
            () => layoutChanged ? changedTopology : originalTopology);
        anchored.Start();
        if (!anchored.IsDisplayed || !anchored.HasSafeStyle)
            throw new InvalidOperationException("The owned topology fixture was not safely visible.");
        layoutChanged = true;
        await Task.Delay(250);
        if (anchored.IsDisplayed) throw new InvalidOperationException("An updated work area did not retire the layer.");
        layoutChanged = false;
        anchored.Apply();
        if (anchored.IsDisplayed || DesktopEffectSurface.GetForegroundWindow() != origin)
            throw new InvalidOperationException("The retired topology fixture reopened or stole focus.");

        using var file = new FileStream(Path.Combine(directory, "effects-desktop-layer.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(file, new
        {
            result = "owned-layer-window-verified",
            noActivation = true, clickThroughStyle = true, taskbarHidden = true,
            autoHideOnFixture = true, retiresOnMonitorLossFixture = true,
            nativeDesktopVisibilityVerified = false, physicalMonitorLossVerified = false,
            nativeOwnedWindowCoverageVerified = true, hideAndRestoreOnOwnedProbe = true,
            realFullscreenForegroundVerified = false, exclusiveDirect3DVerified = false,
            retiresOnWorkAreaChangeFixture = true, requiresNewLayerAfterChange = true, physicalMixedDpiVerified = false
        });
    }
}
