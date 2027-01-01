using System.Buffers.Binary;
using System.Text;
using Nexora.Core;
internal static class GamingCompactChecks{
    public static void Run(string dir){
        static void Check(bool v){if(!v)throw new InvalidOperationException("compact priority or privacy");}
        var profile=new GameProfile("private name",@"C:\Games\private.exe"){RecordSessions=true,CompactPriority=GamingCompactProfile.Pack([3,1,2]),HideGamingContext=true};
        var store=new GameLibraryStore(Path.Combine(dir,"compact-profile"));store.Save(new([profile],[]));
        Check(store.Load()!.Games.Single()==profile);
        Check(GamingCompactProfile.Pack([0,2,0,4])==34&&GamingCompactProfile.Slots(34).SequenceEqual(new[]{2,4,0}));
        var s1=GamingIslandWire.Encode(4,1200,31);var s2=GamingIslandWire.EncodeDetails(4,1200,31,new(new(1500,500,2000),null));
        foreach(var b in new[]{s1,s2}){var old=b.ToArray();var w=GamingCompactProfile.Wrap(b,profile.CompactPriority);
            Check(w.Length==b.Length+2 && w[4]==5 && w[7]==b[4] && BinaryPrimitives.ReadUInt16LittleEndian(w.AsSpan(b.Length))==profile.CompactPriority && b.SequenceEqual(old));
            Check(!Encoding.UTF8.GetString(w).Contains("private")&&old.AsSpan(8).SequenceEqual(w.AsSpan(8,old.Length-8)));
        }
        foreach(var p in new ushort[]{(ushort)(1|1<<3),5,8,513,0xffff}){
            Check(!GamingCompactProfile.Valid(p));bool refused=false;try{store.Save(new([profile with{CompactPriority=p}],[]));}catch(InvalidDataException){refused=true;}Check(refused);
        }
        foreach(var b in new[]{GamingIslandWire.Encode(4,1200,null),GamingIslandWire.Encode(4,1200,28,600)}){bool reject=false;try{GamingCompactProfile.Wrap(b,1);}catch(ArgumentOutOfRangeException){reject=true;}Check(reject);}
        Check(GamingCompactProfile.Valid(0));
    }
}
