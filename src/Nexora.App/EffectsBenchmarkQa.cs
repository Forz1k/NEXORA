using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Nexora.App;

public partial class MainWindow
{
    internal async Task RunEffectsBenchmarkAsync(string directory, string environment, bool hosted)
    {
        hostedMotionProbe = hosted;
        try
        {
            Change(prefs with { ReduceMotion = false });
            EffectsNav.IsChecked = true;
            EffectPreset.SelectedIndex = 3;
            EffectPointerToggle.IsChecked = false;
            if (EffectRunning || !CanAnimateEffects)
                throw new InvalidOperationException("The selected environment does not permit a bounded preview.");
            using var process = Process.GetCurrentProcess();
            var samples = new List<object>();
            int updates = 0;
            List<double>? gaps = null;
            long previousUpdate = 0;
            effectsFrameMeasured = () =>
            {
                updates++;
                if (gaps is null) return;
                long now = Stopwatch.GetTimestamp();
                if (previousUpdate != 0) gaps.Add(Stopwatch.GetElapsedTime(previousUpdate, now).TotalMilliseconds);
                previousUpdate = now;
            };
            await Sample("idle", 1, animate: false);
            await Sample("economy", 0, animate: true);
            await Sample("balanced", 1, animate: true);
            await Sample("smooth", 2, animate: true);
            if (!CanAnimateEffects) throw new InvalidOperationException("The benchmark environment changed.");
            using var output = new FileStream(Path.Combine(directory, "effects-performance.json"), FileMode.CreateNew);
            JsonSerializer.Serialize(output, new
            {
                result = "measured-preview-process",
                environment,
                windowsBuild = Environment.OSVersion.Version.Build,
                scene = "winter-night",
                logicalProcessors = Environment.ProcessorCount,
                samples,
                limits = new[] { "scene updates are not display FPS", "process CPU only; not GPU or DWM", "one ten-second sample per mode" }
            });

            async Task Sample(string mode, int selection, bool animate)
            {
                if (EffectRunning) EffectToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                EffectQualitySelection.SelectedIndex = selection;
                if (animate) EffectToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(1200);
                if (!CanAnimateEffects || EffectRunning != animate)
                    throw new InvalidOperationException("The scene stopped or moved before the sample.");
                process.Refresh();
                var startCpu = process.TotalProcessorTime;
                int startUpdates = updates;
                var clock = Stopwatch.StartNew();
                previousUpdate = 0;
                gaps = new List<double>();
                await Task.Delay(TimeSpan.FromSeconds(10));
                clock.Stop();
                var measuredGaps = gaps;
                gaps = null;
                process.Refresh();
                if (!CanAnimateEffects || EffectRunning != animate)
                    throw new InvalidOperationException("The scene stopped or moved during a sample.");
                int count = updates - startUpdates;
                double seconds = clock.Elapsed.TotalSeconds;
                int limit = animate ? SceneQuality.UpdateLimit : 0;
                if (count < 0 || (!animate && count != 0) || (animate && (count == 0 || count > Math.Ceiling(seconds * limit) + 1)))
                    throw new InvalidOperationException("Scene update counter did not match its cap or pause.");
                var cpu = process.TotalProcessorTime - startCpu;
                double percentOneCore = cpu.TotalSeconds * 100 / seconds;
                measuredGaps.Sort();
                double? max95 = measuredGaps.Count > 0
                    ? Math.Round(measuredGaps[(int)Math.Ceiling(measuredGaps.Count * 0.95) - 1], 2) : null;
                samples.Add(new
                {
                    mode, updateLimit = limit, updates = count, seconds = Math.Round(seconds, 3),
                    updatesPerSecond = Math.Round(count / seconds, 2),
                    updateGapP95Milliseconds = max95,
                    cpuSampleZeroDuringMotion = animate && cpu == TimeSpan.Zero,
                    processCpuPercentOneLogicalCore = Math.Round(percentOneCore, 2),
                    processCpuPercentAllLogicalCores = Math.Round(percentOneCore / Environment.ProcessorCount, 2),
                    workingSetMiBAtEnd = Math.Round(process.WorkingSet64 / (1024d * 1024d), 1)
                });
            }
        }
        finally
        {
            effectsFrameMeasured = null;
            StopEffects();
            hostedMotionProbe = false;
        }
    }
}
