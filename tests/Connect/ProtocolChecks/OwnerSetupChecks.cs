using Nexora.Connect;
using System.Runtime.Versioning;
using Mode=Nexora.Connect.OwnerSetupSelection.Mode;

internal static class OwnerSetupChecks
{
    internal const string PathFixture=@"C:\Nexora UI fixture\root.pem";
    internal const string AddressFixture="192.168.77.42";
    internal static readonly string Leaf=new('A',64),Ca=new('B',64);
    internal static readonly byte[] Bytes="NEXORA CONNECT OWNED PUBLIC READ PROOF (not a certificate)\n"u8.ToArray();
    internal static void Run(Action<bool,string> check)
    {
        OwnerSetupSelection? Select(Mode m,string ip,string path,string leaf,string ca)=>
            OwnerSetupSelection.Validate(m,ip,path,leaf,ca,out _);
        check(Select(Mode.None,"",PathFixture,Leaf,Ca)==null,"guided mode requires explicit choice");
        check(Select(Mode.Local,"",PathFixture,Leaf,Ca)?.ExistingArguments().SequenceEqual(["--tls-current-user-cert",PathFixture,Leaf,Ca])==true,
            "guided local selection maps only to exact existing store route");
        check(Select(Mode.PrivateLan,AddressFixture,PathFixture,Leaf,Ca)?.ExistingArguments().SequenceEqual(["--tls-private-lan",AddressFixture,PathFixture,Leaf,Ca])==true,
            "guided private selection maps only to exact existing LAN route");
        check(Select(Mode.Local,AddressFixture,PathFixture,Leaf,Ca)==null,"guided local rejects a stale hidden LAN address");
        foreach(var ip in new[]{"","127.0.0.1","1.1.1.1","192.168.077.42","192.168.77.42:443","10.0.0.1 ","::1","169.254.1.2"})
            check(Select(Mode.PrivateLan,ip,PathFixture,Leaf,Ca)==null,"guided invalid private address rejected");
        foreach(var path in new[]{@"\\host\share\root.pem",@"C:root.pem",@"C:\x\..\root.pem",@"C:\x\.\root.pem",
                    @"C:/x/root.pem",@"C:\x\file:root.pem",@"C:\x \root.pem",@"C:\CON\root.pem",@"C:\LPT¹.pem",
                    @"C:\root.pfx",@"C:\x\root.pem ",@"\\?\C:\root.pem",@"C:\x\\root.pem",@"C:\x\root?.pem"})
            check(Select(Mode.Local,"",path,Leaf,Ca)==null,"guided unsafe path syntax rejected");
        check(Select(Mode.Local,"",@"D:\Русский путь\root.PEM",Leaf,Ca)!=null,"guided canonical Unicode local PEM syntax");
        check(Select(Mode.Local,"",PathFixture,"0",Ca)==null&&Select(Mode.Local,"",PathFixture,Leaf,"G"+Ca[1..])==null,
            "guided separate exact DER fingerprints required");
    }
    private static void HostedOnly()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("NEXORA_CONNECT_SETUP_HOSTED")!="1"||
            !Console.IsInputRedirected||!Console.IsOutputRedirected||!Console.IsErrorRedirected)
            throw new InvalidOperationException("Explicit hosted setup fixture required.");
    }
    [SupportedOSPlatform("windows")]
    internal static async Task Ui(string expected)
    {
        HostedOnly();
        // This friend executable deliberately calls ONLY the form, never the
        // Program startup path or any certificate/interface/listener API.
        var result=await OwnerSetupPanel.ShowAsync();
        if(expected=="cancel"&&result.Status==OwnerSetupPanel.Status.Cancelled&&result.Selection==null)
            Console.WriteLine("OWNED_SETUP_CANCELLED");
        else if(result is {Status:OwnerSetupPanel.Status.Submitted,Selection:{} value}&&
            ((expected=="local"&&value.ExistingArguments().SequenceEqual(["--tls-current-user-cert",PathFixture,Leaf,Ca]))||
             (expected=="lan"&&value.ExistingArguments().SequenceEqual(["--tls-private-lan",AddressFixture,PathFixture,Leaf,Ca]))))
            Console.WriteLine("OWNED_SETUP_EXACT_"+expected.ToUpperInvariant());
        else throw new InvalidOperationException("Owned setup result mismatch.");
    }
    [SupportedOSPlatform("windows")]
    internal static async Task BindUi(string expected)
    {
        HostedOnly();
        if(expected is not ("confirm" or "cancel" or "stale"))throw new InvalidOperationException("Unknown bind fixture.");
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var result=await OwnerSetupPanel.ConfirmBindAsync(PrivateLanPolicy.ParsePrivate(AddressFixture)!.Value,24,
            ()=>expected!="stale"||clock.ElapsedMilliseconds<5000);
        if(result!=(expected=="confirm"))throw new InvalidOperationException("Owned bind result mismatch.");
        Console.WriteLine("OWNED_BIND_"+expected.ToUpperInvariant());
    }
    [SupportedOSPlatform("windows")]
    internal static void Read(string root,string scenario)
    {
        HostedOnly();
        string runner=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")!);
        if(!string.Equals(Path.GetFullPath(root),root,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(Path.GetDirectoryName(root),runner,StringComparison.OrdinalIgnoreCase)||
            !Path.GetFileName(root).StartsWith("nexora-connect-setup-",StringComparison.Ordinal))
            throw new InvalidOperationException("Owned temporary reader fixture required.");
        string name=scenario switch{
            "valid"=>"root.pem","nested"=>@"sub\root.pem","hardlink"=>"hardlink.pem",
            "junction"=>@"junction\root.pem","oversized"=>"oversized.pem","empty"=>"empty.pem",
            "missing"=>"missing.pem",_=>throw new InvalidOperationException("Unknown reader fixture.")};
        byte[]? found=null;
        try{found=OwnerSetupPublicCa.Read(Path.Combine(root,name));}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {if(scenario is "valid" or "nested")throw;Console.WriteLine("OWNED_CA_REJECTED");return;}
        if(scenario is not ("valid" or "nested")||!found.SequenceEqual(Bytes))
            throw new InvalidOperationException("Unexpected public reader result.");
        Console.WriteLine("OWNED_CA_EXACT");
    }
}
