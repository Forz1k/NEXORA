using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Generated dedicated silent, two-color fixture, not user media.
    private const string WallpaperQaVideoSha256 = "2eda72fd62a3d7e2718037964024286eaf1207792665fc74de9d65a7f36fbb52";
    private const string WallpaperQaVideoBase64 =
        "AAAAIGZ0eXBpc29tAAACAGlzb21pc28yYXZjMW1wNDEAAAWXbW9vdgAAAGxtdmhkAAAAAAAAAAAAAAAAAAAD6AAAB9AAAQAAAQAA" +
        "AAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAA" +
        "BMJ0cmFrAAAAXHRraGQAAAADAAAAAAAAAAAAAAABAAAAAAAAB9AAAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAA" +
        "AAAAAAAAAAAAAABAAAAAAUAAAAC0AAAAAAAkZWR0cwAAABxlbHN0AAAAAAAAAAEAAAfQAAAEAAABAAAAAAQ6bWRpYQAAACBtZGhk" +
        "AAAAAAAAAAAAAAAAAAAyAAAAZABVxAAAAAAALWhkbHIAAAAAAAAAAHZpZGUAAAAAAAAAAAAAAABWaWRlb0hhbmRsZXIAAAAD5W1p" +
        "bmYAAAAUdm1oZAAAAAEAAAAAAAAAAAAAACRkaW5mAAAAHGRyZWYAAAAAAAAAAQAAAAx1cmwgAAAAAQAAA6VzdGJsAAAAwXN0c2QA" +
        "AAAAAAAAAQAAALFhdmMxAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAUAAtABIAAAASAAAAAAAAAABFUxhdmM2MS4xOS4xMDEgbGli" +
        "eDI2NAAAAAAAAAAAAAAAGP//AAAAN2F2Y0MBZAAM/+EAGmdkAAys2UFBn58BEAAAAwAQAAADAyDxQplgAQAGaOvjyyLA/fj4AAAA" +
        "ABBwYXNwAAAAAQAAAAEAAAAUYnRydAAAAAAAABrYAAAAAAAAABhzdHRzAAAAAAAAAAEAAAAyAAACAAAAABhzdHNzAAAAAAAAAAIA" +
        "AAABAAAAGgAAAaBjdHRzAAAAAAAAADIAAAABAAAEAAAAAAEAAAoAAAAAAQAABAAAAAABAAAAAAAAAAEAAAIAAAAAAQAACgAAAAAB" +
        "AAAEAAAAAAEAAAAAAAAAAQAAAgAAAAABAAAKAAAAAAEAAAQAAAAAAQAAAAAAAAABAAACAAAAAAEAAAoAAAAAAQAABAAAAAABAAAA" +
        "AAAAAAEAAAIAAAAAAQAACgAAAAABAAAEAAAAAAEAAAAAAAAAAQAAAgAAAAABAAAKAAAAAAEAAAQAAAAAAQAAAAAAAAABAAACAAAA" +
        "AAEAAAQAAAAAAQAACgAAAAABAAAEAAAAAAEAAAAAAAAAAQAAAgAAAAABAAAKAAAAAAEAAAQAAAAAAQAAAAAAAAABAAACAAAAAAEA" +
        "AAoAAAAAAQAABAAAAAABAAAAAAAAAAEAAAIAAAAAAQAACgAAAAABAAAEAAAAAAEAAAAAAAAAAQAAAgAAAAABAAAKAAAAAAEAAAQA" +
        "AAAAAQAAAAAAAAABAAACAAAAAAEAAAoAAAAAAQAABAAAAAABAAAAAAAAAAEAAAIAAAAAHHN0c2MAAAAAAAAAAQAAAAEAAAAyAAAA" +
        "AQAAANxzdHN6AAAAAAAAAAAAAAAyAAADOQAAACMAAAANAAAADQAAAA0AAAAWAAAADwAAAA0AAAANAAAAFgAAAA8AAAANAAAADQAA" +
        "ABYAAAAPAAAADQAAAA0AAAAWAAAADwAAAA0AAAANAAAAFgAAAA8AAAANAAAADQAAAIYAAAAQAAAADQAAAA0AAAANAAAAFgAAAA8A" +
        "AAANAAAADQAAABYAAAAPAAAADQAAAA0AAAAWAAAADwAAAA0AAAANAAAAFgAAAA8AAAANAAAADQAAABYAAAAPAAAADQAAAA0AAAAU" +
        "c3RjbwAAAAAAAAABAAAFxwAAAGF1ZHRhAAAAWW1ldGEAAAAAAAAAIWhkbHIAAAAAAAAAAG1kaXJhcHBsAAAAAAAAAAAAAAAALGls" +
        "c3QAAAAkqXRvbwAAABxkYXRhAAAAAQAAAABMYXZmNjEuNy4xMDMAAAAIZnJlZQAABr5tZGF0AAACrAYF//+o3EXpvebZSLeWLNgg" +
        "2SPu73gyNjQgLSBjb3JlIDE2NCByMzEwOCAzMWUxOWY5IC0gSC4yNjQvTVBFRy00IEFWQyBjb2RlYyAtIENvcHlsZWZ0IDIwMDMt" +
        "MjAyMyAtIGh0dHA6Ly93d3cudmlkZW9sYW4ub3JnL3gyNjQuaHRtbCAtIG9wdGlvbnM6IGNhYmFjPTEgcmVmPTMgZGVibG9jaz0x" +
        "OjA6MCBhbmFseXNlPTB4MzoweDExMyBtZT1oZXggc3VibWU9NyBwc3k9MSBwc3lfcmQ9MS4wMDowLjAwIG1peGVkX3JlZj0xIG1l" +
        "X3JhbmdlPTE2IGNocm9tYV9tZT0xIHRyZWxsaXM9MSA4eDhkY3Q9MSBjcW09MCBkZWFkem9uZT0yMSwxMSBmYXN0X3Bza2lwPTEg" +
        "Y2hyb21hX3FwX29mZnNldD0tMiB0aHJlYWRzPTYgbG9va2FoZWFkX3RocmVhZHM9MSBzbGljZWRfdGhyZWFkcz0wIG5yPTAgZGVj" +
        "aW1hdGU9MSBpbnRlcmxhY2VkPTAgYmx1cmF5X2NvbXBhdD0wIGNvbnN0cmFpbmVkX2ludHJhPTAgYmZyYW1lcz0zIGJfcHlyYW1p" +
        "ZD0yIGJfYWRhcHQ9MSBiX2JpYXM9MCBkaXJlY3Q9MSB3ZWlnaHRiPTEgb3Blbl9nb3A9MCB3ZWlnaHRwPTIga2V5aW50PTI1IGtl" +
        "eWludF9taW49MiBzY2VuZWN1dD00MCBpbnRyYV9yZWZyZXNoPTAgcmNfbG9va2FoZWFkPTI1IHJjPWNyZiBtYnRyZWU9MSBjcmY9" +
        "MjMuMCBxY29tcD0wLjYwIHFwbWluPTAgcXBtYXg9NjkgcXBzdGVwPTQgaXBfcmF0aW89MS40MCBhcT0xOjEuMDAAgAAAAIVliIQA" +
        "O//+46v4FNbq2HLe0iVTtGNPzxSXbPITNxyv/gd9NWAALGGW9CnGTJVG0AEv1/zSzAHRP/gua+a69u8Xo/jFfJKcGVROAEoSrwcY" +
        "cBcLliq4EK1HWWNo/nYLfA/6X9d8C7rG2TJ26b4RzJ62FBxeevkke/sXKJhPz4DMn/dHMTrhAAAAH0GaJGxDv/6plgMiXwgDbZdh" +
        "rV7X10GmFRJhTZ2pZlQAAAAJQZ5CeIX/AAJvAAAACQGeYXRCvwADUgAAAAkBnmNqQr8AA1MAAAASQZpoSahBaJlMCHf//qmWAAIH" +
        "AAAAC0GehkURLC//AAJvAAAACQGepXRCvwADUwAAAAkBnqdqQr8AA1IAAAASQZqsSahBbJlMCHf//qmWAAIGAAAAC0GeykUVLC//" +
        "AAJvAAAACQGe6XRCvwADUgAAAAkBnutqQr8AA1IAAAASQZrwSahBbJlMCHf//qmWAAIHAAAAC0GfDkUVLC//AAJvAAAACQGfLXRC" +
        "vwADUwAAAAkBny9qQr8AA1IAAAASQZs0SahBbJlMCHf//qmWAAIGAAAAC0GfUkUVLC//AAJvAAAACQGfcXRCvwADUgAAAAkBn3Nq" +
        "Qr8AA1IAAAASQZt4SahBbJlMCHf//qmWAAIHAAAAC0GflkUVLC//AAJuAAAACQGftXRCvwADUwAAAAkBn7dqQr8AA1MAAACCZYiC" +
        "AAR//ufj/ApszJHEUBjta1tdyoujXh1cYhTyC6Mxkf19QAF7xKsX1bfTg8l/gUlT/oHwAHRn/gurH2rJuCF34v3c3bSgzecjUAZ8" +
        "KZdUQMrPB/KuXXYixzNwUn704H/lf436To2jA+7BjhrVOK4ce37AeIg+IkzajWdYEmxUuAAAAAxBmiRsQ7/+qZYAAgcAAAAJQZ5C" +
        "eIV/AANSAAAACQGeYXRCvwADUwAAAAkBnmNqQr8AA1MAAAASQZpoSahBaJlMCHf//qmWAAIGAAAAC0GehkURLC//AAJuAAAACQGe" +
        "pXRCvwADUwAAAAkBnqdqQr8AA1IAAAASQZqsSahBbJlMCHf//qmWAAIHAAAAC0GeykUVLC//AAJuAAAACQGe6XRCvwADUwAAAAkB" +
        "nutqQr8AA1MAAAASQZrwSahBbJlMCG///qeEAAP9AAAAC0GfDkUVLC//AAJvAAAACQGfLXRCvwADUgAAAAkBny9qQr8AA1IAAAAS" +
        "QZs0SahBbJlMCGf//p4QAA+ZAAAAC0GfUkUVLC//AAJuAAAACQGfcXRCvwADUgAAAAkBn3NqQr8AA1MAAAASQZt4SahBbJlMCFf/" +
        "/jhAAD0hAAAAC0GflkUVLC//AAJvAAAACQGftXRCvwADUgAAAAkBn7dqQr8AA1I=";

    private static Mp4PreviewSource VerifiedWallpaperVideoFixture()
    {
        byte[] source = Convert.FromBase64String(WallpaperQaVideoBase64);
        if (!Convert.ToHexString(SHA256.HashData(source)).Equals(WallpaperQaVideoSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The built-in fixture digest does not match.");
        var clip = Mp4PreviewProbe.Parse(source);
        if (clip.Width != 320 || clip.Height != 180 || clip.Seconds is <= 1.8 or >= 2.2 ||
            clip.AverageFps is <= 24 or >= 26)
            throw new InvalidDataException("The built-in silent fixture has unexpected metadata.");
        return clip;
    }

    internal async Task VerifyWallpaperVideoQaAsync(string directory, Func<bool> guard)
    {
        var clip = VerifiedWallpaperVideoFixture();
        WallpaperNav.IsChecked = true;
        if (!WallpaperPage.IsVisible || WallpaperApply.IsEnabled || !guard()) throw new InvalidOperationException();
        videoTemporary = Mp4PreviewCache.Create(directory, clip);
        string copy = videoTemporary;
        try
        {
            AttachVideo(copy);
            var media = videoPreview ?? throw new InvalidOperationException("The preview could not attach.");
            bool opened = false, ended = false, failed = false, advanced = false;
            media.MediaOpened += (_, _) => opened = media.NaturalVideoWidth == 320 && media.NaturalVideoHeight == 180 &&
                media.NaturalDuration.HasTimeSpan && media.NaturalDuration.TimeSpan.TotalSeconds is > 1.8 and < 2.2;
            media.MediaEnded += (_, _) => ended = true;
            media.MediaFailed += (_, _) => failed = true;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            // The test invokes the existing decoder, not the disabled protected-mode Play command.
            // A muted, signed-off fixture alone is accepted, and the window must remain non-activating.
            media.Play();
            while (!ended && !failed && watch.Elapsed < TimeSpan.FromSeconds(10))
            {
                if (!guard()) throw new InvalidOperationException("The secondary preview moved or activated.");
                if (opened && media.Position > TimeSpan.FromMilliseconds(100)) advanced = true;
                await Task.Delay(50);
            }
            if (!opened || !advanced || !ended || failed || !guard())
                throw new InvalidOperationException("The native decoder did not complete the known clip.");
        }
        finally { ClearVideo(); }
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (File.Exists(copy) && limit.Elapsed < TimeSpan.FromSeconds(2))
        {
            await Task.Delay(100);
            if (!guard()) throw new InvalidOperationException();
            RemoveVideoCopy(copy);
        }
        string cache = Path.GetDirectoryName(copy)!;
        if (File.Exists(copy) || (Directory.Exists(cache) && Directory.EnumerateFileSystemEntries(cache).Any()))
            throw new IOException("The temporary decoder copy was not removed.");
        if (Directory.Exists(cache)) Directory.Delete(cache, recursive: false);
    }
}
