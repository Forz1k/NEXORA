using System;
using System.Diagnostics;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly Stopwatch effectsClock = new();
    private readonly EffectsFrameClock frameClock = new();
    private DispatcherTimer? effectsTimer;
    private LinearGradientBrush? effectsGradient;
    private EffectAtmosphere? atmosphere;
    private bool hostedMotionProbe;
    private bool hostedWinterReference;
    private Func<bool>? effectsNonactivatingGuard;
    private Action? effectsFrameMeasured;
    private Action? effectsTickObserved;
    private EffectsOffset pointerTarget;
    private long pointerSampleMs;
    private EffectsOffset pointerOffset;
    private readonly EffectsCursorTrail cursorTrail = new();

    private bool CanAnimateEffects => !gaming && EffectsPreviewMotion.Allows(EffectsPage.IsVisible && IsVisible &&
        (effectsNonactivatingGuard is not null ? effectsNonactivatingGuard() : IsActive || hostedMotionProbe),
        WindowState == WindowState.Minimized, RenderedStudioAppearance.ReduceMotion, (SystemParameters.ClientAreaAnimation || hostedMotionProbe),
        SystemParameters.HighContrast, safeMode, readOnly);

    private bool EffectRunning => effectsTimer?.IsEnabled == true;
    private EffectsQuality SceneQuality => EffectsQuality.FromSelection(EffectQualitySelection.SelectedIndex);

    private void InitializeEffects()
    {
        IsVisibleChanged += (_, _) => RefreshEffects();
        StateChanged += (_, _) => RefreshEffects();
        Activated += (_, _) => RefreshEffects();
        Deactivated += (_, _) => RefreshEffects();
        Closed += (_, _) =>
        {
            effectsScheduleTimer?.Stop();
            StopEffects();
        };
    }

    private void EffectPointerMoved(object sender, MouseEventArgs e)
    {
        if (!EffectRunning || !CanAnimateEffects) return;
        TrackEffectPointer(e.GetPosition(EffectSurface));
    }

    private void TrackEffectPointer(Point point)
    {
        if (EffectPointerToggle.IsChecked == true) UpdatePointerTarget(point);
        if (EffectTrailToggle.IsChecked == true)
            cursorTrail.Add(point.X, point.Y, EffectSurface.ActualWidth, EffectSurface.ActualHeight, effectsClock.ElapsedMilliseconds);
    }

    private void UpdatePointerTarget(Point point)
    {
        AdvanceEffectPointer(effectsClock.ElapsedMilliseconds);
        pointerTarget = EffectsParallax.Pointer(point.X, point.Y, EffectSurface.ActualWidth, EffectSurface.ActualHeight);
    }

    private void EffectPointerLeft(object sender, MouseEventArgs e)
    {
        AdvanceEffectPointer(effectsClock.ElapsedMilliseconds);pointerTarget=default;
    }

    private void AdvanceEffectPointer(long now)
    {
        long dt=Math.Max(0,now-pointerSampleMs);pointerSampleMs=now;
        if(!EffectRunning){pointerOffset=default;return;}
        pointerOffset=EffectsParallax.Step(pointerOffset,EffectPointerToggle.IsChecked==true?pointerTarget:default,dt);
    }

    private void EffectPointerPreferenceChanged(object sender, RoutedEventArgs e)
    {
        pointerTarget = default;
        if (ready && !EffectRunning)
        {
            pointerOffset = default;
            PaintEffect(rebuild: false);
        }
    }

    private void EffectTrailPreferenceChanged(object sender, RoutedEventArgs e)
    {
        cursorTrail.Clear();
        if (ready && EffectsPage.IsVisible) PaintEffect(rebuild: false);
    }

    private void EffectQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        if (EffectRunning)
        {
            frameClock.Reset(effectsClock.Elapsed, SceneQuality.Interval);
            effectsTimer!.Interval = frameClock.DelayFrom(effectsClock.Elapsed);
        }
        if (EffectsPage.IsVisible)
        {
            PaintEffect(rebuild: false);
            RefreshEffectsStatus();
        }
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
            // The foreground scene is render work, not idle housekeeping. Background-priority
            // ticks can be starved while the WPF window remains active. Cadence stays bounded
            // by the unchanged frame clock; one elapsed slot, no catch-up burst, no idle timer.
            effectsTimer = new DispatcherTimer(DispatcherPriority.Render)
                { Interval = SceneQuality.Interval };
            effectsTimer.Tick += (_, _) =>
            {
                effectsTickObserved?.Invoke();
                if (!CanAnimateEffects) { RefreshEffects(); return; }
                if (frameClock.TryAdvance(effectsClock.Elapsed))
                {
                    PaintEffect(rebuild: false);
                    effectsFrameMeasured?.Invoke();
                }
                effectsTimer!.Interval = frameClock.DelayFrom(effectsClock.Elapsed);
            };
        }
        effectsClock.Restart();pointerSampleMs=0;
        frameClock.Reset(TimeSpan.Zero, SceneQuality.Interval);
        effectsTimer.Interval = frameClock.DelayFrom(effectsClock.Elapsed);
        effectsTimer.Start();
        RefreshEffects();
    }

    private void StopEffects()
    {
        effectsTimer?.Stop();
        effectsClock.Reset();
        pointerTarget = pointerOffset = default;pointerSampleMs=0;
        cursorTrail.Clear();
        ResetPreviewAudio();
        atmosphere?.BeginAnimation(OpacityProperty, null);
    }

    private void RefreshEffects()
    {
        if (!ready) return;
        if (!CanAnimateEffects) StopEffects();
        if (!EffectsPage.IsVisible)
        {
            RefreshEffectsSchedule();
            return;
        }

        PopulateEffectStills();
        if (SystemParameters.HighContrast)
        {
            effectsGradient = null;
            EffectSurface.Child = null;
            EffectSurface.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
        }
        else PaintEffect(rebuild: true);

        RefreshEffectsSchedule();
        RefreshEffectsStatus();
    }

    private void RefreshEffectsStatus()
    {
        EffectToggle.IsEnabled = CanAnimateEffects;
        EffectToggle.Content = EffectRunning ? "Остановить" : "Запустить анимацию";
        EffectStatus.Text = EffectRunning ? $"До {SceneQuality.UpdateLimit} обновлений/с. Движение только в этом окне." :
            safeMode || readOnly ? "Анимация недоступна в режиме без записи." :
            !IsActive && !hostedMotionProbe ? "Предпросмотр остановлен: окно неактивно." :
            !CanAnimateEffects ? "Статичный вид: движение ограничено настройками Windows или NEXORA." :
            "Предпросмотр остановлен. Сам не запустится.";
    }

    private static LinearGradientBrush EffectBackground(int preset)
    {
            (Color left, Color middle, Color right) = preset switch
            {
                1 => (C("#062635"), C("#087F83"), C("#87DACC")),
                2 => (C("#351929"), C("#A4514C"), C("#EAC083")),
                3 => (C("#080F24"), C("#17375A"), C("#446C81")),
                4 => (C("#170E20"), C("#612B37"), C("#123931")),
                5 => (C("#0C1726"), C("#273F59"), C("#173942")),
                _ => (C("#101830"), C("#6451A8"), C("#F995A5"))
            };
            return new LinearGradientBrush
            {
                StartPoint = new Point(0.06, 0.19), EndPoint = new Point(0.94, 0.86),
                GradientStops = [new GradientStop(left, 0), new GradientStop(middle, 0.5), new GradientStop(right, 1)]
            };
    }

    private readonly BitmapSource?[] effectReferenceStills=new BitmapSource?[6];
    private BitmapSource EffectReferenceStill(int preset)
    {
        if(effectReferenceStills[preset] is {} cached)return cached;
        const int w=256,h=112;const long t=1250;
        var scene=new EffectAtmosphere();scene.Update(preset,t,default,EffectsQuality.FromSelection(1));
        var backdrop=EffectBackground(preset);backdrop.GradientStops[1].Offset=preset==3?.5:EffectsPreviewMotion.GradientCenter(t);
        var frame=new Border{Width=w,Height=h,Background=backdrop,Child=scene};
        frame.Measure(new Size(w,h));frame.Arrange(new Rect(0,0,w,h));frame.UpdateLayout();
        var still=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);still.Render(frame);still.Freeze();
        return effectReferenceStills[preset]=still;
    }
    private void PopulateEffectStills()
    {
        if(!EffectsPage.IsVisible||SystemParameters.HighContrast)return;
        // Six lazy 256×112 stills from the actual compositor shared with Settings. No animation clock or worker is started.
        int index=0;
        foreach(var card in EffectSceneGallery.Items.OfType<ListBoxItem>()){
            int preset=index++;if(card.Content is not StackPanel view||view.Children[0] is not Border {Child:Image image}||image.Source!=null)continue;
            image.Source=EffectReferenceStill(preset);
        }
    }

    private void PaintEffect(bool rebuild, bool transition = false)
    {
        if (SystemParameters.HighContrast || !EffectsPage.IsVisible) return;
        int preset = EffectPreset.SelectedIndex;
        if (rebuild || effectsGradient is null)
        {
            var previous = effectsGradient;
            effectsGradient = EffectBackground(preset);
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
        // In the winter scene the sky is static. Snow and pointer/glow effects still animate.
        bool reference = hostedMotionProbe && hostedWinterReference;
        effectsGradient.GradientStops[1].Offset = preset == 3 && !reference ? 0.5 : EffectsPreviewMotion.GradientCenter(elapsed);
        atmosphere.HostedWinterReference = reference;
        if(EffectRunning&&CanAnimateEffects)AdvanceEffectPointer(elapsed);else{pointerOffset=default;pointerSampleMs=elapsed;}
        atmosphere.Update(preset, elapsed, pointerOffset, SceneQuality,
            EffectRunning && CanAnimateEffects && EffectTrailToggle.IsChecked == true ? cursorTrail : null, StepPreviewAudio(elapsed));
        if (!rebuild) return;
        EffectSceneDescription.Text = preset switch
        {
            1 => "Аквамарин · блики воды и лёгкая дымка",
            2 => "Медь · тёплое свечение и искры",
            3 => "Лунный свет · тихий снег над елями",
            4 => "Золото и зелень · гирлянда мягко светится",
            5 => "Ночной дождь · фонари и круги на воде",
            _ => "Индиго · розовый отблеск и звёздная пыль"
        };
    }
}
