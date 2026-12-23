using System.Buffers.Binary;
using System.Text;
using Nexora.Core;

internal static class CareWorkerV20Checks
{
    internal static (string Name,Action<string> Run)[] All=>[
        ("V20 streamed facts complete a bounded 100,000-entry plan with a limited preview",_=>Large()),
        ("V20 streamed facts reject stale sequences, duplicate identities and invalid facts",_=>Defensive()),
        ("V20 result distinguishes unavailable, limited, and cancelled",_=>Statuses()),
    ];
    private static void Assert(bool ok){if(!ok)throw new InvalidDataException("Worker proof did not match.");}
    private static void Reject(Action run){try{run();}catch(InvalidDataException){return;}throw new Exception("Invalid fact accepted.");}
    private static byte[] Frame(byte state,byte rows,uint seq,ulong visited,ulong blocked=0)
    {
        var b=new byte[CareWorkerWire.Header];
        "NC20"u8.CopyTo(b);b[4]=1;b[5]=7;b[6]=state;b[7]=rows;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8),seq);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(12),visited);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(20),blocked);
        return b;
    }
    private static byte[] Row(ulong id, string? leaf=null)
    {
        var b=new byte[CareWorkerWire.Row];
        BinaryPrimitives.WriteUInt32LittleEndian(b,1);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(4),id);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(12),(ulong)DateTime.UtcNow.AddDays(-40).ToFileTimeUtc());
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(20),4096);
        Encoding.ASCII.GetBytes(leaf??$".import-{id:x32}.tmp").CopyTo(b,28);
        return b;
    }
    private static void Large()
    {
        var scan=new CareWorkerWire(7);
        uint seen=0,id=0,seq=0;
        while(seen<100_000)
        {
            byte n=(byte)Math.Min(64,100_000-seen);
            seen+=n;
            Assert(scan.Next(Frame(seen==100_000?(byte)1:(byte)0,n,++seq,seen))==n);
            for(int i=0;i<n;i++)scan.Add(Row(++id));
        }
        Assert(scan.Status==1 && scan.Count==100000 && scan.Bytes==409600000 && scan.Preview.Count==40);
    }
    private static void Defensive()
    {
        var scan=new CareWorkerWire(7);
        Reject(()=>scan.Next(Frame(0,0,1,1)));
        var next=new CareWorkerWire(7);
        next.Next(Frame(0,1,1,64));
        next.Add(Row(1));
        next.Next(Frame(1,1,2,65));
        Reject(()=>next.Add(Row(1)));
        var invalid=new CareWorkerWire(7);
        invalid.Next(Frame(1,1,1,1));
        Reject(()=>invalid.Add(Row(2,"personal-file.png")));
    }
    private static void Statuses()
    {
        var scan=new CareWorkerWire(7);
        scan.Next(Frame(4,0,1,0));Assert(scan.Status==4 && scan.Count==0);
        Reject(()=>scan.Next(Frame(1,0,2,0)));
        var partial=new CareWorkerWire(7);
        partial.Next(Frame(2,0,1,1,1));Assert(partial.Status==2 && partial.Blocked==1);
        var cancelled=new CareWorkerWire(7);
        cancelled.Next(Frame(3,0,1,0));Assert(cancelled.Status==3);
        Reject(()=>new CareWorkerWire(7).Next(Frame(1,0,1,1,1)));
    }
}
