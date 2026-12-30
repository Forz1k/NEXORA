using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32.SafeHandles;

namespace Nexora.App;

// Packaged, explicit opt-in only. Uses the existing read-only NX12 protocol on
// authenticated local Windows named pipes. Does not support any privileged commands.
internal static partial class NamedRuntimePilot
{
    private static readonly string? HostHash = NativeRuntimePackagePin.EmbeddedDigest(typeof(NamedRuntimePilot).Assembly);
    internal static bool IsPackaged => NativeRuntimePackagePin.IsPackaged(HostHash);
    internal static string StudioTicket => HostHash![..32].ToLowerInvariant();
    internal static string TrayTicket => DesktopQaProfileV19.Ticket ?? HostHash![32..].ToLowerInvariant();
    static partial void OnSystemReadingsActivated(string ticket);
    static partial void OnSystemReadingsDisabled();

    internal static void SetSystemReadings(string? ticket)
    {
        if (ticket is null) { ReplaceFence(null); OnSystemReadingsDisabled(); }
        else OnSystemReadingsActivated(ticket);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder name, uint capacity, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct FileTag { public uint Attributes; public uint ReparseTag; }
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, out FileTag tag, uint size);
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
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [StructLayout(LayoutKind.Sequential)]
    private struct DetachedStartup
    {
        public uint Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public ushort Show, ReservedCount;
        public IntPtr ReservedBytes, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DetachedProcess
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processSecurity,
        IntPtr threadSecurity, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment,
        string directory, ref DetachedStartup startup, out DetachedProcess result);

    private sealed class VerifiedHost : IDisposable
    {
        internal NativeRuntimePackagePin Pin { get; } = new(typeof(NamedRuntimePilot).Assembly);
        internal string PathName => Pin.PathName;
        internal static void RequireExact(SafeFileHandle handle, string expected, bool directory) =>
            NativeRuntimePackagePin.RequireExact(handle, expected, directory);
        public void Dispose() => Pin.Dispose();

        internal Process Start(string ticket, bool v14Headless = false) =>
            StartExact(ticket, v14Headless ? "--local-runtime-v14-headless" : "--local-runtime-v13");

        internal Process StartTray(string ticket, string identity, bool persistent = true) =>
            StartExact(ticket, DesktopQaProfileV19.Isolated ? "--local-runtime-v19-desktop-qa" : persistent ? "--local-runtime-v15-session" : "--local-runtime-v14-tray", identity);

        internal Process StartExact(string ticket, string transport, string? studioIdentity = null)
        {
            if (!ValidTicket(ticket)) throw new ArgumentException("Unsupported Runtime channel key.");
            // x64-only IsPackaged, exact Win32 layouts. Starting a detached read-only
            // named Host must not copy any redirected handles owned by the exiting WPF
            // process. Unlike .NET 10 Process.Start, this launch forbids handle inheritance.
            if (Marshal.SizeOf<DetachedStartup>() != 104 || Marshal.SizeOf<DetachedProcess>() != 24)
                throw new InvalidDataException("Unexpected named Runtime launch layout.");
            var startup = new DetachedStartup { Size = 104u };
            if (studioIdentity is not null && (studioIdentity.Length != 64 || !studioIdentity.All(char.IsAsciiHexDigit)))
                throw new InvalidDataException("Invalid fixed-size Studio package identity.");
            var command = new StringBuilder($"\"{PathName}\" {transport} {ticket}");
            if (studioIdentity is not null) command.Append($" {Environment.ProcessId.ToString(CultureInfo.InvariantCulture)} {studioIdentity}");
            if (!CreateProcessW(PathName, command, IntPtr.Zero, IntPtr.Zero, false,
                    0x08000000, IntPtr.Zero, Path.GetDirectoryName(PathName)!, ref startup, out var created))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());

            using var original = new SafeProcessHandle(created.Process, ownsHandle: true);
            using var initialThread = new SafeFileHandle(created.Thread, ownsHandle: true);
            // Keeping the original process object pinned prevents reuse of its numeric PID
            // as the managed handle to the same object is acquired.
            var child = Process.GetProcessById(checked((int)created.ProcessId));
            try { _ = child.SafeHandle; return child; }
            catch { child.Dispose(); throw; }
        }

    }

    private static bool ValidTicket(string ticket) => NativeRuntimePeer.ValidTicket(ticket);

    // The shared adapter is read-only. This private lifecycle wrapper retains the
    // old explicit terminal stop operation only for the already-authorized Studio.
    private sealed class Channel : IDisposable
    {
        private readonly NativeRuntimePeer peer;
        private readonly NativeRuntimeReadOnlyProtocol readOnly;
        internal uint Pid => peer.Pid;
        internal bool HasNativeTray => readOnly.HasNativeTray;
        internal bool IsPersistentTray => readOnly.IsPersistentTray;
        internal bool IsNativeIconReady => readOnly.IsNativeIconReady;
        private Channel(NativeRuntimePeer peer)
        {
            this.peer = peer;
            readOnly = new(peer.Stream);
        }
        internal static Channel? Open(VerifiedHost scoped, string ticket, bool waitable = false) =>
            NativeRuntimePeer.Open(scoped.Pin, ticket, waitable) is { } connected ? new(connected) : null;
        internal HostFence WatchExit() => new(peer.ProcessHandle);
        internal long CreationFileTime() => peer.CreationFileTime();
        internal Task Hello(CancellationToken token) => readOnly.Hello(token);
        internal Task<ulong[]> ReadSnapshot(CancellationToken token) => readOnly.ReadSnapshot(token);

        internal async Task Shutdown(CancellationToken outer)
        {
            // Fixed legacy command, terminal on the existing authenticated pipe.
            // No sink/adapter can request it through a generic operation method.
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(outer);
            bound.CancelAfter(TimeSpan.FromSeconds(4));
            uint sequence = checked(readOnly.LastRequestId + 1);
            byte[] tx = new byte[16];
            "NX12"u8.CopyTo(tx);
            BinaryPrimitives.WriteUInt16LittleEndian(tx.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(tx.AsSpan(6), 5);
            BinaryPrimitives.WriteUInt32LittleEndian(tx.AsSpan(8), sequence);
            await peer.Stream.WriteAsync(tx, bound.Token).ConfigureAwait(false);
            byte[] reply = new byte[16];
            await peer.Stream.ReadExactlyAsync(reply, bound.Token).ConfigureAwait(false);
            if (!reply.AsSpan(0,4).SequenceEqual("NX12"u8) ||
                BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(4)) != 1 ||
                BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(6)) != 0x8005 ||
                BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(8)) != sequence ||
                BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(12)) != 0)
                throw new InvalidDataException("Unexpected bounded Runtime reply.");
        }
        internal async Task ShutdownAndWait(CancellationToken token)
        {
            await Shutdown(token).ConfigureAwait(false);
            peer.Stream.Dispose(); // The Host may now complete its bounded ACK drain.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (!peer.IsLive()) return;
                await Task.Delay(50, timeout.Token).ConfigureAwait(false);
            }
        }
        public void Dispose() => peer.Dispose();
    }

    private static async Task<Channel> WaitConnect(VerifiedHost scoped, string ticket, CancellationToken token, bool waitable = false, int connectSeconds = 6)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(connectSeconds));
        while (true)
        {
            limit.Token.ThrowIfCancellationRequested();
            if (Channel.Open(scoped, ticket, waitable) is { } channel) return channel;
            await Task.Delay(100, limit.Token).ConfigureAwait(false);
        }
    }
    private static Task<ulong[]> Snapshot(Channel pipe, CancellationToken token) => pipe.ReadSnapshot(token);

    internal static bool HasIslandPortableAnchor => PortableRuntimeHash is not null;
    internal static string IslandLaunchIdentity()
    {
        if (!IsPackaged || PortableRuntimeHash is not { Length: 64 })
            throw new InvalidDataException("Verified app-local Island package unavailable.");
        return CurrentStudioIdentity();
    }

    private static string CurrentStudioIdentity()
    {
        string directory = Path.GetFullPath(AppContext.BaseDirectory);
        string launcher = Path.Combine(directory, "Nexora.exe");
        if (!string.Equals(Environment.ProcessPath, launcher, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("The native tray requires the packaged Studio apphost.");
        string[] leaves = ["Nexora.exe", "Nexora.dll", "Nexora.Core.dll", "Nexora.deps.json", "Nexora.runtimeconfig.json"];
        Span<byte> package = stackalloc byte[192];
        for (int i = 0; i < leaves.Length; i++)
            PinStudioLaunchLeaf(directory, leaves[i], package.Slice(i * 32, 32), 16 * 1024 * 1024);
        if (PortableRuntimeHash is { } anchor)
        {
            var runtime = package[160..];
            PinStudioLaunchLeaf(directory, "nexora-app-local.sha256", runtime, 256 * 1024);
            if (!CryptographicOperations.FixedTimeEquals(runtime, Convert.FromHexString(anchor)))
                throw new InvalidDataException("App-local .NET manifest does not match the Studio build.");
            return Convert.ToHexStringLower(SHA256.HashData(package));
        }
        // Never start the optional resident tray on an unmanifested app-local CLR.
        if (File.Exists(Path.Combine(directory, "hostfxr.dll")) ||
            File.Exists(Path.Combine(directory, "nexora-app-local.sha256")))
            throw new InvalidDataException("App-local .NET requires a verified portable tray build.");
        return Convert.ToHexStringLower(SHA256.HashData(package[..160]));
    }

    private static void PinStudioLaunchLeaf(string directory, string leaf, Span<byte> digest, int maxLength)
    {
        string target = Path.Combine(directory, leaf);
        using var handle = CreateFileW(target, 0x80000000, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        var actual = new StringBuilder(1024);
        uint count = handle.IsInvalid ? 0u : GetFinalPathNameByHandleW(handle, actual, (uint)actual.Capacity, 0);
        if (count == 0 || count >= actual.Capacity ||
            !string.Equals(actual.ToString(), @"\\?\" + target, StringComparison.OrdinalIgnoreCase) ||
            !GetFileInformationByHandleEx(handle, 9, out var file, 8) ||
            (file.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("Could not pin the exact Studio launch payload.");
        using var stream = new FileStream(handle, FileAccess.Read);
        if (stream.Length < 1 || stream.Length > maxLength) throw new InvalidDataException("Studio package exceeds the launch proof bounds.");
        SHA256.HashData(stream, digest);
    }

    internal static async Task<bool> IsPersistentTrayReady(CancellationToken cancel)
    {
        if (!IsPackaged) return false;
        using var scoped = new VerifiedHost();
        using var pipe = Channel.Open(scoped, TrayTicket);
        if (pipe is null) return false;
        await pipe.Hello(cancel).ConfigureAwait(false);
        return pipe.IsPersistentTray && pipe.IsNativeIconReady;
    }

    internal static async Task<string> StudioTray(bool stop, CancellationToken cancel)
    {
        using var scoped = new VerifiedHost();
        string ticket = TrayTicket;
        Channel? initial = Channel.Open(scoped, ticket, waitable: true);
        if (stop && initial is null) return "Не удалось подключиться: Rust Runtime не запущен или занят.";
        // Launch only from the actual current packaged apphost location, not the Runner's dotnet process.
        using var owned = !stop && initial is null ? scoped.StartTray(ticket, CurrentStudioIdentity()) : null;
        bool accepted = false;
        try
        {
            using var pipe = initial ?? await WaitConnect(scoped, ticket, cancel, waitable: true,
                connectSeconds: PortableRuntimeHash is null ? 6 : 25).ConfigureAwait(false);
            if (stop)
            {
                await pipe.Hello(cancel).ConfigureAwait(false);
                if (!pipe.HasNativeTray) throw new InvalidDataException("This endpoint does not own the native tray.");
                await pipe.ShutdownAndWait(cancel).ConfigureAwait(false);
                return "Нативный Rust Runtime остановлен.";
            }
            ulong[] data = await Snapshot(pipe, cancel).ConfigureAwait(false);
            if (!pipe.IsPersistentTray || !pipe.IsNativeIconReady)
                throw new InvalidDataException("Persistent Runtime or its notification icon is not ready.");
            if (owned is not null && pipe.Pid != (uint)owned.Id)
                throw new UnauthorizedAccessException("The newly selected tray endpoint was already in use.");
            SelectTrayFence(pipe.WatchExit());
            accepted = true; // Explicit opt-in owner, fully authenticated and queried.
            string ws = (data[0] & (1ul << 8)) == 0 ? "WS недоступен" : $"WS Host: {data[9] / 1048576d:F2} МиБ";
            return $"Нативный значок Rust активен (PID {pipe.Pid}). {ws}. Runtime остаётся до выхода из него или завершения сеанса Windows.";
        }
        finally
        {
            if (!accepted && owned != null) StopOwnedFixture(owned);
        }
    }

    // Hosted actual shell registration/role and shutdown only; no menu simulation,
    // settings, persistence, or physical acceptance. Never stop a pre-existing endpoint.
    internal static Task<int> QaV14NativeTray() => QaNativeTray(persistent: false);
    internal static Task<int> QaV15SessionTray() => QaNativeTray(persistent: true);

    private static async Task<int> QaNativeTray(bool persistent)
    {
        if (!IsPackaged) return 2;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        using var scoped = new VerifiedHost();
        // This random suffix is only an independent QA namespace, not a credential.
        // Never attach to or send a shutdown to the customer's regular tray endpoint.
        string ticket = Guid.NewGuid().ToString("N");
        if (ticket == TrayTicket || ticket == StudioTicket) return 3;
        using (var existing = Channel.Open(scoped, ticket))
            if (existing is not null) return 3;
        using var owned = scoped.StartTray(ticket, CurrentStudioIdentity(), persistent);
        try
        {
            long creation = owned.StartTime.ToUniversalTime().ToFileTimeUtc();
            using (var first = await WaitConnect(scoped, ticket, limit.Token).ConfigureAwait(false))
            {
                if (first.Pid != (uint)owned.Id || first.CreationFileTime() != creation) return 1;
                ulong[] data = await Snapshot(first, limit.Token).ConfigureAwait(false);
                if (!first.HasNativeTray || first.IsPersistentTray != persistent || !first.IsNativeIconReady ||
                    (data[0] & (1ul << 8)) == 0 || data[9] == 0) return 1;
            }
            using (var connected = await WaitConnect(scoped, ticket, limit.Token, waitable: true).ConfigureAwait(false))
            {
                if (connected.Pid != (uint)owned.Id || connected.CreationFileTime() != creation) return 1;
                await connected.Hello(limit.Token).ConfigureAwait(false);
                if (!connected.HasNativeTray || connected.IsPersistentTray != persistent || !connected.IsNativeIconReady) return 1;
                await connected.ShutdownAndWait(limit.Token).ConfigureAwait(false);
            }
            await owned.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            if (owned.ExitCode != 0) return 1;

            Console.WriteLine(persistent
                ? "NEXORA V15 proof: owned native session tray registered; same Host reconnect and clean stop."
                : "NEXORA V14 proof: registered a real local native tray and stopped the exact owned Runtime.");
            return 0;
        }
        finally { StopOwnedFixture(owned); }
    }

    internal static async Task<string> Studio(bool stop, CancellationToken cancel, bool eco = false)
    {
        using var scoped = new VerifiedHost();
        string ticket = StudioTicket;
        Channel? initial = Channel.Open(scoped, ticket, waitable:true);
        if (eco && initial is not null)
        {
            initial.Dispose();
            throw new InvalidOperationException("EcoQoS requires a new owned background Host.");
        }
        using var child = !stop && initial is null ? scoped.Start(ticket) : null;
        if (stop && initial is null) return "Не удалось подключиться: Host не запущен или занят.";
        Channel connected;
        try
        {
            connected = initial ?? await WaitConnect(scoped, ticket, cancel, waitable:true).ConfigureAwait(false);
            if (child is not null && connected.Pid != (uint)child.Id)
            {
                connected.Dispose();
                throw new InvalidDataException("Runtime did not connect to the newly started Host.");
            }
        }
        catch { if (child is not null) StopOwnedFixture(child); throw; }
        using var pipe = connected;
        if (stop)
        {
            await pipe.Hello(cancel).ConfigureAwait(false);
            await pipe.Shutdown(cancel).ConfigureAwait(false);
            return "Host подтвердил команду выхода.";
        }
        try
        {
            ulong[] data = await Snapshot(pipe, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (eco)
            {
                if (child is null) throw new InvalidOperationException("Missing owned Host.");
                string result = ApplyOwnedEco(child,pipe);
                if (result != "verified") throw new NotSupportedException("EcoQoS: " + result);
            }
            ReplaceFence(pipe.WatchExit());
            string ram = (data[0] & (1ul << 8)) == 0 ? "WS недоступен" : $"WS Host: {data[9] / 1048576d:F2} МиБ";
            return $"Rust Host подключён (PID {pipe.Pid}). {ram}. Без подключения он завершится через 120 секунд." +
                (eco ? " Windows подтвердила EcoQoS только для этого нового фонового Host." : "");
        }
        catch { if (child is not null) StopOwnedFixture(child); throw; }
    }

    private static void StopOwnedFixture(Process child)
    {
        try { if (!child.HasExited) { child.Kill(); child.WaitForExit(2000); } }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static void RequireMeasuredHost(ulong[] data)
    {
        if ((data[0] & ((1ul << 0) | (1ul << 8))) != ((1ul << 0) | (1ul << 8)) || data[1] == 0 || data[9] == 0)
            throw new InvalidDataException("Owned Runtime working set or monotonic clock unavailable.");
    }

    internal static async Task<int> QaLifecycle(string[] args)
    {
        if (!IsPackaged || args.Length < 3 || !ValidTicket(args[2]) || args[2] == StudioTicket) return 2;
        bool start = args is [_, "start", _];
        uint expectedPid = 0;
        long expectedCreation = 0;
        if (!start && (args is not [_, "reconnect", _, _, _] ||
            !uint.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out expectedPid) || expectedPid == 0 ||
            !long.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out expectedCreation) || expectedCreation <= 0)) return 2;

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        using var scoped = new VerifiedHost();
        using var self = Process.GetCurrentProcess();
        string ticket = args[2];
        if (start)
        {
            using var unexpected = Channel.Open(scoped, ticket);
            if (unexpected is not null) throw new InvalidDataException("Fixture endpoint already exists.");
            using var child = scoped.Start(ticket);
            bool retainForReconnect = false;
            try
            {
                long creation = child.StartTime.ToUniversalTime().ToFileTimeUtc();
                using (var pipe = await WaitConnect(scoped, ticket, limit.Token).ConfigureAwait(false))
                {
                    if (pipe.Pid != (uint)child.Id || pipe.CreationFileTime() != creation)
                        throw new InvalidDataException("Fixture was not connected to its owned Host generation.");
                    var snapshot = await Snapshot(pipe, limit.Token).ConfigureAwait(false);
                    RequireMeasuredHost(snapshot);
                    PrintLifecycle("start", self, pipe.Pid, creation, snapshot, false);
                }
                retainForReconnect = true;
                return 0;
            }
            finally { if (!retainForReconnect) StopOwnedFixture(child); }
        }

        using (var pipe = await WaitConnect(scoped, ticket, limit.Token, waitable: true).ConfigureAwait(false))
        {
            if (pipe.Pid != expectedPid || pipe.CreationFileTime() != expectedCreation)
                throw new InvalidDataException("Reconnect refused a different Host generation.");
            var snapshot = await Snapshot(pipe, limit.Token).ConfigureAwait(false);
            RequireMeasuredHost(snapshot);
            await pipe.ShutdownAndWait(limit.Token).ConfigureAwait(false);
            PrintLifecycle("reconnect", self, expectedPid, expectedCreation, snapshot, true);
            return 0;
        }
    }

    private static void PrintLifecycle(string phase, Process self, uint pid, long creation, ulong[] sample, bool exitVerified)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            schema = "nexora.named-wpf-phase.v13",
            phase, wpf_pid = self.Id,
            wpf_created_filetime = self.StartTime.ToUniversalTime().ToFileTimeUtc().ToString(CultureInfo.InvariantCulture),
            host_pid = pid,
            host_created_filetime = creation.ToString(CultureInfo.InvariantCulture),
            host_working_set_bytes = sample[9],
            monotonic_100ns = sample[1].ToString(CultureInfo.InvariantCulture),
            host_exit_verified = exitVerified
        }));
    }

    internal static async Task<int> Qa()
    {
        if (!IsPackaged) return 2;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            using var scoped = new VerifiedHost();
            string ticket = Guid.NewGuid().ToString("N"); // Separate never-used fixture; not a secret or substitute for OS auth.
            using var child = scoped.Start(ticket);
            try
            {
                using (Channel first = await WaitConnect(scoped, ticket, cancel.Token).ConfigureAwait(false))
                {
                    if (first.Pid != (uint)child.Id) return 1;
                    ulong[] data = await Snapshot(first, cancel.Token).ConfigureAwait(false);
                    if ((data[0] & (1ul << 8)) == 0 || data[9] == 0) return 1;
                }
                using (Channel again = await WaitConnect(scoped, ticket, cancel.Token).ConfigureAwait(false))
                {
                    if (again.Pid != (uint)child.Id) return 1;
                    await again.Hello(cancel.Token).ConfigureAwait(false);
                    await again.Shutdown(cancel.Token).ConfigureAwait(false);
                }
                await child.WaitForExitAsync(cancel.Token).ConfigureAwait(false);
                if (child.ExitCode != 0) return 1;
                Console.WriteLine("NEXORA named Runtime V13 proof: authenticated local reconnect to same Host and bounded shutdown.");
                return 0;
            }
            finally
            {
                StopOwnedFixture(child);
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Console.Error.WriteLine("Named Rust Runtime fixture: " + ex.GetType().Name);
            return 1;
        }
    }

    internal static bool IsExpected(Exception ex) =>
        NativePilot.IsUnavailable(ex) || ex is OperationCanceledException or System.ComponentModel.Win32Exception or System.Security.SecurityException;
}

public partial class MainWindow
{
    internal async Task AdoptExistingTrayAfterExplicitReopen()
    {
        if (safeMode || readOnly || !NamedRuntimePilot.IsPackaged) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        EventHandler closing = (_, _) => cancel.Cancel();
        Closed += closing;
        try
        {
            if (await Task.Run(() => NamedRuntimePilot.IsPersistentTrayReady(cancel.Token)) &&
                !cancel.IsCancellationRequested)
                NamedRuntimePilot.SetSystemReadings(NamedRuntimePilot.TrayTicket);
        }
        catch (Exception ex) when (NamedRuntimePilot.IsExpected(ex)) { }
        finally { Closed -= closing; }
    }

    private void AddNamedRuntimePilotControls()
    {
        if (safeMode || readOnly || !NamedRuntimePilot.IsPackaged || DiagnosticsHardware.Parent is not Panel panel) return;
        var connect = new Button { Content = "Проверить отдельный Runtime Rust", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 0) };
        var eco = new Button { Content = "Запустить новый фоновый Host с EcoQoS", ToolTip="Только Windows 11+ при подтверждённой поддержке. Влияет только на отдельный временный процесс телеметрии NEXORA, не на игру или Studio.", HorizontalAlignment=HorizontalAlignment.Left, Margin=new(0,4,0,0) };
        var stop = new Button { Content = "Остановить отдельный Runtime", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 0) };
        var tray = new Button { Content = "Запустить нативный значок NEXORA", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 0) };
        var trayStop = new Button { Content = "Остановить Runtime с нативным значком", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 0) };
        var closeStudio = new Button { Content = "Завершить Studio, оставив Runtime", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 0) };
        const string desktopInstructions = "Настрой обои и виджеты в Studio, затем в нативном трее выбери «Запустить рабочий стол». После изменения настроек выбери «Перечитать настройки». Кнопка завершения Studio закрывает её процесс; обычное закрытие окна может свернуть Studio в трей.";
        var desktopHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 2),
            Text = NamedRuntimePilot.HasDesktopWorkerPackage ? desktopInstructions :
                "Для независимых обоев, виджетов и повторного открытия Studio через нативный трей нужна отдельная app-local сборка." };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 4),
            Text = "Runtime не запускается автоматически. Перед обновлением или удалением этой тестовой сборки останови Runtime." };
        panel.Children.Add(connect);
        panel.Children.Add(eco);
        panel.Children.Add(stop);
        panel.Children.Add(desktopHint);
        panel.Children.Add(tray);
        panel.Children.Add(trayStop);
        panel.Children.Add(closeStudio);
        panel.Children.Add(note);
        var lifetime = new CancellationTokenSource();
        Closed += (_, _) => { lifetime.Cancel(); NamedRuntimePilot.SetSystemReadings(null); };
        async Task Run(bool shutdown, bool nativeTray = false, bool economy = false)
        {
            if (gaming || !DiagnosticsPage.IsVisible || WindowState == WindowState.Minimized) return;
            eco.IsEnabled = connect.IsEnabled = stop.IsEnabled = tray.IsEnabled = trayStop.IsEnabled = closeStudio.IsEnabled = false;
            if (shutdown) NamedRuntimePilot.SetSystemReadings(null);
            try
            {
                note.Text = await Task.Run(() => nativeTray
                    ? NamedRuntimePilot.StudioTray(shutdown, lifetime.Token)
                    : NamedRuntimePilot.Studio(shutdown, lifetime.Token, economy));
                if (!shutdown && !lifetime.IsCancellationRequested)
                    NamedRuntimePilot.SetSystemReadings(nativeTray ? NamedRuntimePilot.TrayTicket : NamedRuntimePilot.StudioTicket);
            }
            catch (Exception ex) when (NamedRuntimePilot.IsExpected(ex))
            {
                note.Text = economy ? "EcoQoS не подтверждён. Нужен новый свободный Host и поддержка Windows 11+. Существующий Host, игра и Studio не изменены." : "Отдельный Runtime недоступен. Штатный режим C# не изменён.";
            }
            finally { eco.IsEnabled = connect.IsEnabled = stop.IsEnabled = tray.IsEnabled = trayStop.IsEnabled = closeStudio.IsEnabled = true; }
        }
        eco.Click += async (_, _) => await Run(false, economy: true);
        connect.Click += async (_, _) => await Run(false);
        stop.Click += async (_, _) => await Run(true);
        tray.Click += async (_, _) => await Run(false, nativeTray: true);
        trayStop.Click += async (_, _) => await Run(true, nativeTray: true);
        closeStudio.Click += async (_, _) =>
        {
            if (gaming || cacheCareBusy || diskScan is not null || !DiagnosticsPage.IsVisible || WindowState == WindowState.Minimized) return;
            eco.IsEnabled = connect.IsEnabled = stop.IsEnabled = tray.IsEnabled = trayStop.IsEnabled = closeStudio.IsEnabled = false;
            try
            {
                bool ready = await Task.Run(() => NamedRuntimePilot.IsPersistentTrayReady(lifetime.Token));
                if (lifetime.IsCancellationRequested) return;
                // The Dispatcher can start a game, cleanup or scan during the pipe probe.
                if (gaming || cacheCareBusy || diskScan is not null || !DiagnosticsPage.IsVisible || WindowState == WindowState.Minimized)
                {
                    note.Text = "Studio не закрыта: изменилась активная работа или страница.";
                    return;
                }
                if (ready && System.Windows.Application.Current is App app)
                {
                    NamedRuntimePilot.SetSystemReadings(null);
                    app.ExitStudioKeepingNativeRuntime();
                }
                else note.Text = "Не удалось подтвердить отдельный Runtime со значком. Studio не закрыта.";
            }
            catch (Exception ex) when (NamedRuntimePilot.IsExpected(ex))
            {
                note.Text = "Не удалось подтвердить нативный значок. Studio не закрыта.";
            }
            finally
            {
                eco.IsEnabled = connect.IsEnabled = stop.IsEnabled = tray.IsEnabled = trayStop.IsEnabled = closeStudio.IsEnabled = true;
            }
        };
    }
}


public partial class App
{
    internal void ExitStudioKeepingNativeRuntime() => Stop(0);
}
