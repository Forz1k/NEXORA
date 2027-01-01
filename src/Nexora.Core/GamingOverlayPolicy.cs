namespace Nexora.Core;

// Read-only decision. No windows, registrations, work-area changes, monitor switching, user paths or persisted policy.
internal enum GamingOverlayMode { Adaptive, Always, HotkeyOnly, SecondaryMonitor, Hidden }
internal enum GamingOverlayAction { Ordinary, AllowPrivateLane, SuppressForSession, Unavailable }
internal enum GamingOverlayReason { NoVerifiedForeground, UnknownGeometry, ScreenCovered, GlobalSuppression,
    ExplicitHidden, SafeWindow, HotkeyNotQualified, AwaitExplicitHotkey, SecondaryNotQualified, UnsupportedMode }
internal enum GamingScreenFootprint { Unknown, Windowed, CoversMonitor }
internal readonly record struct GamingScreenRect(int Left,int Top,int Right,int Bottom)
{
    internal bool Valid=>Right>Left && Bottom>Top && (long)Right-Left<=131072 && (long)Bottom-Top<=131072;
}
// All rectangles must be in the same PMv2 screen-pixel coordinates. Supply the actual monitor, not its work area.
// If the client OR visible window bounds cover this output treat it conservatively; geometry does not prove exclusive DX.
internal static class GamingScreenFootprints
{
    internal static GamingScreenFootprint Classify(GamingScreenRect? window,GamingScreenRect? client,
        GamingScreenRect? display,bool sameCoordinates,bool foregroundWindowVerified)
    {
        if(!sameCoordinates || !foregroundWindowVerified || window is not {Valid:true} w || client is not {Valid:true} c ||
            display is not {Valid:true} m)return GamingScreenFootprint.Unknown;
        static bool Intersects(GamingScreenRect a,GamingScreenRect b)=>a.Left<b.Right && a.Right>b.Left && a.Top<b.Bottom && a.Bottom>b.Top;
        static bool Covers(GamingScreenRect a,GamingScreenRect b)=>a.Left<=b.Left && a.Top<=b.Top && a.Right>=b.Right && a.Bottom>=b.Bottom;
        if(!Intersects(w,c) || !Intersects(w,m) || !Intersects(c,m))return GamingScreenFootprint.Unknown;
        return Covers(w,m)||Covers(c,m)?GamingScreenFootprint.CoversMonitor:GamingScreenFootprint.Windowed;
    }
}
internal readonly record struct GamingOverlayRequest(GamingOverlayMode Mode,bool SessionGranted,
    bool UniqueFreshGeneration,GameFocusState Focus,GamingScreenFootprint GameFootprint,bool GlobalWindowSuppressed,
    bool HotkeyRegisteredWithoutConflict,bool ExplicitHotkeyReveal,bool SecondaryTargetQualified);
// SecondaryTargetQualified means a specifically chosen separate output and an independent owned, no-activate route
// were both verified (not simply 'Windows lists 2 monitors'). ExplicitHotkeyReveal is bounded, in-memory and user-owned.
internal readonly record struct GamingOverlayDecision(GamingOverlayAction Action,GamingOverlayReason Reason);
internal static class GamingOverlayPolicy
{
    internal static GamingOverlayDecision Evaluate(GamingOverlayRequest r)
    {
        if(!r.SessionGranted || !r.UniqueFreshGeneration || r.Focus!=GameFocusState.Foreground)
            return new(GamingOverlayAction.Ordinary,GamingOverlayReason.NoVerifiedForeground);
        if(r.Mode==GamingOverlayMode.Hidden)return new(GamingOverlayAction.SuppressForSession,GamingOverlayReason.ExplicitHidden);
        if(!Enum.IsDefined(r.Mode))return new(GamingOverlayAction.Unavailable,GamingOverlayReason.UnsupportedMode);
        if(r.Mode==GamingOverlayMode.SecondaryMonitor && !r.SecondaryTargetQualified)
            return new(GamingOverlayAction.Unavailable,GamingOverlayReason.SecondaryNotQualified);
        if(r.Mode==GamingOverlayMode.HotkeyOnly && !r.HotkeyRegisteredWithoutConflict)
            return new(GamingOverlayAction.Unavailable,GamingOverlayReason.HotkeyNotQualified);
        if(r.GlobalWindowSuppressed)return new(GamingOverlayAction.SuppressForSession,GamingOverlayReason.GlobalSuppression);
        if(r.GameFootprint is not (GamingScreenFootprint.Windowed or GamingScreenFootprint.CoversMonitor))
            return new(GamingOverlayAction.SuppressForSession,GamingOverlayReason.UnknownGeometry);
        if(r.GameFootprint==GamingScreenFootprint.CoversMonitor && r.Mode!=GamingOverlayMode.SecondaryMonitor)
            return new(GamingOverlayAction.SuppressForSession,GamingOverlayReason.ScreenCovered);
        if(r.Mode==GamingOverlayMode.HotkeyOnly && !r.ExplicitHotkeyReveal)
            return new(GamingOverlayAction.SuppressForSession,GamingOverlayReason.AwaitExplicitHotkey);
        return new(GamingOverlayAction.AllowPrivateLane,GamingOverlayReason.SafeWindow);
    }
}
