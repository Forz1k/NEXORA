using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly Stopwatch effectsClock = new();
    private DispatcherTimer? effectsTimer;
    private LinearGradientBrush? effectsGradient;

    private bool CanAnimateEffects => EffectsPreviewMotion.Allows(EffectsPage.IsVisible && IsVisible,
        WindowState == WindowState.Minimized, prefs.ReduceMotion, SystemParameters.ClientAreaAnimation,
        SystemParameters.HighContrast, safeMode, readOnly);

    private bool EffectRunning => effectsTimer?.IsEnabled == true;

    private void InitializeEffects()
    {
        IsVisibleChanged += (_, _) => RefreshEffects();
        StateChanged += (_, _) => RefreshEffects();
        Closed += (_, _) => StopEffects();
    }

    private void EffectPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && EffectsPage.IsVisible) PaintEffect(rebuild: true);
    }

    private void ToggleEffectsPreview(object sender, RoutedEventArgs e)
    {
        if (EffectRunning)
        {
            StopEffects();
            RefreshEffects();
            return;
        }

        if (!CanAnimateEffects) { RefreshEffects(); return; }
        if (effectsTimer is null)
        {
            effectsTimer = new DispatcherTimer(DispatcherPriority.Background)
                { Interval = TimeSpan.FromMilliseconds(EffectsPreviewMotion.FrameIntervalMilliseconds) };
            effectsTimer.Tick += (_, _) =>
            {
                if (!CanAnimateEffects) { RefreshEffects(); return; }
                PaintEffect(rebuild: false);
            };
        }
        effectsClock.Restart();
        effectsTimer.Start();
        RefreshEffects();
    }

    private void StopEffects()
    {
        effectsTimer?.Stop();
        effectsClock.Reset();
    }

    private void RefreshEffects()
    {
        if (!ready) return;
        if (!CanAnimateEffects) StopEffects();
        if (!EffectsPage.IsVisible) return;

        if (SystemParameters.HighContrast)
        {
            effectsGradient = null;
            EffectSurface.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
        }
        else PaintEffect(rebuild: true);

        EffectToggle.IsEnabled = CanAnimateEffects;
        EffectToggle.Content = EffectRunning ? "Остановить" : "Запустить анимацию";
        EffectStatus.Text = EffectRunning ? "Движение только в этом окне." :
            safeMode || readOnly ? "Анимация недоступна в режиме без записи." :
            !CanAnimateEffects ? "Статичный вид: движение ограничено настройками Windows или NEXORA." :
            "Предпросмотр остановлен. Сам не запустится.";
    }

    private void PaintEffect(bool rebuild)
    {
        if (SystemParameters.HighContrast || !EffectsPage.IsVisible) return;
        if (rebuild || effectsGradient is null)
        {
            (Color left, Color middle, Color right) = EffectPreset.SelectedIndex switch
            {
                1 => (C("#062635"), C("#087F83"), C("#87DACC")),
                2 => (C("#351929"), C("#A4514C"), C("#EAC083")),
                _ => (C("#101830"), C("#6451A8"), C("#F995A5"))
            };
            effectsGradient = new LinearGradientBrush
            {
                StartPoint = new Point(0.06, 0.19), EndPoint = new Point(0.94, 0.86),
                GradientStops = [new GradientStop(left, 0), new GradientStop(middle, 0.5), new GradientStop(right, 1)]
            };
            EffectSurface.Background = effectsGradient;
        }
        effectsGradient.GradientStops[1].Offset = EffectsPreviewMotion.GradientCenter(effectsClock.ElapsedMilliseconds);
    }
}
