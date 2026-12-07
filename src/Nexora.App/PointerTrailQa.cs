using System;
using Nexora.Core;

namespace Nexora.App;

internal static class PointerTrailQa
{
    internal static void VerifyHosted(string profile)
    {
        if (!DockProcessQa.IsHostedWindowsRunner)
            throw new InvalidOperationException("The live pointer check requires hosted CI.");
        int original = PointerTrailNative.Read() ?? throw new InvalidOperationException("No pointer setting available.");
        var preview = PointerTrailNative.Open(profile);
        try
        {
            if (preview.Begin() != PointerTrailResult.Active || PointerTrailNative.Read() != PointerTrailPreview.PreviewValue)
                throw new InvalidOperationException("No native pointer preview.");
            var reopened = PointerTrailNative.Open(profile);
            if (reopened.Restore() != PointerTrailResult.Restored || PointerTrailNative.Read() is not { } current ||
                (current != original && !(current is 0 or 1 && original is 0 or 1)))
                throw new InvalidOperationException("Native pointer setting did not restore.");
        }
        finally { _ = PointerTrailNative.Open(profile).Restore(); }
    }
}
