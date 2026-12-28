using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32.SafeHandles;
using Nexora.Core;

namespace Nexora.App;

// Loaded only by explicit experiments and QA; never by startup, the default scan, or widgets.
internal sealed partial class NativePilot : IDisposable
{
    internal static readonly string? TrustedHash = typeof(NativePilot).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(x => x.Key == "NexoraNativePilotSha256")?.Value;
    internal static bool IsPackaged => TrustedHash is { Length: 64 } && TrustedHash.All(char.IsAsciiHexDigit);
    private const uint Abi = 0x10000;
    private const uint System32Only = 0x800;
    private const uint ReadAttributes = 0x80;
    private const uint ReadData = 0x80000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private readonly NativeModule module;
    private sealed class NativeModule : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal NativeModule(IntPtr handle) : base(ownsHandle: true) => SetHandle(handle);
        protected override bool ReleaseHandle() => FreeLibrary(handle);
    }
    private readonly ValidateDelegate validate;
    private readonly ScanDelegate scan;
    private readonly TelemetryDelegate telemetry;
    private readonly OpenScanDelegate? openScan;
    private readonly NextScanDelegate? scanNext;
    private readonly ScanControlDelegate? cancelScan, closeScan;
    private const uint ScanProgressSize = 64;

    internal enum ScanState : uint { More, Complete, LimitReached, Cancelled }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ScanProgress
    {
        internal uint Size;
        internal ScanState State;
        internal ulong Visited, Eligible, LogicalBytes, Skipped, Inaccessible, Directories, EnumerationErrors;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ScanResult
    {
        internal uint Size, Flags, Visited, Eligible, Skipped, Reserved;
        internal ulong LogicalBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TelemetryResult
    {
        internal uint Size, Valid;
        internal ulong Monotonic100Ns;
        internal uint LogicalProcessors, Reserved;
        internal ulong Idle, Kernel, User, PhysicalTotal, PhysicalAvailable,
            ProcessCpu, WorkingSet, PrivateBytes, ReadTransferBytes, WriteTransferBytes;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint AbiDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ValidateDelegate([In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U1)] byte[] payload, uint length, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U1)] byte[] flags, uint slots);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ScanDelegate([In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2)] ushort[] path, uint pathLength, uint maxEntries, out ScanResult result, uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int TelemetryDelegate(out TelemetryResult result, uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int OpenScanDelegate(
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2)] ushort[] path,
        uint pathLength, ulong limit, uint depth, out ulong id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NextScanDelegate(ulong id, uint batchSize, out ScanProgress result, uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ScanControlDelegate(ulong id);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr reserved, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr module);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder name, uint capacity, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetModuleFileNameW(IntPtr h, StringBuilder name, uint capacity);
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTagInfo { public uint Attributes, ReparseTag; }
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, out FileTagInfo information, uint size);

    private NativePilot(IntPtr handle)
    {
        T Symbol<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));
        if (Symbol<AbiDelegate>("nexora_abi_version")() != Abi)
            throw new InvalidDataException("Unexpected native ABI.");
        validate = Symbol<ValidateDelegate>("nexora_validate_batch_v1");
        scan = Symbol<ScanDelegate>("nexora_scan_v1");
        telemetry = Symbol<TelemetryDelegate>("nexora_telemetry_v1");
        T? Optional<T>(string name) where T : Delegate =>
            NativeLibrary.TryGetExport(handle, name, out IntPtr symbol)
                ? Marshal.GetDelegateForFunctionPointer<T>(symbol) : null;
        ownedDiagnosticsLab = Optional<OwnedDiagnosticsLabDelegate>("nexora_owned_diagnostics_lab_v19");
        assetValidate = Optional<AssetValidateDelegate>("nexora_validate_asset_v1");
        gameProcessObserve = Optional<GameProcessObserveDelegate>("nexora_observe_game_process_v1");
        assetValidateUtf16 = Optional<AssetValidateUtf16Delegate>("nexora_validate_asset_utf16_v2");
        openScan = Optional<OpenScanDelegate>("nexora_scan_open_v2");
        scanNext = Optional<NextScanDelegate>("nexora_scan_next_v2");
        cancelScan = Optional<ScanControlDelegate>("nexora_scan_cancel_v2");
        closeScan = Optional<ScanControlDelegate>("nexora_scan_close_v2");
        ruleOpen = Optional<OpenRulePlanDelegate>("nexora_rule_plan_open_v2");
        previewNext = Optional<NextPreviewPlanDelegate>("nexora_preview_plan_next_v1");
        if (Marshal.SizeOf<ScanResult>() != 32 || Marshal.SizeOf<TelemetryResult>() != 104 || Marshal.SizeOf<ScanProgress>() != ScanProgressSize)
            throw new InvalidDataException("Managed native ABI mismatch.");
        module = new NativeModule(handle);
    }

    internal static NativePilot OpenPackaged()
    {
        if (!IsPackaged || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045) ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new NotSupportedException("Native pilot is not available in this build.");

        string directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "native-pilot"));
        string file = Path.Combine(directory, "nexora_native_ffi.dll");
        string root = Path.GetPathRoot(directory) ?? "";
        if (root.Length != 3 || root[1] != ':' || new DriveInfo(root).DriveType != DriveType.Fixed)
            throw new InvalidDataException("Pilot requires a fixed local drive.");
        var chain = new Stack<string>();
        for (string? p = directory; p is not null && !string.Equals(p, root, StringComparison.OrdinalIgnoreCase);
             p = Path.GetDirectoryName(p))
            chain.Push(p);
        if (chain.Count > 64 || file.Length > 240)
            throw new InvalidDataException("Pilot installation path is outside support bounds.");

        var pinned = new Stack<SafeFileHandle>();
        IntPtr loaded = IntPtr.Zero;
        try
        {
            foreach (string part in chain)
            {
                SafeFileHandle folder = CreateFileW(part, ReadAttributes, 3, IntPtr.Zero, 3,
                    OpenReparsePoint | BackupSemantics, IntPtr.Zero);
                pinned.Push(folder);
                RequireExact(folder, part, directory: true);
            }
            // No write/delete sharing between verification and LoadLibraryExW.
            using SafeFileHandle handle = CreateFileW(file, ReadData, 1, IntPtr.Zero, 3, OpenReparsePoint, IntPtr.Zero);
            RequireExact(handle, file, directory: false);
            using var stream = new FileStream(handle, FileAccess.Read);
            if (stream.Length is < 4096 or > 16 * 1024 * 1024 ||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), Convert.FromHexString(TrustedHash!)))
                throw new InvalidDataException("Native DLL does not match the digest embedded at build.");
            loaded = LoadLibraryExW(file, IntPtr.Zero, System32Only);
            if (loaded == IntPtr.Zero) throw new InvalidDataException("Could not load the packaged native DLL.");
            var modulePath = new StringBuilder(1024);
            uint chars = GetModuleFileNameW(loaded, modulePath, (uint)modulePath.Capacity);
            if (chars == 0 || chars >= modulePath.Capacity ||
                !string.Equals(modulePath.ToString(), file, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected loaded native DLL.");
            var selected = new NativePilot(loaded);
            loaded = IntPtr.Zero;
            return selected;
        }
        finally
        {
            if (loaded != IntPtr.Zero) FreeLibrary(loaded);
            foreach (SafeFileHandle h in pinned) h.Dispose();
        }
    }

    private static void RequireExact(SafeFileHandle h, string path, bool directory)
    {
        var actual = new StringBuilder(1024);
        uint n = h.IsInvalid ? 0 : GetFinalPathNameByHandleW(h, actual, (uint)actual.Capacity, 0);
        const uint directoryFlag = (uint)FileAttributes.Directory;
        const uint reparseFlag = (uint)FileAttributes.ReparsePoint;
        if (n == 0 || n >= actual.Capacity ||
            !string.Equals(actual.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase) ||
            !GetFileInformationByHandleEx(h, 9, out FileTagInfo t, 8) ||
            (t.Attributes & (directoryFlag | reparseFlag)) != (directory ? directoryFlag : 0))
            throw new InvalidDataException("Native module path could not be pinned.");
    }

    internal bool CompareDiagnosticFixtures() => WithModule(() =>
    {
        var data = new (byte Kind, CareRegistry.Kind ManagedKind, string Name, byte[] Bytes)[]
        {
            (1, CareRegistry.Kind.MsbuildFailure, "MSBuild_pid-123_0123456789abcdef0123456789abcdef.failure.txt",
                "UNHANDLED EXCEPTIONS FROM PROCESS 123:\r\n=====================\r\n5/2/2024\r\nSystem.Exception: test\r\n===================\r\n"u8.ToArray()),
            (2, CareRegistry.Kind.JavaFatal, "hs_err_pid123.log",
                "#\r\n# A fatal error has been detected by the Java Runtime Environment:\r\n#  EXCEPTION_ACCESS_VIOLATION, pid=123, tid=1\r\n# JRE version: Test\r\nEND.\r\n"u8.ToArray()),
            (2, CareRegistry.Kind.JavaFatal, "hs_err_pid999.log", new byte[128])
        };
        bool[] managed = new bool[data.Length];
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write(data.Length);
        for (int i = 0; i < data.Length; ++i)
        {
            var item = data[i];
            using var input = new MemoryStream(item.Bytes, writable: false);
            managed[i] = CareFormatsV9.Identifies(item.ManagedKind, name: item.Name, f: input);
            byte[] name = Encoding.ASCII.GetBytes(item.Name);
            writer.Write(item.Kind);
            writer.Write(name.Length);
            writer.Write(item.Bytes.Length);
            writer.Write(name);
            writer.Write(item.Bytes);
        }
        writer.Flush();
        byte[] packet = buffer.ToArray();
        byte[] results = new byte[data.Length];
        if (validate(packet, (uint)packet.Length, results, (uint)results.Length) != 0 ||
            !results.Select(value => value == 1).SequenceEqual(managed) || results.Any(value => value > 1))
            return false;
        return managed is [true, true, false];
    });

    internal ScanResult? SnapshotDirectory(string directory, uint limit) => WithModule<ScanResult?>(() =>
    {
        ushort[] path = directory.Select(c => (ushort)c).ToArray();
        return scan(path, (uint)path.Length, limit, out var result, 32) == 0 && result.Size == 32 &&
               (result.Flags & ~1u) == 0 && result.Reserved == 0 && result.Visited <= limit &&
               (ulong)result.Eligible + result.Skipped <= result.Visited ? result : null;
    });

    internal TelemetryResult? SnapshotResources() => WithModule<TelemetryResult?>(() =>
    {
        return telemetry(out var result, 104) == 0 && result.Size == 104 &&
               result.Reserved == 0 && result.Valid is > 0 and <= 127 ? result : null;
    });

    private T WithModule<T>(Func<T> body)
    {
        // SafeHandle defers FreeLibrary until the last in-flight operation and
        // its cancellation registration release their references.
        bool added = false;
        try
        {
            module.DangerousAddRef(ref added);
            return body();
        }
        finally
        {
            if (added) module.DangerousRelease();
        }
    }

    internal ScanProgress ScanDirectoryBatches(string directory, uint batchSize, ulong maxTotal, uint maxDepth,
        CancellationToken token, Action<ScanProgress>? progress = null) => WithModule(() =>
    {
        if (openScan is not { } open || scanNext is not { } next ||
            cancelScan is not { } cancel || closeScan is not { } close)
            throw new NotSupportedException("The packaged DLL does not provide the streaming scanner.");
        token.ThrowIfCancellationRequested();
        ushort[] path = directory.Select(c => (ushort)c).ToArray();
        if (open(path, (uint)path.Length, maxTotal, maxDepth, out ulong id) != 0 || id == 0)
            throw new InvalidDataException("Could not open the native scan scope.");
        try
        {
            // Caller's cancellation can race with next. Native control sends only an
            // atomic signal; registration is disposed before close and DLL unload.
            using var cancelRegistration = token.Register(() => { _ = cancel(id); });
            ScanProgress previous = default;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (next(id, batchSize, out ScanProgress current, ScanProgressSize) != 0 ||
                    current.Size != ScanProgressSize || (uint)current.State > (uint)ScanState.Cancelled ||
                    current.Visited < previous.Visited || current.Visited > maxTotal ||
                    current.Eligible < previous.Eligible || current.Eligible > current.Visited ||
                    current.LogicalBytes < previous.LogicalBytes || current.Skipped < previous.Skipped ||
                    current.Inaccessible < previous.Inaccessible || current.Directories < previous.Directories ||
                    current.EnumerationErrors < previous.EnumerationErrors ||
                    current.State == ScanState.More && current.Visited == previous.Visited)
                    throw new InvalidDataException("Invalid native scan progress.");
                token.ThrowIfCancellationRequested();
                previous = current;
                progress?.Invoke(current);
                if (current.State != ScanState.More)
                    return current;
            }
        }
        finally
        {
            _ = close(id);
        }
    });

    // Only Invoke through an explicitly packaged, verified QA build. Never use data outside this owned fixture.
    internal static int RunHostedFixture()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows") return 2;
        return RunPortableFixture();
    }

    internal static int RunPortableFixture()
    {
        if (!IsPackaged || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045) ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64) return 2;
        string? directory = null;
        string? probe = null;
        bool written = false;
        try
        {
            string temp = Path.GetFullPath(Path.GetTempPath());
            string root = Path.GetPathRoot(temp) ?? "";
            if (root.Length != 3 || root[1] != ':') return 2;
            var volume = new DriveInfo(root);
            if (volume.DriveType != DriveType.Fixed ||
                !string.Equals(volume.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)) return 2;
            for (string? part = temp; part is not null; part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) return 2;
            using var bridge = OpenPackaged();
            if (!bridge.CompareDiagnosticFixtures() || !bridge.CompareAssetFixtures()) return 1;
            if (!bridge.CompareGameProcessFixture()) return 1;
            directory = Directory.CreateTempSubdirectory("NEXORA-native-fixture-").FullName;
            if (!bridge.CompareUnicodeCareFixture(directory)) return 1;
            if (!bridge.CompareV16RuleFixtures(directory) || !bridge.ComparePreviewPlanFixture(directory)) return 1;
            if (Environment.GetEnvironmentVariable("NEXORA_V15_SCAN_BENCH") == "hosted" &&
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
                !bridge.MeasurePreviewPlanFixture(directory)) return 1;
            probe = Path.Combine(directory, "metadata.txt");
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { written = true; stream.Write("NEXORA V10 fixture"u8); }
            if (bridge.SnapshotDirectory(directory, 32) is not { Eligible: 1, LogicalBytes: 18 }) return 1;
            string branch = Path.Combine(directory, "recursive");
            string nested = Path.Combine(branch, "another.txt");
            bool branchCreated = false, nestedWritten = false;
            try
            {
                Directory.CreateDirectory(branch);
                branchCreated = true;
                using (var stream = new FileStream(nested, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { nestedWritten = true; stream.Write("second"u8); }
                int batches = 0;
                var full = bridge.ScanDirectoryBatches(directory, 1, 32, 4, CancellationToken.None, _ => batches++);
                if (batches < 2 || full.State != ScanState.Complete || full.Eligible != 2 || full.LogicalBytes != 24)
                    return 1;
                using var stop = new CancellationTokenSource();
                try
                {
                    _ = bridge.ScanDirectoryBatches(directory, 1, 32, 4, stop.Token, _ => stop.Cancel());
                    return 1;
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                if (bridge.ScanDirectoryBatches(directory, 1, 32, 4, CancellationToken.None).Eligible != 2)
                    return 1;
                Console.WriteLine("NEXORA streaming scanner proof: recursive small batches, managed cancellation, and repeat after close.");
            }
            finally
            {
                if (nestedWritten) File.Delete(nested);
                if (branchCreated) Directory.Delete(branch);
            }
            if (bridge.SnapshotResources() is not { } before || (before.Valid & 126) != 126 ||
                before.PhysicalTotal == 0 || before.PhysicalAvailable > before.PhysicalTotal) return 1;
            System.Threading.Thread.Sleep(125);
            if (bridge.SnapshotResources() is not { } after || (after.Valid & 126) != 126 ||
                after.Monotonic100Ns <= before.Monotonic100Ns || after.ProcessCpu < before.ProcessCpu ||
                after.ReadTransferBytes < before.ReadTransferBytes || after.WriteTransferBytes < before.WriteTransferBytes) return 1;
            Console.WriteLine("NEXORA V10 native Windows proof: ABI, diagnostics parity, read-only scan, memory, process and monotonic counters.");
            return 0;
        }
        catch (Exception ex) when (IsUnavailable(ex))
        { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        finally
        {
            // Remove only the two exact objects created by this fixture. Never recurse.
            try
            {
                if (written && probe is not null) File.Delete(probe);
                if (directory is not null) Directory.Delete(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static bool IsUnavailable(Exception ex) =>
        ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException
            or EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or ArgumentException;

    public void Dispose() => module.Dispose();
}

public partial class MainWindow
{
    private void AddNativePilotDiagnostics()
    {
        if (safeMode || readOnly || !NativePilot.IsPackaged || DiagnosticsHardware.Parent is not Panel panel) return;
        var button = new Button { Content = "Проверить нативный пилот Rust", HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new(0, 8, 0, 0), ToolTip = "Одно чтение. Обычная диагностика и очистка остаются на C#." };
        var report = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 4) };
        panel.Children.Add(button);
        panel.Children.Add(report);
        button.Click += async (_, _) =>
        {
            if (gaming || desktopSessionLocked || !MonitorSelfPane.IsVisible || WindowState == WindowState.Minimized) return;
            button.IsEnabled = false;
            report.Text = "Проверка…";
            using var cancel = new CancellationTokenSource();
            var watch = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(150)
            };
            watch.Tick += (_, _) =>
            {
                if (gaming || desktopSessionLocked || !MonitorSelfPane.IsVisible || WindowState == WindowState.Minimized)
                    cancel.Cancel();
            };
            EventHandler closing = (_, _) => cancel.Cancel();
            Closed += closing;
            watch.Start();
            try
            {
                string path = Path.Combine(store.DirectoryPath, "mp4-preview-cache");
                string result = await Task.Run(async () =>
                {
                    using var bridge = NativePilot.OpenPackaged();
                    if (!bridge.CompareDiagnosticFixtures()) return "Форматные проверки разошлись. Основной режим C# не изменён.";
                    var before = bridge.SnapshotResources();
                    await Task.Delay(550, cancel.Token).ConfigureAwait(false);
                    cancel.Token.ThrowIfCancellationRequested();
                    var memory = bridge.SnapshotResources();
                    var view = bridge.SnapshotDirectory(path, 512);
                    string ram = memory is { } sample && (sample.Valid & 2) != 0
                        ? $"RAM: {sample.PhysicalAvailable / 1073741824d:F1} из {sample.PhysicalTotal / 1073741824d:F1} ГиБ доступны."
                        : "RAM: недоступно.";
                    string scanned = view is { } v ? $"Наблюдение кэша: {v.Eligible} файлов, {v.LogicalBytes:N0} логических байт" +
                        ((v.Flags & 1) != 0 ? " (лимит достигнут)." : ".") : "Наблюдение кэша: недоступно.";
                    string own = memory is { } ownNow && (ownNow.Valid & 24) == 24
                        ? $" NEXORA: {ownNow.WorkingSet / 1048576d:F1} МиБ в RAM, {ownNow.PrivateBytes / 1048576d:F1} МиБ частной памяти."
                        : " Память процесса: недоступно.";
                    string io = "";
                    if (before is { } a && memory is { } b && a.Monotonic100Ns < b.Monotonic100Ns &&
                        (a.Valid & b.Valid & 96) == 96 && b.Monotonic100Ns - a.Monotonic100Ns <= (ulong)TimeSpan.FromSeconds(30).Ticks &&
                        ProcessIoRate.Between(new(a.ReadTransferBytes, a.WriteTransferBytes), new(b.ReadTransferBytes, b.WriteTransferBytes),
                            TimeSpan.FromTicks((long)(b.Monotonic100Ns - a.Monotonic100Ns))) is { } rate)
                        io = $" Ввод-вывод процесса: {rate.ReadBytesPerSecond / 1024:F1} КиБ/с чтение, {rate.WrittenBytesPerSecond / 1024:F1} КиБ/с запись.";
                    return $"Два валидатора совпали на проверочных примерах. {ram}{own}{io} {scanned} Очистка не запускалась.";
                });
                report.Text = result;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { report.Text = "Проверка отменена."; }
            catch (Exception ex) when (NativePilot.IsUnavailable(ex)) { report.Text = "Пилот недоступен. Основной режим C# не изменён."; }
            finally { watch.Stop(); Closed -= closing; button.IsEnabled = true; }
        };
    }
}
