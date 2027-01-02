using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly Button smartBoostScan = new() { Content = "Измерить нагрузку CPU", IsEnabled = false, Margin = new(0,6,0,3) };
    private readonly TextBlock smartBoostOutput = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,3,0,6) };
    private CancellationTokenSource? smartBoostTicket;

    private bool MayMeasureSmartBoost => !leaseClosing && gaming && !safeMode && !readOnly &&
        !profileRestrictions.OwnResourcesOnly && !desktopSessionLocked &&
        WindowState != WindowState.Minimized && smartBoostScan.IsVisible;

    private void InstallSmartBoostEvidence(StackPanel card, Button find)
    {
        card.Children.Add(smartBoostScan);
        card.Children.Add(smartBoostOutput);
        find.Click += (_, _) => ClearSmartBoostEvidence();
        smartBoostScan.IsVisibleChanged += (_, _) => SyncSmartBoostEvidence();
        smartBoostScan.Click += async (_, _) => await MeasureSmartBoostAsync();
    }

    private void ClearSmartBoostEvidence()
    {
        smartBoostTicket?.Cancel();
        smartBoostOutput.Text = "";
    }

    private void SyncSmartBoostEvidence()
    {
        if (!MayMeasureSmartBoost) ClearSmartBoostEvidence();
        smartBoostScan.IsEnabled = MayMeasureSmartBoost && smartBoostTicket == null && backgroundChoice.Items.Count > 0;
    }

    private async Task MeasureSmartBoostAsync()
    {
        if (!MayMeasureSmartBoost || smartBoostTicket != null) return;
        var choices = backgroundChoice.Items.OfType<ProcessLease.Choice>()
            .Where(x => !gameLibrary.ContainsExecutable(x.Image))
            .Distinct().Take(SmartBoostEvidence.CandidateLimit).ToArray();
        if (choices.Length == 0) return;

        using var ticket = new CancellationTokenSource();
        smartBoostTicket = ticket;
        var token = ticket.Token;
        smartBoostScan.IsEnabled = false;
        smartBoostOutput.Text = "Три снимка CPU выбранного списка, только чтение…";
        try
        {
            var results = await Task.Run(async () =>
            {
                var a = CaptureSmartBoost(choices, token);
                await Task.Delay(SmartBoostEvidence.Interval, token).ConfigureAwait(false);
                var b = CaptureSmartBoost(choices, token);
                await Task.Delay(SmartBoostEvidence.Interval, token).ConfigureAwait(false);
                var c = CaptureSmartBoost(choices, token);
                var measured = new List<(ProcessLease.Choice Choice, SmartBoostCpuEvidence Evidence)>();
                foreach (var choice in choices)
                {
                    token.ThrowIfCancellationRequested();
                    if (a.TryGetValue(choice, out var first) && b.TryGetValue(choice, out var middle) &&
                        c.TryGetValue(choice, out var last) &&
                        SmartBoostEvidence.Measure(first, middle, last, Environment.ProcessorCount) is { } evidence)
                        measured.Add((choice, evidence));
                }
                return measured;
            }, token);
            if (token.IsCancellationRequested || !MayMeasureSmartBoost) return;
            var valid = results.Where(x => !gameLibrary.ContainsExecutable(x.Choice.Image)).ToArray();
            var sustained = valid.Where(x => x.Evidence.Sustained)
                .OrderByDescending(x => x.Evidence.MinimumPercent).ThenBy(x => x.Choice.Id).Take(5).ToArray();
            string summary = $"Сопоставимые замеры: {valid.Length}/{choices.Length} (до 32 кандидатов; не весь ПК).";
            if (valid.Length == 0)
                summary += "\nНедостаточно данных.";
            else if (sustained.Length == 0)
                summary += "\nУстойчивой нагрузки выше порога не подтверждено.";
            else
                summary += "\n" + string.Join("\n", sustained.Select(x =>
                    $"{Path.GetFileName(x.Choice.Image)} · PID {x.Choice.Id}: минимум {x.Evidence.MinimumPercent:F2}%, среднее {x.Evidence.MeanPercent:F2}% CPU"));
            smartBoostOutput.Text = summary + "\nCPU — доля доступных логических процессоров. Это снимок нагрузки, не диагноз FPS и не разрешение на изменение приоритета. Ничего не изменено.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (LeaseError(ex))
        {
            if (MayMeasureSmartBoost && !token.IsCancellationRequested)
                smartBoostOutput.Text = "Измерение недоступно. Настройки не изменены.";
        }
        finally
        {
            smartBoostTicket = null;
            SyncSmartBoostEvidence();
        }
    }

    private static Dictionary<ProcessLease.Choice, SmartBoostCpuSample> CaptureSmartBoost(
        ProcessLease.Choice[] choices, CancellationToken token)
    {
        var samples = new Dictionary<ProcessLease.Choice, SmartBoostCpuSample>();
        foreach (var choice in choices)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.GetProcessById(choice.Id);
                if (process.StartTime.ToUniversalTime().ToFileTimeUtc() != choice.Born) continue;
                var cpu = process.TotalProcessorTime;
                var at = Stopwatch.GetElapsedTime(0);
                if (ProcessLease.Inspect(choice.Id) != choice) continue;
                samples.Add(choice, new(choice.Id, choice.Born, cpu, at));
            }
            catch (Exception ex) when (LeaseError(ex)) { }
        }
        return samples;
    }
}
