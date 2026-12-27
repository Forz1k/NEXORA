using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Nexora.Connect;

/// <summary>One fixed authored fixture. Ordinary lab retains no payload; optional
/// hosted publication lab retains only the verified synthetic bytes in memory.
/// Pairing serializes every operation (including revoke/expiry) under its single grant lock.</summary>
internal sealed class SyntheticTransferLab(TimeProvider clock, OwnedPublication? publication=null) : IDisposable
{
    internal const string Name = "nexora-connect-fixture.txt";
    internal const string MediaType = "text/plain";
    internal const string Capability = "connect.synthetic-transfer";
    internal const string PublicationCapability = "connect.synthetic-publication";
    internal const int ChunkBytes = 512;
    private static readonly byte[] Expected = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("NEXORA CONNECT SYNTHETIC TRANSFER FIXTURE v1.\n",96)));
    internal static int Size => Expected.Length;
    internal static string Sha256 { get; } = Convert.ToHexString(SHA256.HashData(Expected));
    internal static byte[] ForTestOnly() => Expected.ToArray();
    internal static bool IsExactFixture(ReadOnlySpan<byte> bytes)=>bytes.SequenceEqual(Expected);
    internal sealed record Receipt(string Id,string Phase,int Received,int Size,string Sha256,string? VerifiedSha256,bool Published,string Storage);
    private sealed class Job(string id,string deviceId,long started,bool retain):IDisposable
    {
        internal readonly string Id=id, DeviceId=deviceId;
        internal readonly long Started=started;
        internal string Phase="pending";
        internal int Received;
        internal string? VerifiedSha256;
        internal IncrementalHash Hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        internal byte[]? Exact=retain?new byte[Size]:null;
        internal bool Published;
        internal Receipt Read()=>new(Id,Phase,Received,Size,Sha256,VerifiedSha256,Published,
            Published?"owner-file":Phase=="publish-unconfirmed"?"unconfirmed":"memory-only");
        internal void Forget()
        {
            if(Exact is {} bytes)CryptographicOperations.ZeroMemory(bytes);
            Exact=null;
        }
        public void Dispose(){Forget();Hash.Dispose();}
    }
    private readonly Dictionary<string,Job> jobs = new(StringComparer.Ordinal);
    internal void Expire()
    {
        var now=clock.GetTimestamp();
        foreach(var job in jobs.Values.Where(j=>clock.GetElapsedTime(j.Started,now)>=TimeSpan.FromSeconds(90)).ToArray())
            Remove(job.DeviceId);
    }
    internal Receipt? Request(string deviceId,string name,string size,string sha256,string mime)
    {
        if(name!=Name || size!=Size.ToString(CultureInfo.InvariantCulture) || sha256!=Sha256 || mime!=MediaType ||
            jobs.Count>=Pairing.Limit || jobs.ContainsKey(deviceId) ||
            publication is not null && (!publication.Available || jobs.Count!=0))return null;
        var id=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var job=new Job(id,deviceId,clock.GetTimestamp(),publication!=null);jobs.Add(deviceId,job);return job.Read();
    }
    private Job? Owned(string deviceId,string id) =>
        id.Length==32 && jobs.TryGetValue(deviceId,out var j) && j.Id==id ? j : null;
    internal Receipt? Status(string deviceId,string id)=>Owned(deviceId,id)?.Read();
    internal bool Approve(string id)
    {
        var job=jobs.Values.SingleOrDefault(x=>x.Id==id);
        if(job is not {Phase:"pending"})return false;
        job.Phase="approved";return true;
    }
    internal bool Reject(string id)
    {
        var job=jobs.Values.SingleOrDefault(x=>x.Id==id);
        return job!=null && Remove(job.DeviceId);
    }
    internal bool Cancel(string deviceId,string id)=>Owned(deviceId,id)!=null && Remove(deviceId);
    internal bool Remove(string deviceId)
    {
        if(!jobs.Remove(deviceId,out var j))return false;
        j.Dispose();return true;
    }
    internal Receipt? AddChunk(string deviceId,string id,int offset,ReadOnlySpan<byte> bytes)
    {
        var job=Owned(deviceId,id);
        if(job is null || job.Phase is not ("approved" or "receiving"))return null;
        // Exact size/encoding/content; no file parser, path or attacker-chosen byte output.
        if(offset!=job.Received || bytes.Length!=Math.Min(ChunkBytes,Size-job.Received) ||
            !bytes.SequenceEqual(Expected.AsSpan(job.Received,bytes.Length)))
        { Remove(deviceId);return null; }
        job.Hash.AppendData(bytes);
        if(job.Exact is {} retained)bytes.CopyTo(retained.AsSpan(job.Received));
        job.Received+=bytes.Length;job.Phase="receiving";
        if(job.Received==Size)
        {
            var computed=Convert.ToHexString(job.Hash.GetHashAndReset());
            if(computed!=Sha256){Remove(deviceId);return null;}
            job.VerifiedSha256=computed;
            job.Phase="verified";
        }
        // Ordinary lab still retains metadata only; hosted publication bytes
        // remain bounded until separate local approval, expiry or revocation.
        return job.Read();
    }
    internal OwnedPublication.Result Publish(string id,Func<string,bool> valid)
    {
        if(publication==null||jobs.Values.SingleOrDefault(x=>x.Id==id) is not {Phase:"verified",VerifiedSha256:not null,Exact:not null} job ||
            job.VerifiedSha256!=Sha256 || job.Received!=Size ||
            clock.GetElapsedTime(job.Started)>=TimeSpan.FromSeconds(90) || !valid(job.DeviceId))
            return OwnedPublication.Result.Denied;
        // The local owner command separately authorizes publishing THIS
        // complete verified transfer. Request/pair/upload grant is not that.
        var result=publication.Publish(job.Exact,()=>clock.GetElapsedTime(job.Started)<TimeSpan.FromSeconds(90)&&valid(job.DeviceId));
        job.Forget();
        job.Published=result==OwnedPublication.Result.Published;
        job.Phase=result switch
        {
            OwnedPublication.Result.Published=>"published",
            OwnedPublication.Result.PublicationUnconfirmed or OwnedPublication.Result.CleanupUnconfirmed=>"publish-unconfirmed",
            _=>"publish-failed",
        };
        return result;
    }
    public void Dispose(){foreach(var id in jobs.Keys.ToArray())Remove(id);}
    internal string[] List()=>jobs.Values.Select(j=>$"TRANSFER {j.Id} DEVICE {j.DeviceId} {Name} {j.Received}/{Size} {j.Phase}").ToArray();
}
