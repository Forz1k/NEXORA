using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Nexora.Core;

internal static class TcpObservedTrafficChecks
{
    private static void Check(bool v,string label) { if (!v) throw new InvalidDataException(label); }
    private sealed class Clock : TimeProvider { public override long TimestampFrequency => 1000; }

    internal static void LayoutAndCounters()
    {
        foreach (int family in new[]{2,23})
        {
            int stride=family==2?160:192, state=family==2?0:48, pid=family==2?20:52;
            byte[] buf = new byte[8+stride];
            BinaryPrimitives.WriteUInt32LittleEndian(buf,1);
            Span<byte> row=buf.AsSpan(8);
            for (int i=0;i<(family==2?16:48);i++) row[(family==2?4:0)+i]=(byte)(i+11);
            BinaryPrimitives.WriteInt32LittleEndian(row[state..],5);
            BinaryPrimitives.WriteInt32LittleEndian(row[pid..],123);
            BinaryPrimitives.WriteInt64LittleEndian(row[(pid+4)..],3456);
            var pair=TcpObservedTraffic.Decode(family,buf)!.Single();
            Check(pair.Key.Pid==123 && pair.Key.ConnectionCreated==3456 && pair.Key.Family==family &&
                  pair.Value.Length==(family==2?20:52) && pair.Value[0]==5 && pair.Value[4]==11, "ABI decode");
            Check(TcpObservedTraffic.Decode(family,buf.AsSpan(0,buf.Length-1)) is null, "truncated table accepted");
            BinaryPrimitives.WriteInt32LittleEndian(row[state..],2);
            Check(TcpObservedTraffic.Decode(family,buf)?.Count==0, "listening row accepted");
            BinaryPrimitives.WriteUInt32LittleEndian(buf,uint.MaxValue);
            Check(TcpObservedTraffic.Decode(family,buf) is null, "unbounded count accepted");
        }

        var clock = new Clock();
        var key = new TcpObservedTraffic.Key(90,2,7,"a");
        var idle = new TcpObservedTraffic.Key(91,23,9,"b");
        var stale = new TcpObservedTraffic.Key(92,2,10,"c");
        var rewind = new TcpObservedTraffic.Key(93,2,11,"d");
        var peers = key with { Endpoints = "e" };
        var a = new TcpObservedTraffic.Snapshot(new() {
            [key]=new(10,20,1000), [peers]=new(100,300,1500), [idle]=new(0,0,1000),
            [stale]=new(70,80,1000), [rewind]=new(500,500,1000)
        },5,0);
        var b = new TcpObservedTraffic.Snapshot(new() {
            [key]=new(2010,4020,3000),[peers]=new(1100,300,2500),[idle]=new(0,0,3000),
            [stale]=new(1000,2000,11001),[rewind]=new(100,600,3000),
            [key with { ConnectionCreated=90 }]=new(999999,999999,3000)
        },6,1);
        var rates=TcpObservedTraffic.Compare(a,b,clock);
        Check(rates.Count==2 && rates[90]==new TcpObservedTraffic.Rate(90,2,2000,2000) &&
              rates[91]==new TcpObservedTraffic.Rate(91,1,0,0),"per-row duration, reset, recycled connection, valid idle");
        Check(TcpObservedTraffic.Compare(new(new(),0,2),b,clock).Count==0,"missing counters presented as zero");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try { TcpObservedTraffic.Capture(cts.Token); throw new InvalidDataException("ignored cancellation"); }
        catch (OperationCanceledException) when(cts.IsCancellationRequested) { }
    }

    internal static void PersistentRx()
    {
        var clock = new Clock();
        var v4 = new TcpObservedTraffic.Key(44, 2, 700, "private-a");
        var v6 = new TcpObservedTraffic.Key(44, 23, 701, "private-b");
        var burst = new TcpObservedTraffic.Key(45, 2, 702, "private-c");
        var idle = new TcpObservedTraffic.Key(46, 23, 703, "private-d");
        var replaced = new TcpObservedTraffic.Key(47, 2, 704, "private-e");
        const int unit = 1024;
        TcpObservedTraffic.Snapshot Make(long time, int a, int b, int c, int e) => new(new()
        {
            [v4] = new(0, (ulong)(a*unit), time), [v6] = new(0, (ulong)(b*unit), time),
            [burst] = new(0, (ulong)(c*unit), time), [idle] = new(0, 0, time),
            [replaced] = new(0, (ulong)(e*unit), time)
        }, 5, 0);

        var first = Make(1000,   0,   0,    0,   0);
        var mid   = Make(2000, 100,  28, 1024, 200);
        var last  = Make(4000, 300, 128, 1024, 600);
        last.Measured.Add(replaced with { ConnectionCreated = 705 }, last.Measured[replaced]);
        last.Measured.Remove(replaced);

        var observed = TcpObservedTraffic.ComparePersistentRx(first, mid, last, clock);
        Check(observed.Count == 3 && !observed.ContainsKey(47), "PID/tuple reuse treated as a continuous stream");
        Check(observed[44] == new TcpObservedTraffic.PersistentRx(44, 2, 128*unit, 150*unit) &&
              observed[44].LowerRx == TcpObservedTraffic.SustainedRxThreshold,
              "per-key denominators, IPv4/IPv6 sum or threshold incorrect");
        Check(observed[45].LowerRx == 0 && observed[46].LowerRx == 0, "one-interval burst or real idle sustained");
        Check(TcpObservedTraffic.ComparePersistentRx(first, mid, Make(13000, 300, 128, 1024, 600), clock).Count == 0,
            "stale third capture treated as a valid interval");
        Check(TcpObservedTraffic.ComparePersistentRx(first, new(new(), 0, 2), last, clock).Count == 0,
            "missing middle read reported zero or persisted across gap");
        last.Measured[v4] = new(0, 1, 4000);
        last.Measured[v6] = new(0, 0, 4000);
        Check(!TcpObservedTraffic.ComparePersistentRx(first, mid, last, clock).ContainsKey(44),
            "counter reset treated as sustained traffic");
    }

    internal static void AdaptiveCadence()
    {
        int quiet=0;
        PassiveNetworkReading? prev=null;
        foreach (var (time,rx,expected) in new[]{(10,0,2),(20,0,2),(30,0,2),(40,0,4),(40,0,2),(50,1,2),(60,1,2),(70,1,2),(80,1,4),(90,2,2)})
        {
            var reading=new PassiveNetworkReading(new("fixture",rx,0,null,null),time,time);
            Check(NetworkSubscriptions.NextCadence(prev,reading,ref quiet)==TimeSpan.FromSeconds(expected),"idle/traffic cadence");
            prev=reading;
        }
        Check(NetworkSubscriptions.NextCadence(prev,null,ref quiet)==TimeSpan.FromSeconds(4) && quiet==0,"failure must invalidate idle");
    }

    // Only Windows: prove the system table layout against two owned local endpoints.
    // No remote endpoint or EStats configuration. A disabled EStats source is NOT a
    // throughput pass. The independent physical accuracy gate remains open.
    internal static void PlatformShape()
    {
        if (!OperatingSystem.IsWindows() || IntPtr.Size!=8)
        {
            var unsupported=TcpObservedTraffic.Capture();
            Check(unsupported.Measured.Count==0 && unsupported.UnavailableFamilies==2,"unsupported = zero rate");
            return;
        }
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        using var client=new TcpClient(AddressFamily.InterNetwork);
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        using var server=listener.AcceptTcpClient();
        var topology=TcpObservedTraffic.Topology(2,CancellationToken.None);
        int cp=((IPEndPoint)client.Client.LocalEndPoint!).Port, sp=((IPEndPoint)listener.LocalEndpoint).Port;
        TcpObservedTraffic.Key Owned(int local,int remote) => topology!.Single(kv => kv.Key.Pid==Environment.ProcessId &&
            BinaryPrimitives.ReadUInt16BigEndian(kv.Value.AsSpan(8,2))==local &&
            BinaryPrimitives.ReadUInt16BigEndian(kv.Value.AsSpan(16,2))==remote).Key;
        Check(topology is not null, "owned IPv4 topology unavailable");
        var clientKey=Owned(cp,sp);
        var serverKey=Owned(sp,cp);
        var a=TcpObservedTraffic.Capture();
        if (!a.Measured.TryGetValue(clientKey,out var ca) || !a.Measured.TryGetValue(serverKey,out var sa))
        {
            Console.WriteLine("INFO Network V16 owned loopback payload accuracy NOT_RUN: TCP data counters unavailable; no EStats enabled.");
            return;
        }
        // Only loopback and only when these exact sockets already have counters.
        byte[] owned=new byte[32*1024];
        client.SendTimeout=server.ReceiveTimeout=2000;
        client.GetStream().Write(owned);
        server.GetStream().ReadExactly(owned);
        Thread.Sleep(650);
        var b=TcpObservedTraffic.Capture();
        Check(b.Measured.TryGetValue(clientKey,out var cb) && cb.Sent>=ca.Sent &&
              cb.Sent-ca.Sent >= (ulong)owned.Length && b.Measured.TryGetValue(serverKey,out var sb) &&
              sb.Received>=sa.Received && sb.Received-sa.Received >= (ulong)owned.Length,
              "controlled IPv4 TCP payload not accounted by both exact owned socket counters");
        Console.WriteLine("INFO Network V16 owned IPv4 loopback transferred and observed at least 32768 bytes per matching direction.");
    }
}
