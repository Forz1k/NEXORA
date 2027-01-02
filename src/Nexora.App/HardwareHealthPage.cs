using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly Expander healthSection = new() { Header = "Hardware Health · датчики и накопитель", Margin = new(0,8,0,6) };
    private readonly Button healthRead = new() { Content = "Прочитать аппаратные показатели", Margin = new(0,5,0,5) };
    private readonly TextBlock healthText = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,5,0,6) };
    private bool healthInstalled, healthBusy, healthWasAllowed;
    private int healthRevision;

    private bool MayReadHardwareHealth => healthInstalled && healthSection.IsExpanded && healthSection.IsVisible &&
        IsVisible && WindowState != WindowState.Minimized && !safeMode && !readOnly && !gaming && !desktopSessionLocked;

    private void InstallHardwareHealth()
    {
        var panel = new StackPanel();
        panel.Children.Add(ReportLabel("Разовый снимок CPU, RAM, NVIDIA NVML #0 и накопителя системного тома Windows. Запрос к накопителю может разбудить его. Датчики не устанавливаются, настройки не меняются.",12,"Muted"));
        panel.Children.Add(healthRead); panel.Children.Add(healthText);
        healthSection.Content = panel;
        MonitorOverviewPane.Children.Add(healthSection);
        healthInstalled = true;
        healthRead.Click += async (_, _) => await ReadHardwareHealthAsync();
        healthSection.Expanded += (_, _) => SyncHardwareHealth();
        healthSection.Collapsed += (_, _) => SyncHardwareHealth();
        healthSection.IsVisibleChanged += (_, _) => SyncHardwareHealth();
        IsVisibleChanged += (_, _) => SyncHardwareHealth();
        StateChanged += (_, _) => SyncHardwareHealth();
        Closed += (_, _) => { healthInstalled = false; healthRevision++; };
        SyncHardwareHealth();
    }

    private void SyncHardwareHealth()
    {
        if (!healthInstalled) return;
        bool allowed = MayReadHardwareHealth;
        if (healthWasAllowed != allowed)
        {
            healthWasAllowed = allowed; healthRevision++;
            if (!allowed) healthText.Text = "";
        }
        healthRead.IsEnabled = allowed && !healthBusy;
    }

    private async Task ReadHardwareHealthAsync()
    {
        if (!MayReadHardwareHealth || healthBusy) return;
        int revision = healthRevision;
        healthBusy = true; SyncHardwareHealth();
        healthText.Text = "Получаем доступные данные…";
        try
        {
            // Reuse the existing demand-driven GPU broker and topology implementation.
            var gpuTask = ProcessLoad.SharedGpu.Read();
            var diskTask = StorageHealthNative.Read();
            var systemTask = Task.Run(() =>
            {
                var topology = CpuSchedulerNative.Capture();
                var ram = ReadOnlySystemCounters.Memory();
                return (topology,ram);
            });
            string cpu = "CPU / RAM: данные недоступны.";
            string gpu = "NVIDIA NVML #0: данные недоступны.";
            string disk = "Накопитель: данные недоступны.";
            try
            {
                var system = await systemTask.WaitAsync(TimeSpan.FromSeconds(4));
                cpu = system.topology is { } topology
                    ? $"CPU: {topology.Rows.Select(x => (x.Group,x.Core)).Distinct().Count()} ядер по топологии · {topology.Rows.Length} логических CPU."
                    : "CPU: топология недоступна.";
                cpu += "\nТемпература CPU: не измеряется имеющимися источниками.";
                if (system.ram is { } m && m.Total > 0 && m.Available <= m.Total)
                    cpu += $"\nRAM: доступно {m.Available/1073741824d:0.##} из {m.Total/1073741824d:0.##} ГиБ.";
                else cpu += "\nRAM: недоступна.";
            }
            catch (TimeoutException) { cpu = "CPU/RAM: превышен лимит ожидания; температура CPU не измеряется."; }
            try
            {
                var observed = await gpuTask.WaitAsync(TimeSpan.FromSeconds(4));
                long age = Environment.TickCount64 - observed.Tick;
                if (age is >= 0 and <= 5000) gpu = DescribeHealthGpu(observed.Value);
                else gpu = "NVIDIA NVML #0: замер устарел, показатели не показаны.";
            }
            catch (TimeoutException) { gpu = "NVIDIA NVML #0: драйвер не ответил вовремя."; }
            try { disk = DescribeHealthDisk(await diskTask.WaitAsync(TimeSpan.FromSeconds(4))); }
            catch (TimeoutException) { disk = "Накопитель: превышен лимит ожидания. Повторный запрос не создаёт параллельную операцию."; }
            if (MayReadHardwareHealth && revision == healthRevision)
                healthText.Text = cpu + "\n\n" + gpu + "\n\n" + disk + "\n\nЭто снимок доступных источников, не итоговая оценка исправности ПК.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or System.IO.IOException)
        {
            if (MayReadHardwareHealth && revision == healthRevision) healthText.Text = "Диагностика недоступна; настройки не менялись.";
        }
        finally { healthBusy = false; SyncHardwareHealth(); }
    }

    private static string DescribeHealthGpu(ProcessLoad.Graphics g)
    {
        static string P(double? n,string unit) => n is double v ? $"{v:0.#}{unit}" : "—";
        var heat = HardwareHealth.GpuTemperature(g.TemperatureC);
        return $"NVIDIA NVML #0 (не подтверждена привязка к игре)\n" +
            $"Загрузка {P(HardwareHealth.Percent(g.Usage),"%")} · VRAM {P(HardwareHealth.Percent(g.Vram),"%")} · температура {(heat.HasValue ? heat.Value + " °C" : "—")}\n" +
            $"Мощность платы {P(HardwareHealth.GpuWatts(g.BoardWatts)," Вт")} · графика {P(g.GraphicsMHz," МГц")} · память {P(g.MemoryMHz," МГц")}\n" +
            "Одиночный замер не подтверждает троттлинг; пределы зависят от модели.";
    }

    private static string DescribeHealthDisk(HealthStorageReading reading)
    {
        if (reading.State != HealthStorageState.Mapped)
            return $"Системный том Windows: {(reading.State == HealthStorageState.MappingChanged ? "привязка изменилась" : "однозначная привязка к одному диску недоступна")}. SMART и температура не подтверждены.";
        var t = reading.Temperatures;
        string temperatures = t is { Values.Length: > 0 }
            ? string.Join(" · ", t.Values.Select(x => $"датчик {x.Sensor}: {x.Celsius} °C"))
            : "температура недоступна";
        string prediction = reading.PredictFailure switch
        {
            true => "Драйвер сообщает прогноз отказа. Сделай резервную копию важных данных и проверь накопитель фирменной утилитой.",
            false => "Драйвер не сообщает прогноз отказа сейчас. Это не гарантия исправности.",
            _ => "Прогноз отказа SMART/драйвера недоступен; это не означает исправность."
        };
        string warning = HardwareHealth.AtDeviceCritical(t) == true ? "\nДостигнут сообщённый устройством критический порог температуры."
            : HardwareHealth.AtDeviceWarning(t) == true ? "\nДостигнут сообщённый устройством предупредительный порог температуры." : "";
        return $"Системный том {reading.Volume}: · диск Windows #{reading.Disk}\n{temperatures}{warning}\n{prediction}\n" +
            "Ресурс SSD, часы работы, сырые SMART-атрибуты и другие накопители не проверены.";
    }
}
