using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly ComboBox cpuSchedulerMode = new() { MinWidth = 210, Margin = new(0,3,0,6) };
    private readonly Button cpuSchedulerRead = new() { Content = "Прочитать топологию CPU", Margin = new(0,0,6,6) };
    private readonly Button cpuSchedulerTest = new() { Content = "Проверить CPU Sets на потоке NEXORA", Margin = new(0,0,0,6) };
    private readonly TextBlock cpuSchedulerOutput = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,3,0,6) };
    private bool schedulerInstalled, schedulerControlsSyncing, schedulerBusy;
    private int schedulerRevision;
    private (string Image, byte Trial)? schedulerScope;

    private bool MayUseCpuScheduler => schedulerInstalled && !gameWindowClosed && CanEditGames &&
        !safeMode && !readOnly && !gaming && !desktopSessionLocked && WindowState != WindowState.Minimized &&
        cpuSchedulerRead.IsVisible && SelectedGame is not null;

    private void InstallCpuScheduler(Panel host)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "Экспериментальный план для выбранной игры. Сохраняется только тип сравнения, не маска и не разрешение на изменение игры. Тест использует один новый поток NEXORA; игра и другие приложения не затрагиваются.",
            TextWrapping = TextWrapping.Wrap, Margin = new(0,0,0,5)
        });
        cpuSchedulerMode.ItemsSource = new[] { "Windows · без назначения", "Один логический CPU на ядро · эксперимент", "Высший класс производительности · эксперимент" };
        panel.Children.Add(cpuSchedulerMode);
        var buttons = new WrapPanel();
        buttons.Children.Add(cpuSchedulerRead); buttons.Children.Add(cpuSchedulerTest);
        panel.Children.Add(buttons); panel.Children.Add(cpuSchedulerOutput);
        host.Children.Add(new Expander { Header = "CPU Scheduler · лаборатория", Content = panel, Margin = new(0,8,0,6) });
        schedulerInstalled = true;
        cpuSchedulerMode.SelectionChanged += (_, _) =>
        {
            if (schedulerControlsSyncing || gameControlsSyncing || !MayUseCpuScheduler || schedulerBusy ||
                SelectedGame is not { } game || cpuSchedulerMode.SelectedIndex is < 0 or > 2) return;
            var trial = (byte)cpuSchedulerMode.SelectedIndex;
            if (trial != game.CpuSchedulerTrial)
                ConfigureGameLibrary(gameLibrary.Put(game with { CpuSchedulerTrial = trial }), game.Executable);
        };
        cpuSchedulerRead.Click += async (_, _) => await RunCpuSchedulerAsync(false);
        cpuSchedulerTest.Click += async (_, _) => await RunCpuSchedulerAsync(true);
        cpuSchedulerRead.IsVisibleChanged += (_, _) => SyncCpuScheduler();
        StateChanged += (_, _) => SyncCpuScheduler();
        Closed += (_, _) => { schedulerInstalled = false; schedulerRevision++; schedulerScope = null; };
        SyncCpuScheduler();
    }

    private void SyncCpuScheduler()
    {
        if (!schedulerInstalled) return;
        var selected = SelectedGame;
        bool allowed = MayUseCpuScheduler;
        (string Image, byte Trial)? scope = allowed && selected != null ? (selected.Executable, selected.CpuSchedulerTrial) : null;
        if (scope != schedulerScope)
        {
            schedulerScope = scope;
            schedulerRevision++;
            cpuSchedulerOutput.Text = "";
        }
        schedulerControlsSyncing = true;
        try { cpuSchedulerMode.SelectedIndex = selected?.CpuSchedulerTrial ?? 0; }
        finally { schedulerControlsSyncing = false; }
        cpuSchedulerMode.IsEnabled = cpuSchedulerRead.IsEnabled = allowed && !schedulerBusy;
        cpuSchedulerTest.IsEnabled = allowed && !schedulerBusy && selected?.CpuSchedulerTrial is > 0 and <= 2;
    }

    private async Task RunCpuSchedulerAsync(bool probe)
    {
        if (!MayUseCpuScheduler || schedulerBusy || SelectedGame is not { } game) return;
        byte trial = game.CpuSchedulerTrial;
        if (probe && trial == CpuSchedulerPlan.WindowsDefault) return;
        schedulerBusy = true;
        SyncCpuScheduler();
        int revision = schedulerRevision;
        cpuSchedulerOutput.Text = probe ? "Проверяем новый поток NEXORA…" : "Читаем CPU Sets…";
        try
        {
            string result = await Task.Run(() => probe
                ? DescribeCpuProbe(CpuSchedulerNative.ProbeOwnedThread(trial))
                : DescribeCpuTopology(CpuSchedulerNative.Capture(), trial));
            if (MayUseCpuScheduler && revision == schedulerRevision && SelectedGame == game)
                cpuSchedulerOutput.Text = result;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            if (MayUseCpuScheduler && revision == schedulerRevision)
                cpuSchedulerOutput.Text = "Диагностика недоступна.";
        }
        finally { schedulerBusy = false; SyncCpuScheduler(); }
    }

    private static string DescribeCpuTopology(CpuSchedulerSnapshot? snapshot, byte trial)
    {
        if (snapshot == null) return "Полная топология CPU Sets не подтверждена. План не сформирован.";
        var rows = snapshot.Rows;
        var cores = rows.GroupBy(x => (x.Group, x.Core)).ToArray();
        var classes = string.Join(", ", rows.GroupBy(x => x.Efficiency).OrderBy(x => x.Key)
            .Select(x => $"класс {x.Key}: {x.Count()}"));
        string result = $"Группы Windows: {snapshot.Groups} · ядра по топологии: {cores.Length} · логические CPU: {rows.Length}\n" +
            $"Ядра с несколькими логическими CPU: {cores.Count(x => x.Count() > 1)} · {classes}\n" +
            $"Без парковки/резервирования/неизвестных флагов: {rows.Count(x => x.Eligible)}/{rows.Length}";
        result += snapshot.OwnAffinityMask is ulong mask
            ? $"\nLegacy affinity NEXORA (группа 0): 0x{mask:X}; это не маска игры."
            : "\nLegacy affinity целиком не подтверждена (в том числе многогрупповые CPU).";
        if (trial == CpuSchedulerPlan.WindowsDefault) return result + "\nПлан Windows: без назначения CPU Sets.";
        var plan = CpuSchedulerPlan.Select(rows, trial);
        if (plan.Length == 0) return result + "\nДля выбранного эксперимента нет подходящей подтверждённой топологии.";
        result += $"\nКандидаты плана: {plan.Length} · " + string.Join(", ", plan.Take(32).Select(x => $"G{x.Group}/CPU{x.Logical}"));
        if (plan.Length > 32) result += ", …";
        return result + "\nПлан не применён; улучшение FPS не измерялось.";
    }

    private static string DescribeCpuProbe(CpuSchedulerProbeResult result) => result switch
    {
        CpuSchedulerProbeResult.Verified => "CPU Sets: назначение и возврат пустого назначения подтверждены чтением на отдельном потоке NEXORA. Поток завершён. Это не доказательство фактического распределения кадров игры.",
        CpuSchedulerProbeResult.Unavailable => "Тест недоступен: нужен поддерживаемый одногрупповой CPU и допустимый набор в маске NEXORA. Игра не изменялась.",
        CpuSchedulerProbeResult.RestoreUnverified => "Сброс назначения не подтверждён чтением. Собственный тестовый поток завершён; игровые процессы не менялись.",
        CpuSchedulerProbeResult.TimedOut => "Проверка превысила лимит ожидания; результат не подтверждён. Повторный запуск заблокирован, пока собственный поток выполняется.",
        CpuSchedulerProbeResult.Busy => "Предыдущий собственный тест ещё выполняется.",
        _ => "Назначение CPU Sets не подтверждено. Игровые процессы не менялись."
    };
}
