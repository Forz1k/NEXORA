using System.Collections.Immutable;
using Nexora.Core;

internal static class StandbyNotificationChecks
{
    private const string Selection="Calendar|Fixture.Calendar_123!App\nMail|Fixture.Mail_123!App";
    private sealed class Source : IStandbyNotificationSource
    {
        internal StandbyNotificationAccess Access=StandbyNotificationAccess.Allowed;
        internal int Statuses,Requests,Reads;
        internal ImmutableArray<string> LastIds;
        internal TaskCompletionSource<ImmutableArray<StandbyNotificationCount>>? Pending;
        internal TaskCompletionSource<StandbyNotificationAccess>? Prompt;
        internal CancellationToken QueryToken;
        internal ImmutableArray<StandbyNotificationCount> Counts=[new(0,2)];
        internal Action? BeforeReturn;
        public StandbyNotificationAccess Status(){Statuses++;return Access;}
        public Task<StandbyNotificationAccess> RequestAccessFromUiAsync(CancellationToken token)
        {Requests++;return Prompt?.Task??Task.FromResult(Access);}
        public Task<ImmutableArray<StandbyNotificationCount>> ReadCountsAsync(ImmutableArray<string> allowlist,CancellationToken token)
        {Reads++;LastIds=allowlist;QueryToken=token;BeforeReturn?.Invoke();return Pending?.Task??Task.FromResult(Counts);}
    }
    private static void Run(Task task)=>task.GetAwaiter().GetResult();
    private static void Require(bool good,string message){if(!good)throw new InvalidOperationException(message);}
    internal static void SelectionAndCounts(string root)
    {
        var parsed=StandbyNotificationSelection.Parse(Selection);
        Require(parsed.Length==2&&parsed[0].Label=="Calendar"&&parsed[0].Aumid=="Fixture.Calendar_123!App","exact explicit selection");
        foreach(var invalid in new[]{"","bad","X|Fixture.*","X|Fixture?","X|a\nY|a","X| a","X|a\nY|b\nZ|c\nW|d","X|a|b","X|a\u200d"})
            Require(StandbyNotificationSelection.Parse(invalid).IsEmpty,"invalid selection not a permission");
        var ids=parsed.Select(x=>x.Aumid).ToImmutableArray();
        var counts=StandbyNotificationSelection.Group(ids,new[]{ids[0],ids[0],ids[1],ids[0].ToLowerInvariant(),"Fixture.Unselected!App"});
        Require(counts.SequenceEqual(new StandbyNotificationCount[]{new(0,2),new(1,1)}),"ordinal exact allowlist only");
        bool bound=false;try{_=StandbyNotificationSelection.Group(ids,Enumerable.Repeat(ids[0],513));}catch(InvalidDataException){bound=true;}
        Require(bound,"over-limit broad result refused");
        bool unknown=false;try{_=StandbyNotificationSelection.Group(ids,new[]{""});}catch(InvalidDataException){unknown=true;}
        Require(unknown,"missing identity never becomes false zero");
    }
    internal static void ExplicitGrantAndRevocation(string root)
    {
        var source=new Source();var session=new StandbyNotificationSession(source);
        Run(session.RefreshAsync(()=>true));
        Require(source.Statuses==0&&source.Reads==0&&source.Requests==0,"default off");
        Run(session.EnableAsync("",()=>true));
        Require(source.Statuses==0&&source.Reads==0&&source.Requests==0,"empty list no OS calls");
        Run(session.EnableAsync(Selection,()=>false));
        Require(source.Statuses==0&&source.Requests==0,"inactive UI no calls");
        source.Access=StandbyNotificationAccess.Unavailable;
        Run(session.EnableAsync(Selection,()=>true));
        Require(!session.Permitted&&source.Requests==0&&source.Reads==0&&session.Snapshot.State==StandbyNotificationState.Unavailable,"unsupported not consented");
        source.Access=StandbyNotificationAccess.Denied;
        Run(session.EnableAsync(Selection,()=>true));
        Require(!session.Permitted&&source.Requests==0&&source.Reads==0&&session.Snapshot.State==StandbyNotificationState.Denied,"denial no reprompt");
        source.Access=StandbyNotificationAccess.Allowed;
        Run(session.EnableAsync(Selection,()=>true));
        Require(session.Permitted&&source.Reads==0&&source.Requests==0,"explicit session grant no broad query");
        Run(session.RefreshAsync(()=>false));
        Require(source.Reads==0,"hidden no query");
        Run(session.RefreshAsync(()=>true));
        Require(source.Reads==1&&session.Snapshot.Counts.SequenceEqual(source.Counts)&&source.LastIds.Length==2&&session.Label(0)=="Calendar","only allowed count data");
        source.Access=StandbyNotificationAccess.Denied;
        Run(session.RefreshAsync(()=>true));
        Require(!session.Permitted&&session.Snapshot.Counts.IsEmpty&&source.Reads==1&&session.Label(0)=="","revoke before query clears counts and permission");
        source.Access=StandbyNotificationAccess.Allowed;
        Run(session.EnableAsync(Selection,()=>true));
        source.BeforeReturn=()=>source.Access=StandbyNotificationAccess.Denied;
        Run(session.RefreshAsync(()=>true));
        Require(!session.Permitted&&session.Snapshot.Counts.IsEmpty&&source.Reads==2,"revocation after OS query refuses result");
    }
    internal static void StaleResultsAndBounds(string root)
    {
        var source=new Source{Access=StandbyNotificationAccess.Unspecified,Prompt=new()};
        var session=new StandbyNotificationSession(source);
        Task prompt=session.EnableAsync(Selection,()=>true);
        Require(source.Requests==1&&source.Reads==0,"explicit UI prompt exactly once");
        session.Revoke();
        source.Access=StandbyNotificationAccess.Allowed;
        source.Prompt!.SetResult(StandbyNotificationAccess.Allowed);
        Run(prompt);
        Require(!session.Permitted,"late permission cancelled by local revoke");
        Run(session.EnableAsync(Selection,()=>true));
        source.Pending=new();
        Task read=session.RefreshAsync(()=>true);
        Require(source.Reads==1,"one outstanding query");
        Run(session.RefreshAsync(()=>true));Require(source.Reads==1,"no overlapping query");
        session.Suspend();
        Require(source.QueryToken.IsCancellationRequested&&session.Snapshot.Counts.IsEmpty,"hide cancels and clears");
        source.Pending!.SetResult([new(0,3)]);Run(read);
        Require(session.Snapshot.Counts.IsEmpty,"late hidden result discarded");
        source.Pending=null;source.Counts=[new(9,1)];
        Run(session.RefreshAsync(()=>true));
        Require(!session.Permitted&&session.Snapshot.State==StandbyNotificationState.Error&&session.Snapshot.Counts.IsEmpty,"invalid group slots fail closed");
        Run(session.EnableAsync(Selection,()=>true));
        source.Counts=[];Run(session.RefreshAsync(()=>true));
        Require(session.Snapshot.State==StandbyNotificationState.Ready&&session.Snapshot.Counts.IsEmpty,"successful empty distinct from unavailable");
        source.Pending=new();read=session.RefreshAsync(()=>true);
        session.Revoke();
        Require(source.QueryToken.IsCancellationRequested&&session.Snapshot.Counts.IsEmpty&&session.Label(0)=="","local revoke cancels and erases selection");
        source.Pending.SetResult([new(0,5)]);Run(read);
        Require(!session.Permitted&&session.Snapshot.Counts.IsEmpty,"no late republish");
    }
    internal static void FreshnessAndPending(string root)
    {
        long now=1000;
        var source=new Source{Counts=[new(0,2)]};
        var session=new StandbyNotificationSession(source,()=>now);
        Run(session.EnableAsync(Selection,()=>true));
        Run(session.RefreshAsync(()=>true));
        Require(session.Snapshot.State==StandbyNotificationState.Ready&&session.Snapshot.Counts[0].Count==2,"successful fresh snapshot");
        now+=2500;
        source.Pending=new();
        Task read=session.RefreshAsync(()=>true);
        Require(source.Reads==2&&session.Snapshot.State==StandbyNotificationState.Ready&&session.Snapshot.Counts[0].Count==2,"same current successful result retained during poll");
        now=4499;
        Require(!session.ExpireFreshness()&&session.Snapshot.Counts.Length==1,"freshness before bound");
        now=4500;
        Require(session.ExpireFreshness()&&session.Snapshot.Counts.IsEmpty&&session.Snapshot.State==StandbyNotificationState.Waiting,"expiry clears, never claims empty");
        now=4600;
        source.Pending!.SetResult([new(1,5)]);Run(read);
        Require(session.Snapshot.Counts.SequenceEqual(new StandbyNotificationCount[]{new(1,5)}),"new current query accepted with fresh timestamp");
        source.Pending=new();now=7000;read=session.RefreshAsync(()=>true);
        Require(session.Snapshot.Counts.Length==1,"new pending query keeps fresh result");
        source.Access=StandbyNotificationAccess.Denied;
        Run(session.RefreshAsync(()=>true));
        Require(!session.Permitted&&session.Snapshot.Counts.IsEmpty&&source.QueryToken.IsCancellationRequested,"detected access change clears pending retained result synchronously");
        source.Pending.SetResult([new(0,9)]);Run(read);
        Require(session.Snapshot.Counts.IsEmpty,"late result never republished after revoke");
        source.Access=StandbyNotificationAccess.Allowed;source.Pending=null;source.Counts=[];
        Run(session.EnableAsync(Selection,()=>true));Run(session.RefreshAsync(()=>true));
        Require(session.Snapshot.State==StandbyNotificationState.Ready&&session.Snapshot.Counts.IsEmpty,"confirmed zero distinct from pending");
        now-=1;
        Require(session.ExpireFreshness()&&session.Snapshot.State==StandbyNotificationState.Waiting,"clock regression fail closed");
        source.Counts=[new(0,7)];Run(session.RefreshAsync(()=>true));
        source.Pending=new();read=session.RefreshAsync(()=>true);
        Require(session.Snapshot.Counts.Length==1,"fresh successful result retained before source failure");
        source.Pending.SetException(new InvalidOperationException("synthetic metadata failure"));
        Run(read);
        Require(!session.Permitted&&session.Snapshot.State==StandbyNotificationState.Error&&session.Snapshot.Counts.IsEmpty,"source failure clears retained data");
    }

}
