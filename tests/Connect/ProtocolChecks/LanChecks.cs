using Nexora.Connect;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static class LanChecks
{
    internal static void Run(Action<bool,string> check)
    {
        uint A(string text)=>PrivateLanPolicy.V4(IPAddress.Parse(text))!.Value;
        foreach(var valid in new[]{"10.12.0.5","172.16.0.8","172.31.9.9","192.168.7.42"})
            check(PrivateLanPolicy.ParsePrivate(valid)==A(valid),"canonical RFC1918 IPv4");
        foreach(var invalid in new[]{"0.0.0.0","127.0.0.1","169.254.1.1","100.64.1.1","172.15.1.1","172.32.0.1","192.169.1.2",
                     "8.8.8.8","224.0.0.1","255.255.255.255","::1","::ffff:192.168.1.1","192.168.01.2","192.168.1","0xc0a80101",
                     " 192.168.1.2","localhost","192.168.1.2:443","https://192.168.1.2"})
            check(PrivateLanPolicy.ParsePrivate(invalid)==null,"noncanonical/nonprivate address rejected");
        uint target=A("192.168.7.42");
        check(PrivateLanPolicy.Confirm(target,"BIND 192.168.7.42")&&!PrivateLanPolicy.Confirm(target,"BIND 192.168.7.43")&&
            !PrivateLanPolicy.Confirm(target,"bind 192.168.7.42")&&!PrivateLanPolicy.Confirm(target,"BIND 192.168.7.42 ")&&
            !PrivateLanPolicy.Confirm(target,null),"explicit exact owner consent only");
        var wire=new LanObservation(target,24,7,17,Guid.NewGuid(),Guid.NewGuid(),true,true,true,6,6,0,14,2,0,5,1,1,1);
        check(PrivateLanPolicy.Eligible(wire)&&PrivateLanPolicy.Select(target,new[]{wire})==wire,"single observed qualified wired interface");
        var wifi=wire with{ManagedType=71,NativeType=71,PhysicalMedium=9};
        check(PrivateLanPolicy.Eligible(wifi),"qualified native WLAN observation");
        foreach(var rejected in new[]{
            wire with{Prefix=23},wire with{Prefix=8},wire with{Prefix=31},wire with{Prefix=32},
            wire with{Address=A("192.168.7.0")},wire with{Address=A("192.168.7.255")},
            wire with{Index=0},wire with{Luid=0},wire with{InterfaceGuid=Guid.Empty},wire with{NetworkGuid=Guid.Empty},
            wire with{ManagedUp=false},wire with{Preferred=false},wire with{GuidMatches=false},wire with{ManagedType=71},
            wire with{TunnelType=1},wire with{NativeType=131,ManagedType=131},wire with{PhysicalMedium=0},
            wire with{PhysicalMedium=8},wire with{AccessType=3},wire with{DirectionType=1},
            wire with{Flags=4},wire with{Flags=1},wire with{Flags=7},wire with{Flags=13},
            wire with{Flags=21},wire with{Flags=37},wire with{Flags=69},wire with{Flags=133},
            wire with{OperStatus=2},wire with{AdminStatus=2},wire with{MediaConnectState=2}})
            check(!PrivateLanPolicy.Eligible(rejected),"unsafe or ambiguous interface state rejected");
        check(PrivateLanPolicy.Select(target,new[]{wire,wire with{ManagedUp=false}})==null,"duplicate assignment rejected");
        check(PrivateLanPolicy.Select(target,new[]{wire with{Address=A("192.168.7.43")}})==null,"no address fallback");
        check(PrivateLanPolicy.PeerAllowed(wire,A("192.168.7.1"))&&PrivateLanPolicy.PeerAllowed(wire,A("192.168.7.254")),"same-subnet IPv4 host candidates");
        foreach(var peer in new[]{"192.168.7.0","192.168.7.255","192.168.8.1","10.0.0.2","8.8.8.8","127.0.0.1","224.0.0.1"})
            check(!PrivateLanPolicy.PeerAllowed(wire,A(peer)),"out-of-scope peer denied");
        var narrow=wire with{Address=A("192.168.7.5"),Prefix=30};
        check(PrivateLanPolicy.PeerAllowed(narrow,A("192.168.7.6"))&&!PrivateLanPolicy.PeerAllowed(narrow,A("192.168.7.7")),"exact /30 host bounds");
        IReadOnlyList<LanObservation> now=new[]{wire};
        var lease=PrivateLanLease.Acquire(target,_=>now)!;
        check(lease.AdmitRequest(IPAddress.Parse("192.168.7.42"),IPAddress.Parse("192.168.7.21"))==PrivateLanLease.Admission.Allowed,"local and peer endpoint validated");
        check(lease.AdmitRequest(IPAddress.Loopback,IPAddress.Parse("192.168.7.21"))==PrivateLanLease.Admission.Denied &&
              lease.AdmitRequest(IPAddress.Parse("192.168.7.42"),IPAddress.Parse("::ffff:192.168.7.21"))==PrivateLanLease.Admission.Denied,"different local address or IPv6 rejected");
        now=new[]{wire with{NetworkGuid=Guid.NewGuid()}};
        check(!lease.IsCurrent(),"network identity change denied");
        now=new[]{wire};check(!lease.IsCurrent(),"observed change remains latched after restoration");
        lease=PrivateLanLease.Acquire(target,_=>now)!;now=new[]{wire with{Luid=18}};check(!lease.IsCurrent(),"adapter LUID reuse denied");
        now=new[]{wire};lease=PrivateLanLease.Acquire(target,_=>now)!;now=[];check(!lease.IsCurrent(),"address removed denied");
        check(PrivateLanLease.Acquire(target,_=>throw new NetworkInformationException())==null,"failure to query active interface denies initial lease");
        bool fail=false;lease=PrivateLanLease.Acquire(target,_=>fail?throw new NetworkInformationException():new[]{wire})!;
        fail=true;check(!lease.IsCurrent(),"observed adapter query failure latches denial");fail=false;check(!lease.IsCurrent(),"query recovery cannot restore old lease");
        var budgetClock=new Fake();int observed=0;var localIp=IPAddress.Parse("192.168.7.42");var peerIp=IPAddress.Parse("192.168.7.21");
        using(var bounded=PrivateLanLease.Acquire(target,_=>{observed++;return new[]{wire};},budgetClock)!){
            check(bounded.AdmitHandshake(localIp,IPAddress.Parse("192.168.8.2"))==PrivateLanLease.Admission.Denied&&observed==1,"out-of-subnet handshake denied before interface query");
            bool allAllowed=Enumerable.Range(0,32).All(_=>bounded.AdmitHandshake(localIp,peerIp)==PrivateLanLease.Admission.Allowed);
            check(allAllowed&&observed==33,"32 authorized handshake observations per window");
            check(bounded.AdmitHandshake(localIp,peerIp)==PrivateLanLease.Admission.Throttled&&observed==33&&!bounded.Invalidated.IsCancellationRequested,"handshake pressure skips expensive query, no latch");
            allAllowed=Enumerable.Range(0,80).All(_=>bounded.AdmitRequest(localIp,peerIp)==PrivateLanLease.Admission.Allowed);
            check(allAllowed&&observed==113,"separate request budget for all requests");
            check(bounded.AdmitRequest(localIp,peerIp)==PrivateLanLease.Admission.Throttled&&observed==113&&!bounded.Invalidated.IsCancellationRequested,"request pressure skips expensive query, no latch");
            budgetClock.Advance(9);check(bounded.AdmitHandshake(localIp,peerIp)==PrivateLanLease.Admission.Throttled,"window not reset prematurely");
            budgetClock.Advance(1);check(bounded.AdmitHandshake(localIp,peerIp)==PrivateLanLease.Admission.Allowed&&
                bounded.AdmitRequest(localIp,peerIp)==PrivateLanLease.Admission.Allowed&&observed==115,"monotonic window recovers with actual identity recheck");
        }
        var leaseClock=new Fake();
        using(var bounded=PrivateLanLease.Acquire(target,_=>new[]{wire},leaseClock)!){
            leaseClock.Advance(899);check(bounded.IsCurrent()&&bounded.Remaining==TimeSpan.FromSeconds(1),"LAN authorization lease under 15 minutes");
            leaseClock.Advance(1);check(!bounded.IsCurrent()&&bounded.Invalidated.IsCancellationRequested,"LAN lease expires and signals listener stop");
        }
        check(WindowsLanObservation.KnownAbi(),"MIB_IF_ROW2 known explicit layout");
        if(OperatingSystem.IsWindows()&&Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted")
            check(WindowsLanObservation.HostedLoopbackAbiProbe(),"Windows actual read-only loopback ABI; no LAN bind");
        else Console.WriteLine("NOT_RUN: actual Windows hosted loopback-only ABI probe");

        // Test actual DER SAN parsing against generated public leaf certificates, no listeners/OS stores.
        using var key=RSA.Create(2048);var expected=IPAddress.Parse("192.168.7.42");
        X509Certificate2 Cert(Action<SubjectAlternativeNameBuilder>? populate)
        {
            var req=new CertificateRequest("CN=NEXORA LAN test fixture",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            if(populate!=null){var san=new SubjectAlternativeNameBuilder();populate(san);req.CertificateExtensions.Add(san.Build());}
            return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(2));
        }
        using(var exact=Cert(x=>x.AddIpAddress(expected)))
            check(ServerIdentity.HasExactlyOneIpSan(exact,expected)&&!ServerIdentity.HasExactlyOneIpSan(exact,IPAddress.Loopback)&&
                !ServerIdentity.HasExactlyOneIpSan(exact,IPAddress.Parse("192.168.7.43")),"exact actual IPv4 SAN, no loopback/other host mismatch");
        using(var multi=Cert(x=>{x.AddIpAddress(expected);x.AddIpAddress(IPAddress.Loopback);}))
            check(!ServerIdentity.HasExactlyOneIpSan(multi,expected),"additional IP SAN refused");
        using(var dns=Cert(x=>{x.AddIpAddress(expected);x.AddDnsName("example.invalid");}))
            check(!ServerIdentity.HasExactlyOneIpSan(dns,expected),"additional DNS SAN refused");
        using(var email=Cert(x=>{x.AddIpAddress(expected);x.AddEmailAddress("fixture@example.invalid");}))
            check(!ServerIdentity.HasExactlyOneIpSan(email,expected),"additional other GeneralName SAN refused");
        using(var noSan=Cert(null))check(!ServerIdentity.HasExactlyOneIpSan(noSan,expected),"CN does not replace SAN");
        using(var mapped=Cert(x=>x.AddIpAddress(IPAddress.Parse("::ffff:192.168.7.42"))))
            check(!ServerIdentity.HasExactlyOneIpSan(mapped,expected),"IPv6 mapped SAN refused");
        using(var loop=Cert(x=>x.AddIpAddress(IPAddress.Loopback)))check(ServerIdentity.HasExactlyOneIpSan(loop,IPAddress.Loopback),"existing loopback identity retained");

        using var template=typeof(Pairing).Assembly.GetManifestResourceStream("Nexora.Connect.Web.index.html")!;
        using var reader=new StreamReader(template);var html=reader.ReadToEnd();
        var local=ConnectPage.Render(html,false);var lan=ConnectPage.Render(html,true);
        check(local.Contains("HTTPS / Loopback")&&!local.Contains("{{CONNECT_"),"actual local page template remains local");
        check(lan.Contains("HTTPS / Private LAN")&&lan.Contains("Не игнорируй предупреждения сертификата")&&
            !lan.Contains("{{CONNECT_")&&lan.Contains("id=\"transferlab\" hidden"),"actual LAN page truthful trust warning and hidden lab");
    }
}
