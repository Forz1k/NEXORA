using System.Net;
using System.Net.Sockets;
using System.Buffers.Binary;
using Nexora.Core;

internal static class NetworkCenterChecks
{
    private static void Require(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }
    private static NetworkProbeTarget Target()
    {
        if (!NetworkProbeTarget.TryCreate("127.0.0.1",NetworkProbeScope.ThisPc,out var target) || target==null)
            throw new InvalidOperationException("loopback fixture");
        return target;
    }

    internal static void Run(string _)
    {
        var target=Target(); var id=Guid.NewGuid(); var at=DateTimeOffset.UtcNow;
        NetworkEcho[] echoes = Enumerable.Repeat(new NetworkEcho(NetworkEchoKind.Reply,20),12).ToArray();
        echoes[1]=new(NetworkEchoKind.Timeout); echoes[3]=new(NetworkEchoKind.OtherIpStatus); echoes[5]=new(NetworkEchoKind.Reply,80);
        var a=NetworkDiagnostics.Summarize(target,id,ReportedNetworkCondition.Idle,at,at.AddSeconds(5),echoes);
        var b=NetworkDiagnostics.Summarize(target,id,ReportedNetworkCondition.Download,at.AddSeconds(8),at.AddSeconds(13),echoes);
        Require(NetworkCenter.Attempts(a) is {Count:12} rows && rows[1].Kind==NetworkEchoKind.Timeout &&
            rows[3].Kind==NetworkEchoKind.OtherIpStatus && rows[5].RoundTripMs==80,"ordered original receipts");
        echoes[0]=new(NetworkEchoKind.Reply,999);
        Require(NetworkCenter.Attempts(a)![0].RoundTripMs==20,"immutable evidence");
        Require(NetworkCenter.Attempts(a with { Replies=12 })==null &&
            NetworkCenter.Attempts(a with { P95RttMs=0 })==null &&
            NetworkCenter.Attempts(a with { Echoes=[] })==null,"missing or mismatched evidence");
        var partial=NetworkDiagnostics.Summarize(target,id,ReportedNetworkCondition.Idle,at,at.AddSeconds(1),
            [new(NetworkEchoKind.Reply,0),new(NetworkEchoKind.ProbeUnavailable)]);
        Require(NetworkCenter.Attempts(partial) is {Count:2} && !partial.Complete,"local failure not timeout or invented attempts");
        var x=new NetworkRouteObservation(AddressFamily.InterNetwork,7,"adapter-id","LAN");
        var good=new NetworkRouteEvidence(x,x with {Name="Renamed"});
        var change=new NetworkRouteEvidence(x,x with {Index=8});
        var different=new NetworkRouteEvidence(x with {AdapterId="vpn"},x with {AdapterId="vpn"});
        var unknown=new NetworkRouteEvidence(null,x);
        Require(good.Stable && !change.Stable && !unknown.Stable && !NetworkCenter.SameInterface(x,x with {Family=AddressFamily.InterNetworkV6}),"same family index and adapter ID");
        Require(NetworkCenter.Compare(a,b,good,good,true,100,8000)!=null,"qualified comparison");
        Require(NetworkCenter.Compare(a,b,good,good,false,100,8000)==null &&
            NetworkCenter.Compare(a,b,good,change,true,100,8000)==null &&
            NetworkCenter.Compare(a,b,good,different,true,100,8000)==null &&
            NetworkCenter.Compare(a,b,unknown,good,true,100,8000)==null,"consent / changed / unknown");
        Require(NetworkCenter.Compare(a,b,good,good,true,100,600101)==null &&
            NetworkCenter.Compare(a,b,good,good,true,100,99)==null,"monotonic stale/reversed");
        Require(NetworkCenter.Compare(partial,b,good,good,true,100,8000)==null,"partial series");
        var v4=NetworkRouteNative.SocketAddress(IPAddress.Parse("192.0.2.9"))!;
        Require(v4.Length==16 && v4[0]==2 && v4.AsSpan(4,4).SequenceEqual(new byte[]{192,0,2,9}),"IPv4 sockaddr ABI");
        var v6=NetworkRouteNative.SocketAddress(IPAddress.Parse("fe80::1%17"))!;
        Require(v6.Length==28 && v6[0]==23 && v6[8]==0xfe && v6[9]==0x80 && v6[23]==1 &&
            BinaryPrimitives.ReadUInt32LittleEndian(v6.AsSpan(24))==17,"IPv6 sockaddr ABI and scope");
        Require(NetworkRouteNative.SocketAddress(IPAddress.Parse("::ffff:192.0.2.9"))==null,"no mapped family confusion");
    }

    internal static void RunNative(string _)
    {
        if (!OperatingSystem.IsWindows())
        { Console.WriteLine("NETWORK_CENTER_ROUTE=NOT_RUN_PLATFORM"); return; }
        var target=Target();
        var first=NetworkRouteNative.Read(target);
        var second=NetworkRouteNative.Read(target);
        if (!NetworkCenter.SameInterface(first,second))
        { Console.WriteLine("NETWORK_CENTER_ROUTE=NOT_AVAILABLE_OR_CHANGED"); return; }
        Require(first!.Family==AddressFamily.InterNetwork && first.Index>0 && !string.IsNullOrWhiteSpace(first.AdapterId),"native route receipt");
        Console.WriteLine("NETWORK_CENTER_ROUTE=VerifiedLocalTable family=IPv4 stable=true");
    }
}
