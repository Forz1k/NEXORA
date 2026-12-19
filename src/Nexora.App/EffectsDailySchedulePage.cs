using System;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private DispatcherTimer? effectsScheduleTimer;
    private Func<DateTime>? effectsTestClock;

    private bool CanScheduleEffects => !gaming && !safeMode && !readOnly && IsVisible && EffectsPage.IsVisible &&
        WindowState != WindowState.Minimized && (IsActive || hostedMotionProbe) && !SystemParameters.HighContrast;

    private void EffectScheduleChanged(object sender, RoutedEventArgs e)
    {
        if (ready) RefreshEffectsSchedule();
    }

    private void RefreshEffectsSchedule()
    {
        bool enabled = !safeMode && !readOnly;
        bool selected = enabled && EffectScheduleCheck.IsChecked == true;
        EffectScheduleCheck.IsEnabled = enabled;
        EffectPreset.IsEnabled = !selected;
        if (!selected || !CanScheduleEffects)
        {
            effectsScheduleTimer?.Stop();
            return;
        }
        ApplyScheduledEffect();
        if (effectsScheduleTimer is null)
        {
            effectsScheduleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
            effectsScheduleTimer.Tick += (_, _) => ApplyScheduledEffect();
        }
        if (!effectsScheduleTimer.IsEnabled) effectsScheduleTimer.Start();
    }

    private void ApplyScheduledEffect()
    {
        if (EffectScheduleCheck.IsChecked != true || !CanScheduleEffects)
        {
            effectsScheduleTimer?.Stop();
            return;
        }
        // Re-read local time every time: this naturally follows time-zone, sleep and clock changes.
        int scene = EffectsDailySchedule.PresetForHour((effectsTestClock?.Invoke() ?? DateTime.Now).Hour);
        if (EffectPreset.SelectedIndex != scene) EffectPreset.SelectedIndex = scene;
    }

    private void ExerciseEffectsDailySchedule()
    {
        if (EffectScheduleCheck.IsChecked == true || !EffectPreset.IsEnabled || EffectRunning)
            throw new InvalidOperationException("The schedule was not opt-in.");
        int hour = 7;
        effectsTestClock = () => new DateTime(2026, 12, 8, hour, 0, 0, DateTimeKind.Local);
        try
        {
            EffectScheduleCheck.IsChecked = true;
            if (EffectPreset.SelectedIndex != 1 || EffectPreset.IsEnabled || EffectRunning)
                throw new InvalidOperationException("Morning schedule did not select a static palette.");
            hour = 19;
            ApplyScheduledEffect();
            if (EffectPreset.SelectedIndex != 0 || EffectRunning)
                throw new InvalidOperationException("Evening schedule did not change the palette.");
            hour = 1;
            ApplyScheduledEffect();
            if (EffectPreset.SelectedIndex != 3 || EffectRunning)
                throw new InvalidOperationException("Midnight rollover did not select the winter palette.");
        }
        finally
        {
            EffectScheduleCheck.IsChecked = false;
            effectsTestClock = null;
            EffectPreset.SelectedIndex = 0;
        }
        if (effectsScheduleTimer?.IsEnabled == true || !EffectPreset.IsEnabled || EffectRunning)
            throw new InvalidOperationException("Disabling the daily palette schedule left work running.");
    }
}
