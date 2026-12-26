using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

if(args.Length==2&&args[0]=="--provision-owned-store")
{
    if(!OperatingSystem.IsWindows())return 2;
    return await OwnedStoreFixture.Run(args[1]);
}
if(args.Length==3&&args[0]=="--assert-provisioned")
{
    if(!OperatingSystem.IsWindows()||!OwnedStoreFixture.Presence(args[1],args[2],true))return 5;
    Console.WriteLine("EXACT_OWNED_LEAF_ONLY");return 0;
}

// Read-only exact fingerprint check in disposable hosted Windows only. No cert contents,
// subjects or unrelated identifiers leave the checker; no store opened for writes.
if(args.Length==3 && args[0]=="--assert-absent")
{
    if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
        args.Skip(1).Any(x=>x.Length!=64||!x.All(char.IsAsciiHexDigit)))return 2;
    foreach(var loc in new[]{StoreLocation.CurrentUser,StoreLocation.LocalMachine})
        foreach(var name in new[]{StoreName.My,StoreName.CertificateAuthority,StoreName.Root})
        {
            using var store=new X509Store(name,loc);
            store.Open(OpenFlags.ReadOnly|OpenFlags.OpenExistingOnly);
            var all=store.Certificates;
            try{
                foreach(var pin in args.Skip(1))
                {
                    var found=all.FindByThumbprint(HashAlgorithmName.SHA256,pin);
                    try{if(found.Count!=0)return 5;}
                    finally{foreach(var match in found)match.Dispose();}
                }
            }finally{foreach(var cert in all)cert.Dispose();}
        }
    Console.WriteLine("EXACT_FIXTURE_CERTIFICATES_ABSENT");
    return 0;
}

// Test-only, short-lived private PKI. Root private key never exported.
// Caller provides a randomized synthetic password over its own stdin pipe.
if (args.Length != 2 || !Directory.Exists(args[0])) return 2;
var password = Console.ReadLine();
if (string.IsNullOrEmpty(password) || password.Length<32) return 2;
var dir=Path.GetFullPath(args[0]);var variant=args[1];
if(variant is not ("valid" or "wrong-san" or "missing-eku" or "expired" or "ordinary"))return 2;
var now=DateTimeOffset.UtcNow;
using var rootKey=RSA.Create(2048);using var leafKey=RSA.Create(2048);
var rootReq=new CertificateRequest("CN="+(variant=="ordinary"?"Example non-fixture CA":"NEXORA Connect synthetic root"),rootKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,true,0,true));
rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign|X509KeyUsageFlags.CrlSign,true));
using var root=rootReq.CreateSelfSigned(now.AddMinutes(-60),now.AddMinutes(40));
var leafReq=new CertificateRequest("CN="+(variant=="ordinary"?"Example non-fixture leaf":"NEXORA Connect synthetic leaf"),leafKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
leafReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
if(variant!="missing-eku")leafReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},false));
var names=new SubjectAlternativeNameBuilder();names.AddIpAddress(variant=="wrong-san"?IPAddress.Parse("127.0.0.2"):IPAddress.Loopback);
leafReq.CertificateExtensions.Add(names.Build());
using var publicLeaf=leafReq.Create(root,now.AddMinutes(variant=="expired"?-30:-5),now.AddMinutes(variant=="expired"?-1:30),RandomNumberGenerator.GetBytes(16));
using var leaf=publicLeaf.CopyWithPrivateKey(leafKey);
var pfxPath=Path.Combine(dir,"leaf.pfx");var rootPath=Path.Combine(dir,"root.pem");
if(File.Exists(pfxPath)||File.Exists(rootPath))return 2;
// Restrict test leaf private-key archive to current user when available (test-owned private directory on all OS).
var writeOptions = new FileStreamOptions{Mode=FileMode.CreateNew,Access=FileAccess.Write};
if(!OperatingSystem.IsWindows())writeOptions.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
using(var secret=File.Open(pfxPath,writeOptions))
    secret.Write(leaf.ExportPkcs12(Pkcs12ExportPbeParameters.Pbes2Aes256Sha256,password));
File.WriteAllText(rootPath,root.ExportCertificatePem());
Console.WriteLine(JsonSerializer.Serialize(new{leafPin=leaf.GetCertHashString(HashAlgorithmName.SHA256),caPin=root.GetCertHashString(HashAlgorithmName.SHA256)}));
return 0;
