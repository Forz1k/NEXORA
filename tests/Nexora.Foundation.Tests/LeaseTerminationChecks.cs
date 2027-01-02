using Nexora.Core;
internal static class LeaseTerminationChecks
{
    internal static void Run(){
        void N(bool v,string why){if(!v)throw new InvalidDataException(why);}
        var g=new NextFrameLeasePolicy.Grant(Guid.NewGuid(),@"C:\Games\Test.exe");
        var gen=new GameProcessGeneration(53,971);var t=new NextFrameLeasePolicy.Ticket(g.Id,Guid.NewGuid(),gen,1,100,600100);
        var p=new GameProfile("Synthetic",g.ExactImage){RecordSessions=true};
        var a=new GameProfileObservation(p,GamePresence.Running,gen,GameFocusState.Foreground,g.ExactImage);
        var v=new HubLive(t.Session,"Synthetic",gen,a.Focus,g.ExactImage,7,5,DateTimeOffset.UtcNow,0);
        LeaseSignal At(HubLive[] rows,GameProfileObservation[] samples,bool rec=true,bool same=true,bool timely=true,long now=500)=>
            GamingLeaseTermination.Classify(t,g,rows,samples,rec,same,timely,now);
        var b=a with{Focus=GameFocusState.Background};var off=v with{Focus=b.Focus};
        var absent=a with{Presence=GamePresence.NotRunning,Generation=default,Focus=GameFocusState.Unknown,MatchedExecutable=null};
        N(At([v],[a])==LeaseSignal.Continue&&At([off],[b])==LeaseSignal.Background&&
            At([],[absent])==LeaseSignal.Exited&&At([v],[a],now:t.Deadline)==LeaseSignal.Deadline,"ordinary lease events");
        N(At([v],[a with{Generation=new(gen.Pid,gen.CreationFileTime+1)}])==LeaseSignal.Denied&&
            At([v,v],[a])==LeaseSignal.Denied&&At([v with{Id=Guid.NewGuid()}],[a])==LeaseSignal.Denied&&
            At([v],[a,a])==LeaseSignal.Denied&&At([off],[b with{HubAmbiguous=true}])==LeaseSignal.Denied&&
            At([off],[b],false)==LeaseSignal.Denied&&At([off],[b],true,false)==LeaseSignal.Denied&&At([off],[b],true,true,false)==LeaseSignal.Denied,"no inference/revocation");
        N(At([],[absent,a with{Profile=new("Other",@"D:\Other.exe"){RecordSessions=true}}])==LeaseSignal.Denied&&
            At([v],[a with{Focus=GameFocusState.Unknown}])==LeaseSignal.Denied&&At([v],[a with{Profile=p with{RecordSessions=false}}])==LeaseSignal.Denied,"ambiguity across profiles, unknown focus and no grant");
        N(GamingLeaseTermination.ForegroundCloseWaitMs==250&&
            GamingLeaseTermination.ResolveForegroundClose(true,0)==LeaseSignal.Exited&&
            GamingLeaseTermination.ResolveForegroundClose(true,258)==LeaseSignal.Background&&
            GamingLeaseTermination.ResolveForegroundClose(true,uint.MaxValue)==LeaseSignal.Denied&&
            GamingLeaseTermination.ResolveForegroundClose(true,0x80)==LeaseSignal.Denied&&
            GamingLeaseTermination.ResolveForegroundClose(false,0)==LeaseSignal.Denied&&
            GamingLeaseTermination.ResolveForegroundClose(false,258)==LeaseSignal.Denied,
            "held process exit can disambiguate only an exact generation during the bounded cleanup");
        foreach(var first in new[]{LeaseSignal.Background,LeaseSignal.Exited,LeaseSignal.Deadline}){
            var s=new GamingLeaseTermination();s.Signal(first,100);s.Signal(LeaseSignal.Continue,120);
            s.Signal(LeaseSignal.Exited,1100);N(s.Pending?.Signal==first&&s.Clean(8600)&&!s.Clean(8601)&&!s.Clean(99),"bounded no renewal");
            s.Signal(LeaseSignal.Denied,320);s.Signal(first,321);N(!s.Clean(321)&&s.Pending?.Signal==LeaseSignal.Denied,"late permission loss rejects even confirmed prefix");
            s=new();s.Signal(LeaseSignal.Denied,100);s.Signal(first,101);N(!s.Clean(101),"out of order positive cannot resurrect revoke");
        }
    }
}
