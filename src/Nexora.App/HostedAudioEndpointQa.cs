using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;

namespace Nexora.App;

public partial class App
{
    // Called only by the GitHub-hosted Windows motion route. Never reads or plays user audio.
    private static async Task<string> RunHostedAudioEndpointQaAsync(string directory)
    {
        if (!await Task.Run(PlaybackPeakSampler.HasDefaultRenderMeter)) return "effects_endpoint_unavailable";
        string tone = Path.Combine(directory, "synthetic-tone.wav");
        var sampler = new PlaybackPeakSampler();
        var player = new MediaPlayer { Volume = 0.3 };
        bool created = false;
        try
        {
            await Task.Delay(320);
            if (sampler.Peak > 0.01f) return "effects_endpoint_not_quiet";

            using (var stream = new FileStream(tone, FileMode.CreateNew))
            {
                created = true;
                using var writer = new BinaryWriter(stream);
                const int rate = 16000, frames = 2 * rate;
                writer.Write("RIFF"u8); writer.Write(36 + frames * 2);
                writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1);
                writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2);
                writer.Write((short)2); writer.Write((short)16);
                writer.Write("data"u8); writer.Write(frames * 2);
                for (int i = 0; i < frames; i++)
                {
                    double gain = Math.Clamp(Math.Min(i, frames - 1 - i) / 160d, 0, 1);
                    writer.Write((short)(gain * 8191 * Math.Sin(2 * Math.PI * 440 * i / rate)));
                }
            }

            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.MediaOpened += (_, _) => opened.TrySetResult(true);
            player.MediaFailed += (_, _) => opened.TrySetResult(false);
            player.Open(new Uri(tone, UriKind.Absolute));
            if (!await opened.Task.WaitAsync(TimeSpan.FromSeconds(4)))
                throw new InvalidOperationException("The generated WAV could not be opened.");
            player.Play();
            if (!await PollAsync(() => sampler.Peak > 0.03f, 2300))
                throw new InvalidOperationException("The render meter did not see the generated signal.");
            player.Stop();
            if (!await PollAsync(() => sampler.Peak < 0.01f, 1400))
                throw new InvalidOperationException("The render meter did not return to silence after stop.");
            sampler.Cancel();
            if (!await PollAsync(() => sampler.Complete && sampler.Peak == 0, 800))
                throw new InvalidOperationException("The render meter did not release and zero its sample.");
            return "effects_endpoint_verified";
        }
        finally
        {
            player.Close();
            sampler.Cancel();
            if (created) File.Delete(tone);
        }
    }

    private static async Task<bool> PollAsync(Func<bool> predicate, int milliseconds)
    {
        long until = Environment.TickCount64 + milliseconds;
        while (!predicate() && Environment.TickCount64 < until) await Task.Delay(35);
        return predicate();
    }
}
