using System.Security.Cryptography;
using System.Text;
using System.Globalization;

namespace Nexora.Connect;

// All mutable state belongs to this single worker; no registry, disks, cookies or external identity.
internal sealed class Pairing(TimeProvider clock,bool syntheticTransferEnabled=false,bool monitorEnabled=false,OwnedPublication? publication=null,bool previewEnabled=false) : IDisposable
{
    internal const int Limit = 4;
    private readonly object gate = new();
    private sealed record Invite(byte[] Digest, long Since) { public int Misses; }
    private sealed record Pending(string Id, string Label, byte[] Proof, long Since) { public bool Allowed; internal object Identity {get;}=new(); }
    private sealed record Device(string Id, string Label, byte[] Session, byte[] RequestProof, long Since)
    { internal object Identity {get;}=new(); internal MonitorGrant? Monitor; }
    internal sealed record MonitorGrant(object Scope,long Since);
    internal sealed record MonitorPermit(object Device,MonitorGrant Grant);
    // Internal opaque references only; no credential or generation leaves the worker.
    internal const string MonitorCapability="connect.synthetic-coarse-monitor";
    internal const string SharedMonitorCapability="connect.coarse-monitor";
    internal const string SharedMonitorLabCapability="connect.synthetic-shared-coarse-monitor";
    internal bool MonitorActive(string token,Func<object,bool> current) =>
        CaptureMonitor(token,current)!=null;
    internal object? MonitorCandidate(string id)
    {
        lock(gate){Expire();return monitorEnabled?devices.Find(d=>d.Id==id):null;}
    }
    internal object? MonitorCandidate(OwnerRow exact)
    {
        lock(gate){Expire();return monitorEnabled&&exact.Phase==OwnerPhase.Connected?
            devices.Find(d=>ReferenceEquals(d.Identity,exact.Identity)&&d.Id==exact.Id):null;}
    }
    internal bool OwnerMonitorActive(OwnerRow exact,Func<object,bool> current)
    {
        lock(gate){Expire();return exact.Phase==OwnerPhase.Connected&&ActiveGrant(devices.Find(d=>ReferenceEquals(d.Identity,exact.Identity)&&d.Id==exact.Id),current)!=null;}
    }
    internal bool OwnerRevokeMonitor(OwnerRow exact)
    {
        lock(gate)
        {
            Expire();if(!monitorEnabled||exact.Phase!=OwnerPhase.Connected||
                devices.Find(d=>ReferenceEquals(d.Identity,exact.Identity)&&d.Id==exact.Id) is not {Monitor:not null} target)return false;
            target.Monitor=null;return true;
        }
    }
    internal bool AllowMonitor(object candidate,object scope,Func<object,bool> current,Func<bool>? permitted=null)
    {
        lock(gate){
            Expire();
            if(!monitorEnabled||!current(scope)||permitted?.Invoke()==false||devices.Find(d=>ReferenceEquals(d,candidate)) is not {} target)return false;
            foreach(var d in devices)if(d.Monitor is {} old && !ReferenceEquals(old.Scope,scope))d.Monitor=null;
            target.Monitor=new(scope,clock.GetTimestamp());return true;
        }
    }
    internal bool RevokeMonitor(string id)
    {
        lock(gate){Expire();if(!monitorEnabled||devices.Find(d=>d.Id==id) is not {Monitor:not null} d)return false;d.Monitor=null;return true;}
    }
    private MonitorGrant? ActiveGrant(Device? d,Func<object,bool> current)
    {
        if(!monitorEnabled||d?.Monitor is not {} grant)return null;
        if(clock.GetElapsedTime(grant.Since)>=TimeSpan.FromSeconds(120)||!current(grant.Scope))
        {d.Monitor=null;return null;}
        return grant;
    }
    internal MonitorPermit? CaptureMonitor(string token,Func<object,bool> current)
    {
        lock(gate){Expire();var d=Authenticated(token);return ActiveGrant(d,current) is {} grant?new(d!,grant):null;}
    }
    // Serialize the strictly projected response inside the same grant lock. Any
    // completed owner revocation/reapproval/disconnect/expiry wins before this.
    internal T? CompleteMonitor<T>(string token,MonitorPermit permit,Func<object,bool> current,Func<T> serialize) where T:class
    {
        lock(gate){
            Expire();var d=Authenticated(token);
            return ReferenceEquals(d,permit.Device)&&ReferenceEquals(ActiveGrant(d,current),permit.Grant)?serialize():null;
        }
    }
    private Invite? invite;
    private Pending? pending;
    private readonly List<Device> devices = [];
    private readonly SyntheticTransferLab? transfers = syntheticTransferEnabled?new(clock,publication):null;
    private readonly PreviewRequests? previews=previewEnabled?new(clock):null;
    private int RemoveDevices(Predicate<Device> predicate) {
        foreach(var d in devices.Where(x=>predicate(x))){transfers?.Remove(d.Id);previews?.Remove(d.Identity);}
        return devices.RemoveAll(predicate);
    }
    private Device? Authenticated(string token) => token.Length==64?devices.Find(x=>Matches(x.Session,token)):null;
    static string Secret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
    static bool Matches(byte[] hash, string text) => CryptographicOperations.FixedTimeEquals(hash, Hash(text));
    static string Code() => RandomNumberGenerator.GetInt32(100_000_000).ToString("D8", CultureInfo.InvariantCulture);
    private void Expire() {
        var now = clock.GetTimestamp();
        bool Old(long since, int seconds) => clock.GetElapsedTime(since, now) >= TimeSpan.FromSeconds(seconds);
        if (invite != null && Old(invite.Since, 90)) invite = null;
        if (pending != null && Old(pending.Since, 90)) pending = null;
        RemoveDevices(s => Old(s.Since, 900));
        transfers?.Expire();previews?.Expire();
    }
    internal string? InviteCode() {
        lock (gate) {
            Expire();
            if (devices.Count >= Limit) return null;
            var code = Code(); invite = new(Hash(code), clock.GetTimestamp()); pending = null;
            return code;
        }
    }
    internal static bool ValidLabel(string text) => text.Length is >= 1 and <= 28 && text.Trim()==text &&
        text.All(c=> c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or >= 'А' and <= 'я' or 'Ё' or 'ё' or '-' or ' ');
    internal (string Id,string Ticket)? Begin(string code, string label) {
        lock (gate) {
            Expire(); if (invite==null || !ValidLabel(label) || code.Length!=8 || !code.All(char.IsAsciiDigit)) return null;
            if (!Matches(invite.Digest, code)) { if (++invite.Misses>=5) invite=null; return null; }
            invite=null;
            string id; do { id=Convert.ToHexString(RandomNumberGenerator.GetBytes(4)); } while(devices.Any(s=>s.Id==id));
            var proof=Secret(); pending=new(id,label,Hash(proof),clock.GetTimestamp()); return (id,proof);
        }
    }
    internal bool Cancel(string proof) {
        lock(gate){
            Expire(); if(proof.Length!=64)return false;
            if(pending!=null && Matches(pending.Proof,proof)){pending=null;return true;}
            // A cancellation can coincide with a successful claim whose reply has not reached the client.
            return RemoveDevices(s=>Matches(s.RequestProof,proof))==1;
        }
    }
    internal bool Approve(string id) {
        lock (gate) { Expire(); if(pending?.Id!=id || pending.Allowed || devices.Count>=Limit)return false; pending.Allowed=true; return true; }
    }
    internal (string Status,string? Session) Claim(string proof) {
        lock (gate) {
            Expire(); if(pending==null || proof.Length!=64 || !Matches(pending.Proof,proof))return ("invalid",null);
            if(!pending.Allowed)return ("waiting",null);
            if(devices.Count>=Limit){pending=null;return ("invalid",null);}
            var token=Secret(); devices.Add(new(pending.Id,pending.Label,Hash(token),pending.Proof,clock.GetTimestamp())); pending=null;
            return ("connected",token);
        }
    }
    internal string? Status(string token) {
        lock(gate){Expire(); if(token.Length!=64)return null;return Authenticated(token)?.Label;}
    }
    internal bool Disconnect(string token) {
        lock(gate){Expire();return token.Length==64 && RemoveDevices(x=>Matches(x.Session,token))==1;}
    }
    internal bool Revoke(string id) {
        lock(gate){Expire(); if(pending?.Id==id){pending=null;return true;}return RemoveDevices(x=>x.Id==id)==1;}
    }
    internal SyntheticTransferLab.Receipt? RequestTransfer(string token,string name,string size,string sha,string mime) {
        lock(gate){Expire();var d=Authenticated(token);return d!=null?transfers?.Request(d.Id,name,size,sha,mime):null;}
    }
    internal SyntheticTransferLab.Receipt? TransferStatus(string token,string id) {
        lock(gate){Expire();var d=Authenticated(token);return d!=null?transfers?.Status(d.Id,id):null;}
    }
    internal bool ApproveTransfer(string id) {lock(gate){Expire();return transfers?.Approve(id)==true;}}
    internal bool RejectTransfer(string id) {lock(gate){Expire();return transfers?.Reject(id)==true;}}
    internal bool CancelTransfer(string token,string id) {
        lock(gate){Expire();var d=Authenticated(token);return d!=null && transfers?.Cancel(d.Id,id)==true;}
    }
    internal SyntheticTransferLab.Receipt? TransferChunk(string token,string id,int offset,ReadOnlySpan<byte> bytes) {
        lock(gate){Expire();var d=Authenticated(token);return d!=null?transfers?.AddChunk(d.Id,id,offset,bytes):null;}
    }
    internal OwnedPublication.Result PublishTransfer(string id,Func<bool> eligible)
    {
        lock(gate)
        {
            Expire();
            return transfers?.Publish(id,device=>eligible()&&devices.Any(d=>d.Id==device&&clock.GetElapsedTime(d.Since)<TimeSpan.FromSeconds(900)))
                ?? OwnedPublication.Result.Denied;
        }
    }
    // Existing authenticated device/session fence plus separate local grant
    // and exact owner approval. All transitions use the same pairing lock.
    internal bool AllowPreview(string id)
    {
        lock(gate){Expire();return devices.Find(d=>d.Id==id) is {} target&&previews?.GrantOnce(target.Identity,target.Id)==true;}
    }
    internal bool RevokePreview(string id)
    {
        lock(gate){Expire();return devices.Find(d=>d.Id==id) is {} target&&previews?.Remove(target.Identity)==true;}
    }
    internal bool PreviewGranted(string token)
    {
        lock(gate){Expire();return Authenticated(token) is {} d&&previews?.HasGrant(d.Identity)==true;}
    }
    internal PreviewRequests.Receipt? RequestPreview(string token,string kind)
    {
        lock(gate){Expire();return Authenticated(token) is {} d?previews?.Begin(d.Identity,kind):null;}
    }
    internal PreviewRequests.Receipt? PreviewStatus(string token,string id)
    {
        lock(gate){Expire();return Authenticated(token) is {} d?previews?.Status(d.Identity,id):null;}
    }
    internal bool CancelPreview(string token,string id)
    {
        lock(gate){Expire();return Authenticated(token) is {} d&&previews?.Cancel(d.Identity,id)==true;}
    }
    internal PreviewRequests.Permit? ApprovePreview(string id)
    {lock(gate){Expire();return previews?.Approve(id);}}
    internal bool RejectPreview(string id)
    {lock(gate){Expire();return previews?.Reject(id)==true;}}
    internal bool PreviewCurrent(PreviewRequests.Permit p)
    {lock(gate){Expire();return previews?.Current(p)==true;}}
    internal bool OpenPreview(PreviewRequests.Permit p,Func<bool> show)
    {lock(gate){Expire();return previews?.TryOpen(p,show)==true;}}
    internal bool PreviewRendered(PreviewRequests.Permit p)
    {lock(gate){Expire();return previews?.MarkShown(p)==true;}}
    internal void ClosePreview(PreviewRequests.Permit p)
    {lock(gate){Expire();previews?.Closed(p);}}
    internal string[] PreviewList()
    {lock(gate){Expire();return previews?.List()??[];}}
    public void Dispose()
    {
        lock(gate){invite=null;pending=null;RemoveDevices(_=>true);transfers?.Dispose();}
    }
    internal string[] TransferList(){lock(gate){Expire();return transfers?.List()??[];}}
    // Owner UI only: immutable, credential-free rows. The opaque reference is
    // an exact lifetime fence, not an identifier a network peer can construct.
    internal enum OwnerPhase { Request, Approved, Connected }
    internal sealed record OwnerRow(object Identity,string Id,string Label,OwnerPhase Phase,int Seconds);
    internal sealed record OwnerView(int InviteSeconds,OwnerRow[] Rows);
    internal OwnerView OwnerSnapshot()
    {
        lock(gate)
        {
            Expire();
            int Remaining(long since,int limit) => Math.Max(0,(int)Math.Ceiling(limit-clock.GetElapsedTime(since).TotalSeconds));
            var rows=devices.Select(d=>new OwnerRow(d.Identity,d.Id,d.Label,OwnerPhase.Connected,Remaining(d.Since,900))).ToList();
            if(pending is {} p)rows.Insert(0,new(p.Identity,p.Id,p.Label,p.Allowed?OwnerPhase.Approved:OwnerPhase.Request,Remaining(p.Since,90)));
            return new(invite is {} i?Remaining(i.Since,90):0,rows.ToArray());
        }
    }
    internal bool OwnerApprove(OwnerRow row)
    {
        lock(gate)
        {
            Expire();
            if(!ReferenceEquals(pending?.Identity,row.Identity)||pending is not {Allowed:false} p||row.Phase!=OwnerPhase.Request||devices.Count>=Limit)return false;
            p.Allowed=true;return true;
        }
    }
    internal bool OwnerRevoke(OwnerRow row)
    {
        lock(gate)
        {
            Expire();
            if(ReferenceEquals(pending?.Identity,row.Identity)){pending=null;return true;}
            return RemoveDevices(d=>ReferenceEquals(d.Identity,row.Identity))==1;
        }
    }
    internal void OwnerCancelUnclaimed()
    {
        lock(gate){invite=null;pending=null;}
    }
    internal void OwnerRevokeAll()
    {
        lock(gate){invite=null;pending=null;RemoveDevices(_=>true);}
    }

    internal string[] List() {
        lock(gate){Expire();return devices.Select(x=>$"DEVICE {x.Id} {x.Label}").Concat(pending is null?[]:[$"REQUEST {pending.Id} {pending.Label}"]).ToArray();}
    }
}
