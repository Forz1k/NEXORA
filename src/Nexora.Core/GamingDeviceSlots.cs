using System.Buffers.Binary;
namespace Nexora.Core;

// New profile field. Legacy order remains a valid projection, so V5/V8 semantics never change.
internal static class GamingDeviceSlots
{
    internal const int Temp=5,Busy=6,Vram=7,Ttl=5000,Header=40;
    internal static ushort Pack(IEnumerable<int> choices){
        var a=choices.Where(x=>x!=0).ToArray();
        if(a.Length>3||a.Any(x=>x is <1 or >7)||a.Distinct().Count()!=a.Length)throw new ArgumentOutOfRangeException(nameof(choices));
        return (ushort)a.Select((v,i)=>v<<(3*i)).Sum();
    }
    internal static bool Valid(ushort w){var a=GamingCompactProfile.Slots(w);return w<=511&&a.Any(x=>x>=Temp)&&
        !a.SkipWhile(x=>x!=0).Any(x=>x!=0)&&a.Where(x=>x>0).Distinct().Count()==a.Count(x=>x>0);}
    internal static ushort Base(ushort order)=>GamingCompactProfile.Pack(GamingCompactProfile.Slots(order).Where(x=>x<Temp));
    internal static bool Joined(ushort legacy,ushort extended)=>GamingCompactProfile.Valid(legacy)&&(extended==0||Valid(extended)&&Base(extended)==legacy);
    internal static bool Has(ushort order,int slot)=>GamingCompactProfile.Slots(order).Contains(slot);

    // V9 wraps exactly one regular context (or a validated V8 warning). No new IDs, process paths, or commands.
    // 255 = unsupported temperature/busy. Zero utilization/zero VRAM-used remain valid; zero capacity = missing.
    internal static byte[] Wrap(byte[] inner,ushort order,GameBoardSample? reading){
        if(!Valid(order)||inner.Length<32||!inner.AsSpan(0,4).SequenceEqual("NXG1"u8)||inner[5]!=1||
           ProjectedSize(inner)!=inner.Length)throw new ArgumentOutOfRangeException(nameof(order));
        if(reading is {} sample && !sample.Valid(order))throw new ArgumentOutOfRangeException(nameof(reading));
        byte[] b=new byte[Header+inner.Length];"NXG1"u8.CopyTo(b);b[4]=9;b[5]=1;
        Span<byte> p=b;BinaryPrimitives.WriteUInt16LittleEndian(p[8..],(ushort)inner.Length);BinaryPrimitives.WriteUInt16LittleEndian(p[10..],order);
        BinaryPrimitives.WriteUInt64LittleEndian(p[12..],(ulong)(reading?.At??0));b[20]=reading?.TempC??byte.MaxValue;b[21]=reading?.BusyPct??byte.MaxValue;
        BinaryPrimitives.WriteUInt64LittleEndian(p[24..],reading?.Used??0);BinaryPrimitives.WriteUInt64LittleEndian(p[32..],reading?.Capacity??0);
        inner.CopyTo(b,Header);return b;
    }
    private static int ProjectedSize(byte[] b){
        bool alert=b[4]==8;int ver=alert?b[7]:b[4];int n=ver switch{1=>32,2=>56,3 or 6=>GamingIslandWire.ChartBytes,_=>-100};
        if(n<0||(!alert&&b[7]!=0)||(alert&&b[6] is not (>=1 and <=4))||(ver==1&&BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(28))!=ushort.MaxValue))return -1;
        return n+(alert?GamingMemoryWire.Tail:0);
    }
}
internal readonly record struct GameBoardSample(long At,byte? TempC,byte? BusyPct,ulong? Used,ulong? Capacity){
    internal bool Valid(ushort order)=>At>0&&(TempC!=null||BusyPct!=null||Capacity!=null)&&
        (TempC==null||GamingDeviceSlots.Has(order,GamingDeviceSlots.Temp)&&TempC<=130)&&
        (BusyPct==null||GamingDeviceSlots.Has(order,GamingDeviceSlots.Busy)&&BusyPct<=100)&&
        (Capacity==null?Used==null:GamingDeviceSlots.Has(order,GamingDeviceSlots.Vram)&&Capacity>0&&Capacity<=1UL<<48&&Used!=null&&Used<=Capacity);
    internal static GameBoardSample? Select(ushort order,long start,long now,long at,uint? c,double? busy,ulong? used,ulong? total){
        if(!GamingDeviceSlots.Valid(order)||at<=0||at<start||at>now||now-at>=GamingDeviceSlots.Ttl)return null;
        byte? tc=GamingDeviceSlots.Has(order,5)&&c is <=130?(byte)c.Value:null;
        byte? pc=GamingDeviceSlots.Has(order,6)&&busy is >=0 and <=100 && busy.Value==Math.Truncate(busy.Value)?(byte)busy.Value:null;
        bool vram=GamingDeviceSlots.Has(order,7)&&total is >0 and <=(1UL<<48)&&used!=null&&used<=total;
        var s=new GameBoardSample(at,tc,pc,vram?used:null,vram?total:null);return s.Valid(order)?s:null;
    }
}
