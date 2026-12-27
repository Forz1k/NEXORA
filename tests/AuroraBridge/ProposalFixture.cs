using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Nexora.AuroraBridge;

// Synthetic owned peer, with no Aurora account/provider/voice state. The independent
// cross-language fixture separately exercises real Rust Session and C# CLI.
internal static class ProposalFixture
{
    private static void Require(bool value) { if (!value) throw new InvalidOperationException("proposal fixture assertion"); }
    public static async Task Run()
    {
        Require(AuroraProposalSession.ValidText("Привет\n/command") && AuroraProposalSession.ValidText(new string('x', 2048)));
        foreach (var value in new[]{"", " ", "x\r", "x\u202e", "x\u200b", "x\ud800", new string('я', 1025), new string('x', 2049)})
            Require(!AuroraProposalSession.ValidText(value));
        Console.WriteLine("PASS proposal-v2 bounded unicode input (no network)");
        foreach (var mode in new[]{"success", "bad-version", "oversized", "bad-proof", "bad-grant", "bad-receipt", "revoked", "cancel"})
        { await One(mode); Console.WriteLine($"PASS proposal-v2 {mode}"); }
        Console.WriteLine("PROPOSAL_V2 9/9 grouped local synthetic scenarios");
        foreach (var mode in new[]{"success", "bad-version", "oversized", "bad-proof", "bad-grant", "revoked", "cancel", "bad-offer", "bad-text", "bad-utf8", "oversized-offer", "wrong-domain"})
        { await One(mode,cap: 2); Console.WriteLine($"PASS reply-v2 {mode}"); }
        Console.WriteLine("REPLY_V2 12/12 grouped local synthetic scenarios");
        Require(AuroraProposalSession.ValidAppearanceName("  ФОКУС Café  ")&&AuroraProposalSession.ValidAppearanceName(new string('я',96)));
        foreach(var value in new[]{""," ","x\n","x\t","x\u202e","x\u0600","x\U000110BD","x\U000E0001","x\ud800",new string('x',129),new string('я',97)})
            Require(!AuroraProposalSession.ValidAppearanceName(value));
        Console.WriteLine("PASS appearance-v2 exact bounded name input");
        foreach (var mode in new[]{"success", "bad-version", "oversized", "bad-proof", "bad-grant", "revoked", "cancel", "bad-offer", "bad-text", "bad-utf8", "oversized-offer", "oversized-name", "wrong-domain", "wrong-type", "format-name"})
        {await One(mode,cap:3); Console.WriteLine($"PASS appearance-v2 {mode}");}
        Console.WriteLine("APPEARANCE_V2 16/16 grouped local synthetic scenarios");
        Require(AuroraProposalSession.ValidWorkflowPhrase("  УТРО Café  ")&&AuroraProposalSession.ValidWorkflowPhrase(new string('\u0800',48)));
        foreach(var value in new[]{""," ","x\n","x\t","x\u202e","x\u0600","x\U000110BD","x\U000E0001","x\ud800",new string('x',49),string.Concat(Enumerable.Repeat("😀",25))})
            Require(!AuroraProposalSession.ValidWorkflowPhrase(value));
        Console.WriteLine("PASS workflow-v2 exact bounded phrase input");
        foreach (var mode in new[]{"success", "bad-version", "oversized", "bad-proof", "bad-grant", "revoked", "cancel", "bad-offer", "bad-text", "bad-utf8", "oversized-offer", "oversized-name", "oversized-units", "wrong-domain", "wrong-type", "format-name"})
        {await One(mode,cap:4); Console.WriteLine($"PASS workflow-v2 {mode}");}
        Console.WriteLine("WORKFLOW_V2 17/17 grouped local synthetic scenarios");
    }
    private static async Task One(string mode, byte cap=1)
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var ct = lifetime.Token;
        byte[] key = RandomNumberGenerator.GetBytes(16);
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(1);
        ushort port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
        string? expectedTicket = null;
        string? observedTicket = null;
        bool textObserved = false;
        bool reply=cap==2, appearance=cap==3, workflow=cap==4;
        string Text = workflow?"УТРО Café":appearance ? "ФОКУС Café" : "Привет /chatgpt login";
        var server = Task.Run(async () =>
        {
            using var sock = await listener.AcceptTcpClientAsync(ct);
            using var net = sock.GetStream();
            async Task<byte[]> Read(byte op, int size)
            {
                byte[] h = new byte[4]; await net.ReadExactlyAsync(h, ct); Require(h[2] == 2 && h[3] == op && BinaryPrimitives.ReadUInt16BigEndian(h) == size+2);
                byte[] data = new byte[size]; await net.ReadExactlyAsync(data, ct); return data;
            }
            async Task Send(byte op,byte[] body)
            {
                byte[] h = new byte[4]; BinaryPrimitives.WriteUInt16BigEndian(h, (ushort)(body.Length+2)); h[2]=2;h[3]=op;
                await net.WriteAsync(h,ct);await net.WriteAsync(body,ct);
            }
            byte[] hello = await Read(1,17); Require(hello[0]==cap);
            byte[] host = RandomNumberGenerator.GetBytes(16);
            byte[] Transcript(byte role)
            {
                using var buffer = new MemoryStream(); buffer.Write(workflow ? (mode=="wrong-domain"?"AURORA-LOCAL-APPEARANCE-PREVIEW"u8:"AURORA-LOCAL-WORKFLOW-REVIEW"u8) : appearance ? (mode=="wrong-domain"?"AURORA-LOCAL-REPLY"u8:"AURORA-LOCAL-APPEARANCE-PREVIEW"u8) : reply && mode!="wrong-domain" ? "AURORA-LOCAL-REPLY"u8 : "AURORA-LOCAL-PROPOSAL"u8); buffer.Write([2,role,cap]);
                byte[] ports = new byte[4]; BinaryPrimitives.WriteUInt16BigEndian(ports,port);
                BinaryPrimitives.WriteUInt16BigEndian(ports.AsSpan(2),(ushort)((IPEndPoint)sock.Client.RemoteEndPoint!).Port);
                buffer.Write(ports);buffer.Write(hello,1,16);buffer.Write(host);return buffer.ToArray();
            }
            byte[] mac = HMACSHA256.HashData(key,Transcript(2));
            if(mode=="bad-version"){await net.WriteAsync(new byte[]{0,50,1,2},ct);return;}
            if(mode=="oversized"){await net.WriteAsync(new byte[]{255,255,2,2},ct);return;}
            if(mode=="bad-proof")mac[0]^=1;
            await Send(2,[..host,..mac]); if(mode is "bad-proof" or "wrong-domain")return;
            Require(CryptographicOperations.FixedTimeEquals(await Read(3,32),HMACSHA256.HashData(key,Transcript(3))));
            expectedTicket=Convert.ToHexStringLower(HMACSHA256.HashData(key,Transcript(4)).AsSpan(0,4));
            if(mode is "revoked" or "cancel")
            { if(mode=="cancel"){byte[] b=new byte[1];Require(await net.ReadAsync(b,ct)==0);}return; }
            byte[] Seal(byte role,byte[] clear)
            {
                byte[] derived=HMACSHA256.HashData(key,Transcript((byte)(0x80|role)));byte[] cipher=new byte[clear.Length+16];
                try{using var aes=new AesGcm(derived,16);aes.Encrypt(new byte[12],clear,cipher.AsSpan(0,clear.Length),cipher.AsSpan(clear.Length),Transcript(role));return cipher;}
                finally{CryptographicOperations.ZeroMemory(derived);}
            }
            byte[] grant=Seal(5,[1]);if(mode=="bad-grant")grant[^1]^=1;
            await Send(5,grant);
            if(mode=="bad-grant"){byte[] b=new byte[1];Require(await net.ReadAsync(b,ct)==0);return;}
            if(reply||appearance||workflow)
            {
                if(mode=="oversized-offer"){await net.WriteAsync(new byte[]{255,255,2,6},ct);return;}
                if(mode=="oversized-name") { byte[] header=new byte[4]; BinaryPrimitives.WriteUInt16BigEndian(header,(ushort)(2+16+1+(workflow?145:193)));header[2]=2;header[3]=6;await net.WriteAsync(header,ct);return; }
                byte[] clearBody=mode=="bad-text" ? Encoding.UTF8.GetBytes("x\u202e") : mode=="bad-utf8" ? new byte[]{255} :
                    mode=="format-name" ? Encoding.UTF8.GetBytes("x\u0600") : mode=="oversized-units"?Encoding.UTF8.GetBytes(new string('x',49)):Encoding.UTF8.GetBytes(Text);
                if(appearance||workflow)clearBody=[workflow?(mode=="wrong-type"?(byte)1:(byte)2):(mode=="wrong-type"?(byte)2:(byte)1),..clearBody];
                byte[] body=Seal(6,clearBody);
                if(mode=="bad-offer")body[^1]^=1;
                await Send(6,body);
                if(mode!="success"){byte[] b=new byte[1];Require(await net.ReadAsync(b,ct)==0);return;}
                byte[] ack=await Read(7,17);
                byte[] clear=new byte[1], replyKey=HMACSHA256.HashData(key,Transcript(0x87));
                try{using var aes=new AesGcm(replyKey,16);aes.Decrypt(new byte[12],ack.AsSpan(0,1),ack.AsSpan(1),clear,Transcript(7));Require(clear[0]==1);textObserved=true;}
                finally{CryptographicOperations.ZeroMemory(clear);CryptographicOperations.ZeroMemory(replyKey);}
                return;
            }
            byte[] offer=await Read(6,Encoding.UTF8.GetByteCount(Text)+16);
            Require(!offer.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Text)));
            byte[] plain=new byte[offer.Length-16];byte[] derived=HMACSHA256.HashData(key,Transcript(0x86));
            try{using var aes=new AesGcm(derived,16);aes.Decrypt(new byte[12],offer.AsSpan(0,plain.Length),offer.AsSpan(plain.Length),plain,Transcript(6));Require(Encoding.UTF8.GetString(plain)==Text);textObserved=true;}
            finally{CryptographicOperations.ZeroMemory(plain);CryptographicOperations.ZeroMemory(derived);}
            byte[] receipt=Seal(7,[1]);if(mode=="bad-receipt")receipt[^1]^=1;await Send(7,receipt);
        },ct);
        bool ok=false,cancelled=false;
        try
        {
            void Compare(string t){observedTicket=t;if(mode=="cancel")stop.Cancel();}
            if(workflow)ok=await AuroraProposalSession.ReceiveWorkflowPhraseAsync(port,key,Compare,stop.Token)==Text;
            else if(appearance)ok=await AuroraProposalSession.ReceiveAppearanceNameAsync(port,key,Compare,stop.Token)==Text;
            else if(reply)ok=await AuroraProposalSession.ReceiveReplyAsync(port,key,Compare,stop.Token)==Text;
            else{var receipt=await AuroraProposalSession.ProposeAsync(port,key,Text,Compare,stop.Token);ok=receipt==new AuroraProposalReceipt(2);}
        }
        catch(OperationCanceledException) when(mode=="cancel"){cancelled=true;}
        catch(Exception e) when(mode!="success"&&e is IOException or InvalidDataException){}
        finally{await server;CryptographicOperations.ZeroMemory(key);}
        Require(ok==(mode=="success")&&cancelled==(mode=="cancel"));
        Require(observedTicket==expectedTicket);
        Require(textObserved==(mode is "success" or "bad-receipt"));
    }
}
