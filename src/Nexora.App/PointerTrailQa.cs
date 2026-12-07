using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Nexora.Core;

namespace Nexora.App;

internal static class PointerTrailQa
{
    internal static async Task VerifyHostedAsync(string profile)
    {
        if (!DockProcessQa.IsHostedWindowsRunner)
            throw new InvalidOperationException("The live pointer check requires hosted CI.");
        int original = PointerTrailNative.Read() ?? throw new InvalidOperationException("No pointer setting available.");
        var preview = PointerTrailNative.Open(profile);
        var completion = new TaskCompletionSource<PointerTrailResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new PointerPreviewTimer(() => completion.TrySetResult(preview.Restore()));
        try
        {
            if (preview.Begin() != PointerTrailResult.Active || PointerTrailNative.Read() != PointerTrailPreview.PreviewValue)
                throw new InvalidOperationException("No native pointer preview.");
            var stopwatch = Stopwatch.StartNew();
            timer.Start();
            await Task.Delay(TimeSpan.FromSeconds(1));
            if (completion.Task.IsCompleted || PointerTrailNative.Read() != PointerTrailPreview.PreviewValue)
                throw new InvalidOperationException("The preview ended before its timer.");
            var result = await completion.Task.WaitAsync(TimeSpan.FromSeconds(16));
            if (stopwatch.Elapsed < PointerPreviewTimer.Duration - TimeSpan.FromMilliseconds(150) ||
                timer.IsActive || result != PointerTrailResult.Restored ||
                PointerTrailNative.Read() is not { } current ||
                (current != original && !(current is 0 or 1 && original is 0 or 1)))
                throw new InvalidOperationException("Native pointer setting did not restore after the actual timer.");
        }
        finally
        {
            timer.Stop();
            _ = PointerTrailNative.Open(profile).Restore();
        }
    }
}
