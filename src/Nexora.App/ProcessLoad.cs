using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Nexora.Core;

namespace Nexora.App;

internal sealed class ProcessLoad
{
    internal record Sample(string Name, TimeSpan Cpu, long Ram, ulong? Io, long Captured = 0);
    internal record Frame(long Time, WidgetResourceObservation<SystemCpuCounters?> Cpu, double? Free, Graphics Gpu, string Power,
        Dictionary<(int Pid, long Born), Sample> Rows, TcpObservedTraffic.Snapshot Traffic);
    [StructLayout(LayoutKind.Sequential)]
    private struct Io { public ulong Reads, Writes, Other, ReadBytes, WriteBytes, OtherBytes; }
    [DllImport("kernel32.dll")] private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessIoCounters(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out Io data);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr key, out IntPtr scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);

    private static string Power()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return "—";
        try
        {
            return Marshal.PtrToStructure<Guid>(ptr).ToString("N")[..8] switch
            {
                "381b4222" => "баланс", "8c5e7fda" => "производительность", "a1841308" => "экономия", _ => "другая схема"
            };
        }
        finally { LocalFree(ptr); }
    }

    // The local Studio snapshot reuses the process identity sampler, without I/O, network,
    // power or GPU reads. The existing game sampler keeps its original full set of fields.
    internal static Dictionary<(int Pid,long Born),Sample> CaptureProcessRows(bool ownOnly,bool includeIo,int limit,System.Threading.CancellationToken cancellation)
    {
        var rows=new Dictionary<(int,long),Sample>();
        Process[] processes=ownOnly?[Process.GetCurrentProcess()]:Process.GetProcesses();
        int next=0;
        try{
            while(next<processes.Length&&rows.Count<limit){
                cancellation.ThrowIfCancellationRequested();using var p=processes[next++];
                try{
                    int pid=p.Id;if(pid==0)continue;
                    var key=(pid,p.StartTime.ToUniversalTime().Ticks);
                    var sample=new Sample(p.ProcessName,p.TotalProcessorTime,p.WorkingSet64,null,Stopwatch.GetTimestamp());
                    rows[key]=sample;
                    if(!includeIo)continue;
                    using var handle=OpenProcess(0x1000,false,pid);
                    if(!handle.IsInvalid&&GetProcessIoCounters(handle,out var io))rows[key]=sample with{Io=io.ReadBytes+io.WriteBytes};
                }catch(Exception ex)when(ex is Win32Exception or InvalidOperationException or NotSupportedException){}
            }
        }finally{while(next<processes.Length)processes[next++].Dispose();}
        return rows;
    }
    internal static Frame Read()
    {
        var rows=CaptureProcessRows(false,true,int.MaxValue,System.Threading.CancellationToken.None);
        // CPU and RAM consume the same demand result, never two cache generations
        // if a request completes or the opt-in Host scope changes between checks.
        var shared = NamedRuntimePilot.ReadV14SystemOnDemand();
        var ram = ReadOnlySystemCounters.Memory(shared);
        return new(Stopwatch.GetTimestamp(), ReadOnlySystemCounters.Cpu(shared),
            ram is { } m ? 100d * m.Available / m.Total : null, SharedGpu.Read().GetAwaiter().GetResult().Value, Power(), rows, TcpObservedTraffic.Capture());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization { public uint Gpu, Memory; }
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlInit_v2();
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory info);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization rates);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint degreesC);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetPowerUsage(IntPtr device,out uint milliwatts);
    // nvmlClockType_t: graphics domain = 0, memory domain = 2. Current MHz,
    // not requested/max/boost clocks and not p-state, load or thermal throttling.
    private enum ClockDomain : int { Graphics = 0, Memory = 2 }
    [DllImport("nvml.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetClockInfo(IntPtr device, ClockDomain domain, out uint mhz);

    private static uint? ClockMHz(IntPtr device, ClockDomain domain)
    {
        try
        {
            return nvmlDeviceGetClockInfo(device, domain, out uint value) == 0 ? ValidClockMHz(value) : null;
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    private static uint? ValidClockMHz(uint? value) => value is > 0 and < uint.MaxValue ? value : null;

    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlShutdown();

    internal record Graphics(string Text, double? Usage, double? Vram, uint? GraphicsMHz = null,
        uint? MemoryMHz = null, ulong? UsedBytes = null, ulong? CapacityBytes = null, uint? TemperatureC = null, double? BoardWatts = null);

    // One opt-in product read, with no process table, settings, network, profile or UI.
    // stdout is the caller-owned QA pipe. An unsupported field stays JSON null.
    internal static int WriteGpuSnapshot()
    {
        var started = DateTimeOffset.UtcNow;
        Graphics g = Nvidia();
        bool available = g.Usage.HasValue || g.UsedBytes.HasValue || g.TemperatureC.HasValue ||
            g.GraphicsMHz.HasValue || g.MemoryMHz.HasValue;
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = "nexora.vendor-gpu.v17", startedUtc = started, endedUtc = DateTimeOffset.UtcNow,
            status = available ? "MEASURED_FIELDS" : "NOT_AVAILABLE", source = "NVML", adapter = "NVML ordinal 0",
            scope = "Device-global. Not individual GPU engines, per-process memory, or DXGI budget.",
            utilizationPercent = g.Usage, vramUsedBytes = g.UsedBytes, vramCapacityBytes = g.CapacityBytes,
            temperatureC = g.TemperatureC, graphicsMHz = g.GraphicsMHz, memoryMHz = g.MemoryMHz
        }));
        return 0; // command completed; NOT_AVAILABLE is explicitly NOT a hardware acceptance pass.
    }


    // Driver initialization and queries are never performed by the widget UI thread.
    // The Studio process table and all visible GPU/VRAM cards in this process share one job.
    // No subscriber, no timer. A stuck vendor call cannot queue additional vendor reads.
    internal static readonly WidgetSampleBroker<WidgetResourceObservation<Graphics>> SharedGpu =
        new(() => { var value = Nvidia(); return new(Environment.TickCount64, value); }, () => Environment.TickCount64, intervalMilliseconds: 3000);

    private static Graphics Nvidia()
    {
        try
        {
            if (nvmlInit_v2() == 0)
            try
            {
                if (nvmlDeviceGetHandleByIndex_v2(0, out var device) == 0 && device != IntPtr.Zero)
                {
                    uint? gpu = null, temperature = null;
                    ulong? used = null, total = null;
                    // These read-only queries can be supported independently on a device.
                    // A missing entry point in a legacy driver affects only its own field.
                    try { if (nvmlDeviceGetUtilizationRates(device,out var util)==0) gpu=util.Gpu; }
                    catch (EntryPointNotFoundException) { }
                    try { if (nvmlDeviceGetMemoryInfo(device,out var mem)==0) { used=mem.Used; total=mem.Total; } }
                    catch (EntryPointNotFoundException) { }
                    try { if (nvmlDeviceGetTemperature(device,0,out uint c)==0) temperature=c; }
                    catch (EntryPointNotFoundException) { }
                    uint? power=null;
                    try{if(nvmlDeviceGetPowerUsage(device,out uint mW)==0)power=mW;}catch(EntryPointNotFoundException){}
                    return FormatGpu(gpu,used,total,temperature,ClockMHz(device, ClockDomain.Graphics),ClockMHz(device, ClockDomain.Memory),power);
                }
            }
            finally { nvmlShutdown(); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
        return new("GPU / VRAM  —", null, null);
    }

    internal static Graphics FormatGpu(uint? gpu, ulong? used, ulong? total, uint? temperature, uint? graphicsMHz = null, uint? memoryMHz = null,uint? powerMilliwatts=null)
    {
        double? load = gpu is <= 100 ? gpu.Value : null;
        bool validMemory = total is > 0 and < ulong.MaxValue && used.HasValue && used.Value <= total.Value;
        double? allocated = validMemory ? 100d*used!.Value/total!.Value : null;
        string memory = validMemory ? $"{used!.Value >> 20}/{total!.Value >> 20} МиБ" : "—";
        string heat = temperature is {} degrees && degrees != uint.MaxValue ? $"{degrees} °C" : "—";
        graphicsMHz = ValidClockMHz(graphicsMHz);
        memoryMHz = ValidClockMHz(memoryMHz);
        static string Clock(uint? value) => value.HasValue ? $"{value.Value} МГц" : "—";
        return new($"NVIDIA NVML #0: GPU {(load.HasValue ? $"{load:F0}%" : "—")}   ·   VRAM занято {memory}   ·   GPU {heat}" +
            $"\nЧастоты сейчас: графика {Clock(graphicsMHz)} · память {Clock(memoryMHz)}", load, allocated, graphicsMHz, memoryMHz,
            validMemory ? used : null, validMemory ? total : null, temperature is < uint.MaxValue ? temperature : null,powerMilliwatts is < uint.MaxValue ? powerMilliwatts.Value/1000d:null);
    }

    private static string Category(string name) => name.ToLowerInvariant() switch
    {
        "chrome" or "firefox" or "msedge" or "brave" or "opera" => "браузер",
        "steam" or "epicgameslauncher" or "battle.net" => "клиент игр",
        "onedrive" or "dropbox" => "синхронизация",
        "discord" or "teams" or "ms-teams" => "связь",
        "mousocoreworker" => "обновления",
        _ => "программа"
    };

    internal static string Describe(Frame previous, Frame current, TimeSpan elapsed)
    {
        var tcp = TcpObservedTraffic.Compare(previous.Traffic, current.Traffic, TimeProvider.System);
        var rates = current.Rows.Where(x => previous.Rows.ContainsKey(x.Key)).Select(x =>
        {
            var old = previous.Rows[x.Key];
            var cpu = ProcessCpuRate.FromSamples(old.Cpu, x.Value.Cpu, elapsed, Environment.ProcessorCount);
            double? io = old.Io is ulong a && x.Value.Io is ulong b && b >= a ? (b-a)/elapsed.TotalSeconds/1048576 : null;
            bool matched = tcp.TryGetValue(x.Key.Pid, out var transfer);
            return (x.Key.Pid,x.Value.Name,cpu,x.Value.Ram,io,matched,transfer);
        }).ToList();
        string top = string.Join("\n", rates.OrderByDescending(x => x.cpu).Take(3).Select(x =>
            $"{x.Name}    {x.cpu:F1}% CPU    {x.Ram >> 20} MiB    {(x.io is double n ? $"{n:F1} MiB/s I/O" : "I/O —")}"));
        var memory = rates.OrderByDescending(x => x.Ram).FirstOrDefault();
        var self = rates.FirstOrDefault(x => x.Pid == Environment.ProcessId);
        if (memory.Ram > 0) top += $"\nЛидер RAM   {memory.Name}   {memory.Ram >> 20} MiB";
        if (self.cpu.HasValue) top += $"\nNEXORA   {self.cpu:F2}% CPU   {self.Ram >> 20} MiB";
        var leader = rates.Where(x => x.matched).OrderByDescending(x => x.transfer.SentPerSecond + x.transfer.ReceivedPerSecond).FirstOrDefault();
        string network = leader.matched
            ? $"{leader.Name} ({Category(leader.Name)})  PID {leader.Pid}: ↓ {leader.transfer.ReceivedPerSecond / 1024:F1}   ↑ {leader.transfer.SentPerSecond / 1024:F1} КиБ/с; сопоставлено соединений: {leader.transfer.Connections}"
            : "нет сопоставимых пар включённых счётчиков; это не нулевая скорость";
        return $"{current.Gpu.Text}   ·   Питание: {current.Power}\n{top}\nTCP IPv4/IPv6 · доступные соединения ·  {network}";
    }
}
