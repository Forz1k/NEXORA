using System.Diagnostics;
using Nexora.Core;

internal static class GameTimelineChecks
{
    internal static void Run(string root)
    {
        static void Check(bool ok,string detail) { if (!ok) throw new InvalidOperationException(detail); }
        var boost=new GameBoostAutomation();
        var a=new GameProcessGeneration(101,1000); var b=new GameProcessGeneration(102,1100);
        Check(boost.ObserveMany(GamePresence.Running,false,[a,b],consecutive:false)==GameBoostAction.Nothing &&
              boost.ObserveMany(GamePresence.Running,false,[b],consecutive:true)==GameBoostAction.Enter,
            "An overlap/order change discarded a separately verified game");
        var tracker=new GameProfileTimeline();
        var one=new GameProfile("One",Path.Combine(root,"one.exe"),true);
        var two=new GameProfile("Two",Path.Combine(root,"two.exe"),true);
        var start=DateTimeOffset.UtcNow;
        long seed=Stopwatch.GetTimestamp(), hz=Stopwatch.Frequency;
        TimelineUpdate At(int i, GamePresence left, GamePresence right, bool recording=true) =>
            tracker.Advance([new(one,left,a),new(two,right,b)],recording,i!=0,start.AddSeconds(i*4),seed+i*4*hz);
        Check(At(0,GamePresence.Running,GamePresence.NotRunning).Active.Length==0,"One observation creates a session");
        Check(At(1,GamePresence.Running,GamePresence.Running).Active.SequenceEqual(["One"]),"Second title confirmed prematurely");
        Check(At(2,GamePresence.Running,GamePresence.Running).Active.SequenceEqual(["One","Two"]),"Second game hidden while first was running");
        Check(At(3,GamePresence.NotRunning,GamePresence.Running).Finished.Length==0,"One miss ended a game");
        var first=At(4,GamePresence.NotRunning,GamePresence.Running);
        Check(first.Active.SequenceEqual(["Two"]) && first.Finished.Single() is {Name:"One",Seconds:12},"Overlapping games shared one duration");
        var uncertain=At(5,GamePresence.NotRunning,GamePresence.Unknown);
        Check(uncertain.Finished.Length==0,"A temporary observation failure ended the active game");
        Check(tracker.Finish(seed+24*hz).Single() is {Name:"Two",Seconds:16} &&
              tracker.Finish(seed+24*hz).Length==0,"Manual stop overwrote a game's duration or recorded it twice");
        Check(At(7,GamePresence.NotRunning,GamePresence.Running,false).Active.SequenceEqual(["Two"]) &&
              tracker.Finish(seed+28*hz).Length==0,"Manual state records an unauthorized history entry");
    }
}
