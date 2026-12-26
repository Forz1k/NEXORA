using Nexora.AuroraActionRouterV2;
using Nexora.Core;

var games = new ActionRequest(2, Capability.PreviewGamingAppearance);
var eco = new ActionRequest(2, Capability.PreviewEcoWallpaperLimits);
var cases = new (string Name, Action Run)[] {
    ("Never authorized by default", () => {
        var s = Session(); Equal(Outcome.NotAuthorized, s.Execute(games, null, default).Outcome);
    }),
    ("Wrong protocol version", () => {
        var s = Session(); Equal(Outcome.IncompatibleVersion, s.Negotiate(games with { Version = 1 }, out var p)); Equal<LocalActionSession.Pending?>(null,p);
    }),
    ("Unknown typed capability", () => {
        var s = Session(); Equal(Outcome.UnknownCapability, s.Negotiate(games with { Capability = (Capability)255 }, out var p)); Equal<LocalActionSession.Pending?>(null,p);
    }),
    ("Negotiation does not authorize", () => {
        var s = Session(); Equal(Outcome.Ready,s.Negotiate(games,out _)); Equal(Outcome.NotAuthorized,s.Execute(games,null,default).Outcome);
    }),
    ("Forged proposal refused", () => {
        var s = Session(); Equal(Outcome.Ready,s.Negotiate(games,out _)); Equal(Outcome.NotAuthorized,s.Approve(new(games),out var g)); Equal<LocalActionSession.Consent?>(null,g);
    }),
    ("Forged consent refused", () => {
        var s = Session(); _ = Grant(s,games); Equal(Outcome.NotAuthorized,s.Execute(games,new(),default).Outcome);
    }),
    ("Cross-session consent refused", () => {
        var s = Session(); var g = Grant(s,games); var second = Session(); _ = Grant(second,games);
        Equal(Outcome.NotAuthorized,second.Execute(games,g,default).Outcome);
    }),
    ("Exact capability scope", () => {
        var s = Session(); var g = Grant(s,games); Equal(Outcome.ScopeMismatch,s.Execute(eco,g,default).Outcome);
        Equal(Outcome.Replay,s.Execute(games,g,default).Outcome);
    }),
    ("Malformed authorized operation consumes grant", () => {
        foreach (var bad in new[] { games with { Version=1 }, games with { Capability=(Capability)255 } })
        {
            var s=Session(); var g=Grant(s,games);
            Equal(bad.Version!=2?Outcome.IncompatibleVersion:Outcome.UnknownCapability,s.Execute(bad,g,default).Outcome);
            Equal(Outcome.Replay,s.Execute(games,g,default).Outcome);
        }
    }),
    ("Actual NEXORA appearance preview", () => {
        var s = Session(); var g = Grant(s,games); var r = s.Execute(games,g,default); Equal(Outcome.Success,r.Outcome);
        var expected = ModePresetCatalog.Find("games")!;
        Equal<Preview?>(new GamingAppearance(expected.Name,expected.Theme,expected.Accent,expected.ReduceMotion),r.Value);
        Equal<Preview?>(new GamingAppearance("Игра","Dark","#75D5FB",true),r.Value);
    }),
    ("Actual NEXORA wallpaper limits", () => {
        var s = Session(); var g = Grant(s,eco); var r = s.Execute(eco,g,default); Equal(Outcome.Success,r.Outcome);
        var expected = WallpaperPlaybackLimits.For(WallpaperQuality.Eco);
        Equal<Preview?>(new EcoWallpaperLimits(expected.LongSide,expected.ShortSide,expected.VideoFps,expected.GifFps),r.Value);
        Equal<Preview?>(new EcoWallpaperLimits(1280,720,30,15),r.Value);
    }),
    ("Consumed grant cannot replay", () => {
        var s = Session(); var g = Grant(s,games); Equal(Outcome.Success,s.Execute(games,g,default).Outcome);
        Equal(Outcome.Replay,s.Execute(games,g,default).Outcome);
        Equal(Outcome.Replay,s.Negotiate(eco,out _));
    }),
    ("Repeated proposal and repeated approval rejected", () => {
        var s = Session(); Equal(Outcome.Ready,s.Negotiate(games,out var p)); Equal(Outcome.Replay,s.Negotiate(games,out _));
        Equal(Outcome.Ready,s.Approve(p,out _)); Equal(Outcome.Replay,s.Approve(p,out _));
    }),
    ("Lease expires before approval", () => {
        var clock = new ManualClock(); var s = new LocalActionSession(clock); Equal(Outcome.Ready,s.Negotiate(games,out var p));
        clock.Now += 30_000; Equal(Outcome.Expired,s.Approve(p,out _));
    }),
    ("Lease expires after approval (no renewal)", () => {
        var clock = new ManualClock(); var s = new LocalActionSession(clock); Equal(Outcome.Ready,s.Negotiate(games,out var p));
        clock.Now += 29_999; Equal(Outcome.Ready,s.Approve(p,out var g)); clock.Now += 1;
        Equal(Outcome.Expired,s.Execute(games,g,default).Outcome);
    }),
    ("Clock regression rejected", () => {
        var clock = new ManualClock(); var s = new LocalActionSession(clock); var g = Grant(s,games);
        clock.Now--; Equal(Outcome.Expired,s.Execute(games,g,default).Outcome);
        clock.Now++; Equal(Outcome.Expired,s.Execute(games,g,default).Outcome);
    }),
    ("Revocation closes the grant", () => {
        var s = Session(); var g = Grant(s,games); s.Cancel(); Equal(Outcome.Cancelled,s.Execute(games,g,default).Outcome);
        Equal(Outcome.Cancelled,s.Negotiate(games,out _));
    }),
    ("Cancelled token never reads", () => {
        var s = Session(); var g = Grant(s,games); using var cts = new CancellationTokenSource(); cts.Cancel();
        Equal(Outcome.Cancelled,s.Execute(games,g,cts.Token).Outcome); Equal(Outcome.Cancelled,s.Execute(games,g,default).Outcome);
    }),
    ("Concurrent use at most one success", () => {
        var s = Session(); var g = Grant(s,games); var results = new ActionResult[64];
        Parallel.For(0,results.Length,i=>results[i]=s.Execute(games,g,default));
        Equal(1,results.Count(r=>r.Outcome==Outcome.Success)); Equal(63,results.Count(r=>r.Outcome==Outcome.Replay));
    }),
    ("Cancellation before consent", () => {
        var s = Session(); Equal(Outcome.Ready,s.Negotiate(games,out var p)); s.Cancel(); Equal(Outcome.Cancelled,s.Approve(p,out var g)); Equal<LocalActionSession.Consent?>(null,g);
    })
};
foreach (var (name,run) in cases) { run(); Console.WriteLine("PASS: "+name); }
Console.WriteLine($"PASS {cases.Length}/{cases.Length}");

static LocalActionSession Session()=>new(TimeProvider.System);
static LocalActionSession.Consent Grant(LocalActionSession s,ActionRequest q)
{
    Equal(Outcome.Ready,s.Negotiate(q,out var p)); Equal(Outcome.Ready,s.Approve(p,out var g)); return g!;
}
static void Equal<T>(T expected,T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected,actual)) throw new Exception($"Expected {expected}; observed {actual}");
}
sealed class ManualClock : TimeProvider
{
    public long Now = 1_000;
    public override long TimestampFrequency=>1_000;
    public override long GetTimestamp()=>Now;
}
