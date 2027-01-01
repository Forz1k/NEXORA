using System.Buffers.Binary;
namespace Nexora.Core;
internal enum GameMemoryPool:byte{ BoardVram=1,SystemRam=2 }
internal readonly record struct MemoryEvidence(GameMemoryPool Pool,bool Recovered,long At,ulong Used,ulong Total){
    internal bool Valid=>Enum.IsDefined(Pool)&&At>0&&Total>0&&Total<=1UL<<48&&Used<=Total&&
        (Recovered?(UInt128)Used*100<=(UInt128)Total*88:(UInt128)Used*100>=(UInt128)Total*95);
    internal string Describe(){
        string source=Pool==GameMemoryPool.BoardVram?"VRAM всей платы NVIDIA #0":"Оперативная память всего ПК";
        double pct=100d*Used/Total;
        return $"{source}: {(Recovered?"по замерам ≤88% в течение ≥6 с":"по замерам ≥95% в течение ≥12 с")} · {pct:0.#}% ({Used/1073741824d:0.##}/{Total/1073741824d:0.##} ГиБ). Это не расход игры.";
    }
}
// Volatile, scoped detector. Never starts sampling, persists rows or interprets a hot GPU as a fault.
internal sealed class GameMemoryPressure{
    internal const long HighMs=12000,LowMs=6000,MaxGap=9000,MaxAge=5000,ToastMs=4000,CooldownMs=45000;
    private readonly Lane vram=new(GameMemoryPool.BoardVram),ram=new(GameMemoryPool.SystemRam);
    private sealed class Lane(GameMemoryPool pool){
        internal MemoryEvidence? Notice;private ulong capacity,previousUsed;private (bool Native,NativeTelemetryGeneration? Epoch) source;private long last=-1,from=-1,sent=-1;
        private int samples;private bool active,announced;private long epoch;
        internal void Reset(long start,bool clearCooldown=true){last=from=-1;samples=0;active=announced=false;Notice=null;epoch=start;if(clearCooldown)sent=-1;}
        internal void Read(ulong? used,ulong? total,long at,long now,(bool Native,NativeTelemetryGeneration? Epoch) proof){
            if(used==null||total is not >0||total>1UL<<48||used>total||at<epoch||at<=0||at>now||now-at>MaxAge){Reset(Math.Max(epoch,now),false);return;}
            if(last>=0 && (at<last || (at==last && (capacity!=total || source!=proof || previousUsed!=used)))){Reset(Math.Max(now,epoch),false);return;}
            if(at==last)return;
            if(last>=0 && (source!=proof||capacity!=total||at-last>MaxGap))Reset(at,false);
            last=at;capacity=total.Value;previousUsed=used.Value;source=proof;
            bool threshold=active?(UInt128)used.Value*100<=(UInt128)capacity*88:(UInt128)used.Value*100>=(UInt128)capacity*95;
            if(!threshold){from=-1;samples=0;return;}
            if(from<0){from=at;samples=1;return;}
            samples=Math.Min(32,samples+1);if(at-from<(active?LowMs:HighMs)||samples<(active?2:3))return;
            bool recovered=active;active=!active;from=-1;samples=0;
            if(recovered){if(!announced)return;announced=false;}
            else{if(sent>=0&&at-sent<CooldownMs)return;sent=at;announced=true;}
            Notice=new(pool,recovered,at,used.Value,capacity);
        }
        internal MemoryEvidence? Peek(long now)=>Notice is {} n&&last<=now&&now-last<=MaxAge&&n.At<=now&&now-n.At<ToastMs?n:null;
    }
    private Guid owner;private GameProcessGeneration generation;
    internal void Scope(Guid id,GameProcessGeneration gen,long at){if(id!=Guid.Empty&&gen.IsVerified&&id==owner&&gen==generation)return;
        owner=id;generation=gen;vram.Reset(at);ram.Reset(at);}
    internal bool Matches(Guid id,GameProcessGeneration gen)=>id!=Guid.Empty&&gen.IsVerified&&owner==id&&generation==gen;
    internal void Read(Guid id,GameProcessGeneration gen,GameMemoryPool pool,ulong? used,ulong? total,long at,long now,(bool Native,NativeTelemetryGeneration? Epoch) source=default){
        if(!Matches(id,gen)||!Enum.IsDefined(pool))return;(pool==GameMemoryPool.BoardVram?vram:ram).Read(used,total,at,now,source);
    }
    internal MemoryEvidence? Current(Guid id,GameProcessGeneration gen,long now){
        if(!Matches(id,gen))return null;var g=vram.Peek(now);var r=ram.Peek(now);
        // Prefer an actual warning over a recovery; ties prefer board memory. No repeated toasts on each reading.
        return g is {Recovered:false}?g:r is {Recovered:false}?r:g??r;
    }
}
internal static class GamingMemoryWire{
    internal const int Tail=28;
    // Preserve a verified regular live/short/long chart payload. Header's original advisory flag is saved in
    // tail. This never wraps a cue, revocation, hide, or another wrapper. Optional priorities are display only.
    internal static byte[] Attach(byte[] inner,ushort priority,MemoryEvidence notice){
        if(!notice.Valid||!GamingCompactProfile.Valid(priority)||inner.Length<32||!inner.AsSpan(0,4).SequenceEqual("NXG1"u8)||inner[5]!=1||inner[7]!=0||
           inner.Length!=(inner[4] switch{1=>32,2=>56,3 or 6=>GamingIslandWire.ChartBytes,_=>-1})||
           (inner[4]==1 && BinaryPrimitives.ReadUInt16LittleEndian(inner.AsSpan(28))!=ushort.MaxValue))throw new ArgumentOutOfRangeException(nameof(notice));
        byte[] b=new byte[inner.Length+Tail];inner.CopyTo(b,0);Span<byte> t=b.AsSpan(inner.Length);t[0]=b[6];b[7]=b[4];b[4]=8;
        b[6]=(byte)((notice.Pool==GameMemoryPool.BoardVram?1:3)+(notice.Recovered?1:0));
        BinaryPrimitives.WriteUInt16LittleEndian(t[2..],priority);BinaryPrimitives.WriteUInt64LittleEndian(t[4..],(ulong)notice.At);
        BinaryPrimitives.WriteUInt64LittleEndian(t[12..],notice.Used);BinaryPrimitives.WriteUInt64LittleEndian(t[20..],notice.Total);return b;
    }
}
