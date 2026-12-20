using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly DispatcherTimer adaptiveTimer = new(DispatcherPriority.Background);
    private readonly CheckBox monitor = new() { Content = "Показывать процессы и адаптировать частоту замеров", Margin = new(0,12,0,6) };
    private readonly TextBlock loadText = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 22 };
    private readonly ResourcePressure adaptiveCpu = new(), adaptiveRam = new();
    private readonly Polyline trend = new() { StrokeThickness = 2, Height = 50, Stretch = Stretch.None, ClipToBounds = true };
    private SamplingCadence cadence = new();
    private GameRecoveryEngine? recovery;
    private ProcessLoad.Frame? lastFrame;
    private Guid? currentLease;
    private int generation;
    private bool sampling;

    private void InitializeAdaptive()
    {
        var panel = (StackPanel)GamingStatus.Parent;
        panel.Children.Add(monitor);
        panel.Children.Add(loadText);
        loadText.Text = "Локальный замер CPU, RAM, общего I/O и доступных счётчиков TCP. Имена программ не сохраняются.";
        panel.Children.Add(new TextBlock
        {
            Text = "Загрузки: в Steam проверь разрешение загрузок во время игры. В Epic открой загрузки. В OneDrive или Dropbox поставь синхронизацию на паузу и возобнови после игры.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,0)
        });
        monitor.IsEnabled = !readOnly && !safeMode;
        monitor.Checked += (_, _) => SyncSampling();
        monitor.Unchecked += (_, _) => SyncSampling();
        adaptiveTimer.Tick += (_, _) => SampleLoad();
        Closed += (_, _) => StopSampling();
        var report = (StackPanel)DiagnosticsHardware.Parent;
        int index = report.Children.IndexOf(DiagnosticsHardware);
        trend.SetResourceReference(Shape.StrokeProperty, "Accent");
        report.Children.Insert(index, new TextBlock { Text = "CPU   /   последние 30 замеров   ·   0–100%", Margin = new(0,6,0,0) });
        report.Children.Insert(index + 1, trend);
    }

    private void Plot(double? cpu)
    {
        if (cpu is not double value) { trend.Points.Clear(); return; }
        if (trend.Points.Count == 30) trend.Points.RemoveAt(0);
        for (int i = 0; i < trend.Points.Count; i++) trend.Points[i] = new Point(i * 9, trend.Points[i].Y);
        trend.Points.Add(new Point(trend.Points.Count * 9, 49 - value * .48));
    }

    private void StopSampling()
    {
        generation++;
        adaptiveTimer.Stop();
        lastFrame = null;
        adaptiveCpu.Observe(null, false, default);
        adaptiveRam.Observe(null, true, default);
        try { if (currentLease is Guid owner) recovery?.End(owner); }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        { log.Write("sampling_release_pending"); }
        currentLease = null;
        recovery = null;
        cadence = new();
        loadText.Text = "Мониторинг остановлен.";
    }

    private void SyncSampling()
    {
        StopSampling();
        if (monitor.IsChecked != true || readOnly || safeMode) return;
        try
        {
            recovery = new(System.IO.Path.Combine(store.DirectoryPath, "monitor-recovery"), cadence);
            if (recovery.RecoverAll().PendingCount != 0) { recovery = null; log.Write("sampling_pending"); }
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        { recovery = null; log.Write("sampling_journal_unavailable"); }
        adaptiveTimer.Interval = TimeSpan.FromSeconds(2);
        adaptiveTimer.Start();
        SampleLoad();
    }

    private async void SampleLoad()
    {
        if (sampling || !adaptiveTimer.IsEnabled) return;
        int revision = generation;
        sampling = true;
        try
        {
            var frame = await Task.Run(ProcessLoad.Read);
            if (generation != revision) return;
            var prior = lastFrame;
            lastFrame = frame;
            if (prior == null) { loadText.Text = "Собираем вторую выборку…"; return; }
            var dt = Stopwatch.GetElapsedTime(prior.Time, frame.Time);
            double? cpu = prior.Cpu is { } a && frame.Cpu is { } b ? SystemCpuRate.FromSamples(a, b, dt) : null;
            var c = adaptiveCpu.Observe(cpu, false, dt);
            var m = adaptiveRam.Observe(frame.Free, true, dt);
            bool high = c == PressureStatus.Sustained || m == PressureStatus.Sustained;
            if (gaming && recovery != null)
            {
                if (high && currentLease == null)
                {
                    var id = Guid.NewGuid();
                    if (recovery.Begin(id, [new("interval","6")]).Outcome == GameRecoveryOutcome.Applied) currentLease = id;
                }
                else if (currentLease is Guid lease && c == PressureStatus.WithinThreshold && m == PressureStatus.WithinThreshold)
                {
                    if (recovery.End(lease).PendingCount == 0) currentLease = null;
                }
            }
            adaptiveTimer.Interval = TimeSpan.FromSeconds(cadence.Seconds);
            string status = c == PressureStatus.Sustained ? "Высокая загрузка CPU" :
                m == PressureStatus.Sustained ? "Мало свободной RAM" : "Лидеры по CPU";
            loadText.Text = $"{status}   /   шаг {cadence.Seconds} с\n" + ProcessLoad.Describe(prior, frame, dt)
                + (recovery == null ? "\nАдаптация недоступна" : "");
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            if (generation == revision) { StopSampling(); monitor.IsChecked = false; loadText.Text = "Счётчики недоступны."; }
        }
        finally { sampling = false; }
    }
}
