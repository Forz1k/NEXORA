using System;

namespace Nexora.Core;

// Tested selection rules for classic Explorer. "Below" is the observed Z order,
// not a guess based on an HWND value, enumeration count or window title.
internal enum WallpaperLayerState
{
    Ready, UnsupportedBuild, NonInteractive, DisplayUnavailable, ShellUnavailable,
    UnknownShell, RaisedDesktop, IconRootMissing, IconRootAmbiguous, TopologyChanged,
    NoLowerWorkerW, ForeignWorkerW, HiddenWorkerW, UnsafeWorkerW, OccupiedWorkerW,
    MonitorOutsideWorkerW, MultipleWorkerW, EnumerationLimit
}

internal static class WallpaperLayerPolicy
{
    internal const int CandidateLimit = 12;

    internal static WallpaperLayerState Select(ReadOnlySpan<WallpaperLayerState> candidates, out int index)
    {
        index = -1;
        if (candidates.IsEmpty) return WallpaperLayerState.NoLowerWorkerW;
        if (candidates.Length > CandidateLimit) return WallpaperLayerState.EnumerationLimit;

        // A visible Explorer candidate on another desktop area may be irrelevant.
        // Never skip an unknown, foreign or occupied candidate to get a "success".
        WallpaperLayerState absent = candidates[0];
        WallpaperLayerState? blocker = null;
        for (int i = 0; i < candidates.Length; i++)
        {
            switch (candidates[i])
            {
                case WallpaperLayerState.HiddenWorkerW or WallpaperLayerState.MonitorOutsideWorkerW:
                    continue;
                case WallpaperLayerState.Ready:
                    if (index >= 0) { index = -1; return WallpaperLayerState.MultipleWorkerW; }
                    index = i;
                    break;
                default:
                    blocker ??= candidates[i];
                    break;
            }
        }
        if (blocker is { } blocked) { index = -1; return blocked; }
        return index >= 0 ? WallpaperLayerState.Ready : absent;
    }

    internal static bool MayRequest(WallpaperLayerState state, string iconRootKind) =>
        state == WallpaperLayerState.NoLowerWorkerW && iconRootKind == "Progman";
}
