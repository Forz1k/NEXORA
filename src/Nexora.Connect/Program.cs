using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Nexora.Connect;

if (!args.SequenceEqual(new[]{"--loopback"})) {
    Console.WriteLine("NEXORA Connect · local device pairing. Start explicitly with --loopback. No LAN listener.");
    return args.Length==0?0:2;
}
var state=new Pairing(TimeProvider.System);
var start=TimeProvider.System.GetTimestamp();
var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[],ApplicationName=Assembly.GetExecutingAssembly().GetName().Name});
builder.WebHost.UseKestrel(options=>{
    options.AddServerHeader=false;
    options.Limits.MaxConcurrentConnections=24;options.Limits.MaxRequestBodySize=1024;
    options.Limits.MaxRequestHeadersTotalSize=4096; options.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(5);
    options.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(10);
    options.Listen(IPAddress.Loopback,0, ep=>ep.Protocols=Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1);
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
    if(c.Connection.RemoteIpAddress is not {} ip || !IPAddress.IsLoopback(ip) || c.Request.Host.Value!=host || c.Request.QueryString.HasValue){c.Response.StatusCode=403;return;}
    var path=c.Request.Path.Value??"";
    if(c.Request.Method=="GET"&&resources.TryGetValue(path,out var item)){c.Response.ContentType=item.Mime+"; charset=utf-8";await c.Response.Body.WriteAsync(item.Bytes,c.RequestAborted);return;}
    if(c.Request.Method!="POST" || path is not ("/v1/pair" or "/v1/cancel" or "/v1/claim" or "/v1/status" or "/v1/disconnect")){c.Response.StatusCode=404;return;}
    if(c.Request.Headers.Origin.Count!=1 || c.Request.Headers.Origin[0]!="http://"+host || c.Request.Headers["Sec-Fetch-Site"].ToString() is not ("" or "same-origin") || c.Request.ContentType!="application/json"){c.Response.StatusCode=403;return;}
    // Bounded global budget. IP-based limits provide no distinct identities for loopback.
    lock(rateSync){
        var now=TimeProvider.System.GetTimestamp();
        while(hits.Count>0 && TimeProvider.System.GetElapsedTime(hits.Peek(),now)>=TimeSpan.FromSeconds(10))hits.Dequeue();
        if(hits.Count>=80){c.Response.StatusCode=429;return;}hits.Enqueue(now);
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
    if(data.Count!=0 || c.Request.Headers["X-Nexora-Proof"].Count!=1){c.Response.StatusCode=400;return;}
    var secret=c.Request.Headers["X-Nexora-Proof"].ToString();
    if(path=="/v1/claim"){
        var result=state.Claim(secret);if(result.Status=="invalid"){c.Response.StatusCode=403;return;}
        await c.Response.WriteAsJsonAsync(new{status=result.Status,session=result.Session},c.RequestAborted);return;
    }
    if(path=="/v1/cancel"){c.Response.StatusCode=state.Cancel(secret)?204:403;return;}
    if(path=="/v1/disconnect"){c.Response.StatusCode=state.Disconnect(secret)?204:403;return;}
    if(state.Status(secret) is not {} device){c.Response.StatusCode=403;return;}
    await c.Response.WriteAsJsonAsync(new{version=1,device,transport="loopback",capabilities=new[]{"connect.status","connect.disconnect"},uptimeSeconds=(long)TimeProvider.System.GetElapsedTime(start).TotalSeconds},c.RequestAborted);
});
await app.StartAsync();
var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
Console.WriteLine("CONNECT "+address);
Console.WriteLine("Owner console: invite | list | approve ID | revoke ID | quit. Only approve the matching id shown on your client.");
for(string? line;(line=await Console.In.ReadLineAsync())!=null && line!="quit";){
    if(line=="invite"){var code=state.InviteCode();Console.WriteLine(code==null?"LIMIT":"INVITE "+code+" (90s)");}
    else if(line=="list"){foreach(var entry in state.List())Console.WriteLine(entry);Console.WriteLine("LIST_END");}
    else if(line.StartsWith("approve ",StringComparison.Ordinal)){Console.WriteLine(state.Approve(line[8..])?"APPROVED":"DENIED");}
    else if(line.StartsWith("revoke ",StringComparison.Ordinal)){Console.WriteLine(state.Revoke(line[7..])?"REVOKED":"NOT_FOUND");}
    else Console.WriteLine("UNKNOWN_COMMAND");
}
await app.StopAsync(TimeSpan.FromSeconds(3));
return 0;
