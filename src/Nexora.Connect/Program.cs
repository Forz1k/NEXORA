using System.Net;
using System.Reflection;
using System.Security.Authentication;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Nexora.Connect;

var transferLab = args.Length == 7 && args[0]=="--tls-loopback" && args[5]=="--synthetic-fixture-stdin" && args[6]=="--synthetic-transfer-lab";
var fixtureStdin = transferLab || args.Length == 6 && args[5] == "--synthetic-fixture-stdin";
var storeFixture = args.Length == 5 && args[4]=="--synthetic-store-fixture";
var storeMode = args.Length is 4 or 5 && args[0]=="--tls-current-user-cert" && (args.Length==4||storeFixture);
var pfxMode = (args.Length==5||fixtureStdin)&&args[0]=="--tls-loopback";
var hosted = Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted";
if(!pfxMode&&!storeMode){
    Console.WriteLine("NEXORA Connect: --tls-loopback LEAF.pfx CA.pem LEAF_SHA256 CA_SHA256 (HTTPS only, no LAN listener).");
    Console.WriteLine("Windows pre-provisioned: --tls-current-user-cert CA.pem LEAF_SHA256 CA_SHA256");
    return args.Length==0?0:2;
}
if(pfxMode && OperatingSystem.IsWindows() && (!fixtureStdin||!hosted)){
    Console.WriteLine("CERTIFICATE_REJECTED; ordinary Windows PFX blocked; no listener started.");
    return 3;
}
ServerIdentity identity;
try {
    if(storeMode){
        if(transferLab||fixtureStdin)throw new InvalidOperationException();
        if(!OperatingSystem.IsWindows())throw new InvalidOperationException();
        if(storeFixture ? !hosted || !Console.IsInputRedirected || !Console.IsOutputRedirected || !Console.IsErrorRedirected :
            Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
            throw new InvalidOperationException();
        identity=ServerIdentity.LoadCurrentUser(args[1],args[2],args[3],storeFixture);
    }else{
        var password=ServerIdentity.ReadPassword(fixtureStdin);
        if(password is null) throw new InvalidOperationException();
        identity=ServerIdentity.Load(args[1],args[2],args[3],args[4],password,fixtureStdin);
    }
} catch(Exception e) when (e is System.Security.Cryptography.CryptographicException or ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException) {
    // No path, password, certificate subject, inner exception or other sensitive material in logs.
    Console.WriteLine("CERTIFICATE_REJECTED; no listener started.");
    return 3;
}
using var selectedIdentity=identity;
// On Windows, .NET 10's explicit intermediate-chain context can silently add certificates
// to the Windows LocalMachine/CurrentUser Intermediate CA store. Never construct it there.
// A directly signed leaf is enough: synthetic clients independently possess the exact public CA.
// On Linux keep the explicit offline chain context, with no system trust installation.
SslStreamCertificateContext? certificateContext=null;
try {
    if(!OperatingSystem.IsWindows())
        certificateContext=SslStreamCertificateContext.Create(identity.Leaf,new X509Certificate2Collection(identity.Root),offline:true);
} catch(Exception e) when (e is System.Security.Cryptography.CryptographicException or ArgumentException or InvalidOperationException or NotSupportedException) {
    Console.WriteLine("TLS_CONTEXT_REJECTED; no listener started.");
    return 3;
}
var state=new Pairing(TimeProvider.System,transferLab);
var start=TimeProvider.System.GetTimestamp();
var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[],ApplicationName=Assembly.GetExecutingAssembly().GetName().Name});
builder.WebHost.UseKestrel(options=>{
    options.AddServerHeader=false;
    options.Limits.MaxConcurrentConnections=24;options.Limits.MaxRequestBodySize=1024;
    options.Limits.MaxRequestHeadersTotalSize=4096; options.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(5);
    options.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(10);
    options.Listen(IPAddress.Loopback,0, ep=>{
        ep.Protocols=Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1;
        ep.UseHttps(new TlsHandshakeCallbackOptions{
            HandshakeTimeout=TimeSpan.FromSeconds(5),
            OnConnection=_=>{
                if(!identity.IsCurrent())throw new AuthenticationException("Certificate expired");
                return ValueTask.FromResult(new SslServerAuthenticationOptions{
                    ServerCertificate=OperatingSystem.IsWindows()?identity.Leaf:null,
                    ServerCertificateContext=certificateContext,
                    EnabledSslProtocols=SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                    ClientCertificateRequired=false,
                    AllowRenegotiation=false
                });
            }
        });
    });
});
builder.Logging.ClearProviders();
await using var app=builder.Build();
var resources=new Dictionary<string,(string Mime,byte[] Bytes)>(StringComparer.Ordinal);
foreach(var (url,asset,type) in new[]{("/","index.html","text/html"),("/ui.css","ui.css","text/css"),("/ui.js","ui.js","text/javascript")}){
    using var file=Assembly.GetExecutingAssembly().GetManifestResourceStream("Nexora.Connect.Web."+asset) ?? throw new InvalidOperationException("Missing UI asset");
    using var bytes=new MemoryStream(); file.CopyTo(bytes);resources[url]=(type,bytes.ToArray());
}
var rateSync=new object();var hits=new Queue<long>();
app.Run(async c=>{
    c.Response.Headers.CacheControl="no-store"; c.Response.Headers["X-Content-Type-Options"]="nosniff";
    c.Response.Headers["Referrer-Policy"]="no-referrer";c.Response.Headers["X-Frame-Options"]="DENY";
    c.Response.Headers["Permissions-Policy"]="microphone=(), camera=(), geolocation=(), display-capture=(), clipboard-read=(), clipboard-write=()";
    c.Response.Headers.ContentSecurityPolicy="default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; form-action 'none'; base-uri 'none'; object-src 'none'";
    var host="127.0.0.1:"+c.Connection.LocalPort;
    if(c.Connection.RemoteIpAddress is not {} ip || !IPAddress.Loopback.Equals(ip) || !c.Request.IsHttps || !identity.IsCurrent() || c.Request.Host.Value!=host || c.Request.QueryString.HasValue){c.Response.StatusCode=403;return;}
    var path=c.Request.Path.Value??"";
    if(c.Request.Method=="GET"&&resources.TryGetValue(path,out var item)){c.Response.ContentType=item.Mime+"; charset=utf-8";await c.Response.Body.WriteAsync(item.Bytes,c.RequestAborted);return;}
    bool isTransfer=transferLab && path is ("/v1/transfer/request" or "/v1/transfer/status" or "/v1/transfer/chunk" or "/v1/transfer/cancel");
    if(c.Request.Method!="POST" || (path is not ("/v1/pair" or "/v1/cancel" or "/v1/claim" or "/v1/status" or "/v1/disconnect") && !isTransfer)){c.Response.StatusCode=404;return;}
    bool isChunk=path=="/v1/transfer/chunk";
    if(c.Request.Headers.Origin.Count!=1 || c.Request.Headers.Origin[0]!="https://"+host || c.Request.Headers["Sec-Fetch-Site"].ToString() is not ("" or "same-origin") ||
        c.Request.ContentType!=(isChunk?"application/octet-stream":"application/json")){c.Response.StatusCode=403;return;}
    // Bounded global budget. IP-based limits provide no distinct identities for loopback.
    lock(rateSync){
        var now=TimeProvider.System.GetTimestamp();
        while(hits.Count>0 && TimeProvider.System.GetElapsedTime(hits.Peek(),now)>=TimeSpan.FromSeconds(10))hits.Dequeue();
        if(hits.Count>=80){c.Response.StatusCode=429;return;}hits.Enqueue(now);
    }
    if(isChunk){
        if(c.Request.Headers["X-Nexora-Proof"].Count!=1 || c.Request.Headers["X-Nexora-Transfer"].Count!=1 ||
            c.Request.Headers["X-Nexora-Offset"].Count!=1){c.Response.StatusCode=400;return;}
        var chunkProof=c.Request.Headers["X-Nexora-Proof"].ToString();
        var id=c.Request.Headers["X-Nexora-Transfer"].ToString();
        if(state.TransferStatus(chunkProof,id) is not {Phase:"approved" or "receiving"}){c.Response.StatusCode=403;return;}
        var rawOffset=c.Request.Headers["X-Nexora-Offset"].ToString();
        if(c.Request.ContentLength is not (>=1 and <=SyntheticTransferLab.ChunkBytes) ||
            rawOffset.Length is <1 or >5 || !rawOffset.All(char.IsAsciiDigit) ||
            !int.TryParse(rawOffset,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int offset) ||
            offset.ToString(System.Globalization.CultureInfo.InvariantCulture)!=rawOffset){
            state.CancelTransfer(chunkProof,id);c.Response.StatusCode=400;return;
        }
        byte[] chunk=new byte[(int)c.Request.ContentLength.Value];
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try{
            Console.WriteLine($"TRANSFER_CHUNK_START {id} {offset}");
            await c.Request.Body.ReadExactlyAsync(chunk,limit.Token);
            if(limit.IsCancellationRequested)throw new OperationCanceledException();
            // Reauthenticate and commit under Pairing's same lock; revoke/cancel/expiry can win during read.
            if(state.TransferChunk(chunkProof,id,offset,chunk) is not {} receipt){c.Response.StatusCode=409;return;}
            await c.Response.WriteAsJsonAsync(receipt,c.RequestAborted);
        }catch(Exception e) when(e is IOException or OperationCanceledException or BadHttpRequestException){
            state.CancelTransfer(chunkProof,id);
            if(!c.Response.HasStarted)c.Response.StatusCode=400;
        }finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(chunk);}
        return;
    }
    if(c.Request.ContentLength is not (>=2 and <=1024)){c.Response.StatusCode=400;return;}
    Dictionary<string,string> data=new(StringComparer.Ordinal);
    try {
        using var doc=await JsonDocument.ParseAsync(c.Request.Body,new(){MaxDepth=2},c.RequestAborted);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object){c.Response.StatusCode=400;return;}
        foreach(var p in doc.RootElement.EnumerateObject())if(p.Value.ValueKind!=JsonValueKind.String ||!data.TryAdd(p.Name,p.Value.GetString()!)){c.Response.StatusCode=400;return;}
    }catch(JsonException){c.Response.StatusCode=400;return;}
    if(path=="/v1/pair"){
        if(data.Count!=2||!data.TryGetValue("code",out var code)||!data.TryGetValue("label",out var label)){c.Response.StatusCode=400;return;}
        if(state.Begin(code,label) is not {} pair){c.Response.StatusCode=403;return;}
        Console.WriteLine($"REQUEST {pair.Id} {label}");
        await c.Response.WriteAsJsonAsync(new{id=pair.Id,ticket=pair.Ticket},c.RequestAborted);return;
    }
    if(isTransfer){
        if(c.Request.Headers["X-Nexora-Proof"].Count!=1){c.Response.StatusCode=400;return;}
        var proof=c.Request.Headers["X-Nexora-Proof"].ToString();
        if(path=="/v1/transfer/request"){
            if(data.Count!=4 || !data.TryGetValue("name",out var name)||!data.TryGetValue("size",out var size)||
                !data.TryGetValue("sha256",out var hash)||!data.TryGetValue("contentType",out var mime)){c.Response.StatusCode=400;return;}
            if(state.RequestTransfer(proof,name,size,hash,mime) is not {} receipt){c.Response.StatusCode=403;return;}
            Console.WriteLine("TRANSFER_REQUEST "+receipt.Id+" "+SyntheticTransferLab.Name);
            await c.Response.WriteAsJsonAsync(receipt,c.RequestAborted);return;
        }
        if(data.Count!=1||!data.TryGetValue("id",out var id)){c.Response.StatusCode=400;return;}
        if(path=="/v1/transfer/cancel"){c.Response.StatusCode=state.CancelTransfer(proof,id)?204:403;return;}
        if(state.TransferStatus(proof,id) is not {} current){c.Response.StatusCode=403;return;}
        await c.Response.WriteAsJsonAsync(current,c.RequestAborted);return;
    }
    if(data.Count!=0 || c.Request.Headers["X-Nexora-Proof"].Count!=1){c.Response.StatusCode=400;return;}
    var secret=c.Request.Headers["X-Nexora-Proof"].ToString();
    if(path=="/v1/claim"){
        var result=state.Claim(secret);if(result.Status=="invalid"){c.Response.StatusCode=403;return;}
        await c.Response.WriteAsJsonAsync(new{status=result.Status,session=result.Session},c.RequestAborted);return;
    }
    if(path=="/v1/cancel"){c.Response.StatusCode=state.Cancel(secret)?204:403;return;}
    if(path=="/v1/disconnect"){c.Response.StatusCode=state.Disconnect(secret)?204:403;return;}
    if(state.Status(secret) is not {} device){c.Response.StatusCode=403;return;}
    await c.Response.WriteAsJsonAsync(new{version=1,device,transport="tls-loopback",capabilities=transferLab?new[]{"connect.status","connect.disconnect",SyntheticTransferLab.Capability}:new[]{"connect.status","connect.disconnect"},uptimeSeconds=(long)TimeProvider.System.GetElapsedTime(start).TotalSeconds},c.RequestAborted);
});
await app.StartAsync();
var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
if(!address.StartsWith("https://127.0.0.1:",StringComparison.Ordinal)){await app.StopAsync();return 4;}
Console.WriteLine("\nENROLLED LEAF_SHA256 "+identity.Leaf.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256));
Console.WriteLine("ENROLLED CA_SHA256 "+identity.Root.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256));
Console.WriteLine("CONNECT "+address);
Console.WriteLine("Owner console: invite | list | approve ID | revoke ID | quit. Only approve the matching id shown on your client.");
if(transferLab)Console.WriteLine("Synthetic transfer lab. No disk destination. transfer-list | transfer-approve ID | transfer-reject ID");
for(string? line;(line=await Console.In.ReadLineAsync())!=null && line!="quit";){
    if(line=="invite"){var code=state.InviteCode();Console.WriteLine(code==null?"LIMIT":"INVITE "+code+" (90s)");}
    else if(line=="list"){foreach(var entry in state.List())Console.WriteLine(entry);Console.WriteLine("LIST_END");}
    else if(line.StartsWith("approve ",StringComparison.Ordinal)){Console.WriteLine(state.Approve(line[8..])?"APPROVED":"DENIED");}
    else if(line.StartsWith("revoke ",StringComparison.Ordinal)){Console.WriteLine(state.Revoke(line[7..])?"REVOKED":"NOT_FOUND");}
    else if(transferLab && line=="transfer-list"){foreach(var item in state.TransferList())Console.WriteLine(item);Console.WriteLine("TRANSFER_LIST_END");}
    else if(transferLab && line.StartsWith("transfer-approve ",StringComparison.Ordinal)){Console.WriteLine(state.ApproveTransfer(line[17..])?"TRANSFER_APPROVED":"TRANSFER_DENIED");}
    else if(transferLab && line.StartsWith("transfer-reject ",StringComparison.Ordinal)){Console.WriteLine(state.RejectTransfer(line[16..])?"TRANSFER_REJECTED":"TRANSFER_NOT_FOUND");}
    else Console.WriteLine("UNKNOWN_COMMAND");
}
await app.StopAsync(TimeSpan.FromSeconds(3));
return 0;
