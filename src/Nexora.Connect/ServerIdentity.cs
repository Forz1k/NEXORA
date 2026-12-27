using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Runtime.Versioning;
using System.Formats.Asn1;
using System.Net.Sockets;

namespace Nexora.Connect;

/// <summary>Owner-selected private loopback certificate, never a system trust-store change.</summary>
internal sealed class ServerIdentity : IDisposable
{
    internal X509Certificate2 Leaf { get; }
    internal X509Certificate2 Root { get; }
    private sealed record StoreKeyIdentity(string Name,string UniqueName);
    private readonly StoreKeyIdentity? storeKey;
    private readonly string? storePin;
    private ServerIdentity(X509Certificate2 leaf,X509Certificate2 root,StoreKeyIdentity? key=null,string? pin=null) =>
        (Leaf,Root,storeKey,storePin)=(leaf,root,key,pin);
    private int storeInvalidated;
    internal bool IsCurrent()
    {
        if(storeKey==null)return ValidNow(Leaf)&&ValidNow(Root);
        if(Volatile.Read(ref storeInvalidated)!=0)return false;
        // An observed disappearance/reassociation/expiry latches fail-closed until a fresh
        // explicit worker launch; reinstalling the same leaf must not revive prior grants.
        if(!OperatingSystem.IsWindows()||storePin==null||!ValidNow(Leaf)||!ValidNow(Root))
        {Interlocked.Exchange(ref storeInvalidated,1);return false;}
        bool match;
        try
        {
            using var current=FindPinnedCurrentUserLeaf(storePin);
            match=current.RawData.SequenceEqual(Leaf.RawData)&&ReadExistingKeyIdentity(current)==storeKey;
        }
        catch(Exception e) when(e is CryptographicException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {match=false;}
        if(!match){Interlocked.Exchange(ref storeInvalidated,1);return false;}
        // Preserve an invalidation that another request observed while this read was in flight.
        return Volatile.Read(ref storeInvalidated)==0;
    }
    static bool ValidNow(X509Certificate2 cert)
    {
        var now = DateTime.UtcNow;
        return cert.NotBefore.ToUniversalTime() <= now && now < cert.NotAfter.ToUniversalTime();
    }
    static bool PinMatches(X509Certificate2 cert, string pin)
    {
        return pin.Length == 64 && pin.All(char.IsAsciiHexDigit) &&
            CryptographicOperations.FixedTimeEquals(cert.GetCertHash(HashAlgorithmName.SHA256), Convert.FromHexString(pin));
    }
    static byte[] ReadLimitedFile(string path, int maxBytes)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length < 1 || file.Length > maxBytes) throw new CryptographicException("Invalid certificate file");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if(file.ReadByte() != -1) throw new CryptographicException("Certificate file grew");
        return bytes;
    }
    static bool StrongSigningKey(X509Certificate2 certificate)
    {
        // Restrict to SHA-2 standard signatures and ordinary RSA/NIST EC sizes.
        if (certificate.SignatureAlgorithm.Value is not
            ("1.2.840.113549.1.1.11" or "1.2.840.113549.1.1.12" or "1.2.840.113549.1.1.13" or
             "1.2.840.10045.4.3.2" or "1.2.840.10045.4.3.3" or "1.2.840.10045.4.3.4"))
            return false;
        using var rsa = certificate.GetRSAPublicKey();
        using var ec = certificate.GetECDsaPublicKey();
        return rsa is not null ? rsa.KeySize >= 2048 : ec is not null && ec.KeySize is 256 or 384 or 521;
    }
    static X509Certificate2 LoadPublicRoot(string caFile)=>LoadPublicRoot(ReadLimitedFile(caFile,16384));
    static X509Certificate2 LoadPublicRoot(byte[] exactBytes)
    {
            var pem = new UTF8Encoding(false, true).GetString(exactBytes);
            if (!PemEncoding.TryFind(pem, out var fields) || pem[fields.Label] != "CERTIFICATE" ||
                pem[..fields.Location.Start.Value].Trim().Length != 0 ||
                pem[fields.Location.End.Value..].Trim().Length != 0)
                throw new CryptographicException("Require one public PEM CA");
            return X509Certificate2.CreateFromPem(pem);
    }
    static void ValidateIdentity(X509Certificate2 leaf,X509Certificate2 root,string leafPin,string caPin,IPAddress expectedAddress)
    {
            if (!PinMatches(leaf, leafPin) || !PinMatches(root, caPin) || !leaf.HasPrivateKey ||
                root.HasPrivateKey || !ValidNow(leaf) || !ValidNow(root) ||
                leaf.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault() is not { CertificateAuthority: false } ||
                root.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault() is not { CertificateAuthority: true } ||
                !root.SubjectName.RawData.SequenceEqual(root.IssuerName.RawData) ||
                leaf.Extensions.OfType<X509KeyUsageExtension>().SingleOrDefault() is not { } keyUsage ||
                !keyUsage.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature) ||
                root.Extensions.OfType<X509KeyUsageExtension>().SingleOrDefault() is not { } caUsage ||
                !caUsage.KeyUsages.HasFlag(X509KeyUsageFlags.KeyCertSign) ||
                leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().SingleOrDefault() is not { } eku ||
                !eku.EnhancedKeyUsages.Cast<Oid>().Any(x => x.Value == "1.3.6.1.5.5.7.3.1"))
                throw new CryptographicException("Certificate policy rejected");

            if(!HasExactlyOneIpSan(leaf,expectedAddress))
                throw new CryptographicException("Exactly the selected IPv4 SAN required");
            if (!StrongSigningKey(leaf) || !StrongSigningKey(root))
                throw new CryptographicException("Unsupported or weak signing key");
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.DisableCertificateDownloads = true;
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // local PKI rehearsal; no CRL/network retrieval
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
            if (!chain.Build(leaf) || chain.ChainElements.Count != 2 ||
                !chain.ChainElements[1].Certificate.RawData.SequenceEqual(root.RawData))
                throw new CryptographicException("Direct pinned CA chain required");
    }
    internal static bool HasExactlyOneIpSan(X509Certificate2 leaf,IPAddress expected)
    {
        if(expected.AddressFamily!=AddressFamily.InterNetwork)return false;
        // Exact DER GeneralNames: a sequence containing only one tag [7] (iPAddress), 4 bytes.
        // No DNS, alternate IP, URI/email or other SAN form is accepted.
        try{
            var sans=leaf.Extensions.Cast<X509Extension>().Where(x=>x.Oid?.Value=="2.5.29.17").Take(2).ToArray();
            if(sans.Length!=1)return false;
            var outer=new AsnReader(sans[0].RawData,AsnEncodingRules.DER);
            var sequence=outer.ReadSequence();
            var ip=sequence.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific,7));
            sequence.ThrowIfNotEmpty();outer.ThrowIfNotEmpty();
            return ip.Length==4&&ip.SequenceEqual(expected.GetAddressBytes());
        }catch(AsnContentException){return false;}
    }
    static bool HasNetworkHints(X509Certificate2 leaf,X509Certificate2 root)=>
        leaf.Extensions.Cast<X509Extension>().Concat(root.Extensions.Cast<X509Extension>())
        .Any(x=>x.Oid?.Value is "1.3.6.1.5.5.7.1.1" or "2.5.29.31");

    [SupportedOSPlatform("windows")]
    private static X509Certificate2 FindPinnedCurrentUserLeaf(string pin)
    {
        if(pin.Length!=64||!pin.All(char.IsAsciiHexDigit))throw new CryptographicException("Invalid certificate pin");
        using var store=new X509Store(StoreName.My,StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly|OpenFlags.OpenExistingOnly);
        var all=store.Certificates;
        try{
            var found=all.FindByThumbprint(HashAlgorithmName.SHA256,pin);
            try{
                if(found.Count!=1 || !PinMatches(found[0],pin))throw new CryptographicException("Exactly one pinned owner leaf required");
                return new X509Certificate2(found[0]);
            }finally{foreach(var match in found)match.Dispose();}
        }finally{foreach(var cert in all)cert.Dispose();}
    }

    [SupportedOSPlatform("windows")]
    private static StoreKeyIdentity ReadExistingKeyIdentity(X509Certificate2 cert)
    {
        // First Windows owner lane intentionally accepts only ordinary user-owned persisted RSA CNG
        // software keys. No key creation/import, export of private material, delete, or machine key.
        using var key=cert.GetRSAPrivateKey();
        if(key is not RSACng rsa || rsa.Key.IsEphemeral || rsa.Key.IsMachineKey ||
            rsa.Key.Provider!=CngProvider.MicrosoftSoftwareKeyStorageProvider ||
            string.IsNullOrEmpty(rsa.Key.KeyName)||string.IsNullOrEmpty(rsa.Key.UniqueName))
            throw new CryptographicException("Pre-provisioned current-user RSA CNG key required");
        using var publicKey=cert.GetRSAPublicKey();
        if(publicKey==null || !publicKey.ExportSubjectPublicKeyInfo().SequenceEqual(rsa.ExportSubjectPublicKeyInfo()))
            throw new CryptographicException("Key does not match certificate");
        return new StoreKeyIdentity(rsa.Key.KeyName,rsa.Key.UniqueName);
    }

    [SupportedOSPlatform("windows")]
    internal static ServerIdentity LoadCurrentUser(string caFile,string leafPin,string caPin,bool synthetic,IPAddress expectedAddress) =>
        LoadCurrentUserCore(()=>LoadPublicRoot(caFile),leafPin,caPin,synthetic,expectedAddress);

    [SupportedOSPlatform("windows")]
    internal static ServerIdentity LoadCurrentUser(OwnerSetupSelection selected,IPAddress expectedAddress)
    {
        if(selected.SelectedMode==OwnerSetupSelection.Mode.Local?!IPAddress.Loopback.Equals(expectedAddress):
            PrivateLanPolicy.V4(expectedAddress)!=PrivateLanPolicy.ParsePrivate(selected.Address))
            throw new CryptographicException("Setup address changed");
        // New owner form never reopens the CA by pathname through the CLI
        // reader. One handle-bound local snapshot feeds the same exact parser,
        // trust-chain, pin, SAN, validity, key and existing-store checks.
        byte[] exact=OwnerSetupPublicCa.Read(selected.PublicCaPath);
        try{return LoadCurrentUserCore(()=>LoadPublicRoot(exact),selected.LeafPin,selected.CaPin,false,expectedAddress);}
        finally{CryptographicOperations.ZeroMemory(exact);}
    }

    [SupportedOSPlatform("windows")]
    private static ServerIdentity LoadCurrentUserCore(Func<X509Certificate2> readRoot,string leafPin,string caPin,bool synthetic,IPAddress expectedAddress)
    {
        X509Certificate2? leaf=null,root=null;
        try{
            // No synthetic test mode can authorize an alternative bind address.
            if(synthetic&&!IPAddress.Loopback.Equals(expectedAddress))throw new CryptographicException("Synthetic LAN denied");
            leaf=FindPinnedCurrentUserLeaf(leafPin);
            root=readRoot();
            ValidateIdentity(leaf,root,leafPin,caPin,expectedAddress);
            if(HasNetworkHints(leaf,root)||synthetic&&!IsSyntheticFixture(leaf,root))
                throw new CryptographicException("Unsupported certificate policy");
            var key=ReadExistingKeyIdentity(leaf);
            return new ServerIdentity(leaf,root,key,leafPin);
        }catch{leaf?.Dispose();root?.Dispose();throw;}
    }

    internal static ServerIdentity Load(string pfxFile, string caFile, string leafPin, string caPin, string password, bool fixtureStdin)
    {
        // Explicit pins are mandatory; unauthenticated arbitrary local/developer certificates are not accepted.
        var certs = new X509Certificate2Collection();
        X509Certificate2? root = null;
        byte[]? encrypted = null;
        try
        {
            if (string.IsNullOrEmpty(password) || password.Length > 256)
                throw new CryptographicException("Invalid certificate password");
            // First validate exactly one encrypted PFX snapshot with no persistent key import.
            encrypted = ReadLimitedFile(pfxFile, 65536);
            certs = X509CertificateLoader.LoadPkcs12Collection(encrypted, password, X509KeyStorageFlags.EphemeralKeySet);
            if (certs.Count != 1) throw new CryptographicException("Require leaf-only certificate with key");
            var leaf = certs[0];
            root=LoadPublicRoot(caFile);
            ValidateIdentity(leaf,root,leafPin,caPin,IPAddress.Loopback);
            if (fixtureStdin && !IsSyntheticFixture(leaf,root))
                throw new CryptographicException("Only a marked short-lived fixture is permitted via test pipe");
            if (OperatingSystem.IsWindows())
            {
                // Schannel cannot use an EphemeralKeySet private key for server TLS. Ordinary Windows
                // enrollment is intentionally BLOCKED pending an operator-owned provisioning path.
                if (!fixtureStdin || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
                    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")
                    throw new CryptographicException("Windows temporary key policy denies this invocation");
                // The direct synthetic chain needs no issuer/CRL endpoints. Refuse external fetch
                // hints as well as preventing explicit intermediate-chain enrollment in TLS context.
                if(HasNetworkHints(leaf,root))
                    throw new CryptographicException("Synthetic certificate contains network lookup hints");
                // Hosted synthetic fixture only: use a temporary current-user key container, neither
                // PersistKeySet nor Exportable. Never add anything to My, Root or any trust store.
                var validatedLeaf = leaf.RawData;
                foreach(var c in certs)c.Dispose();
                certs = new X509Certificate2Collection();
                certs = X509CertificateLoader.LoadPkcs12Collection(encrypted,password,X509KeyStorageFlags.UserKeySet);
                if(certs.Count!=1 || !certs[0].HasPrivateKey || !certs[0].RawData.SequenceEqual(validatedLeaf))
                    throw new CryptographicException("Reimported certificate mismatch");
                leaf=certs[0];
            }
            return new ServerIdentity(leaf, root);
        }
        catch
        {
            foreach (var cert in certs) cert.Dispose();
            root?.Dispose();
            throw;
        }
        finally { if(encrypted!=null)CryptographicOperations.ZeroMemory(encrypted); }
    }
    // Synthetic process harnesses can pipe an ephemeral random test password only for a separately marked
    // short-lived fixture. This is not a trusted identity or bypass; all normal pin and chain checks still run.
    static bool IsSyntheticFixture(X509Certificate2 leaf,X509Certificate2 root) =>
        leaf.GetNameInfo(X509NameType.SimpleName, false) == "NEXORA Connect synthetic leaf" &&
        root.GetNameInfo(X509NameType.SimpleName, false) == "NEXORA Connect synthetic root" &&
        leaf.NotAfter - leaf.NotBefore <= TimeSpan.FromHours(2) &&
        root.NotAfter - root.NotBefore <= TimeSpan.FromHours(2);
    internal static string? ReadPassword(bool fixtureStdin)
    {
        if (fixtureStdin)
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected || !Console.IsErrorRedirected) return null;
        }
        else if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
            return null;
        Console.Write("Certificate password (not echoed): ");
        // Test-only marked certificate path; never accept redirected passwords in the ordinary owner path.
        if (Console.IsInputRedirected)
        {
            var password = new StringBuilder();
            for (int c; (c=Console.In.Read())>=0;)
            {
                if (c=='\n') return password.ToString().TrimEnd('\r');
                if (password.Length >= 257) return null;
                password.Append((char)c);
            }
            return null;
        }
        var result = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return result.ToString(); }
            if (key.Key == ConsoleKey.Escape) return null;
            if (key.Key == ConsoleKey.Backspace) { if (result.Length > 0) result.Length--; }
            else if (!char.IsControl(key.KeyChar) && result.Length < 256) result.Append(key.KeyChar);
        }
    }
    public void Dispose() { Leaf.Dispose(); Root.Dispose(); }
}
