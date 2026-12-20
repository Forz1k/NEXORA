using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Nexora.App;

internal static partial class ProcessLease
{
    private const uint IdleForFixture = 0x40;

    // Not a general-purpose command: no PID, process name, file path, priority or handles accepted.
    // This disposable app child runs the same native adjustment logic against itself only.
    internal static int RunPriorityFixture(bool shortLease)
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        try
        {
            // The disposable fixture may inherit a non-normal class from its launcher.
            // Set the known starting state on this fixture alone, via minimal access to self.
            using var handle=OpenProcess(0x101200,false,Environment.ProcessId);
            if (handle.IsInvalid) return SetupBlocked("open_self",0,Marshal.GetLastPInvokeError());
            uint inherited=GetPriorityClass(handle);
            if (inherited==0) return SetupBlocked("query_inherited",0,Marshal.GetLastPInvokeError());
            if (inherited!=Normal && !SetPriorityClass(handle,Normal))
                return SetupBlocked("set_normal",inherited,Marshal.GetLastPInvokeError());
            uint seeded=GetPriorityClass(handle);
            if (seeded!=Normal) return SetupBlocked("readback",inherited,seeded==0 ? Marshal.GetLastPInvokeError() : 0);
            Emit($"fixture_baseline {inherited} {seeded}");
            int code=AdjustAndRestore(handle,()=>true,
                shortLease ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(20));
            Emit("final_priority_"+GetPriorityClass(handle));
            return code;
        }
        catch { return 4; }

        static int SetupBlocked(string step, uint inherited, int error)
        {
            Emit($"fixture_setup_blocked_{step}_inherited_{inherited}_wanted_{Normal}_win32_{error}");
            return 2;
        }
    }

    internal static int CheckOwnedPriorityLifecycle()
    {
        string? exe=Environment.ProcessPath;
        if (!OperatingSystem.IsWindows() || exe is null || !Path.IsPathFullyQualified(exe) ||
            !string.Equals(Path.GetFileName(exe),"Nexora.exe",StringComparison.OrdinalIgnoreCase)) return 2;
        string phase="start";
        try
        {
            foreach (var scenario in new[]{"explicit_stop","controller_eof","expiry","external_edit","cancel_before_apply","invalid_command"})
            {
                phase=scenario;
                Test(scenario);
                Emit("gaming_priority_owned_"+scenario+"_pass");
            }
            Emit("gaming_priority_owned_fixture_verified");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or
            TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Emit("gaming_priority_owned_fixture_failed_"+phase+"_"+ex.GetType().Name);
            return 1;
        }

        void Test(string scenario)
        {
            bool expiry=scenario=="expiry";
            using var child=Process.Start(new ProcessStartInfo(exe!,expiry ? "--qa-priority-fixture-expiry" : "--qa-priority-fixture")
            {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
            }) ?? throw new InvalidOperationException();
            try
            {
                // Both access and cleanup refer only to this owned child object (no lookup by PID).
                var handle=child.SafeHandle;
                string? ReadLine() => child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
                string? baseline=ReadLine();
                if (baseline?.StartsWith("fixture_setup_blocked_",StringComparison.Ordinal)==true)
                    Emit("gaming_priority_owned_"+scenario+"_"+baseline);
                Check(baseline?.Split(' ') is ["fixture_baseline", var initialText, "32"] &&
                    uint.TryParse(initialText,out uint initial) && initial!=0,"Fixture setup did not confirm normal baseline");
                Emit("gaming_priority_owned_"+scenario+"_"+baseline);
                Check(ReadLine()=="ready","Fixture did not become ready");
                uint observed=GetPriorityClass(handle);
                if (observed!=Normal)
                    Emit($"gaming_priority_owned_{scenario}_controller_observed_{observed}_win32_{(observed==0 ? Marshal.GetLastPInvokeError() : 0)}");
                Check(observed==Normal,"Normal baseline was not observed on the exact child handle");
                bool cancelled=scenario is "cancel_before_apply" or "invalid_command";
                bool independent=scenario=="external_edit";
                if (cancelled)
                {
                    if (scenario=="invalid_command")
                    {
                        child.StandardInput.WriteLine(new string('x',110));
                        child.StandardInput.Flush();
                    }
                    else child.StandardInput.Close();
                }
                else
                {
                    child.StandardInput.WriteLine("apply");
                    child.StandardInput.Flush();
                    Check(ReadLine()=="active" && GetPriorityClass(handle)==Lower,"Lowered class not verified");
                    if (independent)
                        Check(SetPriorityClass(handle,IdleForFixture) && GetPriorityClass(handle)==IdleForFixture,
                            "Independent fixture edit not verified");
                    else if (scenario=="controller_eof")
                        child.StandardInput.Close();
                    else if (scenario=="explicit_stop")
                    {
                        child.StandardInput.WriteLine("stop");
                        child.StandardInput.Flush();
                    }
                    // Expiry keeps the control stream open: the scaled timer alone restores priority.
                }
                uint expected=independent ? IdleForFixture : Normal;
                Check(ReadLine()=="final_priority_"+expected,"Fixture did not observe the expected final class");
                Check(child.WaitForExit(8000) && child.ExitCode==(cancelled ? 2 : independent ? 5 : 0),"Unexpected guard exit");
            }
            finally
            {
                try { child.StandardInput.Close(); } catch(IOException) { }
                if (!child.HasExited && !child.WaitForExit(1000))
                {
                    // This fixture never spawns children and is the only object that may be terminated.
                    try { child.Kill(); } catch(InvalidOperationException) when (child.HasExited) { }
                    child.WaitForExit(1000);
                }
            }
        }

        static void Check(bool success, string reason)
        { if (!success) throw new InvalidOperationException(reason); }
    }
}
