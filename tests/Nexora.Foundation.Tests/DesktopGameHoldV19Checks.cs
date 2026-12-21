using Nexora.Core;

internal static class DesktopGameHoldV19Checks
{
    private static readonly GameProfile A = new("One", @"C:\game\one.exe",true) { ForegroundOnly = true };
    private static readonly GameProfile B = new("Two", @"C:\game\two.exe",true);
    private static GameProfileObservation Seen(GameProfile profile,int pid=20,long born=500,
        GameFocusState focus=GameFocusState.Foreground) => new(profile, GamePresence.Running, new(pid,born), focus);
    private static GameProfileObservation Gone(GameProfile profile) => new(profile, GamePresence.NotRunning,default);
    private static GameProfileObservation Unknown(GameProfile profile) => new(profile, GamePresence.Unknown,default);
    private static void Check(bool success, string message) { if (!success) throw new InvalidOperationException(message); }

    internal static void ScopedAndFresh(string _)
    {
        var policy = new DesktopGameHoldV19();
        Check(!policy.Configure([A with { Auto=false }]) && policy.Armed.Count==0, "Manual profile armed a query");
        Check(policy.Configure([A]), "Explicit automatic profile was lost");
        policy.Observe([Seen(A)], true); policy.Observe([Seen(A,born:501)],true);
        Check(!policy.Active, "Reused PID mixed generations");
        policy.Observe([Seen(A,born:501)],false);
        Check(!policy.Active, "Stale interval confirmed entry");
        policy.Observe([Seen(A,born:501)],true);
        Check(policy.Active, "Two fresh observations did not activate");
        Check(!policy.Configure([A]) && policy.Active,"History-only library rewrite disturbed the hold");
        Check(policy.Configure([B]) && !policy.Active, "Edited profile retained old authorization");
        policy.Observe([Seen(A)],true); policy.Observe([Seen(A)],true);
        Check(!policy.Active, "An old worker result reactivated removed profile");
        policy.Observe([Seen(B)],true); policy.Observe([Seen(B)],true);
        Check(policy.Active,"New profile did not activate");
        Check(policy.Configure([]) && !policy.Active && policy.Armed.Count==0,"Removed last profile retained its effects");
    }

    internal static void RestoreAndOverride(string _)
    {
        var policy = new DesktopGameHoldV19();
        policy.Configure([A,B]);
        void Offer(GameProfileObservation a,GameProfileObservation b) => policy.Observe([a,b],true);
        Offer(Seen(A),Gone(B)); Offer(Seen(A),Gone(B)); Check(policy.Active, "First profile failed");
        Offer(Seen(A),Seen(B,30)); Offer(Seen(A),Seen(B,30));
        Offer(Gone(A),Seen(B,30)); Offer(Gone(A),Seen(B,30));
        Check(policy.Active, "Ending one of two games removed the other hold");
        Offer(Gone(A),Gone(B)); Check(policy.Active,"One missing sample restored too early");
        Offer(Gone(A),Gone(B)); Check(!policy.Active,"No restoration on last confirmed exit");
        Offer(Seen(A),Gone(B)); Offer(Seen(A),Gone(B)); policy.SetManual(false);
        var background = Seen(A,focus:GameFocusState.Background);
        Offer(background,Gone(B)); Offer(background,Gone(B)); Offer(Seen(A),Gone(B)); Offer(Seen(A),Gone(B));
        Check(!policy.Active, "Loss of focus overrode manual stop");
        Offer(Gone(A),Gone(B)); Offer(Gone(A),Gone(B));
        Offer(Seen(A),Gone(B)); Offer(Seen(A),Gone(B));
        Check(policy.Active, "Next real launch stayed suppressed");
        policy.SetManual(true); // Adopt automatic hold explicitly, do not release it on game exit.
        Offer(Gone(A),Gone(B)); Offer(Gone(A),Gone(B)); policy.Configure([]);
        Check(policy.Active,"Auto exit or removing profiles cleared a manual hold");
        policy.SetManual(false); Check(!policy.Active,"Manual release failed");
    }

    internal static void ErrorRecovery(string _)
    {
        var policy = new DesktopGameHoldV19(); policy.Configure([A]);
        policy.Observe([Seen(A)],true); policy.Observe([Seen(A)],true);
        for (int i=0;i<3;i++) policy.Observe([Unknown(A)],true);
        Check(policy.Active,"Temporary process access failure restored too early");
        policy.Observe([Unknown(A)],true);
        Check(!policy.Active,"Unconfirmed process generation held renderers indefinitely");
        policy.Observe([Seen(A)],true); Check(!policy.Active,"Recovery reused old positive evidence");
        policy.Observe([Seen(A)],true); Check(policy.Active,"Fresh evidence failed to restore profile");
        policy.Configure(Enumerable.Range(0,GameLibraryData.Limit+1)
            .Select(i=>new GameProfile(i.ToString(),$@"C:\game\{i}.exe",true)));
        Check(!policy.Active && policy.Armed.Count==0, "Oversize caller input silently truncated");
        Check(!new DesktopGameHoldV19().Active,"A new worker inherited an old runtime-only hold");
    }
}
