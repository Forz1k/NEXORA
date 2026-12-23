using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    internal async Task RunEffectsBenchmarkAsync(string directory, string environment, bool hosted, bool longSample = false)
    {
        hostedMotionProbe = hosted;
        try
        {
            if (!hosted) EffectsSecondaryQaPhase = "initialize-scene";
            Change(prefs with { ReduceMotion = false });
            EffectsNav.IsChecked = true;
            EffectPreset.SelectedIndex = 3;
            EffectPointerToggle.IsChecked = false;
            EffectTrailToggle.IsChecked = false;
            EffectAudioToggle.IsChecked = false;
            int windowSeconds = longSample ? 25 : 10;
            if (!hosted) EffectsSecondaryQaPhase = "preview-availability";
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
            if (!hosted) EffectsSecondaryQaPhase = "final-guard";
            if (!CanAnimateEffects) throw new InvalidOperationException("The benchmark environment changed.");
            if (!hosted) EffectsSecondaryQaPhase = "write-evidence";
            using var output = new FileStream(Path.Combine(directory, "effects-performance.json"), FileMode.CreateNew);
            JsonSerializer.Serialize(output, new
            {
                result = "measured-preview-process",
                environment,
                windowsBuild = Environment.OSVersion.Version.Build,
                scene = "winter-night",
                sampleWindowSeconds = windowSeconds,
                playbackMeterUsed = false,
                winterBackdropBuilds = atmosphere?.WinterBackdropBuilds ?? 0,
                logicalProcessors = Environment.ProcessorCount,
                samples,
                limits = new[] { "scene updates are not display FPS", "process CPU only; not GPU or DWM",
                    "cycles are progress evidence, not CPU percent", "one timing sample per mode; no GPU or game test" }
            });

            if (hosted) await CompareHostedWinter();

            async Task Sample(string mode, int selection, bool animate, int? secondsOverride = null)
            {
                if (!hosted) EffectsSecondaryQaPhase = mode + "-prepare";
                if (EffectRunning) EffectToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                EffectQualitySelection.SelectedIndex = selection;
                if (animate) EffectToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(1200);
                if (!CanAnimateEffects || EffectRunning != animate)
                    throw new InvalidOperationException("The scene stopped or moved before the sample.");
                process.Refresh();
                var startCounters = EffectsProcessCounters.Read();
                int startUpdates = updates;
                int startBackdropBuilds = atmosphere?.WinterBackdropBuilds ?? 0;
                var clock = Stopwatch.StartNew();
                previousUpdate = 0;
                gaps = new List<double>();
                if (!hosted) EffectsSecondaryQaPhase = mode + "-sample";
                await Task.Delay(TimeSpan.FromSeconds(secondsOverride ?? windowSeconds));
                clock.Stop();
                var endCounters = EffectsProcessCounters.Read();
                var measuredGaps = gaps;
                gaps = null;
                process.Refresh();
                if (!CanAnimateEffects || EffectRunning != animate)
                    throw new InvalidOperationException("The scene stopped or moved during a sample.");
                int count = updates - startUpdates;
                double seconds = clock.Elapsed.TotalSeconds;
                int limit = animate ? SceneQuality.UpdateLimit : 0;
                if (!hosted) EffectsSecondaryQaPhase = mode + "-update-count";
                if (count < 0 || (!animate && count != 0) || (animate && (count == 0 || count > Math.Ceiling(seconds * limit) + 1)))
                    throw new InvalidOperationException("Scene update counter did not match its cap or pause.");
                ulong? rawTicks = EffectsProcessCounters.Delta(startCounters.TimeTicks, endCounters.TimeTicks);
                long? cpuTicks = rawTicks is ulong ticks && ticks <= long.MaxValue ? (long)ticks : null;
                ulong? cycles = EffectsProcessCounters.Delta(startCounters.Cycles, endCounters.Cycles);
                var cpu = EffectsCpuMeasurement.Evaluate(cpuTicks, cycles, seconds, Environment.ProcessorCount, count > 0);
                measuredGaps.Sort();
                double? max95 = measuredGaps.Count > 0
                    ? Math.Round(measuredGaps[(int)Math.Ceiling(measuredGaps.Count * 0.95) - 1], 2) : null;
                samples.Add(new
                {
                    mode, updateLimit = limit, updates = count, seconds = Math.Round(seconds, 3),
                    renderer = hostedWinterReference ? "reference" : "optimized",
                    updatesPerSecond = Math.Round(count / seconds, 2),
                    updateGapP95Milliseconds = max95,
                    winterBackdropRebuildsDuringSample = (atmosphere?.WinterBackdropBuilds ?? 0) - startBackdropBuilds,
                    cpuStatus = cpu.Status, processCpuTimeTicks = cpuTicks, processCycles = cycles,
                    processCpuPercentOneLogicalCore = cpu.OneLogicalCorePercent,
                    processCpuPercentAllLogicalCores = cpu.AllLogicalCoresPercent,
                    workingSetMiBAtEnd = Math.Round(process.WorkingSet64 / (1024d * 1024d), 1)
                });
            }

            async Task CompareHostedWinter()
            {
                const int abSeconds = 4;
                samples.Clear();
                // ABBA within this installed process and same desktop, with warm-up for each phase.
                foreach (bool reference in new[] { true, false, false, true })
                {
                    if (EffectRunning) EffectToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    hostedWinterReference = reference;
                    await Sample("smooth", 2, animate: true, secondsOverride: abSeconds);
                }
                hostedWinterReference = false;
                using var comparison = new FileStream(Path.Combine(directory, "effects-winter-ab.json"), FileMode.CreateNew);
                JsonSerializer.Serialize(comparison, new
                {
                    result = "hosted-winter-abba", scene = "winter-night", order = "reference,optimized,optimized,reference",
                    sampleWindowSeconds = abSeconds, logicalProcessors = Environment.ProcessorCount,
                    settings = "smooth 30; parallax, cursor glow and audio meter off",
                    samples, nativeWindows10ClientVerified = false
                });
            }
        }
        finally
        {
            hostedWinterReference = false;
            effectsFrameMeasured = null;
            StopEffects();
            hostedMotionProbe = false;
        }
    }
}
