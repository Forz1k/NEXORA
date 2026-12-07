using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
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
        bool shellWasForeground = false, windowWasVisible = false;
        bool usedOwnedDialog = false, ownedDialogWasForeground = false;
        var witness = new DesktopEffectFocusWitness();
        bool motionAllowed = System.Windows.SystemParameters.ClientAreaAnimation && !System.Windows.SystemParameters.HighContrast;
        bool sameShellProcess = false, shellPermittedMotion = false;
        bool testedWithMotionFixture = false, respectedNativeMotionPreference = false, applicationWasForeground = false;
        string foregroundKind = "not-tested", returnForegroundKind = "not-tested";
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
                        void ObserveReturn(IntPtr dialogHandle)
                        {
                            var observed = DesktopEffectSurface.ReadShellForeground();
                            returnForegroundKind = observed.Kind;
                            if (observed.Handle != IntPtr.Zero && observed.Handle == own) applicationWasForeground = true;
                            if (dialogHandle != IntPtr.Zero && observed.Handle == dialogHandle) ownedDialogWasForeground = true;
                            witness.Observe(observed.Handle.ToInt64(), observed.Known, observed.Exact,
                                observed.SameProcess, layer.IsDisplayed);
                        }

                        // Restoring the desktop may activate a different window, shell UI or no HWND.
                        // Observe it before opening a bounded test-owned dialog on this disposable runner.
                        for (int i = 0; i < 8 && !witness.HiddenWithStableApplication; i++)
                        {
                            await Task.Delay(150);
                            ObserveReturn(IntPtr.Zero);
                        }
                        if (windowWasVisible && !witness.HiddenWithStableApplication)
                        {
                            usedOwnedDialog = true;
                            var dialog = new Window
                            {
                                Title = "NEXORA · тест переключения окон",
                                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                                ShowInTaskbar = false, Width = 270, Height = 110,
                                ResizeMode = ResizeMode.NoResize
                            };
                            // ShowDialog uses normal WPF activation. No simulated keys/clicks or focus-lock workarounds.
                            IntPtr dialogHandle = new WindowInteropHelper(dialog).EnsureHandle();
                            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(125) };
                            int samples = 0;
                            timer.Tick += (_, _) =>
                            {
                                ObserveReturn(dialogHandle);
                                if (++samples >= 12 || witness.HiddenWithStableApplication) dialog.Close();
                            };
                            try { timer.Start(); dialog.ShowDialog(); }
                            finally { timer.Stop(); if (dialog.IsVisible) dialog.Close(); }
                        }
                        result = !windowWasVisible ? "native-hosted-layer-not-visible" :
                            witness.HiddenWithStableApplication
                                ? testedWithMotionFixture ? "actual-hosted-focus-with-test-motion" : "native-hosted-desktop-transition-observed"
                                : witness.HiddenWithStableNonDesktop ? "native-hosted-shell-ui-transition-only"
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
            usedOwnedDialog, ownedDialogWasForeground, returnForegroundKind, lastForegroundCategory = witness.LastKind.ToString(),
            stableNonDesktopObserved = witness.StableNonDesktopObserved, stableApplicationObserved = witness.StableApplicationObserved,
            hiddenWithStableNonDesktop = witness.HiddenWithStableNonDesktop,
            hiddenWhenApplicationReturned = witness.HiddenWithStableApplication,
            nativeHostedOnly = true, nativeWindows10ClientVerified = false
        });
    }
}
