using System.Buffers.Binary;
using Nexora.Core;

internal static class NativeRuntimeReadOnlyChecks
{
    internal static readonly (string Name, Action<string> Run)[] All =
    [
        ("Shared NX12 read-only adapter sends only typed economical snapshot operations", _ => Wire()),
        ("Shared NX12 read-only adapter rejects malformed capability, frame and snapshot masks", _ => Negative()),
        ("Shared NX12 adapter cancellation does not write or accept an unauthenticated package", _ => Cancellation()),
        ("Hosted coarse monitor rejects ordinary entry and invalid metrics", _ => Coarse()),
        ("Connect normal owner job rejects loose, foreign or extra-member job shapes", _ => OwnerJob()),
        ("Connect owner variable-length job list requires bounded complete exact membership", _ => OwnerJobVariableList()),
        ("Connect job mismatch diagnostics retain only bounded counts and boolean identity evidence", _ => OwnerJobCoarseObservation()),
        ("Connect no-associated-console requires documented NULL HWND and no positive process-list count", _ => OwnerConsole()),
        ("Connect exact generation local proof framing rejects role/nonce/length mismatches", _ => ParentProofProtocol())
    ];

    private static void Coarse()
    {
        Check(HostedCoarseMonitor.CreateHosted() is null&&HostedCoarseMonitor.CreateNormalOwner() is null&&HostedCoarseMonitor.CreateHostedSibling() is null&&
            !HostedCoarseMonitor.VerifyNormalAnchorHosted()&&HostedCoarseMonitor.VerifyNormalParentHostedAsync().GetAwaiter().GetResult()==3&&HostedCoarseMonitor.AcquireNormalOwnerProofAsync().GetAwaiter().GetResult() is null,"ordinary unanchored entry accepted");
        Check(HostedCoarseMonitor.CoarsePercent(null) is null && HostedCoarseMonitor.CoarsePercent(double.NaN) is null &&
            HostedCoarseMonitor.CoarsePercent(double.PositiveInfinity) is null && HostedCoarseMonitor.CoarsePercent(-1) is null &&
            HostedCoarseMonitor.CoarsePercent(101) is null && HostedCoarseMonitor.CoarsePercent(0)==0 &&
            HostedCoarseMonitor.CoarsePercent(2.49)==0 && HostedCoarseMonitor.CoarsePercent(2.5)==5 &&
            HostedCoarseMonitor.CoarsePercent(97.5)==100 && HostedCoarseMonitor.CoarsePercent(100)==100,"coarse projection");
    }

    private static void OwnerJob()
    {
        Check(NativeRuntimePeer.MatchesConnectJob(0x2008,1,1,1,123,123),"expected bounded one-member job");
        Check(!NativeRuntimePeer.MatchesConnectJob(8,1,1,1,123,123)&&
            !NativeRuntimePeer.MatchesConnectJob(0x2000,1,1,1,123,123)&&
            !NativeRuntimePeer.MatchesConnectJob(0x2808,1,1,1,123,123)&&
            !NativeRuntimePeer.MatchesConnectJob(0x2008,2,1,1,123,123)&&
            !NativeRuntimePeer.MatchesConnectJob(0x2008,1,2,1,123,123)&&
            !NativeRuntimePeer.MatchesConnectJob(0x2008,1,1,2,123,123)&&
            !NativeRuntimePeer.MatchesConnectJob(0x2008,1,1,1,123,124)&&
            !NativeRuntimePeer.MatchesConnectJob(0x2008,1,1,1,0,0),"loose or foreign job accepted");
    }

    private static void OwnerJobVariableList()
    {
        byte[] list=new byte[256];
        BinaryPrimitives.WriteUInt32LittleEndian(list,1);
        BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(4),1);
        BinaryPrimitives.WriteUInt64LittleEndian(list.AsSpan(8),123);
        Check(NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,16,123)&&
            NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,24,123)&&
            NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,256,123),"complete exact padded list denied");
        Check(!NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,15,123)&&
            !NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,257,123)&&
            !NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list.AsSpan(0,8),16,123)&&
            !NativeRuntimePeer.MatchesConnectJobList(0x2008,1,new byte[257],16,123)&&
            !NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,16,124)&&
            !NativeRuntimePeer.MatchesConnectJobList(0x2000,1,list,16,123),"truncated, oversized, foreign or loose list accepted");
        BinaryPrimitives.WriteUInt32LittleEndian(list,2);
        Check(!NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,24,123),"partially listed job accepted");
        BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(4),2);
        Check(!NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,24,123),"multiple members accepted");
        BinaryPrimitives.WriteUInt32LittleEndian(list,1);
        BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(4),1);
        BinaryPrimitives.WriteUInt64LittleEndian(list.AsSpan(8),0x10000007bUL);
        Check(!NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,16,123),"truncated 64-bit foreign PID accepted");
        Check(NativeRuntimePeer.ConnectParentDiagnosticCode(NativeRuntimePeer.ConnectParentReason.JobListQuery,234)==(27<<16|234)&&
            NativeRuntimePeer.ConnectParentDiagnosticCode(NativeRuntimePeer.ConnectParentReason.JobListQuery,-1)==27&&
            NativeRuntimePeer.ConnectParentDiagnosticCode(NativeRuntimePeer.ConnectParentReason.JobListQuery,65536)==27&&
            NativeRuntimePeer.ConnectParentDiagnosticCode(NativeRuntimePeer.ConnectParentReason.JobMembership,234)==29,"unsafe or incorrect native error receipt");
    }

    private static void OwnerJobCoarseObservation()
    {
        byte[] list=new byte[256];
        BinaryPrimitives.WriteUInt32LittleEndian(list,2);
        BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(4),2);
        BinaryPrimitives.WriteUInt64LittleEndian(list.AsSpan(8),987654);
        BinaryPrimitives.WriteUInt64LittleEndian(list.AsSpan(16),123456);
        int observed=NativeRuntimePeer.ObserveConnectJobList(list,24,123456,1);
        string description=NativeRuntimePeer.DescribeConnectParentCode(observed);
        Check(NativeRuntimePeer.ConnectParentDiagnosticCode(NativeRuntimePeer.ConnectParentReason.JobMembership,observed)==observed&&
            description=="reason=29;assigned=2;listed=2;firstMatch=False;containsCurrent=True;completeFit=True;active=1"&&
            !description.Contains("987654")&&!description.Contains("123456")&&
            !NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,24,123456),"diagnostic exposed PID or admitted multiple members");
        BinaryPrimitives.WriteUInt32LittleEndian(list,400);
        BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(4),300);
        string partial=NativeRuntimePeer.DescribeConnectParentCode(NativeRuntimePeer.ObserveConnectJobList(list,16,123456,null),true);
        Check(partial=="list_observation;assigned=255+;listed=255+;firstMatch=False;containsCurrent=False;completeFit=False;active=unknown"&&
            NativeRuntimePeer.ObserveConnectJobList(list,7,123456,null)==28&&NativeRuntimePeer.ObserveConnectJobList(list,257,123456,null)==28,
            "diagnostic used unbounded or truncated source data");
        BinaryPrimitives.WriteUInt32LittleEndian(list,1);
        BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(4),1);
        BinaryPrimitives.WriteUInt64LittleEndian(list.AsSpan(8),123456);
        Check(NativeRuntimePeer.DescribeConnectParentCode(NativeRuntimePeer.ObserveConnectJobList(list,16,123456,1),true)==
            "list_observation;assigned=1;listed=1;firstMatch=True;containsCurrent=True;completeFit=True;active=1"&&
            NativeRuntimePeer.MatchesConnectJobList(0x2008,1,list,16,123456),"exact observation changed predicate");
    }

    private static void OwnerConsole()
    {
        Check(HostedCoarseMonitor.MatchesWindowedConsoleObservation(false,0)&&
            !HostedCoarseMonitor.MatchesWindowedConsoleObservation(true,0)&&
            !HostedCoarseMonitor.MatchesWindowedConsoleObservation(false,1)&&
            !HostedCoarseMonitor.MatchesWindowedConsoleObservation(true,uint.MaxValue),"ambiguous list or present console accepted");
        int a=HostedCoarseMonitor.ObserveWindowedConsoleDenial(true,0,6);
        int b=HostedCoarseMonitor.ObserveWindowedConsoleDenial(false,400,1234567);
        int c=HostedCoarseMonitor.ObserveWindowedConsoleDenial(false,0,1);
        // Actual seventh hosted CREATE_NO_WINDOW observation: hidden window
        // does not imply an unattached console. Preserve this denial.
        int hidden=HostedCoarseMonitor.ObserveWindowedConsoleDenial(false,1,0);
        Check(NativeRuntimePeer.IsConnectConsoleDenial(a)&&NativeRuntimePeer.IsConnectConsoleDenial(b)&&!NativeRuntimePeer.IsConnectConsoleDenial(c)&&
            NativeRuntimePeer.IsConnectConsoleDenial(hidden)&&!HostedCoarseMonitor.MatchesWindowedConsoleObservation(false,1)&&
            NativeRuntimePeer.DescribeConnectParentCode(a)=="reason=48;consoleWindow=True;consoleProcessCount=0;win32=6"&&
            NativeRuntimePeer.DescribeConnectParentCode(hidden)=="reason=48;consoleWindow=False;consoleProcessCount=1;win32=0"&&
            NativeRuntimePeer.DescribeConnectParentCode(b)=="reason=48;consoleWindow=False;consoleProcessCount=255+;win32=0","console denial leaked detail or admitted hidden console");
    }

    private static void ParentProofProtocol()
    {
        var parent=new NativeTelemetryGeneration(123456,123456789);
        var child=new NativeTelemetryGeneration(456789,123456999);
        string name=ConnectParentProof.Name(parent,child);
        Check(ConnectParentProof.IsValidName(name)&&name==ConnectParentProof.Name(parent,child)&&
            name!=ConnectParentProof.Name(parent,child with{CreationFileTime=123457000})&&
            name!=ConnectParentProof.Name(parent with{ProcessId=123457},child)&&!name.Contains("123456789")&&
            !ConnectParentProof.IsValidName(name+"/other")&&!ConnectParentProof.IsValidName(name.ToUpperInvariant()),"generation rendezvous is not fixed and private");
        byte[] nonce=Enumerable.Range(1,16).Select(n=>(byte)n).ToArray();
        byte[] request=ConnectParentProof.Frame(false,nonce),reply=ConnectParentProof.Frame(true,nonce),ack=ConnectParentProof.Ack(nonce),end=ConnectParentProof.End(nonce);
        Check(request.Length==24&&reply.Length==24&&ack.Length==24&&end.Length==24&&ConnectParentProof.RequestNonce(request)?.SequenceEqual(nonce)==true&&
            ConnectParentProof.ValidResponse(reply,nonce)&&ConnectParentProof.ValidAck(ack,nonce)&&ConnectParentProof.ValidEnd(end,nonce),"fixed local proof frames rejected");
        byte[] other=nonce.ToArray();other[0]^=1;
        Check(ConnectParentProof.RequestNonce(reply) is null&&ConnectParentProof.RequestNonce(ack) is null&&ConnectParentProof.RequestNonce(request[..23]) is null&&
            ConnectParentProof.RequestNonce([..request,0]) is null&&!ConnectParentProof.ValidResponse(request,nonce)&&!ConnectParentProof.ValidResponse(reply,other)&&
            !ConnectParentProof.ValidResponse([..reply,0],nonce)&&!ConnectParentProof.ValidAck(reply,nonce)&&!ConnectParentProof.ValidAck(ack,other)&&
            !ConnectParentProof.ValidAck(ack[..23],nonce)&&!ConnectParentProof.ValidEnd(ack,nonce)&&!ConnectParentProof.ValidEnd(reply,nonce)&&
            !ConnectParentProof.ValidEnd(end,other)&&!ConnectParentProof.ValidEnd(end[..23],nonce)&&!ConnectParentProof.ValidEnd([..end,0],nonce),"malformed/role/replay proof frame accepted");
        // ReadExactly must deny EOF after ACK, partial final and a wrong role
        // even if the earlier response was authenticated and nonce-matched.
        using(var absent=new MemoryStream([]))
        using(var truncated=new MemoryStream(end[..23]))
        using(var wrongRole=new MemoryStream(ack))
        using(var exact=new MemoryStream(end))
        {
            Check(!ConnectParentProof.ReadEndAsync(absent,nonce,CancellationToken.None).GetAwaiter().GetResult()&&
                !ConnectParentProof.ReadEndAsync(truncated,nonce,CancellationToken.None).GetAwaiter().GetResult()&&
                !ConnectParentProof.ReadEndAsync(wrongRole,nonce,CancellationToken.None).GetAwaiter().GetResult()&&
                ConnectParentProof.ReadEndAsync(exact,nonce,CancellationToken.None).GetAwaiter().GetResult(),"EOF/truncated or wrong final accepted, or exact final denied");
        }
        Check(NativeRuntimePeer.ConnectParentDiagnosticCode(NativeRuntimePeer.ConnectParentReason.ProofUnavailable,2)==(44<<16|2)&&
            NativeRuntimePeer.DescribeConnectParentCode(44<<16|2)=="reason=44;win32=2", "bad unavailable proof receipt");
    }

    private sealed class WireFixture(byte[] replies, Action<int>? onWrite = null) : MemoryStream(replies, writable: false)
    {
        internal List<byte[]> Requests { get; } = [];
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(buffer.ToArray());
            onWrite?.Invoke(Requests.Count);
            return ValueTask.CompletedTask;
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(buffer.AsSpan(offset,count).ToArray());
            onWrite?.Invoke(Requests.Count);
            return Task.CompletedTask;
        }
    }

    private static byte[] Frame(ushort operation, uint sequence, byte[] body)
    {
        byte[] frame = new byte[16 + body.Length];
        "NX12"u8.CopyTo(frame);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6), operation);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), sequence);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(12), body.Length);
        body.CopyTo(frame.AsSpan(16));
        return frame;
    }

    private static byte[] Hello(uint flags = 63)
    {
        byte[] data = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(data, flags);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 184);
        return Frame(0x8001, 1, data);
    }

    private static byte[] Snapshot(ulong sequence = 1, ulong flags = 0x7f)
    {
        byte[] data = new byte[184];
        BinaryPrimitives.WriteUInt64LittleEndian(data, sequence);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(8), flags);
        // Timestamp, count, CPU times and system memory only; absent own-process
        // counters must remain zero in this synthetic frame.
        for (int i=0; i<7; i++) BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(16+i*8), (ulong)(i+1));
        return Frame(0x8003, 3, data);
    }

    private static byte[] Reply() => [.. Hello(), .. Frame(0x8002,2,[]), .. Snapshot(), .. Frame(0x8004,4,[])];
    private static void Check(bool success, string reason) { if(!success) throw new InvalidDataException(reason); }
    private static ulong[] Read(NativeRuntimeReadOnlyProtocol protocol, CancellationToken token = default) =>
        protocol.ReadSnapshot(token).GetAwaiter().GetResult();

    private static void Wire()
    {
        using var wire = new WireFixture(Reply());
        var adapter = new NativeRuntimeReadOnlyProtocol(wire);
        var data = Read(adapter);
        Check(adapter.LastRequestId==4 && adapter.HasNativeTray && adapter.IsPersistentTray && adapter.IsNativeIconReady &&
            data.Length==22 && data[0]==0x7f && data[1]==1 && data[7]==7 && data[8]==0,"typed response changed");
        byte[] subscription=new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(subscription,2);
        byte[][] expected = [Frame(1,1,[]),Frame(2,2,subscription),Frame(3,3,[]),Frame(4,4,[])];
        Check(wire.Requests.Count==4 && wire.Requests.Zip(expected).All(pair=>pair.First.SequenceEqual(pair.Second)) &&
            wire.Position==wire.Length,"unexpected request or extra read");
    }

    private static void Negative()
    {
        static byte[] Change(byte[] bytes,int index,byte value) { bytes[index]=value; return bytes; }
        byte[][] bad = [Change(Reply(),0,(byte)'X'), Change(Reply(),4,2), Change(Reply(),6,5),
            Change(Reply(),8,2), Change(Reply(),12,9), [..Hello(1),..Frame(0x8002,2,[])],
            [..Hello(),..Frame(0x8002,2,[]),..Snapshot(0)],
            [..Hello(),..Frame(0x8002,2,[]),..Snapshot(flags: 1UL<<21)],
            [..Hello(),..Frame(0x8002,2,[]),..Snapshot(flags: 0)], Reply()[..^1]];
        foreach (var reply in bad)
        {
            using var wire = new WireFixture(reply);
            try { _=Read(new(wire)); throw new InvalidOperationException("Malformed reply accepted."); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { }
            Check(wire.Requests.Count is >=1 and <=4 && wire.Requests.All(r=>BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) is >=1 and <=4),
                "invalid reply caused an out-of-scope operation");
        }
    }

    private static void Cancellation()
    {
        using var wire = new WireFixture(Reply());
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        try { _=Read(new(wire),cancel.Token); throw new InvalidOperationException("Cancelled read accepted."); }
        catch (OperationCanceledException) { }
        Check(wire.Requests.Count==0,"cancelled read wrote a command");
        using var during = new CancellationTokenSource();
        using var partial = new WireFixture(Reply(), count => { if(count==2) during.Cancel(); });
        try { _=Read(new(partial),during.Token); throw new InvalidOperationException("Mid-read cancellation accepted."); }
        catch (OperationCanceledException) { }
        Check(partial.Requests.Count==2 && partial.Requests.Select(r=>BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).SequenceEqual(new ushort[]{1,2}),
            "cancelled fixture continued requesting data");
        // Foundation assembly has no embedded Host anchor. Even on Windows
        // this cannot open a named endpoint or launch a binary.
        Check(NativeRuntimeReadOnlyClient.ReadExistingSystemAsync(typeof(NativeRuntimeReadOnlyChecks).Assembly,
            Guid.NewGuid().ToString("N"),CancellationToken.None).GetAwaiter().GetResult() is null,"unanchored caller accepted");
    }
}
