using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nexora.Core;

// Read-only format predicates, never deserialize an extension or execute code.
// Keys are read only to identify cache entries; they are never logged or returned.
internal static class CareFormatsV9
{
    internal const int MaxFile = 32 * 1024 * 1024;
    internal static readonly string[] Labels =
    [
        "Браузеры Chromium · одиночные HTTP-записи · 30 дней",
        "Firefox · незакреплённые HTTP-записи · 30 дней",
        "VS Code · загруженные пакеты расширений · 30 дней",
        "Go · результаты компиляции · 30 дней",
        "MSBuild · закрытые отчёты о сбоях · 30 дней",
        "Java · завершённые отчёты HotSpot · 30 дней",
        "npm · копии tar.gz пакетов · 30 дней",
        "Firefox · миниатюры посещённых страниц · 30 дней"
    ];
    internal static readonly string[] Ids = ["chromium.http.simple.v5", "firefox.http.cache2.v3", "vscode.downloaded-vsix", "go.build-output.sha256","msbuild.crash-report","hotspot.fatal-report","npm.content-v2.tarball","firefox.pagethumbs.png"];
    internal static bool IsNew(CareRegistry.Kind k) => k is >= CareRegistry.Kind.ChromiumHttp and <= CareRegistry.Kind.FirefoxThumb;
    static uint LE(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32LittleEndian(b);
    static uint BE(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32BigEndian(b);
    static ulong LE64(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt64LittleEndian(b);
    static bool IsHttpKey(ReadOnlySpan<byte> raw, bool firefox)
    {
        foreach (byte value in raw) if (value is < 32 or > 126) return false;
        string key = Encoding.ASCII.GetString(raw);
        string url;
        if (firefox) {
            // Normal non-private profile only. No anonymous, pinned or offline namespace.
            if (!key.StartsWith(':')) return false;
            url = key[1..];
        } else {
            // Resource URL is last in a partitioned GET key, after the isolation origins.
            if (!key.StartsWith("1/0/", StringComparison.Ordinal)) return false;
            url = key[(key.LastIndexOf(' ') + 1)..];
            if (url == key) url = key[4..];
        }
        return Uri.TryCreate(url, UriKind.Absolute, out var u) &&
            (u.Scheme == "http" || u.Scheme == "https") && u.UserInfo.Length == 0 && u.Host.Length != 0;
    }
    internal static bool Identifies(CareRegistry.Kind kind, string name, Stream f)
    {
        if (!f.CanSeek || f.Length is < 64 or > MaxFile) return false;
        try {
            f.Position = 0;
            return kind switch {
                CareRegistry.Kind.ChromiumHttp => Chromium(name, f),
                CareRegistry.Kind.FirefoxHttp => Firefox(name, f),
                CareRegistry.Kind.Vsix => Vsix(name, f),
                CareRegistry.Kind.NpmTarball => Tarball(f),
                CareRegistry.Kind.FirefoxThumb => Thumbnail(name, f),
                CareRegistry.Kind.MsbuildFailure => Diagnostic(name, f, true),
                CareRegistry.Kind.JavaFatal => Diagnostic(name, f, false),
                // Bound to the canonical content hash by MatchesDigest after reading the whole file.
                CareRegistry.Kind.GoBuild => Regex.IsMatch(name, @"\A[0-9a-f]{64}-d\z"),
                _ => false
            };
        } catch (Exception e) when (e is IOException or InvalidDataException or JsonException or ArgumentException or NotSupportedException) { return false; }
        finally { f.Position = 0; }
    }
    internal static bool MatchesDigest(CareRegistry.Kind kind, string name, string digest) =>
        kind != CareRegistry.Kind.GoBuild || name[..64].Equals(digest, StringComparison.OrdinalIgnoreCase);
    // Normalized diagnostic subset only. Never widens the V9 production predicates.
    internal static bool IsNormalizedHttp(CareRegistry.Kind kind,string name,Stream f)
    {
        if(f.Length<100 || f.Length>MaxFile)return false;
        f.Position=0;
        try { return kind switch {CareRegistry.Kind.ChromiumHttp=>Chromium(name,f,true),
                  CareRegistry.Kind.FirefoxHttp=>Firefox(name,f,true),_=>false}; }
        finally {f.Position=0;}
    }
    private static bool NarrowHttpKey(byte[] key,bool firefox)
    {
        if (key.Any(c=>c<32 || c>126))return false;
        string s=Encoding.ASCII.GetString(key);string prefix=firefox?":":"1/0/";
        if(!s.StartsWith(prefix,StringComparison.Ordinal))return false;
        s=s[prefix.Length..];
        bool Url(string input,bool origin){
            int start=input.StartsWith("https://",StringComparison.Ordinal)?8:input.StartsWith("http://",StringComparison.Ordinal)?7:0;
            if(start==0)return false;
            int slash=input.IndexOf('/',start);if(slash<0)slash=input.Length;
            if((!origin && slash==input.Length) || (origin && slash!=input.Length) ||
                input[slash..].Any(c=>c<33 || c>126 || c is '\\' or '#'))return false;
            string[] hp=input[start..slash].Split(':');
            if(hp.Length>2 || (hp.Length==2 && (hp[1].Length is <1 or >5 || !hp[1].All(char.IsAsciiDigit) ||
               !ushort.TryParse(hp[1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out ushort port) || port==0)))return false;
            return hp[0].Length is >=1 and <=253 && hp[0].Split('.').All(v=>v.Length is >=1 and <=63 && v[0]!='-' && v[^1]!='-' && v.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'));
        }
        if(!firefox && s.StartsWith("_dk_",StringComparison.Ordinal)) {
            var fields=s[4..].Split(' ',4);
            return fields.Length is 2 or 3 && Url(fields[^1],false) && fields[..^1].All(f=>Url(f,true));
        }
        return Url(s,false);
    }
    static bool Chromium(string name, Stream f, bool narrow=false)
    {
        if (!Regex.IsMatch(name, @"\A[0-9a-f]{16}_0\z") || f.Length < 100) return false;
        Span<byte> h = stackalloc byte[24]; f.ReadExactly(h);
        uint n = LE(h[12..]);
        if (LE64(h) != 0xfcfb6d1ba7725c30 || LE(h[8..]) != 5 || LE(h[20..]) != 0 ||
            n is < 8 or > 4096 || 24L + n + 80 > f.Length) return false;
        var key = new byte[n]; f.ReadExactly(key);
        if ((!IsHttpKey(key,false) || (narrow && !NarrowHttpKey(key,false))) || name[..16] != LE64(SHA1.HashData(key)).ToString("x16")) return false;
        f.Position = f.Length - 24; f.ReadExactly(h);
        uint size = LE(h[16..]);
        if (LE64(h) != 0xf4fa6f45970d41d8 || LE(h[8..]) is not (2 or 3) ||
            LE(h[20..]) != 0 || size == 0 || size > 1024*1024 || 24L + n + 80 + size > f.Length) return false;
        f.Position = f.Length - 56;
        Span<byte> keyProof = stackalloc byte[32]; f.ReadExactly(keyProof);
        if (!keyProof.SequenceEqual(SHA256.HashData(key))) return false;
        f.Position = f.Length - 80 - size; f.ReadExactly(h);
        return LE64(h) == 0xf4fa6f45970d41d8 && LE(h[8..]) <= 1 && LE(h[20..]) == 0;
    }
    static bool Firefox(string name, Stream f, bool narrow=false)
    {
        if (!Regex.IsMatch(name, @"\A[0-9A-F]{40}\z")) return false;
        Span<byte> buf = stackalloc byte[32]; f.Position = f.Length - 4; f.ReadExactly(buf[..4]);
        long offset = BE(buf), hdr = offset + 4 + 2 * ((offset + 262143) / 262144);
        if (hdr + 33 >= f.Length - 4 || f.Length - offset > 1024*1024) return false;
        f.Position = hdr; f.ReadExactly(buf);
        uint n = BE(buf[24..]);
        if (BE(buf) != 3 || BE(buf[28..]) != 0 || n is < 8 or > 4096 || hdr+32+n+1 >= f.Length-4) return false;
        var key = new byte[n]; f.ReadExactly(key);
        if (f.ReadByte() != 0 || (!IsHttpKey(key,true) || (narrow && !NarrowHttpKey(key,true))) || Convert.ToHexString(SHA1.HashData(key)) != name) return false;
        // An ordinary HTTP response, not a local scheme / offline application record.
        var metadata = new byte[checked((int)(f.Length - 4 - f.Position))]; f.ReadExactly(metadata);
        return metadata.AsSpan().IndexOf("response-head\0HTTP/"u8) >= 0;
    }
    internal static string? DiagnosticPid(string name,bool msbuild) {
        var match=Regex.Match(name,msbuild?@"\AMSBuild_pid-([1-9][0-9]{0,8})_[0-9a-f]{32}\.failure\.txt\z":@"\Ahs_err_pid([1-9][0-9]{0,8})\.log\z",RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }
    static bool Diagnostic(string name,Stream f,bool msbuild) {
        string? pid=DiagnosticPid(name,msbuild);
        if(pid==null || f.Length>4*1024*1024)return false;
#if NEXORA_BENCH_STACK_BUFFERS
        // Opt-in comparison leg only. The same bytes and decoding are used;
        // at most 4096+96 bytes of stack, no data-dependent unbounded allocation.
        Span<byte> head = stackalloc byte[(int)Math.Min(4096,f.Length)];
#else
        var head=new byte[(int)Math.Min(4096,f.Length)];
#endif
        f.ReadExactly(head);
        string first=Encoding.UTF8.GetString(head).TrimStart('\ufeff').Replace("\r\n","\n",StringComparison.Ordinal);
        f.Position=f.Length-Math.Min(f.Length,96);
#if NEXORA_BENCH_STACK_BUFFERS
        Span<byte> tail=stackalloc byte[(int)(f.Length-f.Position)];
#else
        var tail=new byte[f.Length-f.Position];
#endif
        f.ReadExactly(tail);
        string end=Encoding.UTF8.GetString(tail).TrimEnd('\r','\n');
        return msbuild ? first.StartsWith($"UNHANDLED EXCEPTIONS FROM PROCESS {pid}:\n=====================\n", StringComparison.Ordinal) &&
            first.Contains("Exception", StringComparison.Ordinal) && end.EndsWith("\n===================",StringComparison.Ordinal) :
            first.StartsWith("#\n# A fatal error has been detected by the Java Runtime Environment:",StringComparison.Ordinal) &&
            first.Contains(", pid="+pid+", tid=",StringComparison.Ordinal) && first.Contains("# JRE version:",StringComparison.Ordinal) &&
            end.EndsWith("\nEND.",StringComparison.Ordinal);
    }

    internal static bool IsThumbnailName(string name) => name.Length == 36 &&
        name.EndsWith(".png", StringComparison.Ordinal) &&
        name.AsSpan(0,32).IndexOfAnyExcept("0123456789abcdef") < 0;

    static bool Thumbnail(string name, Stream f) {
        long length=f.Length;
        if(!IsThumbnailName(name) || length>2*1024*1024)return false;
        // Never decode page content or allocate proportional to the image payload.
        Span<byte> header=stackalloc byte[8];
        Span<byte> block=stackalloc byte[8192];
        f.ReadExactly(header);
        if(!header.SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))return false;
        bool data=false;
        for(int chunk=0;chunk<128 && length-f.Position>=12;chunk++) {
            f.ReadExactly(header);
            uint len=BE(header);
            if(len>length-f.Position-4)return false;
            var tag=header[4..];
            bool idat=tag.SequenceEqual("IDAT"u8)&&len>0;
            bool end=tag.SequenceEqual("IEND"u8);
            if(chunk==0) {
                if(!tag.SequenceEqual("IHDR"u8)||len!=13)return false;
            } else if(end) {
                if(len!=0 || !data || f.Position+4!=length)return false;
            } else if(!idat && (data || !(tag.SequenceEqual("sRGB"u8)&&len==1 ||
                 tag.SequenceEqual("gAMA"u8)&&len==4 || tag.SequenceEqual("cHRM"u8)&&len==32 ||
                 tag.SequenceEqual("pHYs"u8)&&len==9)))return false;

            uint crc=0xffffffff;
            foreach(byte value in tag)crc=(crc>>8)^PngCrc[(crc^value)&255];
            for(uint left=len;left>0;) {
                int count=(int)Math.Min(left,(uint)block.Length);
                var sample=block[..count];
                f.ReadExactly(sample);
                foreach(byte value in sample)crc=(crc>>8)^PngCrc[(crc^value)&255];
                left-=(uint)count;
            }
            if(chunk==0 && (BE(block) is <16 or >2048 || BE(block[4..]) is <16 or >2048 ||
                 block[8]!=8 || block[9] is not (2 or 6) || !block[10..13].SequenceEqual(new byte[]{0,0,0})))return false;
            f.ReadExactly(header[..4]);
            if((crc^0xffffffff)!=BE(header))return false;
            if(end)return true;
            data|=idat;
        }
        return false;
    }
    static readonly uint[] PngCrc=Enumerable.Range(0,256).Select(i=>{
        uint n=(uint)i;for(int k=0;k<8;k++)n=(n>>1)^((n&1)!=0?0xedb88320u:0);return n;
    }).ToArray();

    static bool Tarball(Stream f) {
        Span<byte> wrapper=stackalloc byte[3]; f.ReadExactly(wrapper);
        if (!wrapper.SequenceEqual(new byte[]{31,139,8}))return false;
        f.Position=0;
        using var gzip=new GZipStream(f,CompressionMode.Decompress,true);
        // No extraction. No path resolution. Only accept archives with a normal,
        // checksum-confirmed package.json header near the start. Limit all inflation.
        byte[] probe=new byte[128*1024];
        int got=gzip.ReadAtLeast(probe,probe.Length,false);
        for(int p=0, items=0;p+512<=got && items++<128;) {
            var h=probe.AsSpan(p,512);p+=512;
            string entry=Encoding.ASCII.GetString(h[..100]).TrimEnd('\0');
            if(!entry.StartsWith("package/",StringComparison.Ordinal) || entry.Split('/').Any(x=>x=="..") ||
                !h.Slice(257,5).SequenceEqual("ustar"u8))return false;
            static int Oct(ReadOnlySpan<byte> part) {
                int n=0;bool saw=false;
                foreach(byte c in part) {
                    if(c==0 || c==32)continue;
                    if(c<48||c>55 || n>int.MaxValue/8-8)return -1;
                    saw=true;n=n*8+c-48;
                }
                return saw?n:-1;
            }
            int size=Oct(h.Slice(124,12)), sum=0;
            for(int j=0;j<512;j++)sum+=(j is >=148 and <156)?32:h[j];
            if(sum!=Oct(h.Slice(148,8)) || size<0 || size>got-p)return false;
            if(entry=="package/package.json" && (h[156]==0||h[156]=='0')) {
                if(size is <2 or >65536)return false;
                using var j=JsonDocument.Parse(probe.AsMemory(p,size),new JsonDocumentOptions{MaxDepth=24});
                if(j.RootElement.ValueKind!=JsonValueKind.Object)return false;
                return j.RootElement.TryGetProperty("name",out var a) && a.ValueKind==JsonValueKind.String &&
                    a.GetString() is {Length:>0 and <=214} && j.RootElement.TryGetProperty("version",out var v) &&
                    v.ValueKind==JsonValueKind.String && v.GetString() is {Length:>0 and <128};
            }
            p+=((size+511)/512)*512;
        }
        return false;
    }

    internal static bool VsixName(string value) => value.Length <= 180 &&
        Regex.IsMatch(value, @"\A[a-z0-9][a-z0-9-]*\.[a-z0-9][a-z0-9-]*-[0-9]+\.[0-9]+\.[0-9]+(?:-win32-(?:x64|arm64|ia32))?\z", RegexOptions.CultureInvariant);
    static bool Vsix(string name, Stream f)
    {
        if (!VsixName(name)) return false;
        Span<byte> head = stackalloc byte[22]; f.ReadExactly(head[..4]);
        if (!head[..4].SequenceEqual("PK\x03\x04"u8)) return false;
        f.Position=f.Length-22; f.ReadExactly(head);
        uint cd = LE(head[12..]), pos=LE(head[16..]); int entries=BinaryPrimitives.ReadUInt16LittleEndian(head[10..]);
        if (LE(head) != 0x06054b50 || LE(head[4..]) != 0 || entries is < 3 or > 2048 ||
            BinaryPrimitives.ReadUInt16LittleEndian(head[8..]) != entries || cd > 2*1024*1024 || (long)pos+cd != f.Length-22 ||
            BinaryPrimitives.ReadUInt16LittleEndian(head[20..]) != 0) return false;
        f.Position=0; using var zip=new ZipArchive(f, ZipArchiveMode.Read, true);
        if (zip.Entries.Count != entries || zip.Entries.Count(e => e.FullName == "extension/package.json") != 1 ||
            zip.GetEntry("extension.vsixmanifest") == null || zip.GetEntry("[Content_Types].xml") == null) return false;
        var pkg = zip.GetEntry("extension/package.json")!;
        if (pkg.Length is < 2 or > 65536) return false;
        using var s=pkg.Open(); var bytes = new byte[(int)pkg.Length]; s.ReadExactly(bytes); if(s.ReadByte()!=-1) return false;
        using var j=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=24});
        var r=j.RootElement;
        string? Prop(string p) => r.ValueKind==JsonValueKind.Object && r.TryGetProperty(p,out var v) && v.ValueKind==JsonValueKind.String ? v.GetString() : null;
        string id=$"{Prop("publisher")}.{Prop("name")}-{Prop("version")}".ToLowerInvariant();
        return name==id || name==id+"-win32-x64" || name==id+"-win32-arm64" || name==id+"-win32-ia32";
    }
}
