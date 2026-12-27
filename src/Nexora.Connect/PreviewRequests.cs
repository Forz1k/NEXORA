using System.Security.Cryptography;

namespace Nexora.Connect;

// Closed hosted preview request only. Pairing owns the single synchronization
// gate and supplies the exact authenticated device lifetime reference. No user
// profile/catalog, mutable setting, executable, path or arbitrary text.
internal sealed class PreviewRequests(TimeProvider clock)
{
    internal const string Capability="connect.synthetic-night-preview";
    internal const string Kind="night";
    internal const int GrantSeconds=90,RequestSeconds=30,VisibleSeconds=20;
    internal sealed record Receipt(string Id,string Kind,string Phase);
    internal sealed class Permit
    {
        internal readonly object Device,Grant,Request;
        internal Permit(object device,object grant,object request)=>(Device,Grant,Request)=(device,grant,request);
    }
    private sealed class Grant(string deviceId,long since)
    {
        internal readonly string DeviceId=deviceId;
        internal readonly long Since=since;
        internal Request? Job;
    }
    private sealed class Request(string id,long since)
    {
        internal readonly string Id=id;
        internal readonly long Since=since;
        internal string Phase="pending";
        internal bool Opened;
        internal long Shown;
        internal Receipt Read()=>new(Id,Kind,Phase);
        internal bool Active=>Phase is "pending" or "opening" or "shown";
    }
    private readonly Dictionary<object,Grant> grants=new(ReferenceEqualityComparer.Instance);

    private bool Old(long since,int seconds)
    {
        long now=clock.GetTimestamp();
        return now<since||clock.GetElapsedTime(since,now)>=TimeSpan.FromSeconds(seconds);
    }
    internal void Expire()
    {
        foreach(var (device,grant) in grants.ToArray())
        {
            if(Old(grant.Since,GrantSeconds)){grants.Remove(device);continue;}
            if(grant.Job is {Active:true} j &&
                (j.Phase=="shown"?Old(j.Shown,VisibleSeconds):Old(j.Since,RequestSeconds)))
                j.Phase="expired";
        }
    }
    internal bool GrantOnce(object device,string deviceId)
    {
        if(grants.Count>=Pairing.Limit||grants.ContainsKey(device))return false;
        grants.Add(device,new(deviceId,clock.GetTimestamp()));return true;
    }
    internal bool HasGrant(object device)=>grants.ContainsKey(device);
    internal bool Remove(object device)=>grants.Remove(device);
    internal Receipt? Begin(object device,string kind)
    {
        if(kind!=Kind||!grants.TryGetValue(device,out var grant)||grant.Job!=null||
            grants.Values.Any(g=>g.Job is {Active:true}))return null;
        string id;
        do{id=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));}
        while(grants.Values.Any(g=>g.Job?.Id==id));
        grant.Job=new(id,clock.GetTimestamp());return grant.Job.Read();
    }
    private Request? Owned(object device,string id)=>
        id.Length==32 && grants.TryGetValue(device,out var g) && g.Job is {} j && j.Id==id?j:null;
    internal Receipt? Status(object device,string id)=>Owned(device,id)?.Read();
    internal bool Cancel(object device,string id)
    {
        if(Owned(device,id) is not {Active:true} j)return false;
        j.Phase="cancelled";return true;
    }
    internal bool Reject(string id)
    {
        var j=grants.Values.Select(g=>g.Job).SingleOrDefault(j=>j?.Id==id);
        if(j is not {Active:true})return false;
        j.Phase="denied";return true;
    }
    internal Permit? Approve(string id)
    {
        // Caller is the local owner console. Remote sessions cannot invoke
        // this method. The handle is exact and one-use, not a wire credential.
        foreach(var (device,g) in grants)
            if(g.Job is {Phase:"pending"} j&&j.Id==id)
            {j.Phase="opening";return new(device,g,j);}
        return null;
    }
    private Request? Exact(Permit p)=>
        grants.TryGetValue(p.Device,out var grant)&&ReferenceEquals(grant,p.Grant)&&
        ReferenceEquals(grant.Job,p.Request)?grant.Job:null;
    internal bool Current(Permit p)=>Exact(p) is {Phase:"opening" or "shown"};
    // The local UI's short synchronous show transition is ordered with the
    // grant/revoke lock. No arbitrary callback is provided by the browser.
    internal bool TryOpen(Permit p,Func<bool> show)
    {
        if(Exact(p) is not {Phase:"opening",Opened:false} j)return false;
        j.Opened=true;
        if(!show())
        {
            if(j.Phase=="opening")j.Phase="unavailable";
            return false;
        }
        return true;
    }
    internal bool MarkShown(Permit p)
    {
        if(Exact(p) is not {Phase:"opening",Opened:true} j)return false;
        j.Shown=clock.GetTimestamp();j.Phase="shown";return true;
    }
    internal void Closed(Permit p)
    {
        if(Exact(p) is {Phase:"shown" or "opening"} j)
            j.Phase=j.Phase=="shown"?"closed":"unavailable";
    }
    internal string[] List()=>grants.Values.Where(g=>g.Job!=null)
        .Select(g=>$"PREVIEW {g.Job!.Id} DEVICE {g.DeviceId} {Kind} {g.Job.Phase}").ToArray();
}
