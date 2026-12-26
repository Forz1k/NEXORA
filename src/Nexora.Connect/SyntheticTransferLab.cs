using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Nexora.Connect;

/// <summary>One fixed authored fixture, streamed verification only. No path, filesystem, content retention or publication APIs.
/// Pairing serializes every operation (including revoke/expiry) under its single grant lock.</summary>
internal sealed class SyntheticTransferLab(TimeProvider clock)
{
    internal const string Name = "nexora-connect-fixture.txt";
    internal const string MediaType = "text/plain";
    internal const string Capability = "connect.synthetic-transfer";
    internal const int ChunkBytes = 512;
    private static readonly byte[] Expected = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("NEXORA CONNECT SYNTHETIC TRANSFER FIXTURE v1.\n",96)));
    internal static int Size => Expected.Length;
    internal static string Sha256 { get; } = Convert.ToHexString(SHA256.HashData(Expected));
    internal static byte[] ForTestOnly() => Expected.ToArray();
    internal sealed record Receipt(string Id,string Phase,int Received,int Size,string Sha256,string? VerifiedSha256,bool Published,string Storage);
    private sealed class Job(string id,string deviceId,long started):IDisposable
    {
        internal readonly string Id=id, DeviceId=deviceId;
        internal readonly long Started=started;
        internal string Phase="pending";
        internal int Received;
        internal string? VerifiedSha256;
        internal IncrementalHash Hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        internal Receipt Read()=>new(Id,Phase,Received,Size,Sha256,VerifiedSha256,false,"memory-only");
        public void Dispose()=>Hash.Dispose();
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
            jobs.Count>=Pairing.Limit || jobs.ContainsKey(deviceId))return null;
        var id=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var job=new Job(id,deviceId,clock.GetTimestamp());jobs.Add(deviceId,job);return job.Read();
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
        job.Received+=bytes.Length;job.Phase="receiving";
        if(job.Received==Size)
        {
            var computed=Convert.ToHexString(job.Hash.GetHashAndReset());
            if(computed!=Sha256){Remove(deviceId);return null;}
            job.VerifiedSha256=computed;
            job.Phase="verified";
        }
        // Only receipt metadata survives; no chunk bytes can be recovered or published.
        return job.Read();
    }
    internal string[] List()=>jobs.Values.Select(j=>$"TRANSFER {j.Id} DEVICE {j.DeviceId} {Name} {j.Received}/{Size} {j.Phase}").ToArray();
}
