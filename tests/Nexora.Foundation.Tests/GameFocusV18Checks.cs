using Nexora.Core;
using System.Diagnostics;

internal static class GameFocusV18Checks
{
    internal static void Persistence(string root)
    {
        var path=Path.Combine(root,"v18-foreground");
        var store=new GameLibraryStore(path);
        var selected=new GameProfile("Foreground",Path.Combine(root,"foreground.exe"),true) { ForegroundOnly=true };
        var legacy=new GameProfile("Legacy",Path.Combine(root,"legacy.exe"),true);
        store.Save(new([selected,legacy],[]));
        Check(store.Load()!.Games.SequenceEqual([selected,legacy]),"Foreground opt-in did not round-trip");
        var document=File.ReadAllText(Path.Combine(path,"gaming-library-v1.json"));
        Check(document.Split("ForegroundOnly",StringSplitOptions.None).Length==2,"Legacy/default setting was serialized or real opt-in absent");
        Check(new GameProfileObservation(legacy,GamePresence.Running,new(5,1),GameFocusState.Unknown).Eligible==GamePresence.Running,
            "The opt-in changed legacy behavior without a preference");
    }

    internal static void Eligibility(string root)
    {
        var focused=new GameProfile("Focus",Path.Combine(root,"focus.exe"),true)
            { ForegroundOnly=true,PauseDetailedSampler=true };
        var background=new GameProfile("Always",Path.Combine(root,"always.exe"),true) { OwnResourcesOnly=true };
        var library=new GameLibraryData([focused,background],[]);
        var session = new GameBoostAutomation();
        var timeline = new GameProfileTimeline();
        var a=new GameProcessGeneration(101,123);
        var b=new GameProcessGeneration(202,123);
        bool enabled=false;
        GameBoostAction Offer(GameFocusState focus,GamePresence second=GamePresence.NotRunning,
            bool consecutive=true,GameProcessGeneration? identity=null)
        {
            GameProfileObservation[] samples=[new(focused,GamePresence.Running,identity??a,focus),new(background,second,b)];
            var action=session.ObserveMany(GameLibraryData.MergePresence(samples.Select(o=>o.Eligible)),enabled,
                samples.Where(o=>o.Eligible==GamePresence.Running).Select(o=>o.Generation).ToArray(),
                consecutive,GameLibraryData.MergePresence(samples.Select(o=>o.Presence)));
            if (action==GameBoostAction.Enter) enabled=true;
            if (action is GameBoostAction.Exit or GameBoostAction.ExitUnconfirmed) enabled=false;
            timeline.Advance(samples,false,consecutive,DateTimeOffset.UtcNow,Stopwatch.GetTimestamp());
            return action;
        }
        Check(Offer(GameFocusState.Background)==GameBoostAction.Nothing && Offer(GameFocusState.Background)==GameBoostAction.Nothing,
            "Background game started the opt-in boost");
        Check(Offer(GameFocusState.Unknown)==GameBoostAction.Nothing && Offer(GameFocusState.Unknown)==GameBoostAction.Nothing,
            "Unknown foreground triggered opt-in");
        Check(Offer(GameFocusState.Foreground)==GameBoostAction.Nothing
            && Offer(GameFocusState.Foreground,identity:new(101,124))==GameBoostAction.Nothing
            && Offer(GameFocusState.Foreground)==GameBoostAction.Nothing
            && Offer(GameFocusState.Foreground,consecutive:false)==GameBoostAction.Nothing
            && Offer(GameFocusState.Foreground)==GameBoostAction.Enter
            && timeline.Restrictions(library)==new GameSessionRestrictions(true,false),
            "Only two fresh confirmations of the exact process generation may activate the profile");
        Check(Offer(GameFocusState.Background)==GameBoostAction.Nothing
            && timeline.Restrictions(library).PauseDetailedSampler,"Single Alt-Tab released effects");
        Check(Offer(GameFocusState.Foreground)==GameBoostAction.Nothing
            && Offer(GameFocusState.Foreground,GamePresence.Running)==GameBoostAction.Nothing
            && Offer(GameFocusState.Foreground,GamePresence.Running)==GameBoostAction.Nothing
            && timeline.Restrictions(library)==new GameSessionRestrictions(true,true),"Overlapping profile not applied");
        Check(Offer(GameFocusState.Background,GamePresence.Running)==GameBoostAction.Nothing &&
            Offer(GameFocusState.Background,GamePresence.Running)==GameBoostAction.Nothing && enabled &&
            timeline.Restrictions(library)==new GameSessionRestrictions(false,true),
            "Losing one game's focus removed another game's independent profile");
        Check(Offer(GameFocusState.Foreground)==GameBoostAction.Nothing &&
            Offer(GameFocusState.Foreground)==GameBoostAction.Nothing &&
            Offer(GameFocusState.Background)==GameBoostAction.Nothing &&
            Offer(GameFocusState.Background)==GameBoostAction.Exit && !enabled,
            "Confirmed background did not release an auto session");
    }

    internal static void ManualStop(string _)
    {
        var boost=new GameBoostAutomation();
        var generation=new GameProcessGeneration(42,1);
        GameBoostAction Observe(GamePresence eligible,GamePresence actual,bool enabled=false,bool consecutive=true)=>
            boost.ObserveMany(eligible,enabled,[generation],consecutive,actual);
        Observe(GamePresence.Running,GamePresence.Running);
        Check(Observe(GamePresence.Running,GamePresence.Running)==GameBoostAction.Enter,"Invalid manual-off setup");
        boost.OnManualToggle(true);
        foreach (var sample in Enumerable.Repeat(GamePresence.NotRunning,5).Concat(Enumerable.Repeat(GamePresence.Running,3)))
            Check(Observe(sample,GamePresence.Running)==GameBoostAction.Nothing,"Alt-Tab canceled a manual stop");
        Observe(GamePresence.NotRunning,GamePresence.NotRunning);
        Observe(GamePresence.Unknown,GamePresence.Unknown);
        Observe(GamePresence.NotRunning,GamePresence.NotRunning);
        Check(Observe(GamePresence.Running,GamePresence.Running)==GameBoostAction.Nothing &&
              Observe(GamePresence.Running,GamePresence.Running)==GameBoostAction.Nothing,
              "Ambiguous or isolated real exit lifted manual stop");
        Observe(GamePresence.NotRunning,GamePresence.NotRunning);
        Observe(GamePresence.NotRunning,GamePresence.NotRunning);
        Check(Observe(GamePresence.Running,GamePresence.Running)==GameBoostAction.Nothing &&
              Observe(GamePresence.Running,GamePresence.Running)==GameBoostAction.Enter,
              "Real departure/relaunch did not restore old auto preference");
        boost.OnManualToggle(false);
        for (int i=0;i<5;i++)
            Check(Observe(GamePresence.NotRunning,GamePresence.Running,true)==GameBoostAction.Nothing,
                "Foreground eligibility ended a manually started mode");
    }

    internal static void OverlappingSamplerScopes(string root)
    {
        var summary=new GameProfile("Summary",Path.Combine(root,"summary.exe"),true) { CpuRamSummary=true };
        var pause=new GameProfile("Pause",Path.Combine(root,"pause.exe"),true) { PauseDetailedSampler=true };
        var library=new GameLibraryData([summary,pause],[]);
        var store=new GameLibraryStore(Path.Combine(root,"v18-sampler-scope"));
        store.Save(library);
        Check(store.Load()!.Games.SequenceEqual([summary,pause]),"New optional sampler scope did not round-trip");

        var timeline=new GameProfileTimeline();
        var now=DateTimeOffset.UtcNow;
        long tick=Stopwatch.GetTimestamp();
        void Observe(GamePresence a,GamePresence b)
        {
            timeline.Advance([new(summary,a,new(20,1)),new(pause,b,new(21,1))],false,true,now,tick);
        }
        GameSamplerScope Active()=>timeline.Restrictions(library).SamplerScope(true);
        var running=GamePresence.Running; var absent=GamePresence.NotRunning;
        Observe(running,absent);
        Check(Active()==GameSamplerScope.Full,"One observation enabled the summary by mistake");
        Observe(running,absent);
        Check(Active()==GameSamplerScope.CpuRam &&
            timeline.Restrictions(library).SamplerScope(false)==GameSamplerScope.Full,"Summary did not apply only to a game");
        Observe(running,running); Observe(running,running);
        Check(Active()==GameSamplerScope.Paused,"One game's summary overrode the other's pause");
        Observe(running,absent);
        Check(Active()==GameSamplerScope.Paused,"Pause did not survive a transient exit observation");
        Observe(running,absent);
        Check(Active()==GameSamplerScope.CpuRam,"Pause release did not restore the separately held summary");
        var edited=library.Put(summary with { CpuRamSummary=false });
        Check(timeline.Restrictions(edited).SamplerScope(true)==GameSamplerScope.Full,"Independent profile edit was ignored");
        Observe(absent,absent); Observe(absent,absent);
        Check(Active()==GameSamplerScope.Full,"The last game's exit did not restore the default sampler");
    }

    private static void Check(bool success,string detail) { if (!success) throw new InvalidOperationException(detail); }
}
