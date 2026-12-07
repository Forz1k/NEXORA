using System;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private PlaybackPeakSampler? previewPeakSampler;
    private bool previewPeakCancelled;
    private long nextPeakStart;
    private long lastAudioFrame;
    private double sceneAudioLevel;
    private Func<float>? audioPeakFixture; // Synthetic installed smoke; never initializes a real meter.

    private void EffectAudioPreferenceChanged(object sender, RoutedEventArgs e)
    {
        ResetPreviewAudio();
        if (ready && EffectsPage.IsVisible) PaintEffect(rebuild: false);
    }

    private double StepPreviewAudio(long elapsed)
    {
        if (!EffectRunning || !CanAnimateEffects || EffectAudioToggle.IsChecked != true)
        {
            ResetPreviewAudio();
            return 0;
        }

        float peak = 0;
        if (audioPeakFixture is not null) peak = audioPeakFixture();
        else if (!hostedMotionProbe && effectsNonactivatingGuard is null)
        {
            CollectFinishedPeakSampler();
            if (previewPeakSampler is null && elapsed >= nextPeakStart)
            {
                previewPeakSampler = new PlaybackPeakSampler();
                previewPeakCancelled = false;
                nextPeakStart = elapsed + 2_000;
            }
            if (previewPeakSampler is not null && !previewPeakCancelled) peak = previewPeakSampler.Peak;
        }

        long delta = Math.Max(0, elapsed - lastAudioFrame);
        lastAudioFrame = elapsed;
        sceneAudioLevel = EffectsAudioEnvelope.Step(sceneAudioLevel, peak, delta);
        return sceneAudioLevel;
    }

    private void ResetPreviewAudio()
    {
        if (previewPeakSampler is not null && !previewPeakCancelled)
        {
            previewPeakSampler.Cancel();
            previewPeakCancelled = true;
        }
        CollectFinishedPeakSampler();
        nextPeakStart = lastAudioFrame = 0;
        sceneAudioLevel = 0;
    }

    private void CollectFinishedPeakSampler()
    {
        if (previewPeakSampler?.Complete != true) return;
        previewPeakSampler = null;
        previewPeakCancelled = false;
    }
}
