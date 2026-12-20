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
    internal record Sample(string Name, TimeSpan Cpu, long Ram, ulong? Io);
    internal record Frame(long Time, WidgetResourceObservation<SystemCpuCounters?> Cpu, double? Free, Graphics Gpu, string Power,
        Dictionary<(int Pid, long Born), Sample> Rows, Dictionary<SocketId, TrafficBytes> Traffic);
    internal readonly record struct SocketId(int Pid, int Family, string Endpoints);
    internal readonly record struct TrafficBytes(ulong Sent, ulong Received);
    [StructLayout(LayoutKind.Sequential)]
    private struct Io { public ulong Reads, Writes, Other, ReadBytes, WriteBytes, OtherBytes; }
    [DllImport("kernel32.dll")] private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessIoCounters(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out Io data);
    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(IntPtr buffer, ref int size,
        bool order, int family, int table, int reserved);
    [DllImport("iphlpapi.dll")] private static extern uint GetPerTcpConnectionEStats(IntPtr row, int type,
        out byte enabled, int version, int rwSize, IntPtr ros, int rosVersion, int rosSize,
        [Out] byte[] values, int rodVersion, int rodSize);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr key, out IntPtr scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);

    [DllImport("iphlpapi.dll")] private static extern uint GetPerTcp6ConnectionEStats(byte[] row, int type,
        out byte enabled, int version, int rwSize, IntPtr ros, int rosVersion, int rosSize,
        [Out] byte[] values, int rodVersion, int rodSize);

    // Query existing counters only. TCP6 owner rows put state last, TCP6ROW puts it first.
    private static Dictionary<SocketId, TrafficBytes> Tcp()
    {
        var result = new Dictionary<SocketId, TrafficBytes>();
        foreach (int family in new[]{2,23})
        {
            int size = 0, stride = family == 2 ? 24 : 56;
            if (GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0) != 122 || size is < 4 or > 1048576) continue;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buffer,ref size,false,family,5,0)!=0) continue;
                int count = Math.Min(1024, Math.Min((size-4)/stride, Marshal.ReadInt32(buffer)));
                var data = new byte[96];
                var row6 = new byte[52];
                row6[0] = 5;
                for (int i=0; i<count; i++)
                {
                    var row = buffer + 4 + stride*i;
                    if (Marshal.ReadInt32(row,family==2?0:48)!=5) continue;
                    if (family==23) Marshal.Copy(row,row6,4,48);
                    byte enabled;
                    uint status = family==2 ?
                        GetPerTcpConnectionEStats(row,1,out enabled,0,1,IntPtr.Zero,0,0,data,0,data.Length) :
                        GetPerTcp6ConnectionEStats(row6,1,out enabled,0,1,IntPtr.Zero,0,0,data,0,data.Length);
                    if (status!=0 || enabled!=1) continue;
                    var endpoints=new byte[stride-8];
                    Marshal.Copy(row+(family==2?4:0),endpoints,0,endpoints.Length);
                    result[new(Marshal.ReadInt32(row,stride-4),family,Convert.ToHexString(endpoints))] =
                        new(BitConverter.ToUInt64(data,0),BitConverter.ToUInt64(data,16));
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return result;
    }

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

    internal static Frame Read()
    {
        var rows = new Dictionary<(int, long), Sample>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            try
            {
                if (p.Id == 0) continue;
                var k = (p.Id, p.StartTime.ToUniversalTime().Ticks);
                var sample = new Sample(p.ProcessName, p.TotalProcessorTime, p.WorkingSet64, null);
                rows[k] = sample;
                using var handle = OpenProcess(0x1000, false, p.Id);
                if (!handle.IsInvalid && GetProcessIoCounters(handle, out var io)) rows[k] = sample with { Io = io.ReadBytes + io.WriteBytes };
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
        }
        var ram = ReadOnlySystemCounters.Memory();
        return new(Stopwatch.GetTimestamp(), ReadOnlySystemCounters.Cpu(),
            ram is { } m ? 100d * m.Available / m.Total : null, Nvidia(), Power(), rows, Tcp());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory { public ulong Total, Free, Used; }
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlInit_v2();
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory info);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out ulong rates);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlShutdown();

    internal record Graphics(string Text, double? Usage, double? Vram);

    private static Graphics Nvidia()
    {
        try
        {
            if (nvmlInit_v2() == 0)
            try
            {
                if (nvmlDeviceGetHandleByIndex_v2(0, out var device) == 0 &&
                    nvmlDeviceGetMemoryInfo(device, out var mem) == 0 &&
                    nvmlDeviceGetUtilizationRates(device, out var rates) == 0)
                    return new($"GPU 0  {(uint)rates}%   ·   VRAM  {mem.Used >> 20}/{mem.Total >> 20} MiB", (uint)rates, mem.Total == 0 ? null : 100d*mem.Used/mem.Total);
            }
            finally { nvmlShutdown(); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
        return new("GPU / VRAM  —", null, null);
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
        var rates = current.Rows.Where(x => previous.Rows.ContainsKey(x.Key)).Select(x =>
        {
            var old = previous.Rows[x.Key];
            var cpu = ProcessCpuRate.FromSamples(old.Cpu, x.Value.Cpu, elapsed, Environment.ProcessorCount);
            double? io = old.Io is ulong a && x.Value.Io is ulong b && b >= a ? (b-a)/elapsed.TotalSeconds/1048576 : null;
            double sent=0, received=0;
            foreach (var (socket, value) in current.Traffic)
            {
                if (socket.Pid!=x.Key.Pid || !previous.Traffic.TryGetValue(socket,out var prior) ||
                    value.Sent<prior.Sent || value.Received<prior.Received) continue;
                sent+=value.Sent-prior.Sent;
                received+=value.Received-prior.Received;
            }
            double scale=1024*elapsed.TotalSeconds;
            return (x.Key.Pid,x.Value.Name,cpu,x.Value.Ram,io,net:sent+received,up:sent/scale,down:received/scale);
        }).ToList();
        string top = string.Join("\n", rates.OrderByDescending(x => x.cpu).Take(3).Select(x =>
            $"{x.Name}    {x.cpu:F1}% CPU    {x.Ram >> 20} MiB    {(x.io is double n ? $"{n:F1} MiB/s I/O" : "I/O —")}"));
        var memory = rates.MaxBy(x => x.Ram);
        var self = rates.FirstOrDefault(x => x.Pid == Environment.ProcessId);
        if (memory.Ram > 0) top += $"\nЛидер RAM   {memory.Name}   {memory.Ram >> 20} MiB";
        if (self.cpu.HasValue) top += $"\nNEXORA   {self.cpu:F2}% CPU   {self.Ram >> 20} MiB";
        var transfer = rates.MaxBy(x => x.net);
        string network = transfer.net > 0 ? $"{transfer.Name} ({Category(transfer.Name)})  PID {transfer.Pid}   ↓ {transfer.down:F1}   ↑ {transfer.up:F1} КиБ/с" :
            current.Traffic.Count == 0 ? "нет доступных счётчиков" : "нет подтверждённого трафика";
        return $"{current.Gpu.Text}   ·   Питание: {current.Power}\n{top}\nTCP IPv4/IPv6 · доступные соединения ·  {network}";
    }
}
