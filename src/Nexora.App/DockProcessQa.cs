using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Nexora.App;

internal static class DockProcessQa
{
    internal static bool IsHostedWindowsRunner =>
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
        Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows";

    internal static async Task VerifyNotepadAsync(Action<string> log)
    {
        if (!IsHostedWindowsRunner)
            throw new InvalidOperationException("The live launch check requires a fresh hosted CI desktop.");
        var preexisting = Process.GetProcessesByName("notepad");
        foreach (var item in preexisting) item.Dispose();
        if (preexisting.Length != 0)
            throw new InvalidOperationException("A previous Notepad process already exists.");

        log("dock_ci_no_previous_notepad");
        if (DockWindow.Resolve("note") is not { } expected)
            throw new FileNotFoundException("The built-in Notepad binary is unavailable.");
        log("dock_ci_local_notepad_resolved");
        Process? child = null;
        var panel = new DockWindow(launch: id => (child = DockWindow.StartBuiltInProcess(id)) is not null);
        try
        {
            panel.ExerciseSearch("note");
            if (child is null)
                throw new InvalidOperationException("The dock click did not start Notepad.");
            log("dock_ci_child_started");
            var deadline = Stopwatch.StartNew();
            for (; deadline.Elapsed < TimeSpan.FromSeconds(10); await Task.Delay(100))
            {
                child.Refresh();
                if (child.HasExited)
                    throw new InvalidOperationException("The launched process exited without showing a window.");
                if (child.MainWindowHandle != IntPtr.Zero) break;
            }
            if (child.MainWindowHandle == IntPtr.Zero ||
                !string.Equals(child.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The launched process did not own a window at the expected native path.");
            log("dock_ci_visible_child_verified");
            if (!child.CloseMainWindow() || !child.WaitForExit(3000))
                throw new InvalidOperationException("The native child did not close normally.");
        }
        finally
        {
            panel.Close();
            if (child is not null)
            {
                using (child)
                {
                    if (!child.HasExited)
                    {
                        child.Kill();
                        _ = child.WaitForExit(3000);
                    }
                }
            }
        }
    }
}
