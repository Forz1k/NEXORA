using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private DispatcherTimer? performanceTimer;
    private (long Time, TimeSpan Cpu)? lastPerformanceSample;

    private void InitializePerformanceCenter()
    {
        var timer = performanceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        timer.Tick += (_, _) => ReadPerformanceProcess();
        DiagnosticsPage.IsVisibleChanged += (_, _) => UpdatePerformanceSampling();
        StateChanged += (_, _) => UpdatePerformanceSampling();
        Closed += (_, _) => timer.Stop();
    }

    private void UpdatePerformanceSampling()
    {
        if (performanceTimer is null) return;
        if (!DiagnosticsPage.IsVisible || WindowState == WindowState.Minimized)
        {
            performanceTimer.Stop();
            lastPerformanceSample = null;
            return;
        }

        RefreshPerformanceCounters();
        if (!safeMode && !readOnly && !gaming) performanceTimer.Start();
        else performanceTimer.Stop();
    }

    private void RefreshPerformanceCounters()
    {
        ReadPerformanceProcess();
        // This is volume capacity, not a recursive scan or NEXORA's disk I/O.
        var unavailable = TranslateStudio("Недоступно");
        try
        {
            string? root = Path.GetPathRoot(store.DirectoryPath);
            // Do not probe a UNC path or a removable device from this panel.
            if (root is not { Length: 3 } || root[1] != ':' || !char.IsAsciiLetter(root[0]))
            {
                DiagnosticsDisk.Text = unavailable;
                return;
            }

            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
            {
                DiagnosticsDisk.Text = unavailable;
                return;
            }

            double gibibyte = 1024d * 1024 * 1024;
            DiagnosticsDisk.Text = string.Format(CultureInfo.CurrentCulture,
                TranslateStudio("{0:F1} из {1:F1} ГиБ доступны"), drive.AvailableFreeSpace / gibibyte, drive.TotalSize / gibibyte);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        {
            DiagnosticsDisk.Text = unavailable;
        }
    }

    private void ReadPerformanceProcess()
    {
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

            DiagnosticsValue.Text = string.Format(CultureInfo.CurrentCulture,
                TranslateStudio("Рабочий набор: {0:F1} МиБ · частная память: {1:F1} МиБ"),
                process.WorkingSet64 / (1024d * 1024), process.PrivateMemorySize64 / (1024d * 1024));
            DiagnosticsCpuTime.Text = string.Format(CultureInfo.CurrentCulture,
                TranslateStudio("CPU с запуска: {0:F2} с"), cpu.TotalSeconds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            DiagnosticsValue.Text = DiagnosticsCpuTime.Text = DiagnosticsCpu.Text = unavailable;
            lastPerformanceSample = null;
        }
    }
}
