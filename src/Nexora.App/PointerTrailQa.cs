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
        await VerifyRetryPolicyAsync();
        int original = PointerTrailNative.Read() ?? throw new InvalidOperationException("No pointer setting available.");
        var preview = PointerTrailNative.Open(profile);
        var completion = new TaskCompletionSource<PointerTrailResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        var retry = new PointerRestoreRetry(
            () => ++attempts == 1 ? PointerTrailResult.Unavailable : preview.Restore(),
            () => { },
            result => completion.TrySetResult(result));
        var timer = new PointerPreviewTimer(retry.Start);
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
                timer.IsActive || retry.IsPending || attempts != 2 || result != PointerTrailResult.Restored ||
                PointerTrailNative.Read() is not { } current ||
                (current != original && !(current is 0 or 1 && original is 0 or 1)))
                throw new InvalidOperationException("Native pointer setting did not restore after the actual timer.");
        }
        finally
        {
            timer.Stop();
            retry.Cancel();
            _ = PointerTrailNative.Open(profile).Restore();
        }
    }
    private static async Task VerifyRetryPolicyAsync()
    {
        var complete = new TaskCompletionSource<PointerTrailResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int failedAttempts = 0, pending = 0;
        var exhausted = new PointerRestoreRetry(() => { failedAttempts++; return PointerTrailResult.Unavailable; },
            () => pending++, result => complete.TrySetResult(result), TimeSpan.FromMilliseconds(35));
        exhausted.Start();
        if (await complete.Task.WaitAsync(TimeSpan.FromSeconds(4)) != PointerTrailResult.Unavailable || exhausted.IsPending ||
            failedAttempts != PointerRestoreRetry.MaximumAttempts || pending != PointerRestoreRetry.MaximumAttempts - 1)
            throw new InvalidOperationException("Pointer recovery retries were not bounded.");

        PointerTrailResult? terminal = null;
        int outsideAttempts = 0;
        var outside = new PointerRestoreRetry(() => { outsideAttempts++; return PointerTrailResult.ExternalChange; },
            () => throw new InvalidOperationException("Outside change must not be retried."), result => terminal = result);
        outside.Start();
        if (outsideAttempts != 1 || terminal != PointerTrailResult.ExternalChange || outside.IsPending)
            throw new InvalidOperationException("External pointer changes were not respected.");

        int canceledAttempts = 0;
        var canceled = new PointerRestoreRetry(() => { canceledAttempts++; return PointerTrailResult.Unavailable; },
            () => { }, _ => throw new InvalidOperationException("Canceled recovery must not complete."), TimeSpan.FromMilliseconds(35));
        canceled.Start();
        canceled.Cancel();
        await Task.Delay(170);
        if (canceledAttempts != 1 || canceled.IsPending)
            throw new InvalidOperationException("Pending pointer recovery could not be canceled.");
    }
}
