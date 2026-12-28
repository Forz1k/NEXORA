using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    internal async Task RunEffectsMotionSmokeAsync(string directory)
    {
        hostedMotionProbe = true;
        // The probe owns its synthetic pointer trajectory. A real Windows mouse move over a
        // repainted window must not replace the injected target. No global pointer is read,
        // moved or synthesized; ordinary production handlers are restored in finally.
        int unsolicitedMoves=0,unsolicitedLeaves=0,frames=0,ticks=0,phaseTicks=0;
        void ObserveMove(object sender,System.Windows.Input.MouseEventArgs e)=>unsolicitedMoves++;
        void ObserveLeave(object sender,System.Windows.Input.MouseEventArgs e)=>unsolicitedLeaves++;
        void ObserveFrame()=>frames++;
        void ObserveTick()=>ticks++;
        EffectSurface.MouseMove-=EffectPointerMoved;EffectSurface.MouseLeave-=EffectPointerLeft;
        EffectSurface.MouseMove+=ObserveMove;EffectSurface.MouseLeave+=ObserveLeave;
        effectsFrameMeasured+=ObserveFrame;
        effectsTickObserved+=ObserveTick;
        int phaseFrames=0;
        long phaseStart=0,phasePulses=0,phasePosts=0,phaseUi=0,uiOperations=0;
        // Observe actual dispatcher completions, without adding a QA wake/tick or changing frame cadence.
        void UiCompleted(object? sender,DispatcherHookEventArgs args)=>Interlocked.Increment(ref uiOperations);
        Dispatcher.Hooks.OperationCompleted+=UiCompleted;
        void Probe(string stage)
        {
            // Fixed numeric diagnostics from the isolated synthetic scene only. No global
            // pointer coordinates, private state, paths, exception messages or other windows.
            static int Bound(long n)=>(int)Math.Clamp(n,0,9999);
            static int Axis(double n)=>double.IsFinite(n)?(int)Math.Round(Math.Clamp(n,-1,1)*1000):0;
            var actual=effectsTimer?.Snapshot()??default;
            log.Write(FormattableString.Invariant($"effects_pointer_{stage};x={Axis(pointerOffset.X)};y={Axis(pointerOffset.Y)};tx={Axis(pointerTarget.X)};ty={Axis(pointerTarget.Y)};elapsed={Bound(effectsClock.ElapsedMilliseconds-phaseStart)};frames={Bound(frames-phaseFrames)};moves={Bound(unsolicitedMoves)};leaves={Bound(unsolicitedLeaves)};glows={Bound(atmosphere?.VisibleCursorGlows??0)};ticks={Bound(ticks-phaseTicks)};timer={(EffectRunning?1:0)};eligible={(CanAnimateEffects?1:0)};visible={(EffectsPage.IsVisible&&IsVisible?1:0)};interval={Bound((long)(effectsTimer?.Interval.TotalMilliseconds??0))};due={Bound((long)frameClock.DelayFrom(effectsClock.Elapsed).TotalMilliseconds)};pulses={Bound(actual.Pulses-phasePulses)};posts={Bound(actual.Posts-phasePosts)};pending={(actual.Pending?1:0)};uiops={Bound(Interlocked.Read(ref uiOperations)-phaseUi)}"));
        }
        try
        {
            log.Write("effects_probe_phase_start");
            Change(prefs with { ReduceMotion = false });
            EffectsNav.IsChecked = true;
            log.Write("effects_probe_phase_schedule");
            ExerciseEffectsDailySchedule();
            if (EffectRunning || !EffectToggle.IsEnabled || atmosphere is null)
                throw new InvalidOperationException("Effects did not wait for explicit opt-in.");
            log.Write("effects_probe_phase_economy");
            EffectQualitySelection.SelectedIndex = 0;
            if (EffectRunning || atmosphere?.Quality.AtmosphereParticles != 18)
                throw new InvalidOperationException("Economy mode did not reduce density or started itself.");
            var initial = effectsGradient ?? throw new InvalidOperationException("No gradient was rendered.");
            double offset = initial.GradientStops[1].Offset;
            EffectToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!EffectRunning || effectsTimer is null || effectsTimer.Interval > EffectsQuality.FromSelection(0).Interval)
                throw new InvalidOperationException("Hosted economy preview refused its update budget.");
            log.Write("effects_probe_phase_quality_change");
            await Task.Delay(180);
            long priorTime = effectsClock.ElapsedMilliseconds;
            EffectQualitySelection.SelectedIndex = 2;
            if (!EffectRunning || effectsTimer is null || effectsTimer.Interval > EffectsQuality.FromSelection(2).Interval ||
                atmosphere?.Quality.AtmosphereParticles != EffectsAtmosphere.ParticleCount ||
                effectsClock.ElapsedMilliseconds < priorTime)
                throw new InvalidOperationException("Switching motion quality reset the animation or missed its update budget.");
            log.Write("effects_probe_phase_motion");
            await Task.Delay(600);
            if (!EffectRunning || effectsGradient is null || Math.Abs(effectsGradient.GradientStops[1].Offset - offset) < 0.015)
                throw new InvalidOperationException("The installed WPF scene did not move.");
            if (EffectPointerToggle.IsChecked == true || pointerOffset != default)
                throw new InvalidOperationException("Cursor parallax was not off by default.");
            EffectPointerToggle.IsChecked = true;
            log.Write("effects_probe_phase_pointer_input");
            UpdatePointerTarget(new Point(EffectSurface.ActualWidth * 0.9, EffectSurface.ActualHeight * 0.8));
            await Task.Delay(350);
            if (pointerOffset.X <= 0.25 || pointerOffset.Y <= 0.20)
                throw new InvalidOperationException("Preview cursor input did not affect bounded scene parallax.");
            log.Write("effects_probe_phase_pointer_leave");
            phaseFrames=frames;phaseTicks=ticks;phaseStart=effectsClock.ElapsedMilliseconds;var before=effectsTimer.Snapshot();phasePulses=before.Pulses;phasePosts=before.Posts;phaseUi=Interlocked.Read(ref uiOperations);
            EffectPointerLeft(EffectSurface, null!); // Simulated preview-only leave, no injected system input.
            await Task.Delay(850);
            if (Math.Abs(pointerOffset.X) >= 0.08 || Math.Abs(pointerOffset.Y) >= 0.08)
            {
                Probe("return_failed");
                throw new InvalidOperationException("Scene did not return smoothly after the pointer left.");
            }
            Probe("return_pass");
            EffectPointerToggle.IsChecked = false;
            if (EffectTrailToggle.IsChecked == true || atmosphere.VisibleCursorGlows != 0)
            {
                Probe("trail_default_failed");
                throw new InvalidOperationException("Cursor glow was not off by default.");
            }
            log.Write("effects_probe_phase_trail");
            EffectTrailToggle.IsChecked = true;
            TrackEffectPointer(new Point(EffectSurface.ActualWidth * 0.6, EffectSurface.ActualHeight * 0.5));
            await Task.Delay(100);
            if (atmosphere.VisibleCursorGlows != 1 || Math.Abs(pointerOffset.X) >= 0.08 ||
                Math.Abs(pointerOffset.Y) >= 0.08)
            {
                Probe("trail_render_failed");
                throw new InvalidOperationException("Installed cursor glow did not render independently of parallax.");
            }
            CaptureEffectSample(Path.Combine(directory, "effects-cursor-glow.png"));
            await Task.Delay(500);
            if (atmosphere.VisibleCursorGlows != 0)
                throw new InvalidOperationException("The glow did not expire after motion ceased.");
            TrackEffectPointer(new Point(EffectSurface.ActualWidth * 0.4, EffectSurface.ActualHeight * 0.5));
            EffectTrailToggle.IsChecked = false;
            if (atmosphere.VisibleCursorGlows != 0)
                throw new InvalidOperationException("Turning off the glow kept samples visible.");
            log.Write("effects_probe_phase_audio_fixture");
            ExerciseAudioPreviewOff();
            audioPeakFixture = () => 0.74f;
            EffectAudioToggle.IsChecked = true;
            await Task.Delay(350);
            if (atmosphere.AudioGlow < 0.4 || previewPeakSampler is not null)
                throw new InvalidOperationException("The installed preview did not respond to a synthetic audio peak.");
            CaptureEffectSample(Path.Combine(directory, "effects-playback-glow.png"));
            audioPeakFixture = () => 0;
            await Task.Delay(600);
            if (atmosphere.AudioGlow > 0.32)
                throw new InvalidOperationException("Playback glow did not relax on silence.");
            EffectAudioToggle.IsChecked = false;
            if (atmosphere.AudioGlow != 0)
                throw new InvalidOperationException("Turning off playback glow retained its visual state.");
            EffectQualitySelection.SelectedIndex = 1;
            CaptureEffectSample(Path.Combine(directory, "effects-twilight.png"));

            log.Write("effects_probe_phase_palette");
            EffectPreset.SelectedIndex = 1;
            await Task.Delay(500);
            if (!EffectRunning || !EffectSceneDescription.Text.Contains("Аквамарин", StringComparison.Ordinal))
                throw new InvalidOperationException("Palette did not change while playing.");
            CaptureEffectSample(Path.Combine(directory, "effects-lagoon.png"));

            EffectPreset.SelectedIndex = 2;
            await Task.Delay(500);
            CaptureEffectSample(Path.Combine(directory, "effects-ember.png"));

            log.Write("effects_probe_phase_snow");
            EffectPreset.SelectedIndex = 3;
            await Task.Delay(500);
            if (!EffectRunning || !EffectSceneDescription.Text.Contains("снег", StringComparison.Ordinal))
                throw new InvalidOperationException("Snow scene did not run.");
            CaptureEffectSample(Path.Combine(directory, "effects-winter-night.png"));
            int backdropBuilds = atmosphere.WinterBackdropBuilds;
            long snowAt = effectsClock.ElapsedMilliseconds;
            await Task.Delay(350);
            if (backdropBuilds < 1 || atmosphere.WinterBackdropBuilds != backdropBuilds ||
                effectsClock.ElapsedMilliseconds <= snowAt)
                throw new InvalidOperationException("The installed winter frame rebuilt its static backdrop or stopped.");
            EffectPreset.SelectedIndex = 4;
            await Task.Delay(500);
            if (!EffectRunning || !EffectSceneDescription.Text.Contains("гирлянда", StringComparison.Ordinal))
                throw new InvalidOperationException("Garland scene did not run.");
            CaptureEffectSample(Path.Combine(directory, "effects-holiday-garland.png"));
            log.Write("effects_probe_phase_rain");
            EffectPreset.SelectedIndex = 5;
            await Task.Delay(500);
            if (!EffectRunning || !EffectSceneDescription.Text.Contains("дождь", StringComparison.Ordinal))
                throw new InvalidOperationException("Rain scene did not run.");
            CaptureEffectSample(Path.Combine(directory, "effects-rain-on-glass.png"));

            log.Write("effects_probe_phase_reduced_motion_exit");
            audioPeakFixture = () => 0.8f;
            EffectAudioToggle.IsChecked = true;
            await Task.Delay(220);
            Change(prefs with { ReduceMotion = true });
            if (EffectRunning || EffectToggle.IsEnabled || sceneAudioLevel != 0 || atmosphere.AudioGlow != 0) throw new InvalidOperationException("Reduce motion did not stop the running preview.");
            Change(prefs with { ReduceMotion = false });
            if (EffectRunning) throw new InvalidOperationException("Animations resumed without consent.");
            EffectToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!EffectRunning) throw new InvalidOperationException("Explicit restart failed.");
            EffectTrailToggle.IsChecked = true;
            TrackEffectPointer(new Point(EffectSurface.ActualWidth * 0.4, EffectSurface.ActualHeight * 0.5));
            HomeNav.IsChecked = true;
            if (EffectRunning || pointerOffset != default || atmosphere.VisibleCursorGlows != 0)
                throw new InvalidOperationException("Leaving Effects kept motion or cursor state alive.");
            EffectsNav.IsChecked = true;
            if (EffectRunning) throw new InvalidOperationException("Returning to Effects restarted it.");
        }
        finally
        {
            effectsFrameMeasured-=ObserveFrame;
            effectsTickObserved-=ObserveTick;
            Dispatcher.Hooks.OperationCompleted-=UiCompleted;
            EffectSurface.MouseMove-=ObserveMove;EffectSurface.MouseLeave-=ObserveLeave;
            EffectSurface.MouseMove+=EffectPointerMoved;EffectSurface.MouseLeave+=EffectPointerLeft;
            StopEffects();
            hostedMotionProbe = false;
            audioPeakFixture = null;
        }
    }

    private void ExerciseAudioPreviewOff()
    {
        if (EffectAudioToggle.IsChecked == true || sceneAudioLevel != 0 || previewPeakSampler is not null)
            throw new InvalidOperationException("Playback metering was not off by default.");
    }

    private void CaptureEffectSample(string path)
    {
        EffectSurface.UpdateLayout();
        int width = (int)Math.Ceiling(EffectSurface.ActualWidth);
        int height = (int)Math.Ceiling(EffectSurface.ActualHeight);
        if (width < 140 || height < 120 || width > 2400 || height > 800)
            throw new InvalidOperationException("No bounded effect surface to capture.");
        var sample = new DrawingVisual();
        using (var draw = sample.RenderOpen())
            draw.DrawRectangle(new VisualBrush(EffectSurface) { Stretch = Stretch.Fill }, null, new Rect(0, 0, width, height));
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(sample);
        foreach (int y in new[] { 4, height - 5 })
        {
            byte[] pixel = new byte[4];
            image.CopyPixels(new Int32Rect(width / 2, y, 1, 1), pixel, 4, 0);
            if (pixel[3] < 220) throw new InvalidOperationException("The Effects sample was clipped.");
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new FileStream(path, FileMode.CreateNew);
        encoder.Save(stream);
    }
}
