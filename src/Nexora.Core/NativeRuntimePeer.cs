using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

// Shared local peer verification only. The internal transport also serves the
// existing Studio lifecycle; it is not an exported command/remote API.
internal sealed class NativeRuntimePeer : IDisposable
{
    private readonly SafeProcessHandle server;
    internal uint Pid { get; }
    internal NamedPipeClientStream Stream { get; }
    internal SafeProcessHandle ProcessHandle => server;
    private NativeRuntimePeer(SafePipeHandle pipe, SafeProcessHandle server, uint pid)
    {
        this.server = server;
        Pid = pid;
        Stream = new NamedPipeClientStream(PipeDirection.InOut, true, true, pipe);
    }
    internal static bool ValidTicket(string ticket) => ticket.Length == 32 &&
        ticket.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafePipeHandle OpenPipe(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder name, ref uint capacity);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);


    internal static NativeRuntimePeer? Open(NativeRuntimePackagePin scoped, string ticket, bool waitable = false)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045)) throw new NotSupportedException("Windows local Runtime only.");
        scoped.RequireActive();
        using var self = WindowsIdentity.GetCurrent();
        string owner = self.User?.Value ?? throw new InvalidDataException("Windows user SID unavailable.");
        if (!ProcessIdToSessionId((uint)Environment.ProcessId, out uint session))
            throw new InvalidDataException("Windows session identity unavailable.");
        if (!NativeRuntimePeer.ValidTicket(ticket)) throw new ArgumentException("Unsupported Runtime channel key.");
        string name = $@"\\.\pipe\NEXORA.V13.{owner}.{session}.{ticket}";
        // No GENERIC_WRITE / append-data / new-instance access. Security identification,
        // not impersonation; all operations bounded through asynchronous framing.
        SafePipeHandle pipe = OpenPipe(name, 0x0012019B, 0, IntPtr.Zero, 3, 0x40110000, IntPtr.Zero);
        if (pipe.IsInvalid)
        {
            int win32 = Marshal.GetLastPInvokeError();
            pipe.Dispose();
            if (win32 is 2 or 231 or 233) return null;
            throw new UnauthorizedAccessException("Could not establish an authorized local Runtime connection.");
        }
        SafeProcessHandle? process = null;
        try
        {
            if (!GetNamedPipeServerProcessId(pipe, out uint pid) || pid == 0 || !ProcessIdToSessionId(pid, out uint peerSession) || peerSession != session)
                throw new UnauthorizedAccessException("Runtime peer is not in this Windows session.");
            process = OpenProcess(waitable ? 0x00101000u : 0x1000u, false, pid);
            if (process.IsInvalid || !OpenProcessToken(process, 8, out SafeAccessTokenHandle token))
                throw new UnauthorizedAccessException("Could not verify the Runtime peer token.");
            using (token)
            using (var peer = new WindowsIdentity(token.DangerousGetHandle()))
                if (!string.Equals(peer.User?.Value, owner, StringComparison.Ordinal))
                    throw new UnauthorizedAccessException("Runtime peer Windows user differs.");
            var module = new StringBuilder(1024);
            uint length = (uint)module.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, module, ref length) ||
                !string.Equals(module.ToString(), scoped.PathName, StringComparison.OrdinalIgnoreCase) ||
                !GetNamedPipeServerProcessId(pipe, out uint confirmed) || confirmed != pid)
                throw new UnauthorizedAccessException("Runtime peer is not the verified packaged executable.");
            var channel = new NativeRuntimePeer(pipe, process, pid);
            process = null;
            return channel;
        }
        catch { pipe.Dispose(); throw; }
        finally { process?.Dispose(); }
    }

    internal long CreationFileTime()
    {
        if (!GetProcessTimes(server, out long creation, out _, out _, out _) || creation <= 0)
            throw new InvalidDataException("Could not pin Runtime process generation.");
        return creation;
    }

    internal bool IsLive()
    {
        // Caller opened the exact same process object with SYNCHRONIZE.
        uint wait = WaitForSingleObject(server, 0);
        if (wait is not (0 or 258)) throw new InvalidDataException("Cannot prove Runtime process lifetime.");
        return wait == 258;
    }
    public void Dispose()
    {
        try { Stream.Dispose(); }
        finally { server.Dispose(); }
    }
}
