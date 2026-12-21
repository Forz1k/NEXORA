using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
    private static readonly TimeSpan SummaryInterval = TimeSpan.FromSeconds(4);
    private SamplingCadence cadence = new();
    private GameRecoveryEngine? recovery;
    private ProcessLoad.Frame? lastFrame;
    private HardwareBottleneckAdvisor.Sample? lastAdvice;
    private Guid? currentLease;
    private int generation;
    private bool sampling;
    private ResourceMeter? meter;
    private readonly Polyline[] histories = [new(), new(), new(), new()];
    private readonly TextBlock[] labels = [new(), new(), new(), new()];

    private void PlotLoad(int slot, string name, double? value)
    {
        var series = histories[slot].Points;
        labels[slot].Text = name + (value.HasValue ? $"   {value:F0}%" : "   —");
        if (value is not double n) { series.Clear(); return; }
        if (series.Count == 24) series.RemoveAt(0);
        double step = 115d / Math.Max(1,series.Count);
        for (int i = 0; i < series.Count; i++) series[i] = new Point(i*step, series[i].Y);
        series.Add(new Point(series.Count*step, 33-Math.Clamp(n,0,100)*.3));
    }

    private void InitializeAdaptive()
    {
        var panel = (StackPanel)GamingStatus.Parent;
        monitor.Content = "Замеры процессов · в игре снижать приоритет собственного потока мониторинга";
        InitLease(panel);
        panel.Children.Add(monitor);
        var charts = new WrapPanel();
        for (int i = 0; i < histories.Length; i++)
        {
            var box = new StackPanel { Width = 125, Margin = new Thickness(0,4,10,8) };
            var line = histories[i];
            line.Height = 36;
            line.StrokeThickness = 2;
            line.SetResourceReference(Shape.StrokeProperty, i % 2 == 0 ? "Accent" : "Positive");
            box.Children.Add(labels[i]);
            box.Children.Add(line);
            var tile = new Border { Child = box, Padding = new Thickness(10,4,0,0),
                CornerRadius = new CornerRadius(9), Margin = new Thickness(0,0,6,6) };
            tile.SetResourceReference(Border.BackgroundProperty,"Ground");
            charts.Children.Add(tile);
        }
        charts.Visibility = Visibility.Collapsed;
        monitor.Checked += (_,_) => charts.Visibility = Visibility.Visible;
        monitor.Unchecked += (_,_) => charts.Visibility = Visibility.Collapsed;
        panel.Children.Add(charts);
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
        double step = 260d / Math.Max(1,trend.Points.Count);
        for (int i = 0; i < trend.Points.Count; i++) trend.Points[i] = new Point(i * step, trend.Points[i].Y);
        trend.Points.Add(new Point(trend.Points.Count * step, 49 - value * .48));
    }

    private void StopSampling()
    {
        generation++;
        adaptiveTimer.Stop();
        lastFrame = null;
        lastAdvice = null;
        meter?.Dispose();
        meter = null;
        for (int i = 0; i < histories.Length; i++) PlotLoad(i,"",null);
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
        var scope=profileRestrictions.SamplerScope(gaming);
        if (scope==GameSamplerScope.Paused)
        {
            loadText.Text="Подробные замеры приостановлены игровым профилем.";
            return;
        }
        if (scope==GameSamplerScope.CpuRam)
        {
            meter=new ResourceMeter();
            adaptiveTimer.Interval=SummaryInterval;
            adaptiveTimer.Start();
            SampleLoad();
            return;
        }
        try
        {
            recovery = new(System.IO.Path.Combine(store.DirectoryPath, "monitor-recovery"), cadence);
            if (recovery.RecoverAll().PendingCount != 0) { recovery = null; log.Write("sampling_pending"); }
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        { recovery = null; log.Write("sampling_journal_unavailable"); }
        meter = new ResourceMeter();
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
            if (meter is null) return;
            var scope=profileRestrictions.SamplerScope(gaming);
            var (frame, resources) = await meter.Sample(gaming,scope);
            if (generation != revision) return;
            var prior = lastFrame;
            lastFrame = frame;
            if (prior == null && scope==GameSamplerScope.Full) { loadText.Text = "Собираем вторую выборку…"; return; }
            var dt=prior is null ? default : Stopwatch.GetElapsedTime(prior.Time,frame.Time);
            double? cpu=prior is null ? null : WidgetCpuObservation.PairedRate(prior.Cpu,frame.Cpu);
            if (scope==GameSamplerScope.CpuRam)
            {
                PlotLoad(0,"CPU",cpu);
                PlotLoad(1,"RAM",100-frame.Free);
                string usage=cpu is double measured ? $"{measured:F1}%" : "нет пары замеров";
                string ram=frame.Free is double free ? $"{100-free:F1}% занято" : "нет данных";
                loadText.Text=$"Сводка игрового профиля · шаг {SummaryInterval.TotalSeconds:F0} с\nCPU: {usage}   ·   RAM: {ram}." +
                    "\nПроцессы, GPU, сеть и диск не измеряются.";
                return;
            }
            if (prior is null) return;
            var advisorySample = new HardwareBottleneckAdvisor.Sample(cpu, resources.Peak, frame.Free, frame.Gpu.Usage, frame.Gpu.Vram);
            var hints = lastAdvice is { } past ? HardwareBottleneckAdvisor.Compare(past, advisorySample, dt) : [];
            lastAdvice = advisorySample;
            var advice = hints.Count == 0 ? "" : "\nНаблюдения (не диагноз): " + string.Join("; ", hints.Select(h => h switch
            {
                HardwareBottleneckAdvisor.Hint.LowAvailableRam => "мало свободной RAM",
                HardwareBottleneckAdvisor.Hint.VramNearCapacity => "VRAM близка к заполнению",
                HardwareBottleneckAdvisor.Hint.IsolatedCpuCoreLoad => "отдельное ядро CPU перегружено",
                _ => "высокая суммарная нагрузка GPU"
            }));
            PlotLoad(0,"CPU",cpu);
            PlotLoad(1,"RAM",100 - frame.Free);
            PlotLoad(2,"GPU",frame.Gpu.Usage);
            PlotLoad(3,"VRAM",frame.Gpu.Vram);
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
            static string Number(double? x) => x.HasValue ? $"{x:F1}" : "—";
            string activity = $"Пик ядра {Number(resources.Peak)}%   ·   Физический диск {Number(resources.Disk)} MiB/s\nДатаграмм/с   IPv4 {Number(resources.Network)}   IPv6 {Number(resources.IPv6)}   UDPv4 {Number(resources.Udp4)}   UDPv6 {Number(resources.Udp6)}";
            string applied = $"Приоритет потока замера: {resources.Priority}   ·   Интервал: {(currentLease.HasValue ? "экономия" : "базовый")}";
            loadText.Text = $"{activity}\n{applied}\n{status}   /   шаг {cadence.Seconds} с\n" + ProcessLoad.Describe(prior, frame, dt)
                + advice + (recovery == null ? "\nАдаптация недоступна" : "");
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException or System.ComponentModel.Win32Exception or System.Threading.ThreadStateException)
        {
            if (generation == revision) { StopSampling(); monitor.IsChecked = false; loadText.Text = "Счётчики недоступны."; }
        }
        finally { sampling = false; }
    }
}
