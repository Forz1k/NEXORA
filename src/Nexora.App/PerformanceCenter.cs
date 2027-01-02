using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeProcessIo
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr process, out NativeProcessIo counters);

    private (long Time, ProcessIoCounters Counters)? lastProcessIo;
    // Called only by VerifyStudioDesignAsync after it checks the hosted Windows guard.
    private void VerifyHostedProcessTransfers(string directory)
    {
        if (Marshal.SizeOf<NativeProcessIo>() != 48 ||
            Marshal.OffsetOf<NativeProcessIo>(nameof(NativeProcessIo.ReadBytes)).ToInt32() != 24 ||
            !GetProcessIoCounters(GetCurrentProcess(), out var before))
            throw new InvalidOperationException("Native process I/O accounting is unavailable.");
        string fixture = Path.Combine(directory, "nexora-io-qa-fixture.bin");
        byte[] scratch = new byte[128 * 1024];
        using (var stream = new FileStream(fixture, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.DeleteOnClose))
        {
            stream.Write(scratch);
            stream.Flush();
            stream.Position = 0;
            stream.ReadExactly(scratch);
        }
        if (!GetProcessIoCounters(GetCurrentProcess(), out var after) ||
            after.ReadBytes < before.ReadBytes || after.WriteBytes < before.WriteBytes ||
            after.ReadBytes - before.ReadBytes < (ulong)scratch.Length ||
            after.WriteBytes - before.WriteBytes < (ulong)scratch.Length)
            throw new InvalidOperationException("Windows process I/O counters did not account for the owned fixture.");
        log.Write("native_process_io_hosted_verified");
    }

    private DispatcherTimer? performanceTimer;
    private (long Time, TimeSpan Cpu)? lastPerformanceSample;
    private readonly WidgetCpuObservation hardwareCpuObservation = new();
    private long? lastHardwareTick;
    private readonly ResourcePressure cpuPressure = new(), memoryPressure = new();

    private void InitializePerformanceCenter()
    {
        var timer = performanceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        timer.Tick += (_, _) => { ReadPerformanceProcess(); ReadHardwareCounters(); };
        MonitorProcessesPane.IsVisibleChanged+=(_,_)=>{if(!MonitorProcessesPane.IsVisible)LeaveMonitorProcesses();};
        DiagnosticsPage.IsVisibleChanged += (_, _) => UpdatePerformanceSampling();
        StateChanged += (_, _) => UpdatePerformanceSampling();
        Closed += (_, _) => {timer.Stop();LeaveMonitorProcesses();savedMonitorSnapshots.Clear();};
        InstallHardwareHealth();
    }

    private void UpdatePerformanceSampling()
    {
        if (performanceTimer is null) return;
        SyncHardwareHealth();
        if (MonitorProcessesPane.IsVisible){if(!MayReadProcessList)LeaveMonitorProcesses();ProcessListCapture.IsEnabled=MayReadProcessList&&activeProcessCapture==null;}
        if (!DiagnosticsPage.IsVisible || WindowState == WindowState.Minimized || MonitorProcessesPane.IsVisible || MonitorNetworkPane.IsVisible || desktopSessionLocked)
        {
            performanceTimer.Stop();
            lastPerformanceSample = null;
            lastProcessIo = null;
            ResetHardwareCounters();
            return;
        }

        RefreshPerformanceCounters();
        if (!safeMode && !readOnly && !gaming) performanceTimer.Start();
        else { performanceTimer.Stop(); ResetHardwareCounters(); }
    }

    private void ResetHardwareCounters()
    {
        ++monitorGeneration; monitorGpuStamp=null; monitorCpuStamp=null; monitorRamStamp=null;
        PaintMonitor(MonitorCpuValue,MonitorCpuLine,null);
        PaintMonitor(MonitorRamValue,MonitorRamLine,null);
        PaintMonitor(MonitorGpuValue,MonitorGpuLine,null);PaintMonitor(MonitorVramValue,MonitorVramLine,null);
        hardwareCpuObservation.Reset();
        lastHardwareTick = null;
        cpuPressure.Observe(null, false, default);
        memoryPressure.Observe(null, true, default);
        DiagnosticsHardware.Text = "Системные показатели измеряются только на открытой вкладке, вне игрового и безопасного режимов.";
    }

    private bool HardwareMonitorDemand=>!safeMode&&!readOnly&&!gaming&&!desktopSessionLocked&&WindowState!=WindowState.Minimized&&
        (MonitorOverviewPane.IsVisible||MonitorHistoryPane.IsVisible||MonitorSelfPane.IsVisible);
    private void ReadHardwareCounters()
    {
        // This visible report never changes scheduling, power, device or application state.
        if (!HardwareMonitorDemand)
        { ResetHardwareCounters(); return; }
        long now = Stopwatch.GetTimestamp();
        TimeSpan elapsed = lastHardwareTick is long previousTick ? Stopwatch.GetElapsedTime(previousTick, now) : default;
        // A manual refresh cannot manufacture additional consecutive samples.
        if (lastHardwareTick is not null && elapsed < TimeSpan.FromMilliseconds(500)) return;
        lastHardwareTick = now;
        var runtime = NamedRuntimePilot.ReadV14SystemOnDemand();
        var cpuSample = ReadOnlySystemCounters.Cpu(runtime);
        double? cpu = hardwareCpuObservation.Observe(cpuSample);
        var ramSample = ReadOnlySystemCounters.MemoryObservation(runtime);
        var memory=ramSample.Value;
        double? available = memory is { } m ? 100d * m.Available / m.Total : null;
        static string Status(PressureStatus status) => status switch
        {
            PressureStatus.Sustained => " · держится выше порога нагрузки",
            PressureStatus.Unknown => "",
            _ => ""
        };
        if(monitorCpuStamp!=cpuSample)
        {
            monitorCpuStamp=cpuSample;
            PaintMonitor(MonitorCpuValue,MonitorCpuLine,cpu);
        }
        if(monitorRamStamp!=ramSample)
        {
            if(monitorRamStamp is {} prior && (prior.FromNativeRuntime!=ramSample.FromNativeRuntime ||
                prior.ProcessGeneration!=ramSample.ProcessGeneration)) PaintMonitor(MonitorRamValue,MonitorRamLine,null);
            monitorRamStamp=ramSample;
            PaintMonitor(MonitorRamValue,MonitorRamLine,available is double free ? 100-free : null);
        }
        ObserveMonitorGpu();
        var cpuStatus = cpuPressure.Observe(cpu, false, elapsed);
        var ramStatus = memoryPressure.Observe(available, true, elapsed);
        string cpuText = cpu is double load ? $"{load:F1}%{Status(cpuStatus)}" : "нет пары замеров";
        string ramText = memory is { } memoryValue && available is double percent ?
            $"доступно {memoryValue.Available / 1073741824d:F2} ГиБ из {memoryValue.Total / 1073741824d:F2} ({percent:F1}%)" +
            (ramStatus == PressureStatus.Sustained ? " · мало доступной памяти несколько замеров подряд" : "") : "нет данных";
        string cpuSource = cpuSample.FromNativeRuntime ? "Rust Host" : "Studio";
        string ramSource = runtime?.Memory is not null ? "Rust Host" : "Studio";
        DiagnosticsHardware.Text = $"Загрузка CPU группы Windows ({cpuSource}): {cpuText}.\nОперативная память Windows ({ramSource}): {ramText}.";
    }

    private void RefreshPerformanceCounters()
    {
        ReadPerformanceProcess();
        ReadHardwareCounters();
        // This is volume capacity, not a recursive scan or NEXORA's disk I/O.
        var unavailable = TranslateStudio("Недоступно");
        try
        {
            string? root = Path.GetPathRoot(store.DirectoryPath);
            // Do not probe a UNC path or a removable device from this panel.
            if (root is not { Length: 3 } || root[1] != ':' || !char.IsAsciiLetter(root[0]))
            {
                PaintMonitorCapacity(null);
                DiagnosticsDisk.Text = unavailable;
                return;
            }

            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
            {
                PaintMonitorCapacity(null);
                DiagnosticsDisk.Text = unavailable;
                return;
            }

            long total=drive.TotalSize, free=drive.AvailableFreeSpace;
            PaintMonitorCapacity(total>0 && free>=0 && free<=total ? 100d*(total-free)/total : null);
            double gibibyte = 1024d * 1024 * 1024;
            DiagnosticsDisk.Text = string.Format(CultureInfo.CurrentCulture,
                TranslateStudio("{0:F1} из {1:F1} ГиБ доступны"), free / gibibyte, total / gibibyte);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        {
            PaintMonitorCapacity(null);
            DiagnosticsDisk.Text = unavailable;
        }
    }

    private void ReadProcessTransfers(long now)
    {
        if (safeMode || readOnly || gaming || !DiagnosticsPage.IsVisible || WindowState == WindowState.Minimized)
        {
            lastProcessIo = null;
            DiagnosticsIo.Text = TranslateStudio("Недоступно");
            return;
        }

        var previous = lastProcessIo;
        var elapsed = previous is { } sample ? Stopwatch.GetElapsedTime(sample.Time, now) : default;
        if (previous is not null && elapsed < TimeSpan.FromMilliseconds(500)) return;
        if (!GetProcessIoCounters(GetCurrentProcess(), out var counters))
        {
            lastProcessIo = null;
            DiagnosticsIo.Text = TranslateStudio("Недоступно");
            return;
        }

        var current = new ProcessIoCounters(counters.ReadBytes, counters.WriteBytes);
        lastProcessIo = (now, current);
        var measured = previous is { } before ? ProcessIoRate.Between(before.Counters, current, elapsed) : null;
        DiagnosticsIo.Text = measured is { } rate ? string.Format(CultureInfo.CurrentCulture,
            TranslateStudio("Чтение: {0:F1} КиБ/с · запись: {1:F1} КиБ/с"),
            rate.ReadBytesPerSecond / 1024, rate.WrittenBytesPerSecond / 1024)
            : TranslateStudio("Ожидает второго замера");
    }

    private void ReadPerformanceProcess()
    {
        ReadProcessTransfers(Stopwatch.GetTimestamp());
        var unavailable = TranslateStudio("Недоступно");
        try
        {
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            var now = Stopwatch.GetTimestamp();
            if (lastPerformanceSample is not { } previous)
            {
                DiagnosticsCpu.Text = TranslateStudio("Ожидает второго замера");
                lastPerformanceSample = (now, cpu);
            }
            else
            {
                var elapsed = Stopwatch.GetElapsedTime(previous.Time, now);
                if (elapsed >= TimeSpan.FromMilliseconds(250))
                {
                    var rate = ProcessCpuRate.FromSamples(previous.Cpu, cpu, elapsed, Environment.ProcessorCount);
                    DiagnosticsCpu.Text = rate is { } percent
                        ? string.Format(CultureInfo.CurrentCulture, "{0:F1}%", percent)
                        : TranslateStudio("Ожидает второго замера");
                    lastPerformanceSample = (now, cpu);
                }
            }

            var workingMiB=process.WorkingSet64/(1024d*1024);
            MonitorStudioWorkingSet.Text=$"{workingMiB:F1} "+(studioOptions.English?"MiB":"МиБ");
            DiagnosticsValue.Text = string.Format(CultureInfo.CurrentCulture,
                TranslateStudio("Рабочий набор: {0:F1} МиБ · частная память: {1:F1} МиБ"),
                workingMiB, process.PrivateMemorySize64 / (1024d * 1024));
            DiagnosticsCpuTime.Text = string.Format(CultureInfo.CurrentCulture,
                TranslateStudio("CPU с запуска: {0:F2} с"), cpu.TotalSeconds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            MonitorStudioWorkingSet.Text="—";DiagnosticsValue.Text = DiagnosticsCpuTime.Text = DiagnosticsCpu.Text = unavailable;
            lastPerformanceSample = null;
        }
    }
}
