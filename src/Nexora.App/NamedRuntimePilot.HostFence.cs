using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Nexora.App;

internal static partial class NamedRuntimePilot
{
    // Additional restrict-only condition. A lost verified Host may revoke existing explicit
    // permission; it can never grant a permission, select a target, or reapply a priority.
    private static HostFence? runtimeFence;
    internal static CancellationToken SelectedHostLifetime => Volatile.Read(ref runtimeFence)?.Stopped ?? CancellationToken.None;
    private static void ReplaceFence(HostFence? next) => Interlocked.Exchange(ref runtimeFence,next)?.Dispose();
    [DllImport("kernel32.dll", EntryPoint="DuplicateHandle", ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateWait(IntPtr source, SafeProcessHandle original, IntPtr target,
        out SafeWaitHandle copy, uint desired, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);

    private sealed class HostFence : IDisposable
    {
        private sealed class Signal : WaitHandle { internal Signal(SafeWaitHandle owned) { SafeWaitHandle = owned; } }
        private readonly Signal signal;
        private readonly RegisteredWaitHandle registration;
        private readonly CancellationTokenSource stopped = new();
        internal CancellationToken Stopped => stopped.Token;
        internal HostFence(SafeProcessHandle held)
        {
            // Exactly SYNCHRONIZE to the original verified process object; never reopen using a PID.
            if (!DuplicateWait(new IntPtr(-1),held,new IntPtr(-1),out var copy,0x00100000,false,0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            signal = new(copy);
            try
            {
                registration = ThreadPool.RegisterWaitForSingleObject(signal,static (s,_) =>
                    ((CancellationTokenSource)s!).Cancel(),stopped,Timeout.Infinite,executeOnlyOnce:true);
                if (signal.WaitOne(0)) stopped.Cancel();
            }
            catch { signal.Dispose(); throw; }
        }
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed,1) != 0) return;
            stopped.Cancel(); // Consumers only queue a release or close their own verified child pipe.
            registration.Unregister(null);
            signal.Dispose();
        }
    }
}
