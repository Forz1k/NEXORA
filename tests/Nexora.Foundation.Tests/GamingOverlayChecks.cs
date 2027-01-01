using Nexora.Core;
internal static class GamingOverlayChecks
{
    internal static void Run(){
        static void Check(bool v,string name){if(!v)throw new Exception("overlay-policy: "+name);}
        GamingScreenRect m=new(-2560,-120,0,1320),normal=new(-2400,-20,-240,990),maxWork=new(-2560,-120,0,1270);
        GamingScreenRect off=new(14,20,1290,900);
        GamingScreenFootprint Foot(GamingScreenRect? w,GamingScreenRect? c,bool pixels=true,bool trusted=true)=>
            GamingScreenFootprints.Classify(w,c,m,pixels,trusted);
        Check(Foot(normal,normal)==GamingScreenFootprint.Windowed,"negative origin mixed-monitor pixels");
        Check(Foot(m,m)==GamingScreenFootprint.CoversMonitor &&
              Foot(new(-2566,-128,5,1328),m)==GamingScreenFootprint.CoversMonitor,"client or overscan covers output");
        Check(Foot(maxWork,maxWork)==GamingScreenFootprint.Windowed,"work area maximized ≠ exclusive");
        Check(Foot(null,normal)==GamingScreenFootprint.Unknown && Foot(normal,off)==GamingScreenFootprint.Unknown &&
              Foot(off,off)==GamingScreenFootprint.Unknown && Foot(normal,normal,false)==GamingScreenFootprint.Unknown &&
              Foot(normal,normal,true,false)==GamingScreenFootprint.Unknown,"untrusted geometry never guessed");
        Check(GamingHudPreference.Valid(0,0)&&GamingHudPreference.Valid(1,1)&&GamingHudPreference.Valid(1,3)&&GamingHudPreference.Valid(2,0)&&!GamingHudPreference.Valid(2,3)&&!GamingHudPreference.Valid(1,0)&&!GamingHudPreference.Valid(3,0),"only qualified profile preferences");
        var hidden=GamingHudPreference.Suppress(9,31415);Check(hidden.Length==24&&hidden[4]==7&&hidden[5]==2&&hidden[6]==0&&hidden[7]==0&&BitConverter.ToUInt64(hidden,8)==9&&BitConverter.ToUInt64(hidden,16)==31415,"strict numeric own-window suppression TTL");
        var r=new GamingOverlayRequest(GamingOverlayMode.Adaptive,true,true,GameFocusState.Foreground,GamingScreenFootprint.Windowed,false,false,false,false);
        GamingOverlayDecision D(GamingOverlayRequest value)=>GamingOverlayPolicy.Evaluate(value);
        foreach(var mode in Enum.GetValues<GamingOverlayMode>()){
            var x=r with{Mode=mode,HotkeyRegisteredWithoutConflict=true,ExplicitHotkeyReveal=true,SecondaryTargetQualified=true};
            Check(D(x with{Focus=GameFocusState.Background}).Action==GamingOverlayAction.Ordinary &&
                D(x with{SessionGranted=false}).Action==GamingOverlayAction.Ordinary && D(x with{UniqueFreshGeneration=false}).Action==GamingOverlayAction.Ordinary,
                "Alt+Tab, loss or revoke restore ordinary state; no session engine side effect");
            Check(D(x with{GlobalWindowSuppressed=true}).Action==GamingOverlayAction.SuppressForSession &&
                D(x with{GameFootprint=GamingScreenFootprint.Unknown}).Action==GamingOverlayAction.SuppressForSession,"cannot override external guard");
        }
        Check(D(r).Action==GamingOverlayAction.AllowPrivateLane && D(r with{Mode=GamingOverlayMode.Always}).Action==GamingOverlayAction.AllowPrivateLane,"windowed allowed");
        foreach(var mode in new[]{GamingOverlayMode.Always,GamingOverlayMode.Adaptive,GamingOverlayMode.HotkeyOnly})
            Check(D(r with{Mode=mode,GameFootprint=GamingScreenFootprint.CoversMonitor,HotkeyRegisteredWithoutConflict=true,ExplicitHotkeyReveal=true}).Reason==GamingOverlayReason.ScreenCovered,
                "never force fullscreen or label it exclusive");
        Check(D(r with{Mode=GamingOverlayMode.SecondaryMonitor}).Reason==GamingOverlayReason.SecondaryNotQualified &&
            D(r with{Mode=GamingOverlayMode.HotkeyOnly,ExplicitHotkeyReveal=true}).Reason==GamingOverlayReason.HotkeyNotQualified,"missing capability explicitly unavailable");
        Check(D(r with{Mode=GamingOverlayMode.HotkeyOnly,HotkeyRegisteredWithoutConflict=true}).Reason==GamingOverlayReason.AwaitExplicitHotkey,
            "no auto-opening on registration");
        Check(D(r with{Mode=GamingOverlayMode.SecondaryMonitor,SecondaryTargetQualified=true,GameFootprint=GamingScreenFootprint.CoversMonitor}).Action==GamingOverlayAction.AllowPrivateLane,"separate independently qualified output");
        Check(D(r with{Mode=(GamingOverlayMode)999}).Action==GamingOverlayAction.Unavailable,"unsupported");
    }
}
