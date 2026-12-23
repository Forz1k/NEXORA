using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Nexora.App;

internal static partial class NamedRuntimePilot
{
    [DllImport("kernel32.dll", EntryPoint="TerminateProcess", ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateOwnedCrashFixture(SafeProcessHandle retainedOriginal, uint exitCode);

    private static async Task<string?> QaV20OwnedDesktopHostCrash(VerifiedHost package)
    {
        // This scenario is not invoked by Studio or the product tray.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows") return null;
        var start = new ProcessStartInfo(package.PathName)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true,
            WorkingDirectory = Path.GetDirectoryName(package.PathName)!
        };
        start.ArgumentList.Add("--owned-v20-desktop-control-crash");
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(CurrentStudioIdentity());
        const uint intentionalExit = 86;
        using var host = Process.Start(start) ?? throw new IOException("Owned desktop crash fixture failed to launch.");
        // Retain original process object. The termination call never resolves a numeric PID.
        SafeProcessHandle original = host.SafeHandle;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            var proof = new byte[20];
            await host.StandardOutput.BaseStream.ReadExactlyAsync(proof, timeout.Token);
            if (!proof.AsSpan(0, 8).SequenceEqual("NXV20CR1"u8))
                throw new InvalidDataException("Owned crash fixture did not report private ACK readiness.");
            uint workerPid = BinaryPrimitives.ReadUInt32LittleEndian(proof.AsSpan(8, 4));
            long claimedGeneration = BinaryPrimitives.ReadInt64LittleEndian(proof.AsSpan(12));
            if (workerPid == 0 || workerPid == host.Id || workerPid == Environment.ProcessId ||
                !ProcessIdToSessionId(workerPid, out uint childSession) ||
                !ProcessIdToSessionId((uint)Environment.ProcessId, out uint ownSession) || childSession != ownSession)
                throw new InvalidDataException("Owned worker process identity was not established.");
            using var worker = OpenProcess(0x00101000u, false, workerPid); // synchronize + query
            if (worker.IsInvalid || !OpenProcessToken(worker, 8, out SafeAccessTokenHandle token))
                throw new InvalidDataException("Can not pin acknowledged worker process.");
            using (token)
            using (var peer = new WindowsIdentity(token.DangerousGetHandle()))
            using (var self = WindowsIdentity.GetCurrent())
                if (peer.User?.Value is not { } sid || !string.Equals(sid,self.User?.Value,StringComparison.Ordinal))
                    throw new InvalidDataException("Acknowledged owned worker changed its security scope.");
            var image = new StringBuilder(1024);
            uint capacity = (uint)image.Capacity;
            if (!QueryFullProcessImageNameW(worker, 0, image, ref capacity) ||
                !string.Equals(image.ToString(), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
                !GetProcessTimes(worker, out long childCreation, out _, out _, out _) || childCreation != claimedGeneration ||
                !GetProcessTimes(original, out long hostCreation, out _, out _, out _) || hostCreation <= 0 ||
                childCreation <= hostCreation)
                throw new InvalidDataException("Worker image or creation time is different from the receipt.");
            using var exact = new HostFence(worker);
            if (exact.Stopped.IsCancellationRequested || host.HasExited)
                throw new InvalidDataException("Owned Host and Worker must be alive before the fault.");
            using var exitWait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (!TerminateOwnedCrashFixture(original, intentionalExit))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            await host.WaitForExitAsync(exitWait.Token);
            if (host.ExitCode != intentionalExit) throw new InvalidDataException("Unexpected original Host exit code.");
            // Wait only on SYNCHRONIZE access duplicated from the original scoped
            // worker handle. Never enumerate, stop, or reacquire any other process.
            var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var signalled = exact.Stopped.Register(() => observed.TrySetResult());
            await observed.Task.WaitAsync(exitWait.Token);
            return FormattableString.Invariant($"NEXORA V20 owned crash: hostPid={host.Id} hostGeneration={hostCreation} hostExit={host.ExitCode} workerPid={workerPid} workerGeneration={childCreation} workerExited=1");
        }
        finally
        {
            host.StandardInput.Dispose();
            if (!host.HasExited)
            {
                _ = TerminateOwnedCrashFixture(original, intentionalExit);
                host.WaitForExit(2000);
            }
        }
    }
}
