using System;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private CancellationTokenSource? networkMeasurement;
    private NetworkProbeResult? networkIdle;
    private NetworkTrafficSample? networkIdleTraffic;
    private static readonly NetworkTrafficAdapter NoNetworkAdapter = new(null, "Без измерения трафика адаптера");
    private readonly ComboBox networkAdapter = new()
    {
        DisplayMemberPath = nameof(NetworkTrafficAdapter.Name),
        HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 240,
        Margin = new(0, 0, 0, 6),
        ToolTip = "Показывает суммарный трафик выбранного адаптера во время проверки. Не определяет маршрут ICMP."
    };
    private readonly Button readSockets = new()
    {
        Content = "Снимок сокетов по PID", HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new(0, 10, 0, 4)
    };
    private readonly TextBlock socketsReport = new() { TextWrapping = TextWrapping.Wrap };
    private bool readingSockets;
    private bool canMeasureNetwork => !safeMode && !readOnly && !gaming && DiagnosticsPage.IsVisible &&
        WindowState != WindowState.Minimized;

    private void InitializeNetworkDiagnostics()
    {
        if (NetworkResult.Parent is Panel panel)
        {
            AutomationProperties.SetName(networkAdapter, "Адаптер для измерения трафика (необязательно)");
            networkAdapter.ItemsSource = new[] { NoNetworkAdapter };
            networkAdapter.SelectedIndex = 0;
            networkAdapter.DropDownOpened += (_, _) => ReadNetworkAdapters();
            panel.Children.Insert(panel.Children.IndexOf(NetworkResult), networkAdapter);
            panel.Children.Add(readSockets);
            panel.Children.Add(socketsReport);
            readSockets.Click += ReadSocketsClick;
        }
        DiagnosticsPage.IsVisibleChanged += (_, _) => UpdateNetworkControls();
        StateChanged += (_, _) => UpdateNetworkControls();
        Closed += (_, _) => networkMeasurement?.Cancel();
        UpdateNetworkControls();
    }

    private void UpdateNetworkControls()
    {
        if (NetworkMeasure is null) return;
        bool allow = canMeasureNetwork;
        readSockets.IsEnabled = allow && !readingSockets;
        if (!allow) { networkMeasurement?.Cancel(); socketsReport.Text = string.Empty; }
        NetworkTargetAddress.IsEnabled = NetworkScope.IsEnabled = NetworkCondition.IsEnabled = NetworkMeasure.IsEnabled = networkAdapter.IsEnabled =
            allow && networkMeasurement is null;
        NetworkCancel.IsEnabled = allow && networkMeasurement is { IsCancellationRequested: false };
        NetworkReset.IsEnabled = allow && networkMeasurement is null && networkIdle is not null;
    }

    private void ReadNetworkAdapters()
    {
        if (!canMeasureNetwork || networkMeasurement is not null) return;
        var selectedId = (networkAdapter.SelectedItem as NetworkTrafficAdapter)?.Id;
        NetworkTrafficAdapter[] options = [NoNetworkAdapter, .. NetworkInterfaceTraffic.GetAvailableAdapters()];
        networkAdapter.ItemsSource = options;
        networkAdapter.SelectedItem = options.FirstOrDefault(x => x.Id == selectedId) ?? NoNetworkAdapter;
    }

    private async void ReadSocketsClick(object sender, RoutedEventArgs e)
    {
        if (!canMeasureNetwork || readingSockets) return;
        readingSockets = true;
        UpdateNetworkControls();
        try
        {
            var snapshot = await Task.Run(NetworkSocketInventory.Read);
            if (!canMeasureNetwork) return;
            static string Count(int value, int mask, int index) => (mask & (1 << index)) != 0 ? "—" : value.ToString();
            var unavailable = snapshot.UnavailableMask;
            socketsReport.Text = $"TCP4 / TCP6 / UDP4 / UDP6. PID: {snapshot.Owners.Count}. " +
                "Число сокетов не измеряет трафик. UDP показывает локальные привязки." +
                (unavailable != 0 ? " Часть таблиц недоступна." : "") +
                (snapshot.Owners.Count > 24 ? " Показаны первые 24 PID." : "") + "\n" +
                string.Join("\n", snapshot.Owners.Take(24).Select(x => $"PID {x.Pid}: " +
                    $"{Count(x.Tcp4, unavailable, 0)} / {Count(x.Tcp6, unavailable, 1)} / " +
                    $"{Count(x.Udp4, unavailable, 2)} / {Count(x.Udp6, unavailable, 3)}"));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        { if (canMeasureNetwork) socketsReport.Text = "Снимок сокетов недоступен."; }
        finally { readingSockets = false; UpdateNetworkControls(); }
    }

    private void ResetNetworkClick(object sender, RoutedEventArgs e)
    {
        if (!canMeasureNetwork || networkMeasurement is not null) return;
        networkIdle = null;
        networkIdleTraffic = null;
        NetworkResult.Text = "Сравнение сброшено. Адрес и результаты не сохраняются после выхода из приложения.";
        UpdateNetworkControls();
    }

    private void CancelNetworkClick(object sender, RoutedEventArgs e)
    {
        networkMeasurement?.Cancel();
        UpdateNetworkControls();
    }

    private async void MeasureNetworkClick(object sender, RoutedEventArgs e)
    {
        if (!canMeasureNetwork || networkMeasurement is not null) return;
        var scope = (NetworkProbeScope)NetworkScope.SelectedIndex;
        var condition = (ReportedNetworkCondition)NetworkCondition.SelectedIndex;
        if (!NetworkProbeTarget.TryCreate(NetworkTargetAddress.Text, scope, out var target) || target is null ||
            !Enum.IsDefined(condition))
        {
            NetworkResult.Text = "Нужен один допустимый IP-адрес для выбранной цели. Например, для проверки этого ПК: 127.0.0.1.";
            return;
        }

        // Reuse only an explicitly observed idle sample for the same target. Reject old or incomparable samples in the core.
        var idle = condition == ReportedNetworkCondition.Idle || networkIdle?.Target != target ? null : networkIdle;
        var adapterId = (networkAdapter.SelectedItem as NetworkTrafficAdapter)?.Id;
        using var cancel = new CancellationTokenSource();
        networkMeasurement = cancel;
        UpdateNetworkControls();
        NetworkResult.Text = "Измеряем задержку… Выйди со страницы или нажми «Отменить», чтобы остановить проверку.";
        try
        {
            var seriesId = idle?.SeriesId ?? Guid.NewGuid();
            Task<NetworkProbeResult> Probe(CancellationToken token) => NetworkDiagnostics.MeasureAsync(target, seriesId, condition, token);
            (NetworkProbeResult result, NetworkTrafficSample? traffic) = adapterId is null
                ? (await Probe(cancel.Token), null)
                : await NetworkInterfaceTraffic.ObserveAsync(adapterId, Probe, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            static string Ms(double? value) => value is double n ? $"{n:F1} мс" : "нет данных";
            var summary = $"Ответы: {result.Replies}/{result.Planned} · тайм-ауты: {result.Timeouts} · другие ответы сети: {result.OtherIpStatuses}.\n" +
                $"Медиана RTT: {Ms(result.MedianRttMs)} · p95: {Ms(result.P95RttMs)} · джиттер соседних ответов: {Ms(result.MeanAdjacentRttChangeMs)}.";
            if (result.ProbeUnavailable) summary += " Проверка прервалась из-за локальной ошибки.";
            else if (result.EchoWithoutReplyPercent is double rate) summary += $" Без ICMP-ответа: {rate:F1}%. Это не потери в игре.";
            if (idle is not null && NetworkDiagnostics.Compare(idle, result) is { } comparison)
                summary += $"\nΔ RTT {Ms(comparison.MedianDeltaMs)} · P95 {Ms(comparison.P95DeltaMs)}" +
                    $"\nΔ джиттера {Ms(comparison.MeanAdjacentRttChangeDeltaMs)} · без ответа {comparison.EchoWithoutReplyDeltaPoints:+0.0;-0.0;0} п.п. Это сравнение ICMP, причина не установлена.";
            else if (condition is ReportedNetworkCondition.Download or ReportedNetworkCondition.Upload or ReportedNetworkCondition.MixedLoad)
                summary += "\nДля сравнения сначала измерь тот же адрес без нагрузки, затем повтори под нагрузкой в течение 10 минут.";
            if (adapterId is not null)
            {
                static string Rates(NetworkTrafficSample x) =>
                    $"↓ {x.ReceiveMegabitsPerSecond:F2} · ↑ {x.SendMegabitsPerSecond:F2} Мбит/с";
                summary += traffic is { } sample
                    ? $"\nВесь трафик адаптера за {sample.Duration.TotalSeconds:F1} с: {Rates(sample)}" +
                      $" (↓ {sample.BytesReceived:N0} · ↑ {sample.BytesSent:N0} байт). Это не скорость тарифа."
                    : "\nТрафик адаптера: нет данных для этого замера.";
                if (traffic is { } current && networkIdleTraffic is { } baseline && baseline.AdapterId == current.AdapterId &&
                    idle is not null && NetworkDiagnostics.Compare(idle, result) is not null)
                    summary += $"\nТот же адаптер в контрольном замере: {Rates(baseline)}.";
            }
            NetworkResult.Text = summary;
            if (condition == ReportedNetworkCondition.Idle)
            {
                networkIdle = result.Complete ? result : null;
                networkIdleTraffic = result.Complete ? traffic : null;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            NetworkResult.Text = "Измерение отменено.";
        }
        finally { networkMeasurement = null; UpdateNetworkControls(); }
    }
}
