using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Interop;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    internal async Task ObserveRealHostedDesktopAsync(string directory)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows")
            throw new InvalidOperationException("Real shell observation requires a disposable hosted desktop.");

        string display = Forms.Screen.PrimaryScreen?.DeviceName ?? throw new InvalidOperationException("No hosted primary display.");
        string result = "owned-window-not-foreground";
        bool shellWasForeground = false, windowWasVisible = false, hiddenWhenApplicationReturned = false;
        bool motionAllowed = System.Windows.SystemParameters.ClientAreaAnimation && !System.Windows.SystemParameters.HighContrast;
        bool sameShellProcess = false, shellPermittedMotion = false;
        bool testedWithMotionFixture = false, respectedNativeMotionPreference = false, applicationWasForeground = false;
        string foregroundKind = "not-tested";
        IntPtr own = new WindowInteropHelper(this).Handle;
        Activate();
        await Task.Delay(170);

        if (own != IntPtr.Zero && DesktopEffectSurface.GetForegroundWindow() == own)
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            object? shell = null;
            if (shellType is not null)
            {
                try { shell = Activator.CreateInstance(shellType); }
                catch (COMException) { }
            }
            if (shell is null) result = "shell-toggle-unavailable";
            else
            {
                bool toggled = false;
                try
                {
                    ((dynamic)shell).ToggleDesktop();
                    toggled = true;
                    for (int i = 0; i < 16; i++)
                    {
                        await Task.Delay(150);
                        var foreground = DesktopEffectSurface.ReadShellForeground();
                        foregroundKind = foreground.Kind;
                        sameShellProcess = foreground.SameProcess;
                        if (foreground.Exact) { shellWasForeground = true; break; }
                    }
                    if (!shellWasForeground) result = "exact-desktop-foreground-not-observed";
                    else
                    {
                        shellPermittedMotion = DesktopEffectInterruption.ShellPermitsEffects();
                        var nativeDecision = DesktopEffectSurface.ReadNativeGate(true, display);
                        respectedNativeMotionPreference = motionAllowed && shellPermittedMotion
                            ? nativeDecision == DesktopEffectGateResult.Visible : nativeDecision == DesktopEffectGateResult.Hidden;
                        if (!respectedNativeMotionPreference)
                            throw new InvalidOperationException("Native desktop gate did not respect the motion and interruption settings.");

                        testedWithMotionFixture = !motionAllowed;
                        DesktopEffectGateResult TestGate() => testedWithMotionFixture
                            ? DesktopEffectSurface.ReadObservedNativeFocus(true, display, motionAllowed: true)
                            : DesktopEffectSurface.ReadNativeGate(true, display);
                        using var layer = new DesktopEffectSurface(display, TestGate);
                        layer.Start();
                        await Task.Delay(240);
                        windowWasVisible = layer.IsCompositedVisible && layer.HasSafeStyle &&
                            TestGate() == DesktopEffectGateResult.Visible;
                        ((dynamic)shell).ToggleDesktop();
                        toggled = false;
                        await Task.Delay(300);
                        // Explorer need not restore the former foreground automatically.
                        // Reactivate only this owned WPF window on the disposable hosted runner.
                        if (WindowState == System.Windows.WindowState.Minimized)
                            WindowState = System.Windows.WindowState.Normal;
                        if (!IsVisible) Show();
                        Activate();
                        for (int i = 0; i < 16; i++)
                        {
                            await Task.Delay(150);
                            if (DesktopEffectSurface.GetForegroundWindow() == own)
                            {
                                applicationWasForeground = true;
                                if (!layer.IsDisplayed) { hiddenWhenApplicationReturned = true; break; }
                            }
                        }
                        result = windowWasVisible && hiddenWhenApplicationReturned
                            ? testedWithMotionFixture ? "actual-hosted-focus-with-test-motion" : "native-hosted-desktop-transition-observed"
                            : "native-hosted-layer-transition-incomplete";
                    }
                }
                catch (COMException) { result = "shell-toggle-error"; }
                finally
                {
                    if (toggled)
                    {
                        try { ((dynamic)shell).ToggleDesktop(); }
                        catch (COMException) { }
                    }
                    if (Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
                }
            }
        }

        using var output = new FileStream(Path.Combine(directory, "effects-native-hosted-desktop.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(output, new
        {
            result, motionAllowed, shellWasForeground, sameShellProcess, foregroundKind,
            respectedNativeMotionPreference, shellPermittedMotion, testedWithMotionFixture, windowWasVisible, applicationWasForeground,
            hiddenWhenApplicationReturned,
            nativeHostedOnly = true, nativeWindows10ClientVerified = false
        });
    }
}
