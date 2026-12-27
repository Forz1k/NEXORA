// Disposable IPv4 loopback fixtures, random one-run keys; no machine, profile or user data.
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Nexora.AuroraBridge;

static void Require(bool v) { if (!v) throw new InvalidOperationException("fixture assertion"); }
static async Task<(byte Op, byte[] Body)> Read(NetworkStream stream, CancellationToken ct)
{
    var h = new byte[4]; await stream.ReadExactlyAsync(h, ct);
    var n = BinaryPrimitives.ReadUInt16BigEndian(h); Require(n is >= 2 and <= 80 && h[2] == 1);
    var data = new byte[n-2]; await stream.ReadExactlyAsync(data, ct); return (h[3], data);
}
static async Task Send(NetworkStream s, byte op, byte[] value, CancellationToken ct)
{
    byte[] h = [0, checked((byte)(value.Length+2)), 1, op];
    await s.WriteAsync(h, ct);
    foreach (var b in value) await s.WriteAsync(new byte[]{b}, ct);
}
static async Task Fixture(string mode)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
    var ct = timeout.Token;
    using var operatorCancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
    byte[] key = RandomNumberGenerator.GetBytes(16);
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start(1);
    ushort port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
    string? ticketShown = null;
    var server = Task.Run(async () => {
        using var sock = await listener.AcceptTcpClientAsync(ct);
        using var s = sock.GetStream();
        var (op, hello) = await Read(s, ct);
        Require(op == 1 && hello.Length == 17 && hello[0] == 1);
        var hn = RandomNumberGenerator.GetBytes(16);
        byte[] Transcript(byte role)
        {
            using var m = new MemoryStream();
            m.Write("AURORA-LOCAL-SDK"u8); m.Write([1, role, 1]);
            var p = new byte[4];
            BinaryPrimitives.WriteUInt16BigEndian(p, port);
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), (ushort)((IPEndPoint)sock.Client.RemoteEndPoint!).Port);
            m.Write(p); m.Write(hello,1,16); m.Write(hn); return m.ToArray();
        }
        byte[] mac = HMACSHA256.HashData(key, Transcript(2));
        if (mode == "version") { await s.WriteAsync(new byte[]{0,50,2,2}, ct); return; }
        if (mode == "length") { await s.WriteAsync(new byte[]{0,81,1,2}, ct); return; }
        if (mode == "different-key") mac = HMACSHA256.HashData(RandomNumberGenerator.GetBytes(16), Transcript(2));
        await Send(s, 2, [..hn, ..mac], ct);
        if (mode == "different-key") return;
        var (proofOp,proof) = await Read(s, ct);
        Require(proofOp == 3 && CryptographicOperations.FixedTimeEquals(proof,HMACSHA256.HashData(key,Transcript(3))));
        await Send(s, 4, [0x12,0xab,0x01,0xff], ct);
        if (mode == "cancel" || mode == "host-stop")
        {
            if (mode == "cancel") { var b = new byte[1]; Require(await s.ReadAsync(b, ct) == 0); }
            return;
        }
        byte[] grant = RandomNumberGenerator.GetBytes(16);
        await Send(s,5,grant, ct);
        for (byte seq = 1; seq <= 2; seq++)
        {
            var (callOp, call) = await Read(s, ct);
            Require(callOp == 6 && call.Length == 18 && call[16] == seq && call[17] == seq
                && CryptographicOperations.FixedTimeEquals(call.AsSpan(0,16),grant));
            if (seq == 1) await Send(s,7, [1,1], ct);
            else await Send(s,7, mode switch {
                "other-scope" => [2,2,3,14,0], "wrong-sequence" => [3,2,1,14,0],
                "unexpected-right" => [2,2,1,14,1], "wrong-budget" => [2,2,1,15,0], _ => [2,2,1,14,0] }, ct);
        }
    }, ct);
    bool ok = false, cancelled = false;
    try
    {
        var res = await AuroraBasicSession.InspectAsync(port,key,shown => {
            ticketShown = shown;
            if (mode == "cancel") operatorCancel.Cancel();
        },operatorCancel.Token);
        ok = res == new AuroraBasicReceipt(1,14);
    }
    catch (OperationCanceledException) when (mode == "cancel") { cancelled = true; }
    catch (Exception e) when (mode != "basic" && (e is IOException or InvalidDataException)) { }
    finally { await server; CryptographicOperations.ZeroMemory(key); }
    Require(ok == (mode == "basic") && cancelled == (mode == "cancel"));
    Require((ticketShown == "12ab01ff") == (mode is not ("version" or "length" or "different-key")));
}
// Child only for the test-owned cross-language Rust Session. Secret never in args or logs.
if (args is ["--owned-reply-interop"] or ["--owned-appearance-interop"] or ["--owned-workflow-interop"])
{
    byte[] key=Convert.FromHexString(Console.ReadLine()!);
    ushort port=ushort.Parse(Console.ReadLine()!,System.Globalization.CultureInfo.InvariantCulture);
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
    try
    {
        bool appearance=args[0]=="--owned-appearance-interop",workflow=args[0]=="--owned-workflow-interop";
        string reply=workflow ? await AuroraProposalSession.ReceiveWorkflowPhraseAsync(port,key,t=>Console.WriteLine("TICKET="+t),timeout.Token) : appearance ? await AuroraProposalSession.ReceiveAppearanceNameAsync(port,key,t=>Console.WriteLine("TICKET="+t),timeout.Token)
            : await AuroraProposalSession.ReceiveReplyAsync(port,key,t=>Console.WriteLine("TICKET="+t),timeout.Token);
        Require(reply==(workflow?"Синтетическое утро":appearance?"Синтетическая ночь":"Синтетический ответ /shutdown"));
        Console.WriteLine(workflow?"CROSS_WORKFLOW_CLIENT=EXACT_TYPED_PHRASE":appearance?"CROSS_APPEARANCE_CLIENT=EXACT_TYPED_NAME":"CROSS_REPLY_CLIENT=EXACT_INERT_TEXT");
    }
    finally { CryptographicOperations.ZeroMemory(key); }
    return;
}
foreach (string mode in new[]{"basic","cancel","host-stop","version","length","different-key","other-scope",
    "wrong-sequence","unexpected-right","wrong-budget"})
{
    await Fixture(mode); Console.WriteLine($"PASS {mode}");
}
foreach (var pair in new[]{ (0,16), (1,0), (1,15), (1,17) })
{
    try { await AuroraBasicSession.InspectAsync((ushort)pair.Item1,new byte[pair.Item2],_ => {},default); }
    catch (ArgumentException) { Console.WriteLine($"PASS invalid-input port={pair.Item1} bytes={pair.Item2}"); continue; }
    throw new Exception("Invalid input accepted.");
}
Console.WriteLine("AUTOMATED 14/14 protocol and input scenarios, isolated synthetic only.");
await ProposalFixture.Run();
