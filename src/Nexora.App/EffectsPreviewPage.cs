using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly Stopwatch effectsClock = new();
    private DispatcherTimer? effectsTimer;
    private LinearGradientBrush? effectsGradient;
    private EffectAtmosphere? atmosphere;
    private bool hostedMotionProbe;

    private bool CanAnimateEffects => EffectsPreviewMotion.Allows(EffectsPage.IsVisible && IsVisible,
        WindowState == WindowState.Minimized, prefs.ReduceMotion, (SystemParameters.ClientAreaAnimation || hostedMotionProbe),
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
        if (ready && EffectsPage.IsVisible) PaintEffect(rebuild: true, transition: EffectRunning && CanAnimateEffects);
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
        atmosphere?.BeginAnimation(OpacityProperty, null);
    }

    private void RefreshEffects()
    {
        if (!ready) return;
        if (!CanAnimateEffects) StopEffects();
        if (!EffectsPage.IsVisible) return;

        if (SystemParameters.HighContrast)
        {
            effectsGradient = null;
            EffectSurface.Child = null;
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

    private void PaintEffect(bool rebuild, bool transition = false)
    {
        if (SystemParameters.HighContrast || !EffectsPage.IsVisible) return;
        int preset = EffectPreset.SelectedIndex;
        if (rebuild || effectsGradient is null)
        {
            var previous = effectsGradient;
            (Color left, Color middle, Color right) = EffectPreset.SelectedIndex switch
            {
                1 => (C("#062635"), C("#087F83"), C("#87DACC")),
                2 => (C("#351929"), C("#A4514C"), C("#EAC083")),
                3 => (C("#080F24"), C("#17375A"), C("#446C81")),
                4 => (C("#170E20"), C("#612B37"), C("#123931")),
                _ => (C("#101830"), C("#6451A8"), C("#F995A5"))
            };
            effectsGradient = new LinearGradientBrush
            {
                StartPoint = new Point(0.06, 0.19), EndPoint = new Point(0.94, 0.86),
                GradientStops = [new GradientStop(left, 0), new GradientStop(middle, 0.5), new GradientStop(right, 1)]
            };
            EffectSurface.Background = effectsGradient;
            if (transition && previous is not null)
            {
                for (int i = 0; i < effectsGradient.GradientStops.Count; i++)
                {
                    var stop = effectsGradient.GradientStops[i];
                    stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(previous.GradientStops[i].Color, stop.Color,
                        TimeSpan.FromMilliseconds(380)) { EasingFunction = new SineEase() { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop });
                }
            }
        }
        atmosphere ??= new EffectAtmosphere { IsHitTestVisible = false };
        if (!ReferenceEquals(EffectSurface.Child, atmosphere)) EffectSurface.Child = atmosphere;
        if (transition)
            atmosphere.BeginAnimation(OpacityProperty, new DoubleAnimation(0.52, 1, TimeSpan.FromMilliseconds(380))
                { EasingFunction = new SineEase(), FillBehavior = FillBehavior.Stop });
        long elapsed = effectsClock.ElapsedMilliseconds;
        effectsGradient.GradientStops[1].Offset = EffectsPreviewMotion.GradientCenter(elapsed);
        atmosphere.Update(preset, elapsed);
        EffectSceneDescription.Text = preset switch
        {
            1 => "Аквамарин · блики воды и лёгкая дымка",
            2 => "Медь · тёплое свечение и искры",
            3 => "Лунный свет · тихий снег над елями",
            4 => "Золото и зелень · гирлянда мягко светится",
            _ => "Индиго · розовый отблеск и звёздная пыль"
        };
    }
}
