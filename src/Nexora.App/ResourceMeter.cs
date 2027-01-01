using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Nexora.Core;

namespace Nexora.App;

// One PDH query per monitoring session. Read only on the dedicated sampling worker.
internal sealed class ResourceMeter : IDisposable
{
    private sealed class Query : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Query() : base(true) { }
        protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0;
    }
    [DllImport("pdh.dll")] private static extern int PdhOpenQueryW(IntPtr source, UIntPtr user, out Query query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int PdhAddEnglishCounterW(Query query, string path, UIntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(Query query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, int format, IntPtr type, out Value result);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
    [StructLayout(LayoutKind.Explicit)]
    private struct Value
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public double Number;
    }

    private Query? query;
    private IntPtr disk, network, ipv6, udp4, udp6;
    private readonly List<IntPtr> cores = [];
    private readonly object gate = new();
    private bool closed;
    internal record Data(double? Disk, double? Peak, double? Network, double? IPv6, double? Udp4, double? Udp6, string Priority);

    private static IntPtr Bind(Query profile,string name)=>
        PdhAddEnglishCounterW(profile,name,UIntPtr.Zero,out var value)==0?value:IntPtr.Zero;
    private IntPtr Counter(string name)=>Bind(query!,name);
    private static IEnumerable<IntPtr> BindCores(Query profile)
    {
        for(int i=0;i<Math.Min(64,Environment.ProcessorCount);i++)
            yield return Bind(profile,$@"\Processor({i})\% Processor Time");
    }
    private static double? Read(IntPtr counter) =>
        counter != IntPtr.Zero && PdhGetFormattedCounterValue(counter, 0x200, IntPtr.Zero, out var result) == 0 &&
        result.Status <= 1 && double.IsFinite(result.Number) && result.Number >= 0 ? result.Number : null;

    // On-demand logical CPU view. Shares the existing PDH counter bindings/validation;
    // does not sample the process table, network, GPU or physical disks and opens no process.
    internal sealed class CoresOnly : IDisposable
    {
        [DllImport("kernel32.dll")] private static extern ushort GetActiveProcessorGroupCount();
        private readonly object sync=new();
        private Query? handle;private IntPtr[] bound=[];
        private bool disposed;private long last;
        internal double?[] ReadOnce()
        {
            lock(sync){
                if(disposed||GetActiveProcessorGroupCount()!=1)return [];
                if(handle==null){
                    if(PdhOpenQueryW(IntPtr.Zero,UIntPtr.Zero,out var q)!=0){q?.Dispose();return [];}
                    handle=q;bound=BindCores(q).ToArray();
                }
                long now=Environment.TickCount64;bool bracket=last>0 && now-last is >=600 and <=8000;
                if(PdhCollectQueryData(handle)!=0){last=0;return [];}last=now;
                if(!bracket)return [];
                return bound.Select(c=>Read(c) is {} v && v<=100?(double?)v:null).ToArray();
            }
        }
        public void Dispose(){lock(sync){disposed=true;handle?.Dispose();handle=null;bound=[];}}
    }

    private Data Get(string priority)
    {
        lock (gate)
        {
            if (closed) return new(null, null, null, null, null, null, priority);
            if (query == null)
            {
                if (PdhOpenQueryW(IntPtr.Zero, UIntPtr.Zero, out var handle) != 0)
                    return new(null, null, null, null, null, null, priority);
                query = handle;
                disk = Counter(@"\PhysicalDisk(_Total)\Disk Bytes/sec");
                network = Counter(@"\IPv4\Datagrams/sec");
                ipv6 = Counter(@"\IPv6\Datagrams/sec");
                udp4 = Counter(@"\UDPv4\Datagrams/sec");
                udp6 = Counter(@"\UDPv6\Datagrams/sec");
                cores.AddRange(BindCores(query));
            }
            if (PdhCollectQueryData(query) != 0) return new(null, null, null, null, null, null, priority);
            return new(Read(disk) / 1048576, cores.Select(Read).Max(), Read(network), Read(ipv6), Read(udp4), Read(udp6), priority);
        }
    }

    private static (ProcessLoad.Frame Frame,Data Data) ReadCpuRamSummary()
    {
        // Reuse the demand broker once. Do not query PDH, the process table,
        // per-process I/O, TCP EStats, NVML or the power policy in this scope.
        var shared=NamedRuntimePilot.ReadV14SystemOnDemand();
        var ram=ReadOnlySystemCounters.Memory(shared);
        return (new(System.Diagnostics.Stopwatch.GetTimestamp(),ReadOnlySystemCounters.Cpu(shared),
            ram is { } m ? 100d*m.Available/m.Total : null,new("GPU / VRAM —",null,null),"—",[],new(new(),0,0)),
            new(null,null,null,null,null,null,"сводка"));
    }

    internal Task<(ProcessLoad.Frame Frame, Data Data)> Sample(bool reduce,GameSamplerScope scope=GameSamplerScope.Full)
    {
        if (scope==GameSamplerScope.Paused) throw new InvalidOperationException("Paused sampler cannot dispatch work.");
        return Task.Factory.StartNew(() =>
        {
            if (scope==GameSamplerScope.CpuRam) return ReadCpuRamSummary();
            return ReadFullSample(reduce);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private (ProcessLoad.Frame Frame,Data Data) ReadFullSample(bool reduce)
    {
        var thread = Thread.CurrentThread;
        var original = thread.Priority;
        bool changed = false;
        string status = "штатный";
        try
        {
            if (reduce && original == ThreadPriority.Normal)
            {
                thread.Priority = ThreadPriority.BelowNormal;
                changed = thread.Priority == ThreadPriority.BelowNormal;
                status = changed ? "понижен" : "не подтверждён";
            }
            return (ProcessLoad.Read(), Get(status));
        }
        finally
        {
            if (changed && thread.Priority == ThreadPriority.BelowNormal) thread.Priority = original;
        }
    }

    public void Dispose()
    {
        lock (gate) { closed = true; query?.Dispose(); }
    }
}
