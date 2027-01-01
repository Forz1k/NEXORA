using System.Buffers.Binary;
using Nexora.Core;
internal static class GamingIconV10Checks
{
    internal static void Run(string root){
        static void Check(bool yes,string msg){if(!yes)throw new InvalidOperationException(msg);}
        const ulong now=12345;
        var tile=new byte[GamingIconWire.TileBytes];tile[2]=127;tile[3]=128;
        var grant=new GamingIconAttachment(now,tile);
        var plain=GamingIslandWire.Encode(1,now-300,12);
        Check(GamingIconWire.TryWrap(plain,grant,now,out var packet),"valid icon on live context");
        Check(packet.Length==24+32+1600&&packet.AsSpan(0,8).SequenceEqual(new byte[]{78,88,71,49,10,1,0,0})&&
            BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8))==32&&BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(10))==1600&&
            BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(12))==0&&BinaryPrimitives.ReadUInt64LittleEndian(packet.AsSpan(16))==now&&
            packet.AsSpan(24,32).SequenceEqual(plain)&&packet.AsSpan(56).SequenceEqual(tile),"canonical wire fixture");
        Check(!GamingIconWire.TryWrap(plain,grant with{AuthorizedAt=now-2000},now,out _)&&
            !GamingIconWire.TryWrap(plain,grant with{AuthorizedAt=now+1},now,out _)&&
            !GamingIconWire.TryWrap(plain,grant with{AuthorizedAt=0},now,out _),"old or invalid authorization");
        Check(!GamingIconWire.TryWrap(GamingIslandWire.Encode(2,now-6000,2),grant,now,out _),"stale inner");
        Check(!GamingIconWire.TryWrap(GamingIslandWire.Encode(2,now+1,2),grant,now,out _),"future inner");
        Check(!GamingIconWire.TryWrap(GamingIslandWire.Encode(2,now,null),grant,now,out _)&&
            !GamingIconWire.TryWrap(GamingHudPreference.Suppress(2,now),grant,now,out _),"clear or hide envelope");
        Check(!GamingIconWire.TryWrap(packet,grant,now,out _),"recursive or oversized");
        Check(!GamingIconWire.TryWrap(plain[..^1],grant,now,out _)&&
            !GamingIconWire.TryWrap([..plain,0],grant,now,out _),"missing and extra bytes");
        foreach(var bad in new byte[][]{new byte[1600],new byte[1599],new byte[1601]}){
            Check(!GamingIconWire.TryWrap(plain,new(now,bad),now,out var unchanged)&&ReferenceEquals(unchanged,plain),"bad tile fails plain");
        }
        var rgb=(byte[])tile.Clone();rgb[6]=1;Check(!GamingIconWire.ValidTile(rgb),"hidden RGB");
        rgb=(byte[])tile.Clone();rgb[0]=255;Check(!GamingIconWire.ValidTile(rgb),"not premultiplied");
        var cue=new GamingCue(GamingCuePhase.Detected,GamingCatalog.Valorant,GamingModeReceipt.NotClaimed,6,6,now-50,3000,GamingMeasuredSpan.Missing);
        Check(GamingIconWire.TryWrap(GamingIslandWire.EncodeCue(2,now,cue),grant,now,out _),"start cue");
        Check(!GamingIconWire.TryWrap(GamingIslandWire.EncodeCue(2,now,cue with{Phase=GamingCuePhase.Finished,DisplayMs=5000}),grant,now,out _),"finished cue");
        ushort p=GamingCompactProfile.Pack([1,3]);
        Check(GamingIconWire.TryWrap(GamingCompactProfile.Wrap(plain,p),grant,now,out _),"v5 priorities");
        Check(GamingIconWire.TryWrap(GamingDeviceSlots.Wrap(plain,GamingDeviceSlots.Pack([1,5]),null),grant,now,out _),"v9 priorities");

        var gen=new GameProcessGeneration(101,123);string exe=Path.Combine(root,"synthetic.exe");
        var profile=new GameProfile("Synthetic",exe){RecordSessions=true,LocalIconPng=Path.Combine(root,"private.png")};
        var live=new HubLive(Guid.NewGuid(),"Title",gen,GameFocusState.Foreground,exe,15,12,DateTimeOffset.UtcNow,1);
        var first=GamingIconTarget.From(live,profile,true)!;
        Check(first.Image==exe&&first.Generation==gen,"local PNG not used for wire target");
        Check(GamingIconTarget.From(live,profile,false)==null&&GamingIconTarget.From(live with{Focus=GameFocusState.Background},profile,true)==null&&
            GamingIconTarget.From(live with{MatchedExecutable=exe+"other"},profile with{AlternateExecutable=exe+"other"},true)==null&&
            GamingIconTarget.From(live,profile with{RecordSessions=false},true)==null&&GamingIconTarget.From(live,profile with{HideGamingContext=true},true)==null&&
            GamingIconTarget.From(live,profile with{ExcludedFromDetection=true},true)==null&&GamingIconTarget.From(live,profile with{WorkerGrant=Guid.NewGuid()},true)==null,
            "permission, exact primary, existing exclusion and profile gates");
        var cache=new GamingIconCache();var delayed=cache.SetTarget(first)!;cache.Revoke();
        Check(!cache.Accept(delayed,tile)&&cache.Project(first,(long)now)==null,"revoked asynchronous result");
        var ticket=cache.SetTarget(first)!;Check(cache.SetTarget(first)==null&&cache.Accept(ticket,tile),"single scope and cache");
        Check(cache.Project(first,(long)now)?.Tile.SequenceEqual(tile)==true,"exact live tile");
        var next=first with{Generation=new(101,456)};var nextTicket=cache.SetTarget(next)!;
        Check(!cache.Accept(ticket,tile)&&cache.Project(first,(long)now)==null&&cache.Project(next,(long)now)==null&&cache.Accept(nextTicket,tile),"new same-PID generation");
        cache.SetTarget(null);Check(!cache.Accept(nextTicket,tile)&&cache.Project(next,(long)now)==null,"focus lost");
    }
}
