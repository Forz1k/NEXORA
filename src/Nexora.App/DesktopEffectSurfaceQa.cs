using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    internal async Task RunDesktopEffectSurfaceSmokeAsync(string directory)
    {
        string display = Forms.Screen.PrimaryScreen?.DeviceName ?? throw new InvalidOperationException("No test monitor.");
        IntPtr origin = DesktopEffectSurface.GetForegroundWindow();
        if (origin == IntPtr.Zero) throw new InvalidOperationException("No foreground window for non-activation guard.");

        // Render an actual separate layered HWND on the disposable hosted PC.
        // Signals are explicit fixtures; they are not evidence of native desktop focus.
        long foregroundFixture = 84;
        bool optedIn = false, monitorExists = true;
        var readOnlyNativeStatus = DesktopEffectSurface.ReadNativeGate(false, display);
        if (readOnlyNativeStatus != DesktopEffectGateResult.Hidden)
            throw new InvalidOperationException("Native desktop gate did not default to hidden.");
        using var sample = new DesktopEffectSurface(display, () =>
            DesktopEffectGate.Evaluate(optedIn, motionAllowed: true, shell: 42, foregroundFixture, monitorExists));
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
        monitorExists = false;
        sample.Apply();
        monitorExists = true;
        sample.Apply();
        if (sample.IsDisplayed || DesktopEffectSurface.GetForegroundWindow() != origin)
            throw new InvalidOperationException("A retired monitor surface reopened.");

        using var file = new FileStream(Path.Combine(directory, "effects-desktop-layer.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(file, new
        {
            result = "owned-layer-window-verified",
            noActivation = true, clickThroughStyle = true, taskbarHidden = true,
            autoHideOnFixture = true, retiresOnMonitorLossFixture = true,
            nativeDesktopVisibilityVerified = false, physicalMonitorLossVerified = false
        });
    }
}
