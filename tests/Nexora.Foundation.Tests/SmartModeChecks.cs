using Nexora.Core;

internal static class SmartModeChecks
{
    private static readonly Preferences Before = new(){Theme="Dark",Accent="#7755AA",ReduceMotion=false};
    private static readonly ModePreviewRule Night=new("night",ModeTrigger.LocalTime,50,new(22,0),new(6,0));
    private static readonly ModePreviewRule Work=new("work",ModeTrigger.OnBattery,90);
    internal static readonly (string Name,Action<string> Run)[] All = [
        ("Smart Modes accepts only bounded typed time and battery rules",_=>Rules()),
        ("Smart Modes deterministically chooses exact rule across midnight and overlapping priorities",_=>Winner()),
        ("Smart Modes fails closed on unknown observations and profile/lifecycle conflict without replay",_=>Revocation()),
        ("Smart Modes overlay never changes saved appearance or relaxes reduced motion",_=>Appearance())
    ];
    private static void Require(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);}
    private static void Rules()
    {
        Require(SmartModeSession.Create([Night,Work],Before) is { HasBattery:true,HasTime:true },"valid rules rejected");
        Require(SmartModeSession.Create([],Before) is null && SmartModeSession.Create([Night,Night],Before) is null &&
            SmartModeSession.Create(Enumerable.Range(0,9).Select(i=>Night with {Priority=i}).ToArray(),Before) is null,"invalid rule count/duplicate accepted");
        foreach(var bad in new[]{Night with {ProfileId="launch-shell"},Night with {Priority=-1},Night with {Priority=101},
            Night with {EndsAt=Night.StartsAt},Night with {StartsAt=new TimeOnly(1,2,3)},Night with {StartsAt=null},
            Work with {EndsAt=new TimeOnly(6,0)},new ModePreviewRule("games",ModeTrigger.Fullscreen,90),Night with {Trigger=(ModeTrigger)99}})
            Require(!SmartModeSession.ValidRule(bad)&&SmartModeSession.Create([bad],Before) is null,"invalid typed rule accepted");
    }
    private static void Winner()
    {
        var game=Night with {ProfileId="games",Priority=90};
        var session=SmartModeSession.Create([Work,Night,game],Before)!;
        var first=session.Evaluate(new(null,true,new TimeOnly(23,0)),Before,true,true);
        Require(first is {State:SmartModeState.Overlay,Winner:var winner}&&winner==game,"priority tie not ordinal/stable");
        Require(session.Evaluate(new(null,true,new TimeOnly(5,59)),Before,true,true).Winner==game,"midnight interval failed");
        Require(session.Evaluate(new(null,true,new TimeOnly(6,0)),Before,true,true).Winner==Work,"exclusive end or battery priority failed");
        Require(session.Evaluate(new(null,false,new TimeOnly(6,0)),Before,true,true).State==SmartModeState.Waiting&&session.Running,"known false/no match not waiting");
        var overlapping=game with {StartsAt=new(21,0)};
        var a=SmartModeSession.Create([game,overlapping],Before)!;
        var b=SmartModeSession.Create([overlapping,game],Before)!;
        Require(a.Evaluate(new(null,null,new TimeOnly(23,0)),Before,true,true).Winner==overlapping&&b.Evaluate(new(null,null,new TimeOnly(23,0)),Before,true,true).Winner==overlapping,"same profile tie depended on insertion order");
    }
    private static void Revocation()
    {
        var unknown=SmartModeSession.Create([Night,Work],Before)!;
        Require(unknown.Evaluate(new(null,null,new TimeOnly(23,0)),Before,true,true).State==SmartModeState.Unavailable&&!unknown.Running,"unknown could choose a lower-priority rule");
        Require(unknown.Evaluate(new(null,true,new TimeOnly(23,0)),Before,true,true).State==SmartModeState.Stopped,"unavailable silently restarted");
        var clock=SmartModeSession.Create([Night],Before)!;
        Require(clock.Evaluate(new(null,null,null),Before,true,true).State==SmartModeState.Unavailable,"missing clock guessed");
        var external=SmartModeSession.Create([Night],Before)!;
        Require(external.Evaluate(new(null,null,new TimeOnly(23,0)),Before,false,true).State==SmartModeState.Conflict&&!external.Running,"external conflict ignored");
        var local=SmartModeSession.Create([Night],Before)!;
        Require(local.Evaluate(new(null,null,new TimeOnly(23,0)),Before with {Accent="#123456"},true,true).State==SmartModeState.Conflict,"manual changed prefs ignored");
        var hidden=SmartModeSession.Create([Night],Before)!;
        Require(hidden.Evaluate(new(null,null,new TimeOnly(23,0)),Before,true,false).State==SmartModeState.Stopped&&!hidden.Running&&
            hidden.Evaluate(new(null,null,new TimeOnly(23,0)),Before,true,true).State==SmartModeState.Stopped,"lifecycle silently restarted");
    }
    private static void Appearance()
    {
        var night=SmartModeSession.Create([Night],Before)!;
        var result=night.Evaluate(new(null,null,new TimeOnly(23,0)),Before,true,true);
        Require(result.Appearance is {Theme:"Dark",Accent:"#F2B574",ReduceMotion:true}&&Before==new Preferences{Theme="Dark",Accent="#7755AA",ReduceMotion=false},"overlay mutated baseline or failed reduction");
        var reduced=Before with {ReduceMotion=true};
        var music=SmartModeSession.Create([Night with {ProfileId="music"}],reduced)!;
        Require(music.Evaluate(new(null,null,new TimeOnly(23,0)),reduced,true,true).Appearance is {Theme:"System",Accent:"#79E2CC",ReduceMotion:true},"automation relaxed saved accessibility");
        Require(music.Evaluate(new(null,null,new TimeOnly(12,0)),reduced,true,true).Appearance is null,"no match retains overlay");
        music.Stop();Require(music.Evaluate(new(null,null,new TimeOnly(23,0)),reduced,true,true).Appearance is null,"manual stop replayed");
    }
}
