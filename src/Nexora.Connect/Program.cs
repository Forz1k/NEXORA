using System.Net;
using System.Reflection;
using System.Security.Authentication;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using System.Text.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Nexora.Connect;
using Nexora.Core;

var hosted = Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted";
// Read-only exact normal-package anchor proof; never creates a listener,
// requests a Host snapshot, enrolls trust or obtains a device grant.
if(args is ["--qa-normal-shared-monitor-anchor"])
{
    bool verified=HostedCoarseMonitor.VerifyNormalAnchorHosted();
    Console.WriteLine(verified?"NORMAL_SHARED_MONITOR_ANCHOR_VERIFIED;fixed_sibling;no_listener;no_sampling":"NORMAL_SHARED_MONITOR_ANCHOR_REJECTED;no_listener");
    return verified?0:3;
}
if(args is ["--qa-normal-shared-parent-fence"])
{
    int reason=await HostedCoarseMonitor.VerifyNormalParentHostedAsync();
    Console.WriteLine(reason==0?"NORMAL_SHARED_MONITOR_PARENT_VERIFIED;no_listener;no_sampling":
        $"NORMAL_SHARED_MONITOR_PARENT_REJECTED;{HostedCoarseMonitor.DescribeNormalParentHostedCode(reason)};no_listener");
    return reason;
}
bool sharedLabBuild=Assembly.GetEntryAssembly()!.GetCustomAttributes<AssemblyMetadataAttribute>().Any(x=>x.Key=="NexoraConnectHostedSharedMonitor");
bool sharedMonitorLab=args is ["--tls-loopback",_,_,_,_,"--synthetic-fixture-stdin","--synthetic-shared-monitor-lab"];
if(sharedLabBuild&&!sharedMonitorLab){Console.WriteLine("SHARED_MONITOR_LAB_REJECTED; no listener started.");return 3;}
var previewLab=args is ["--tls-loopback",_,_,_,_,"--synthetic-fixture-stdin","--synthetic-preview-lab"];
var preview=previewLab?HostedPreviewPresenter.CreateHosted(args,hosted):null;
// Normal binary/ordinary LAN never gains the special preview route. The
// independently marked WPF lab build cannot enter any ordinary owner mode.
if((previewLab||HostedPreviewPresenter.IsLabBuild)&&preview is null)
{Console.WriteLine("PREVIEW_LAB_REJECTED; no listener started.");return 3;}
// A protected normal child consumes its one-shot local creator proof before
// waiting for any human setup. Direct/unanchored console guided setup
// remains pairing/status-only; hosted product setup refuses both routes.
bool windowedOwner=args is ["--owner-setup-windowed"];
if(windowedOwner&&(!OperatingSystem.IsWindows()||hosted||!HostedCoarseMonitor.IsWindowedOwnerSession()||
    System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture!=System.Runtime.InteropServices.Architecture.X64))
{Console.WriteLine("OWNER_SETUP_REJECTED; no listener started.");return 3;}
using var normalOwnerProof=windowedOwner?await HostedCoarseMonitor.AcquireNormalOwnerProofAsync():null;
if(windowedOwner&&normalOwnerProof is null){Console.WriteLine("OWNER_PROOF_REJECTED; no listener started.");return 3;}
OwnerSetupSelection? guidedOwner=null;
if(windowedOwner||args is ["--owner-setup"])
{
    // An ordinary visible owner session only. The test form lives in a
    // separate friend test executable and can never start a server.
    if(!OperatingSystem.IsWindows()||hosted||System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture!=System.Runtime.InteropServices.Architecture.X64||
        (!windowedOwner&&(Console.IsInputRedirected||Console.IsOutputRedirected||Console.IsErrorRedirected)))
    {Console.WriteLine("OWNER_SETUP_REJECTED; no listener started.");return 3;}
    var setup=await OwnerSetupPanel.ShowAsync(windowedOwner);
    if(setup.Status==OwnerSetupPanel.Status.Cancelled)
    {Console.WriteLine("OWNER_SETUP_CANCELLED; no listener started.");return 0;}
    if(setup.Status!=OwnerSetupPanel.Status.Submitted||setup.Selection is not {} selection)
    {Console.WriteLine("OWNER_SETUP_UNAVAILABLE; no listener started.");return 3;}
    guidedOwner=selection;
    // Not a general command line editor or subprocess launch. The only two
    // typed selection routes are the pre-existing CurrentUser and private LAN
    // modes, with the original certificate and interface gates below.
    args=selection.ExistingArguments();
}
var publishLab = args is ["--tls-loopback",_,_,_,_,"--synthetic-fixture-stdin","--synthetic-transfer-lab","--synthetic-publish-lab",_];
var transferLab = publishLab || args.Length == 7 && args[0]=="--tls-loopback" && args[5]=="--synthetic-fixture-stdin" && args[6]=="--synthetic-transfer-lab";
var monitorLab=args is ["--tls-loopback",_,_,_,_,"--synthetic-fixture-stdin","--synthetic-monitor-lab"];
var fixtureStdin = transferLab || monitorLab || sharedMonitorLab || previewLab || args.Length == 6 && args[5] == "--synthetic-fixture-stdin";
var privateLan = args.Length == 5 && args[0]=="--tls-private-lan";
var storeFixture = args.Length == 5 && args[4]=="--synthetic-store-fixture";
var storeMode = args.Length is 4 or 5 && args[0]=="--tls-current-user-cert" && (args.Length==4||storeFixture);
var pfxMode = (args.Length==5||fixtureStdin)&&args[0]=="--tls-loopback";
if(!pfxMode&&!storeMode&&!privateLan){
    Console.WriteLine("NEXORA Connect: --tls-loopback LEAF.pfx CA.pem LEAF_SHA256 CA_SHA256 (HTTPS only, no LAN listener).");
    Console.WriteLine("Windows guided setup (existing owner certificate): --owner-setup");
    Console.WriteLine("Protected Studio windowed setup requires its exact Studio launcher.");
    Console.WriteLine("Windows pre-provisioned: --tls-current-user-cert CA.pem LEAF_SHA256 CA_SHA256");
    Console.WriteLine("Experimental private LAN (visible owner console, separately confirmed): --tls-private-lan IPV4 CA.pem LEAF_SHA256 CA_SHA256");
    return args.Length==0?0:2;
}
if(publishLab&&(!OperatingSystem.IsWindows()||!hosted||Environment.GetEnvironmentVariable("NEXORA_CONNECT_PUBLISH_HOSTED")!="1"||
    !Console.IsInputRedirected||!Console.IsOutputRedirected||!Console.IsErrorRedirected))
{
    Console.WriteLine("PUBLICATION_LAB_REJECTED; no listener started.");return 3;
}
if(pfxMode && OperatingSystem.IsWindows() && (!fixtureStdin||!hosted)){
    Console.WriteLine("CERTIFICATE_REJECTED; ordinary Windows PFX blocked; no listener started.");
    return 3;
}
var labMonitor=monitorLab?HostedCoarseMonitor.CreateHosted():sharedMonitorLab?HostedCoarseMonitor.CreateHostedSibling():null;
using var selectedLabMonitor=labMonitor;
if((monitorLab||sharedMonitorLab)&&labMonitor==null)
{
    Console.WriteLine(sharedMonitorLab?"SHARED_MONITOR_LAB_REJECTED; no listener started.":"MONITOR_LAB_REJECTED; no listener started.");return 3;
}
PrivateLanLease? lan=null;
var bindAddress=IPAddress.Loopback;
ServerIdentity? identity=null;
try {
    if(privateLan){
        // No test harness/proxy/redirection/private network guessed from configuration.
        if(!OperatingSystem.IsWindows()||hosted||transferLab||fixtureStdin||storeFixture||
            (!windowedOwner&&(Console.IsInputRedirected||Console.IsOutputRedirected||Console.IsErrorRedirected)) ||
            PrivateLanPolicy.ParsePrivate(args[1]) is not {} exact){
            Console.WriteLine("LAN_ELIGIBILITY_REJECTED; no listener started.");return 3;
        }
        lan=PrivateLanLease.Acquire(exact,WindowsLanObservation.Read);
        if(lan==null){Console.WriteLine("LAN_ELIGIBILITY_REJECTED; selected active adapter not qualified.");return 3;}
        bindAddress=lan.Address;
        identity=guidedOwner is null?ServerIdentity.LoadCurrentUser(args[2],args[3],args[4],false,bindAddress):
            ServerIdentity.LoadCurrentUser(guidedOwner,bindAddress);
        Console.WriteLine($"Experimental LAN: https://{bindAddress} (random port); observed subnet prefix /{lan.Prefix}; maximum 15 minutes from eligibility.");
        Console.WriteLine("Only same-subnet peers, TLS, one-use invitation plus separate owner pairing approval, own status/disconnect. Optional read-only monitor requires a separate owner grant and verified existing Host. No transfer or computer control.");
        Console.WriteLine("Private IP is not network trust. Confirm intended home adapter and separately verified client CA trust; no firewall or trust-store changes will be made.");
        Console.WriteLine($"Type BIND {bindAddress} to explicitly start, otherwise exit.");
        bool consent=windowedOwner
            ? await OwnerSetupPanel.ConfirmBindAsync(exact,lan.Prefix,()=>lan.IsCurrent()&&identity.IsCurrent())
            : PrivateLanPolicy.Confirm(exact,Console.ReadLine());
        if(!consent || !lan.IsCurrent() || !identity.IsCurrent()){
            identity.Dispose();lan.Dispose();Console.WriteLine("LAN_CONSENT_OR_IDENTITY_REJECTED; no listener started.");return 3;
        }
    }else if(storeMode){
        if(transferLab||fixtureStdin)throw new InvalidOperationException();
        if(!OperatingSystem.IsWindows())throw new InvalidOperationException();
        if(storeFixture ? !hosted || !Console.IsInputRedirected || !Console.IsOutputRedirected || !Console.IsErrorRedirected :
            (!windowedOwner&&(Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)))
            throw new InvalidOperationException();
        identity=guidedOwner is null?ServerIdentity.LoadCurrentUser(args[1],args[2],args[3],storeFixture,IPAddress.Loopback):
            ServerIdentity.LoadCurrentUser(guidedOwner,IPAddress.Loopback);
    }else{
        var password=ServerIdentity.ReadPassword(fixtureStdin);
        if(password is null) throw new InvalidOperationException();
        identity=ServerIdentity.Load(args[1],args[2],args[3],args[4],password,fixtureStdin);
    }
} catch(Exception e) when (e is System.Security.Cryptography.CryptographicException or ArgumentException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException) {
    // No path, password, certificate subject, inner exception or other sensitive material in logs.
    identity?.Dispose();lan?.Dispose();Console.WriteLine("CERTIFICATE_REJECTED; no listener started.");
    return 3;
}
using var selectedIdentity=identity;
using var selectedLan=lan;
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
OwnedPublication? publication=null;
if(publishLab)
{
    try
    {
        publication=OwnedPublication.Enroll(args[8],Environment.GetEnvironmentVariable("RUNNER_TEMP")??"",TimeProvider.System);
    }
    catch(Exception e) when(OwnedPublication.IsExpectedBoundaryFailure(e))
    {
        Console.WriteLine("PUBLICATION_DESTINATION_REJECTED; no listener started.");return 3;
    }
}
// An ordinary standalone/manual CLI never gains monitor authority. Only
// a verified protected normal guided owner entry after existing trust/adapter
// qualification may offer a separate read-only capability.
using var normalMonitor=guidedOwner is not null&&identity.IsCurrent()&&(lan==null||lan.IsCurrent())?
    HostedCoarseMonitor.CreateNormalOwner(normalOwnerProof):null;
if(windowedOwner&&normalMonitor is null){Console.WriteLine("SHARED_MONITOR_UNAVAILABLE; no listener started.");return 3;}
if(guidedOwner is not null&&normalMonitor is null)Console.WriteLine("SHARED_MONITOR_UNAVAILABLE; pairing/status only.");
var anchoredMonitor=labMonitor??normalMonitor;
using var state=new Pairing(TimeProvider.System,transferLab,anchoredMonitor!=null,publication,preview!=null);
var start=TimeProvider.System.GetTimestamp();
var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[],ApplicationName=Assembly.GetExecutingAssembly().GetName().Name});
builder.WebHost.UseKestrel(options=>{
    options.AddServerHeader=false;
    options.Limits.MaxConcurrentConnections=24;options.Limits.MaxRequestBodySize=1024;
    options.Limits.MaxRequestHeadersTotalSize=4096; options.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(5);
    options.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(10);
    options.Listen(bindAddress,0, ep=>{
        ep.Protocols=Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1;
        ep.UseHttps(new TlsHandshakeCallbackOptions{
            HandshakeTimeout=TimeSpan.FromSeconds(5),
            OnConnection=hello=>{
                if(lan!=null&&lan.AdmitHandshake((hello.Connection.LocalEndPoint as IPEndPoint)?.Address,
                    (hello.Connection.RemoteEndPoint as IPEndPoint)?.Address)!=PrivateLanLease.Admission.Allowed)
                    throw new AuthenticationException("Interface, peer or budget unavailable");
                if(!identity.IsCurrent()){lan?.Revoke();throw new AuthenticationException("Identity unavailable");}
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
var monitor=anchoredMonitor!=null?new MonitorCoordinator(anchoredMonitor,state,
    ()=>!app.Lifetime.ApplicationStopping.IsCancellationRequested&&identity.IsCurrent()&&(lan==null||lan.IsCurrent())):null;
var resources=new Dictionary<string,(string Mime,byte[] Bytes)>(StringComparer.Ordinal);
foreach(var (url,asset,type) in new[]{("/","index.html","text/html"),("/ui.css","ui.css","text/css"),("/ui.js","ui.js","text/javascript")}){
    using var file=Assembly.GetExecutingAssembly().GetManifestResourceStream("Nexora.Connect.Web."+asset) ?? throw new InvalidOperationException("Missing UI asset");
    using var bytes=new MemoryStream(); file.CopyTo(bytes);
    var content=bytes.ToArray();
    if(url=="/")content=Encoding.UTF8.GetBytes(ConnectPage.Render(Encoding.UTF8.GetString(content),privateLan));
    resources[url]=(type,content);
}
var rateSync=new object();var hits=new Queue<long>();
app.Run(async c=>{
    c.Response.Headers.CacheControl="no-store"; c.Response.Headers["X-Content-Type-Options"]="nosniff";
    c.Response.Headers["Referrer-Policy"]="no-referrer";c.Response.Headers["X-Frame-Options"]="DENY";
    c.Response.Headers["Permissions-Policy"]="microphone=(), camera=(), geolocation=(), display-capture=(), clipboard-read=(), clipboard-write=()";
    c.Response.Headers.ContentSecurityPolicy="default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; form-action 'none'; base-uri 'none'; object-src 'none'";
    var host=bindAddress+":"+c.Connection.LocalPort;
    bool peerOk;
    if(lan!=null){
        if(!c.Request.IsHttps||c.Request.Host.Value!=host||c.Request.QueryString.HasValue){c.Response.StatusCode=403;return;}
        var admission=lan.AdmitRequest(c.Connection.LocalIpAddress,c.Connection.RemoteIpAddress);
        if(admission!=PrivateLanLease.Admission.Allowed){c.Response.StatusCode=admission==PrivateLanLease.Admission.Throttled?429:403;return;}
        peerOk=true;
    }else peerOk=IPAddress.Loopback.Equals(c.Connection.RemoteIpAddress)&&IPAddress.Loopback.Equals(c.Connection.LocalIpAddress);
    bool identityOk=identity.IsCurrent();
    if(!identityOk)lan?.Revoke();
    if(!peerOk || !c.Request.IsHttps || !identityOk || c.Request.Host.Value!=host || c.Request.QueryString.HasValue){c.Response.StatusCode=403;return;}
    var path=c.Request.Path.Value??"";
    if(c.Request.Method=="GET"&&resources.TryGetValue(path,out var item)){c.Response.ContentType=item.Mime+"; charset=utf-8";await c.Response.Body.WriteAsync(item.Bytes,c.RequestAborted);return;}
    bool isTransfer=transferLab && path is ("/v1/transfer/request" or "/v1/transfer/status" or "/v1/transfer/chunk" or "/v1/transfer/cancel");
    bool isPreview=preview!=null&&path is ("/v1/preview/request" or "/v1/preview/status" or "/v1/preview/cancel");
    if(c.Request.Method!="POST" || (path is not ("/v1/pair" or "/v1/cancel" or "/v1/claim" or "/v1/status" or "/v1/disconnect") && !isTransfer && !isPreview && !(monitor!=null&&path=="/v1/monitor"))){c.Response.StatusCode=404;return;}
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
    if(isPreview)
    {
        if(c.Request.Headers["X-Nexora-Proof"].Count!=1){c.Response.StatusCode=400;return;}
        string proof=c.Request.Headers["X-Nexora-Proof"].ToString();
        if(path=="/v1/preview/request")
        {
            if(data.Count!=1||!data.TryGetValue("kind",out var kind)){c.Response.StatusCode=400;return;}
            if(state.RequestPreview(proof,kind) is not {} request){c.Response.StatusCode=403;return;}
            Console.WriteLine("PREVIEW_REQUEST "+request.Id+" "+PreviewRequests.Kind);
            await c.Response.WriteAsJsonAsync(request,c.RequestAborted);return;
        }
        if(data.Count!=1||!data.TryGetValue("id",out var id)){c.Response.StatusCode=400;return;}
        if(path=="/v1/preview/cancel"){c.Response.StatusCode=state.CancelPreview(proof,id)?204:403;return;}
        if(state.PreviewStatus(proof,id) is not {} status){c.Response.StatusCode=403;return;}
        await c.Response.WriteAsJsonAsync(status,c.RequestAborted);return;
    }
    if(data.Count!=0 || c.Request.Headers["X-Nexora-Proof"].Count!=1){c.Response.StatusCode=400;return;}
    var secret=c.Request.Headers["X-Nexora-Proof"].ToString();
    if(path=="/v1/monitor" && monitor!=null){
        var bytes=await monitor.Read(secret,c.RequestAborted);
        if(bytes==null){c.Response.StatusCode=403;return;}
        c.Response.ContentType="application/json; charset=utf-8";
        await c.Response.Body.WriteAsync(bytes,c.RequestAborted);return;
    }
    if(path=="/v1/claim"){
        var result=state.Claim(secret);if(result.Status=="invalid"){c.Response.StatusCode=403;return;}
        await c.Response.WriteAsJsonAsync(new{status=result.Status,session=result.Session},c.RequestAborted);return;
    }
    if(path=="/v1/cancel"){c.Response.StatusCode=state.Cancel(secret)?204:403;return;}
    if(path=="/v1/disconnect"){c.Response.StatusCode=state.Disconnect(secret)?204:403;return;}
    if(state.Status(secret) is not {} device){c.Response.StatusCode=403;return;}
    var capabilities=new List<string>{"connect.status","connect.disconnect"};
    if(transferLab)capabilities.Add(SyntheticTransferLab.Capability);
    if(publishLab)capabilities.Add(SyntheticTransferLab.PublicationCapability);
    if(monitor!=null&&state.MonitorActive(secret,monitor.Current))capabilities.Add(
        monitorLab?Pairing.MonitorCapability:sharedMonitorLab?Pairing.SharedMonitorLabCapability:Pairing.SharedMonitorCapability);
    if(preview!=null&&state.PreviewGranted(secret))capabilities.Add(PreviewRequests.Capability);
    await c.Response.WriteAsJsonAsync(new{version=1,device,transport=privateLan?"tls-private-lan":"tls-loopback",capabilities,uptimeSeconds=(long)TimeProvider.System.GetElapsedTime(start).TotalSeconds},c.RequestAborted);
});
if(lan!=null&&(!lan.IsCurrent()||!identity.IsCurrent()))return 4;
await app.StartAsync();
var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
if(!Uri.TryCreate(address,UriKind.Absolute,out var bound)||bound.Scheme!="https"||
    bound.Host!=bindAddress.ToString()||bound.Port<=0||bound.AbsolutePath!="/"||bound.Query.Length!=0||
    lan!=null&&!lan.IsCurrent()){await app.StopAsync();return 4;}
// Protected windowed route never enters console input or leaves a hidden
// listener. Closing or failure of its sole native owner panel ends all grants.
if(windowedOwner)
{
    try
    {
        if(!OperatingSystem.IsWindows()||!identity.IsCurrent()||lan!=null&&!lan.IsCurrent()||
            PairingQr.Create(bindAddress,bound.Port) is not {} ownerQr)return 4;
        var outcome=await OwnerPanel.ShowAsync(state,ownerQr,
            ()=>identity.IsCurrent()&&(lan==null||lan.IsCurrent()),app.Lifetime.ApplicationStopping,monitor,windowed:true);
        return outcome==OwnerPanel.Result.Stop?0:4;
    }
    finally
    {
        state.OwnerRevokeAll();lan?.Revoke();
        await app.StopAsync(TimeSpan.FromSeconds(3));
    }
}
Console.WriteLine("\nENROLLED LEAF_SHA256 "+identity.Leaf.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256));
Console.WriteLine("ENROLLED CA_SHA256 "+identity.Root.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256));
Console.WriteLine("CONNECT "+address);
if(privateLan)Console.WriteLine("LAN_URL_ONLY (no code or credential in URL/QR). Use only a separately trusted TLS client.");
Console.WriteLine("Owner console: qr | invite | list | approve ID | revoke ID | quit. Only approve the matching id shown on your client.");
var ownerPanelSupported=OperatingSystem.IsWindows() && !transferLab && !monitorLab && !previewLab &&
    (!Console.IsInputRedirected && !Console.IsOutputRedirected && !Console.IsErrorRedirected ||
     hosted && (storeFixture||sharedMonitorLab));
if(ownerPanelSupported)Console.WriteLine("Windows owner panel: panel (QR, invitations and exact device approval; no admin endpoint).");
if(monitor!=null)Console.WriteLine(monitorLab?"Synthetic hosted monitor laboratory. Owner-only commands: allow-monitor ID | revoke-monitor ID":
    sharedMonitorLab?"Synthetic hosted sibling monitor laboratory. Owner-only commands: allow-monitor ID | revoke-monitor ID":
    "Optional local read-only CPU/RAM. One device grant for 120 seconds, no automatic sampling. Owner: allow-monitor ID | revoke-monitor ID");
if(preview!=null)Console.WriteLine("Synthetic hosted Night preview only. Owner: allow-preview DEVICE_ID | preview-list | approve-preview REQUEST_ID | reject-preview REQUEST_ID | revoke-preview DEVICE_ID");
if(transferLab)Console.WriteLine("Synthetic transfer lab. transfer-list | transfer-approve ID | transfer-reject ID");
if(publishLab)Console.WriteLine("Synthetic publication lab only. Review verified job then explicitly issue transfer-publish ID; one fixed new file, no overwrite.");
else if(transferLab)Console.WriteLine("No disk destination.");
bool guidedPanel=guidedOwner!=null;
async Task<string?> NextOwnerLine(){
    if(lan!=null&&(!lan.IsCurrent()||!identity.IsCurrent())){lan.Revoke();return null;}
    // The setup submit explicitly requested this owner UI; it opens the
    // already-authorized listener's QR panel, not an invitation or session.
    if(guidedPanel){guidedPanel=false;return "panel";}
    if(lan==null)return await Console.In.ReadLineAsync();
    // Console read may block synchronously; stop waiting and close the listener at expiry or
    // observed interface invalidation regardless of whether the operator types again.
    try{return await Task.Run(()=>Console.ReadLine()).WaitAsync(lan.Remaining,lan.Invalidated);}
    catch(Exception e) when(e is TimeoutException or OperationCanceledException){return null;}
}
for(string? line;(line=await NextOwnerLine())!=null && line!="quit";){
    if(lan!=null&&(!lan.IsCurrent()||!identity.IsCurrent())){lan.Revoke();break;}
    if(line=="qr"){
        // Read-only owner action, never creates or consumes an invitation or session.
        // Existing endpoint, TLS identity and LAN lease remain the only trust boundary.
        if(!identity.IsCurrent()){lan?.Revoke();Console.WriteLine("QR_UNAVAILABLE; server identity revoked.");if(lan!=null)break;continue;}
        var qr=PairingQr.Create(bindAddress,bound.Port);
        if(qr==null){Console.WriteLine("QR_UNAVAILABLE; endpoint not qualified.");continue;}
        Console.WriteLine("QR_URL_ONLY "+qr.Origin);
        if(!qr.TryWriteOwner())
            Console.WriteLine("QR_UNAVAILABLE; terminal cannot display the QR. Enter the exact HTTPS URL manually.");
        Console.WriteLine("QR opens URL only; independently verify TLS trust, then type invite for the separate one-use code and approve the matching request ID.");
    }
    else if(line=="panel"){
        if(!ownerPanelSupported || !OperatingSystem.IsWindows() || !identity.IsCurrent() ||
            PairingQr.Create(bindAddress,bound.Port) is not {} qr)
        {Console.WriteLine("PANEL_UNAVAILABLE");continue;}
        var outcome=await OwnerPanel.ShowAsync(state,qr,
            ()=>identity.IsCurrent()&&(lan==null||lan.IsCurrent()),app.Lifetime.ApplicationStopping,monitor);
        Console.WriteLine(outcome==OwnerPanel.Result.Unavailable?"PANEL_UNAVAILABLE":"PANEL_CLOSED");
        if(outcome==OwnerPanel.Result.Stop)break;
    }
    else if(line=="invite"){var code=state.InviteCode();Console.WriteLine(code==null?"LIMIT":"INVITE "+code+" (90s)");}
    else if(line=="list"){foreach(var entry in state.List())Console.WriteLine(entry);Console.WriteLine("LIST_END");}
    else if(line.StartsWith("approve ",StringComparison.Ordinal)){Console.WriteLine(state.Approve(line[8..])?"APPROVED":"DENIED");}
    else if(line.StartsWith("revoke ",StringComparison.Ordinal)){Console.WriteLine(state.Revoke(line[7..])?"REVOKED":"NOT_FOUND");}
    else if(monitor!=null && line.StartsWith("allow-monitor ",StringComparison.Ordinal)){
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Console.WriteLine(await monitor.Grant(line[14..],limit.Token)?"MONITOR_ALLOWED":"MONITOR_DENIED");
    }
    else if(monitor!=null && line.StartsWith("revoke-monitor ",StringComparison.Ordinal))
        Console.WriteLine(state.RevokeMonitor(line[15..])?"MONITOR_REVOKED":"MONITOR_NOT_FOUND");
    else if(preview!=null&&line.StartsWith("allow-preview ",StringComparison.Ordinal))
        Console.WriteLine(identity.IsCurrent()&&state.AllowPreview(line[14..])?"PREVIEW_ALLOWED":"PREVIEW_DENIED");
    else if(preview!=null&&line.StartsWith("revoke-preview ",StringComparison.Ordinal))
        Console.WriteLine(state.RevokePreview(line[15..])?"PREVIEW_REVOKED":"PREVIEW_NOT_FOUND");
    else if(preview!=null&&line=="preview-list")
    {foreach(string entry in state.PreviewList())Console.WriteLine(entry);Console.WriteLine("PREVIEW_LIST_END");}
    else if(preview!=null&&line.StartsWith("reject-preview ",StringComparison.Ordinal))
        Console.WriteLine(state.RejectPreview(line[15..])?"PREVIEW_REJECTED":"PREVIEW_NOT_FOUND");
    else if(preview!=null&&line.StartsWith("approve-preview ",StringComparison.Ordinal))
    {
        if(!identity.IsCurrent()||state.ApprovePreview(line[16..]) is not {} permit)
            Console.WriteLine("PREVIEW_DENIED");
        else Console.WriteLine(await preview.OpenAsync(state,permit,()=>identity.IsCurrent(),app.Lifetime.ApplicationStopping)?"PREVIEW_SHOWN":"PREVIEW_UNAVAILABLE");
    }
    else if(transferLab && line=="transfer-list"){foreach(var item in state.TransferList())Console.WriteLine(item);Console.WriteLine("TRANSFER_LIST_END");}
    else if(transferLab && line.StartsWith("transfer-approve ",StringComparison.Ordinal)){Console.WriteLine(state.ApproveTransfer(line[17..])?"TRANSFER_APPROVED":"TRANSFER_DENIED");}
    else if(publishLab && line.StartsWith("transfer-publish ",StringComparison.Ordinal))
    {
        publication!.ResetDiagnostic();
        var result=state.PublishTransfer(line[17..],()=>identity.IsCurrent()&&!app.Lifetime.ApplicationStopping.IsCancellationRequested);
        Console.WriteLine(publication.LastDiagnostic.Line); // exact hosted lab, enum/status codes only
        Console.WriteLine("TRANSFER_PUBLICATION "+result.ToString().ToUpperInvariant());
    }
    else if(transferLab && line.StartsWith("transfer-reject ",StringComparison.Ordinal)){Console.WriteLine(state.RejectTransfer(line[16..])?"TRANSFER_REJECTED":"TRANSFER_NOT_FOUND");}
    else Console.WriteLine("UNKNOWN_COMMAND");
}
await app.StopAsync(TimeSpan.FromSeconds(3));
if(preview!=null&&!await preview.StopAsync())
{Console.WriteLine("PREVIEW_CLEANUP_UNCONFIRMED");return 4;}
return 0;
