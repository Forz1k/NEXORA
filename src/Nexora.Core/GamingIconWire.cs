using System.Buffers.Binary;
namespace Nexora.Core;

// Version 10 is negotiated only by the authenticated icon-capable Studio→Island child.
// Tile is straight from one locally confirmed game EXE resource, in premultiplied BGRA, not a path or a codec.
internal readonly record struct GamingIconAttachment(ulong AuthorizedAt,byte[] Tile);
internal static class GamingIconWire
{
    internal const int Side=20,TileBytes=Side*Side*4,Header=24,MaxInner=748,Ttl=2000;
    internal static bool ValidTile(ReadOnlySpan<byte> p){
        if(p.Length!=TileBytes)return false;
        bool visible=false;
        for(int i=0;i<p.Length;i+=4){
            byte a=p[i+3];if(p[i]>a||p[i+1]>a||p[i+2]>a)return false;
            visible|=a!=0;
        }
        return visible;
    }
    private static bool Magic(ReadOnlySpan<byte> p)=>p.Length>=8&&p[..4].SequenceEqual("NXG1"u8);
    private static int Body(int ver)=>ver switch{1=>32,2=>56,3 or 6=>GamingIslandWire.ChartBytes,_=>-1};
    private static bool Context(ReadOnlySpan<byte> inner,out ulong stamp){
        stamp=0;if(!Magic(inner)||inner.Length>MaxInner)return false;
        if(inner[4]==9){
            if(inner.Length<40||!inner[5..8].SequenceEqual(new byte[]{1,0,0}) || BinaryPrimitives.ReadUInt16LittleEndian(inner[8..])!=inner.Length-40||inner[40..].Length<8||
                inner[44] is not(1 or 2 or 3 or 6 or 8))return false;
            return Context(inner[40..],out stamp);
        }
        if(inner.Length<32)return false;
        int n=inner[4]==4?GamingIslandWire.CueBytes:inner[4] is 5 or 8?Body(inner[7])+(inner[4]==5?2:GamingMemoryWire.Tail):Body(inner[4]);
        if(n<32||inner.Length!=n||inner[5]!=(inner[4]==4?(byte)GamingCuePhase.Detected:(byte)1))return false;
        if(BinaryPrimitives.ReadUInt64LittleEndian(inner[8..])==0)return false;
        stamp=BinaryPrimitives.ReadUInt64LittleEndian(inner[16..]);return stamp!=0;
    }
    internal static bool TryWrap(byte[] inner,GamingIconAttachment grant,ulong now,out byte[] packet){
        packet=inner;
        if(!ValidTile(grant.Tile)||grant.AuthorizedAt==0||grant.AuthorizedAt>now||now-grant.AuthorizedAt>=Ttl||
            !Context(inner,out ulong context)||context>grant.AuthorizedAt||now-context>=GamingIslandWire.MaxAgeMs)return false;
        var b=new byte[Header+inner.Length+TileBytes];"NXG1"u8.CopyTo(b);b[4]=10;b[5]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8),(ushort)inner.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(10),TileBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(16),grant.AuthorizedAt);
        inner.CopyTo(b,Header);grant.Tile.CopyTo(b,Header+inner.Length);packet=b;return true;
    }
}

// One extraction result is valid only for one exact confirmed foreground session/generation
// and one in-process authorization epoch. Reference equality on a ticket fences stale asynchronous work.
internal sealed record GamingIconTarget(Guid Session,GameProcessGeneration Generation,string Image)
{
    internal static GamingIconTarget? From(HubLive? live,GameProfile? profile,bool permitted){
        return permitted && live is {Focus:GameFocusState.Foreground,MatchedExecutable:not null} &&
            live.Id!=Guid.Empty&&live.Generation.IsVerified&&profile is {RecordSessions:true,HideGamingContext:false,WorkerGrant:var worker}&&worker==Guid.Empty&&
            GamingHubSessions.IsSupported(profile)&&string.Equals(profile.Executable,live.MatchedExecutable,StringComparison.OrdinalIgnoreCase)?
            new(live.Id,live.Generation,profile.Executable):null;
    }
}
internal sealed class GamingIconCache
{
    internal sealed class Ticket(GamingIconTarget target){internal GamingIconTarget Target=>target;}
    private Ticket? current;
    private byte[]? tile;
    internal Ticket? SetTarget(GamingIconTarget? target){
        if(current?.Target==target)return null;
        current=target!=null?new Ticket(target):null;tile=null;return current;
    }
    internal void Revoke(){current=null;tile=null;}
    internal bool Accept(Ticket ticket,byte[]? candidate){
        if(!ReferenceEquals(current,ticket)||candidate==null||!GamingIconWire.ValidTile(candidate))return false;
        tile=candidate.ToArray();return true;
    }
    internal GamingIconAttachment? Project(GamingIconTarget target,long now)=>now>0&&current?.Target==target&&tile!=null?new((ulong)now,tile):null;
}
