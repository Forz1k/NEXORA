using System;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly Expander benchmarkSection = new() { Header = "Benchmark Lab · A/B", Margin = new(0,8,0,6) };
    private readonly Button benchmarkSetA = new() { Content = "Выбрать текущий замер как A", Margin = new(0,0,6,6) };
    private readonly Button benchmarkClear = new() { Content = "Сбросить A", Margin = new(0,0,0,6) };
    private readonly CheckBox benchmarkConfirm = new()
    {
        Content = new TextBlock { Text = "Подтверждаю: та же сцена, длительность, сборка игры, разрешение, настройки, железо, драйвер и источник питания. Между A и B менялся только изучаемый параметр.", TextWrapping = TextWrapping.Wrap },
        Margin = new(0,5,0,6)
    };
    private readonly TextBlock benchmarkAStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,3,0,4) };
    private readonly TextBlock benchmarkBStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,3,0,4) };
    private readonly StackPanel benchmarkMetrics = new() { Margin = new(0,5,0,5) };
    private readonly TextBlock benchmarkNotice = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,3,0,4) };
    private BenchmarkWindowKey? benchmarkA;
    private (BenchmarkWindowKey A, BenchmarkWindowKey B)? benchmarkApprovedPair;
    private bool benchmarkInstalled, benchmarkRefreshing;

    private bool MayReviewBenchmark => benchmarkInstalled && benchmarkSection.IsExpanded && benchmarkSection.IsVisible &&
        !safeMode && !readOnly && CanEditGames && !gameWindowClosed && !desktopSessionLocked &&
        WindowState != WindowState.Minimized && !hubHistoryDamaged && !reportDamaged;

    private void InstallBenchmarkLab(Panel host)
    {
        var panel = new StackPanel();
        panel.Children.Add(ReportLabel("Выбери завершённую сессию и кадровый замер в истории выше. Сохрани A, затем выбери более поздний замер B. Нужны сохранённые метки сопоставления одного профиля.", 12, "Muted"));
        var actions = new WrapPanel();
        actions.Children.Add(benchmarkSetA); actions.Children.Add(benchmarkClear);
        panel.Children.Add(actions); panel.Children.Add(benchmarkAStatus); panel.Children.Add(benchmarkBStatus);
        panel.Children.Add(benchmarkConfirm); panel.Children.Add(benchmarkMetrics); panel.Children.Add(benchmarkNotice);
        benchmarkSection.Content = panel;
        host.Children.Add(benchmarkSection);
        benchmarkInstalled = true;
        benchmarkSetA.Click += (_, _) =>
        {
            if (!MayReviewBenchmark || CurrentBenchmarkKey() is not { } key || ResolveBenchmark(key) == null) return;
            benchmarkA = key; ResetBenchmarkApproval(); RefreshBenchmarkLab();
        };
        benchmarkClear.Click += (_, _) => { benchmarkA = null; ResetBenchmarkApproval(); RefreshBenchmarkLab(); };
        benchmarkConfirm.Click += (_, _) =>
        {
            benchmarkApprovedPair = MayReviewBenchmark && benchmarkConfirm.IsChecked == true &&
                benchmarkA is { } a && CurrentBenchmarkKey() is { } b ? (a,b) : null;
            RefreshBenchmarkLab();
        };
        benchmarkSection.Expanded += (_, _) => RefreshBenchmarkLab();
        benchmarkSection.Collapsed += (_, _) => { ResetBenchmarkApproval(); RefreshBenchmarkLab(); };
        benchmarkSection.IsVisibleChanged += (_, _) => RefreshBenchmarkLab();
        StateChanged += (_, _) => RefreshBenchmarkLab();
        Closed += (_, _) => { benchmarkInstalled = false; benchmarkA = null; ResetBenchmarkApproval(); };
        RefreshBenchmarkLab();
    }

    private BenchmarkWindowKey? CurrentBenchmarkKey() => SelectedReport is { } r && SelectedWindow is { } w
        ? new(r.Id, w.Key) : null;
    private BenchmarkWindow? ResolveBenchmark(BenchmarkWindowKey key) => BenchmarkLab.Resolve(key, savedHub, storedWindows, scopeReceipts);
    private void ResetBenchmarkApproval()
    {
        benchmarkApprovedPair = null;
        benchmarkConfirm.IsChecked = false;
    }

    private void RefreshBenchmarkLab()
    {
        if (!benchmarkInstalled || benchmarkRefreshing) return;
        benchmarkRefreshing = true;
        try
        {
            benchmarkMetrics.Children.Clear();
            if (!MayReviewBenchmark)
            {
                ResetBenchmarkApproval();
                benchmarkSetA.IsEnabled = benchmarkClear.IsEnabled = benchmarkConfirm.IsEnabled = false;
                benchmarkAStatus.Text = benchmarkBStatus.Text = "";
                benchmarkNotice.Text = "";
                return;
            }
            var bKey = CurrentBenchmarkKey();
            var b = bKey is { } current ? ResolveBenchmark(current) : null;
            var a = benchmarkA is { } first ? ResolveBenchmark(first) : null;
            if (a == null) benchmarkA = null; // Deleted, pruned, invalidated or missing scope.
            benchmarkSetA.IsEnabled = b != null;
            benchmarkClear.IsEnabled = a != null;
            benchmarkAStatus.Text = a == null ? "A · исходный замер не выбран" : "A · " + DescribeBenchmarkWindow(a);
            benchmarkBStatus.Text = b == null ? "B · нет подходящего выбранного замера" : "B · " + DescribeBenchmarkWindow(b);

            (BenchmarkWindowKey A, BenchmarkWindowKey B)? pair = benchmarkA is { } aa && bKey is { } bb ? (aa,bb) : null;
            var eligibility = BenchmarkLab.Compare(a, b, false);
            if (eligibility.Block != BenchmarkBlock.Conditions || benchmarkApprovedPair != pair)
                ResetBenchmarkApproval();
            benchmarkConfirm.IsEnabled = eligibility.Block == BenchmarkBlock.Conditions;
            bool approved = benchmarkConfirm.IsChecked == true && pair.HasValue && benchmarkApprovedPair == pair;
            var result = BenchmarkLab.Compare(a, b, approved);
            if (result.Pair is not { } metrics || a == null || b == null)
            {
                benchmarkNotice.Text = result.Block switch
                {
                    BenchmarkBlock.Scope => "Замеры относятся к разным меткам профиля.",
                    BenchmarkBlock.Order => "B должен быть из отдельной, более поздней завершённой сессии без пересечения с A.",
                    BenchmarkBlock.Duration => "Длительность замеров отличается более чем на допустимый порог (короткий замер < 90% длинного).",
                    BenchmarkBlock.Conditions => "Подтверди условия для этой пары. Проценты ещё не рассчитаны.",
                    _ => "Нужны две сохранённые сессии с одной меткой профиля, естественным завершением и валидными окнами 10–35 с (от 300 интервалов, исключено не более 5%)."
                };
                return;
            }

            AddBenchmarkMetric("Средний Present FPS", metrics.MeanFps, " FPS");
            AddBenchmarkMetric("Среднее время между Present", metrics.MeanMs, " мс");
            AddBenchmarkMetric("1% Low", metrics.Low1, " FPS");
            AddBenchmarkMetric("0,1% Low", metrics.Low01, " FPS");
            AddBenchmarkMetric("Длительность зарегистрированных просадок", metrics.SlowSeconds, " с", false);
            AddBenchmarkMetric("Группы длинных интервалов", metrics.Hitches, "", false);
            benchmarkMetrics.Children.Add(ReportLabel("Аппаратные пики сессий (не выбранных кадровых окон)", 13, "Ink", true));
            AddBenchmarkMachine(a,b,HubSensor.CpuPercent,"CPU всего ПК");
            AddBenchmarkMachine(a,b,HubSensor.GpuBusyPercent,"GPU NVIDIA #0");
            benchmarkNotice.Text = "A/B — описательное сравнение двух окон, не доказательство эффекта оптимизации. " +
                "Меньшее время кадра обычно предпочтительнее, больший FPS/Low — обычно лучше. " +
                "Аппаратные пики не синхронизированы с окнами PresentMon и не являются нагрузкой отдельной игры. " +
                "Для устойчивого вывода повтори испытания A/B и B/A. Данные не отправляются и не сохраняются отдельно.";
        }
        finally { benchmarkRefreshing = false; }
    }

    private static string DescribeBenchmarkWindow(BenchmarkWindow w) =>
        $"{w.Record.Game} · {w.Record.StartUtc.ToLocalTime():dd.MM HH:mm} · замер {w.Window.EndUtc.ToLocalTime():HH:mm:ss} · {w.Window.Seconds:0.#} с · {w.Window.Frames} интервалов";

    private void AddBenchmarkMetric(string label, BenchmarkMetric? metric, string unit, bool percent = true)
    {
        string content = metric is { } m
            ? $"A {m.A:0.##}{unit} → B {m.B:0.##}{unit} · Δ {m.Difference:+0.##;-0.##;0}{unit}" +
              (percent && m.Percent is double p ? $" ({p:+0.#;-0.#;0}%)" : "")
            : "Сопоставимое значение отсутствует; не вычисляется из средних.";
        AddBenchmarkRow(label,content);
    }

    private void AddBenchmarkMachine(BenchmarkWindow a, BenchmarkWindow b, HubSensor sensor, string label)
    {
        var pair = BenchmarkLab.Machine(a,b,hardwareSaved,sensor);
        static string Describe(BenchmarkMachineSide? s) => s is { } v
            ? $"{v.Peak:0.#}% · {v.Samples} отсч. / {v.SampledSeconds:0.#} с" : "нет данных";
        string content = $"A {Describe(pair.A)}\nB {Describe(pair.B)}";
        content += pair.ComparableCoverage
            ? "\nПокрытие близкое; пики остаются описательными (синхронизация и идентичность GPU не подтверждены источником)."
            : "\nПокрытие недостаточно сопоставимо; разница пиков не рассчитана.";
        AddBenchmarkRow(label,content);
    }

    private void AddBenchmarkRow(string label,string value)
    {
        var row = new StackPanel { Margin = new(0,3,0,5) };
        row.Children.Add(ReportLabel(label,12,"Ink",true));
        row.Children.Add(ReportLabel(value,12,"Muted"));
        benchmarkMetrics.Children.Add(row);
    }
}
