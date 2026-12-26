using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

[SupportedOSPlatform("windows")]
internal static class OwnedStoreFixture
{
    internal static bool IsHosted()=>Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted";
    internal static bool Presence(string leafPin,string caPin,bool provisioned)
    {
        if(!IsHosted()||new[]{leafPin,caPin}.Any(x=>x.Length!=64||!x.All(char.IsAsciiHexDigit)))return false;
        foreach(var loc in new[]{StoreLocation.CurrentUser,StoreLocation.LocalMachine})
        foreach(var name in new[]{StoreName.My,StoreName.CertificateAuthority,StoreName.Root}){
            using var store=new X509Store(name,loc);store.Open(OpenFlags.ReadOnly|OpenFlags.OpenExistingOnly);
            var all=store.Certificates;
            try{
                var leaf=all.FindByThumbprint(HashAlgorithmName.SHA256,leafPin);
                var ca=all.FindByThumbprint(HashAlgorithmName.SHA256,caPin);
                try{
                    int want=provisioned&&loc==StoreLocation.CurrentUser&&name==StoreName.My?1:0;
                    if(ca.Count!=0||leaf.Count!=want||want==1&&!leaf[0].HasPrivateKey)return false;
                }finally{foreach(var match in leaf)match.Dispose();foreach(var match in ca)match.Dispose();}
            }finally{foreach(var cert in all)cert.Dispose();}
        }
        return true;
    }

    // Explicit, test-owned hosted provisioning: only a newly created random-name key and the
    // exact generated leaf may be added/deleted. Never install a CA, touch an unrelated entry,
    // enumerate/export private keys, or operate on a real owner machine.
    internal static async Task<int> Run(string dir)
    {
        if(!IsHosted()||!Console.IsInputRedirected||!Console.IsOutputRedirected||!Console.IsErrorRedirected||
            !Directory.Exists(dir)||Directory.EnumerateFileSystemEntries(dir).Any())return 2;
        var provider=CngProvider.MicrosoftSoftwareKeyStorageProvider;
        string keyName="NEXORA.Connect.QA."+Guid.NewGuid().ToString("N"); // non-exportable and fresh, no overwrite
        if(CngKey.Exists(keyName,provider))return 2;
        var parameters=new CngKeyCreationParameters{Provider=provider,KeyUsage=CngKeyUsages.Signing,ExportPolicy=CngExportPolicies.None};
        parameters.Parameters.Add(new CngProperty("Length",BitConverter.GetBytes(2048),CngPropertyOptions.None));
        using var key=CngKey.Create(CngAlgorithm.Rsa,keyName,parameters);
        string? leafPin=null,caPin=null;bool attemptedAdd=false;byte[]? leafDer=null;bool clean=false;
        try{
            using var leafKey=new RSACng(key);
            using var rootKey=RSA.Create(2048);
            var now=DateTimeOffset.UtcNow;
            var rootReq=new CertificateRequest("CN=NEXORA Connect synthetic root",rootKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,true,0,true));
            rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign|X509KeyUsageFlags.CrlSign,true));
            using var root=rootReq.CreateSelfSigned(now.AddMinutes(-60),now.AddMinutes(40));
            var leafReq=new CertificateRequest("CN=NEXORA Connect synthetic leaf",leafKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
            leafReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
            leafReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},false));
            var names=new SubjectAlternativeNameBuilder();names.AddIpAddress(IPAddress.Loopback);
            leafReq.CertificateExtensions.Add(names.Build());
            using var publicLeaf=leafReq.Create(root,now.AddMinutes(-5),now.AddMinutes(30),RandomNumberGenerator.GetBytes(16));
            using var leaf=publicLeaf.CopyWithPrivateKey(leafKey);
            leafDer=leaf.RawData;leafPin=leaf.GetCertHashString(HashAlgorithmName.SHA256);caPin=root.GetCertHashString(HashAlgorithmName.SHA256);
            if(!Presence(leafPin,caPin,false))throw new CryptographicException("Unexpected existing fixture");
            using(var store=new X509Store(StoreName.My,StoreLocation.CurrentUser)){
                store.Open(OpenFlags.ReadWrite|OpenFlags.OpenExistingOnly);
                attemptedAdd=true;store.Add(leaf);
            }
            if(!Presence(leafPin,caPin,true))throw new CryptographicException("Unexpected provisioning result");
            using(var file=File.Open(Path.Combine(dir,"root.pem"),FileMode.CreateNew,FileAccess.Write))
            using(var writer=new StreamWriter(file))writer.Write(root.ExportCertificatePem());
            Console.WriteLine("PROVISIONED "+JsonSerializer.Serialize(new{leafPin,caPin}));Console.Out.Flush();
            // The test controller must explicitly ask to remove the exact leaf; EOF/timeout also cleans.
            string? line=await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2));
            if(line=="remove"){
                RemoveExact(leafPin,leafDer);
                if(!Presence(leafPin,caPin,false))throw new CryptographicException("Fixture leaf removal failed");
                Console.WriteLine("REMOVED_LEAF");Console.Out.Flush();
                line=await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(1));
                if(line=="restore"){
                    if(!Presence(leafPin,caPin,false))throw new CryptographicException("Fixture restoration precondition failed");
                    // Restore only the same owned leaf and key to test that observed revocation is sticky.
                    using(var store=new X509Store(StoreName.My,StoreLocation.CurrentUser)){
                        store.Open(OpenFlags.ReadWrite|OpenFlags.OpenExistingOnly);
                        store.Add(leaf);
                    }
                    if(!Presence(leafPin,caPin,true))throw new CryptographicException("Fixture restoration failed");
                    Console.WriteLine("RESTORED_OWNED_LEAF");Console.Out.Flush();
                    _=await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(1));
                }
            }
        }
        finally{
            try{
                if(attemptedAdd&&leafPin!=null&&leafDer!=null)RemoveExact(leafPin,leafDer);
                clean=leafPin==null||caPin==null||Presence(leafPin,caPin,false);
            }finally{
                // Delete only the handle that this fixture created, never a path or arbitrary name.
                key.Delete();
                clean=clean&&!CngKey.Exists(keyName,provider);
            }
        }
        if(!clean)return 5;
        Console.WriteLine("OWNED_STORE_AND_KEY_CLEANED");return 0;
    }

    private static void RemoveExact(string leafPin,byte[] der)
    {
        using var store=new X509Store(StoreName.My,StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite|OpenFlags.OpenExistingOnly);
        var all=store.Certificates;
        try{
            var found=all.FindByThumbprint(HashAlgorithmName.SHA256,leafPin);
            try{
                if(found.Count==0)return;
                if(found.Count!=1||!found[0].RawData.SequenceEqual(der))throw new CryptographicException("Fixture identity changed");
                store.Remove(found[0]);
            }finally{foreach(var match in found)match.Dispose();}
        }finally{foreach(var cert in all)cert.Dispose();}
    }
}
