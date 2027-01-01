using System.Buffers.Binary;
using Nexora.Core;
internal static class GamingBoardSlotsChecks
{
    internal static void Run(string root){
        static void Check(bool yes,string msg){if(!yes)throw new InvalidOperationException(msg);}
        ushort order=GamingDeviceSlots.Pack([5,6,7]),mixed=GamingDeviceSlots.Pack([7,1,3]);
        foreach(ushort x in Enumerable.Range(0,512).Select(x=>(ushort)x)){
            var ids=GamingCompactProfile.Slots(x);bool expected=ids.Any(id=>id>=5)&&ids.Where(id=>id>0).Distinct().Count()==ids.Count(id=>id>0)&&ids.SkipWhile(id=>id>0).All(id=>id==0);
            Check(GamingDeviceSlots.Valid(x)==expected,"canonical slot order");
            if(expected)Check(GamingCompactProfile.Valid(GamingDeviceSlots.Base(x))&&GamingDeviceSlots.Joined(GamingDeviceSlots.Base(x),x),"legacy profile compatibility");
        }
        Check(!GamingCompactProfile.Valid(order)&&GamingDeviceSlots.Base(order)==0&&GamingDeviceSlots.Base(mixed)==GamingCompactProfile.Pack([1,3]),"V5 unchanged");
        var p=new GameProfile("test","C:\\Games\\Test\\Game.exe"){CompactPriority=GamingDeviceSlots.Base(mixed),DeviceCompactPriority=mixed};
        var storage=new GameLibraryStore(Directory.CreateDirectory(Path.Combine(root,"board-slot-order")).FullName);var data=new GameLibraryData([p],[]);
        storage.Save(data);Check(storage.Load()?.Games.Single()==p,"profile roundtrip, display grant not in data");
        bool invalid=false;try{storage.Save(data with{Games=[p with{CompactPriority=0}]});}catch(InvalidDataException){invalid=true;}
        Check(invalid&&storage.Load()?.Games.Single()==p,"malformed joined version cannot replace valid profile");
        GameBoardSample? Read(ushort options,long at,uint? c,double? busy,ulong? used,ulong? total)=>GameBoardSample.Select(options,1000,7000,at,c,busy,used,total);
        Check(Read(order,2000,22,10,5,20)==null&&Read(order,7500,22,10,5,20)==null,"expired and future source");
        Check(Read(order,6999,null,null,null,null)==null&&Read(order,6999,199,101,44,22)==null,"unknown never substituted; invalid fields filtered");
        var zero=Read(order,6999,0,0,0,3UL<<30);Check(zero is{TempC:0,BusyPct:0,Used:0,Capacity:3221225472},"genuine measured zero preserved");
        Check(Read(mixed,6999,65,56,1234,10000) is {TempC:null,BusyPct:null,Used:1234,Capacity:10000},"minimize unselected fields");
        var raw=GamingIslandWire.Encode(9,6500,31);var sha=raw.ToArray();var envelope=GamingDeviceSlots.Wrap(raw,order,zero);var empty=GamingDeviceSlots.Wrap(raw,order,null);
        Check(envelope.Length==72&&envelope[4]==9&&BinaryPrimitives.ReadUInt16LittleEndian(envelope.AsSpan(10))==order&&envelope.AsSpan(40).SequenceEqual(sha)&&raw.SequenceEqual(sha),"whole original source and timing untouched");
        Check(empty[20]==255&&empty[21]==255&&BinaryPrimitives.ReadUInt64LittleEndian(empty.AsSpan(12))==0,"explicit unavailable");
        var warning=new MemoryEvidence(GameMemoryPool.SystemRam,false,6600,98,100);var high=GamingMemoryWire.Attach(raw,0,warning);
        Check(GamingDeviceSlots.Wrap(high,order,zero).AsSpan(40).SequenceEqual(high),"independent pressure stays intact");
        bool Blocked(byte[] inner,ushort ids,GameBoardSample? sample){try{GamingDeviceSlots.Wrap(inner,ids,sample);return false;}catch(ArgumentOutOfRangeException){return true;}}
        Check(Blocked(envelope,order,null)&&Blocked(GamingIslandWire.Encode(10,7000,null),order,null)&&Blocked(raw,mixed,zero)&&Blocked(raw,0,null),"no recursion, no clear, no unselected readings");
    }
}
