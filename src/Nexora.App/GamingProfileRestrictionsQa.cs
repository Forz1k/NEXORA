using System;
using System.Diagnostics;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Called only by the hosted disposable Studio workflow. The only process identity used
    // below is synthetic and is NEVER passed to a native process API, a guard, or an OS setter.
    internal void VerifyHostedGameProfileRestrictions()
    {
        if (desktopAllowed || gaming || monitor.IsChecked==true || priorityGuards.Count!=0 ||
            gameLibrary.Games.Length!=0 || profileRestrictions!=default)
            throw new InvalidOperationException("Expected an isolated idle Studio.");
        var previous=gameLibrary;
        var game=new GameProfile("QA", @"C:\not-used\Game.exe",true) { PauseDetailedSampler=true,OwnResourcesOnly=true,ForegroundOnly=true };
        var gen=new GameProcessGeneration(101,123);
        var choice=new ProcessLease.Choice(202,456,@"C:\not-used\Background.exe");
        var observation=new GameProfileObservation(game,GamePresence.Running,gen,GameFocusState.Foreground);
        try
        {
            gameLibrary=new([game],[]);
            gameTimeline.Advance([observation],false,false,DateTimeOffset.UtcNow,Stopwatch.GetTimestamp());
            gameBoost.Observe(GamePresence.Running,false,gen,false);
            gameTimeline.Advance([observation],false,true,DateTimeOffset.UtcNow,Stopwatch.GetTimestamp());
            if (gameBoost.Observe(GamePresence.Running,false,gen,true)!=GameBoostAction.Enter)
                throw new InvalidOperationException("Missing confirmed automated session.");
            gaming=true; RefreshProfileRestrictions();
            // The real check box retains the user's preference without creating a meter or worker.
            monitor.IsChecked=true;
            if (adaptiveTimer.IsEnabled || meter!=null || MayStart(choice) || backgroundChoice.IsEnabled ||
                leaseStatus.Text!=ProfileLeaseMessage || !profileRestrictions.PauseDetailedSampler)
                throw new InvalidOperationException("Profile did not stop the actual sampler or block the action gate.");
            // Simulate Alt-Tab observations with synthetic identities, exercising the real
            // profile controls and gates without a desktop, input, game or external target.
            var background=observation with { Focus=GameFocusState.Background };
            gameTimeline.Advance([background],false,true,DateTimeOffset.UtcNow,Stopwatch.GetTimestamp());
            if (gameBoost.ObserveMany(background.Eligible,true,[],true,background.Presence)!=GameBoostAction.Nothing)
                throw new InvalidOperationException("One lost focus observation ended the game.");
            RefreshProfileRestrictions();
            if (!profileRestrictions.PauseDetailedSampler || MayStart(choice))
                throw new InvalidOperationException("One lost focus observation removed profile restrictions.");
            // Independent uncheck while held must be respected when the last eligible game leaves.
            monitor.IsChecked=false;
            gameTimeline.Advance([background],false,true,DateTimeOffset.UtcNow,Stopwatch.GetTimestamp());
            if (gameBoost.ObserveMany(background.Eligible,true,[],true,background.Presence)!=GameBoostAction.Exit)
                throw new InvalidOperationException("Persistent lost focus did not release the auto session.");
            RefreshProfileRestrictions();

            if (adaptiveTimer.IsEnabled || meter!=null || !MayStart(choice) || !backgroundChoice.IsEnabled ||
                leaseStatus.Text==ProfileLeaseMessage || priorityGuards.Count!=0)
                throw new InvalidOperationException("Profile release lost the user's choice or initiated an external action.");
        }
        finally
        {
            gaming=false; gameBoost.Disarm(false);
            gameTimeline.Advance([],false,false,DateTimeOffset.UtcNow,Stopwatch.GetTimestamp());
            gameLibrary=previous; monitor.IsChecked=false; RefreshProfileRestrictions(); SyncLease();
        }
    }
}
