using System;
using System.Threading;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private CancellationTokenSource? networkMeasurement;
    private NetworkProbeResult? networkIdle;
    private bool canMeasureNetwork => !safeMode && !readOnly && !gaming && DiagnosticsPage.IsVisible &&
        WindowState != WindowState.Minimized;

    private void InitializeNetworkDiagnostics()
    {
        DiagnosticsPage.IsVisibleChanged += (_, _) => UpdateNetworkControls();
        StateChanged += (_, _) => UpdateNetworkControls();
        Closed += (_, _) => networkMeasurement?.Cancel();
        UpdateNetworkControls();
    }

    private void UpdateNetworkControls()
    {
        if (NetworkMeasure is null) return;
        bool allow = canMeasureNetwork;
        if (!allow) networkMeasurement?.Cancel();
        NetworkTargetAddress.IsEnabled = NetworkScope.IsEnabled = NetworkCondition.IsEnabled = NetworkMeasure.IsEnabled =
            allow && networkMeasurement is null;
        NetworkCancel.IsEnabled = allow && networkMeasurement is { IsCancellationRequested: false };
        NetworkReset.IsEnabled = allow && networkMeasurement is null && networkIdle is not null;
    }

    private void ResetNetworkClick(object sender, RoutedEventArgs e)
    {
        if (!canMeasureNetwork || networkMeasurement is not null) return;
        networkIdle = null;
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
        using var cancel = new CancellationTokenSource();
        networkMeasurement = cancel;
        UpdateNetworkControls();
        NetworkResult.Text = "Измеряем задержку… Выйди со страницы или нажми «Отменить», чтобы остановить проверку.";
        try
        {
            var result = await NetworkDiagnostics.MeasureAsync(target, idle?.SeriesId ?? Guid.NewGuid(), condition, cancel.Token);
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
            NetworkResult.Text = summary;
            if (condition == ReportedNetworkCondition.Idle) networkIdle = result.Complete ? result : null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            NetworkResult.Text = "Измерение отменено.";
        }
        finally { networkMeasurement = null; UpdateNetworkControls(); }
    }
}
