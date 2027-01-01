using System.Buffers.Binary;
using Nexora.Core;
internal static class GamingPressureChecks
{
    internal static void Run(string _){
        void Check(bool want,string fail){if(!want)throw new InvalidOperationException(fail);}
        var state=new GameMemoryPressure();Guid id=Guid.NewGuid();var gen=new GameProcessGeneration(716,1844313);var pool=GameMemoryPool.BoardVram;
        long now=1000;
        void Scope()=>state.Scope(id,gen,now);
        void Read(ulong? v,ulong? cap=100,int delay=0,(bool,NativeTelemetryGeneration?) src=default)=>state.Read(id,gen,pool,v,cap,now-delay,now,src);
        MemoryEvidence? View()=>state.Current(id,gen,now);
        void Advance(long v)=>now+=v;
        Read(99);Check(View()==null,"no consent");Scope();Read(95);Advance(6000);Read(96);Read(96);Check(View()==null,"short high/duplicate");
        Advance(6000);Read(98);Check(View() is {Recovered:false,Used:98,Total:100} h&&h.Valid,"qualified 12s board-global");
        var warning=View()!.Value;Advance(4000);Check(View()==null,"4 second hard TTL");
        Read(90);Advance(2000);Read(88);Advance(6000);Read(86);Check(View() is {Recovered:true},"qualified recovery");
        Advance(4100);Read(98);Advance(6000);Read(98);Advance(6000);Read(98);Check(View()==null,"warnings rate limited");
        Read(null);Advance(6000);Read(81);Advance(6000);Read(81);Check(View()==null,"missing never creates recovery");
        pool=GameMemoryPool.SystemRam;Read(96);Advance(6500);Read(96);Advance(6000);Read(194,200);Check(View()==null,"capacity changed");
        Advance(6000);Read(194,200);Advance(6000);Read(195,200);Check(View() is {Pool:GameMemoryPool.SystemRam,Recovered:false},"stable PC-wide capacity");
        Advance(150);Read(180,200,30);Check(View()!=null,"normal odd sample doesn't retrigger");
        Read(150,200,100);Check(View()==null,"out-of-order sample withdraws");
        Read(197,200,5500);Check(View()==null,"stale/too old to start");Read(ulong.MaxValue,ulong.MaxValue);Check(View()==null,"impossible capacity");
        gen=new(716,1844314);Check(View()==null,"PID reuse");Scope();pool=GameMemoryPool.BoardVram;
        Read(95);Advance(9001);Read(95);Advance(6000);Read(95);Check(View()==null,"no bridge across gap");Advance(6000);Read(96);Check(View()!=null,"new run after gap");
        state.Scope(Guid.Empty,default,now);Check(View()==null,"revoked");
        byte[] raw=GamingIslandWire.Encode(9,1100,45,null);var before=raw.ToArray();
        byte[] wire=GamingMemoryWire.Attach(raw,209,warning);Check(raw.SequenceEqual(before)&&wire.Length==60&&wire[4]==8&&wire[5]==1&&wire[6]==1&&wire[7]==1,"bounded wrapper no change to caller");
        Check(wire.AsSpan(8,24).SequenceEqual(raw.AsSpan(8,24))&&BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(34))==209&&BinaryPrimitives.ReadUInt64LittleEndian(wire.AsSpan(44))==98,"retain raw source/actual byte pair");
        bool Reject(byte[] b,MemoryEvidence n){try{GamingMemoryWire.Attach(b,0,n);return false;}catch(ArgumentOutOfRangeException){return true;}}
        Check(Reject(wire,warning)&&Reject(GamingIslandWire.Encode(10,1101,null),warning)&&Reject(raw,warning with{Used=5}),"reject recursive/clear/bad evidence");
    }
}
