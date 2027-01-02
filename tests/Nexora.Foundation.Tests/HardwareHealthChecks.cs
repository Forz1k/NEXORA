using System.Buffers.Binary;
using Nexora.Core;

internal static class HardwareHealthChecks
{
    private static void Require(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    internal static void Run(string _)
    {
        byte[] e = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(e,1);
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(8),3);
        BinaryPrimitives.WriteInt64LittleEndian(e.AsSpan(16),4096);
        BinaryPrimitives.WriteInt64LittleEndian(e.AsSpan(24),8192);
        Require(HardwareHealth.ParseExtent(e)==new HealthDiskExtent(3,4096,8192),"x64 extent ABI");
        Require(HardwareHealth.ParseExtent(e.AsSpan(0,31))==null,"truncated extent");
        e[0]=2; Require(HardwareHealth.ParseExtent(e)==null,"multi-extent refused"); e[0]=1;
        BinaryPrimitives.WriteInt64LittleEndian(e.AsSpan(16),long.MaxValue);
        Require(HardwareHealth.ParseExtent(e)==null,"overflow");
        byte[] p = new byte[516];
        Require(HardwareHealth.ParsePrediction(p)==false,"zero is actual no-prediction result");
        p[3]=1; Require(HardwareHealth.ParsePrediction(p)==true,"nonzero ULONG");
        Require(HardwareHealth.ParsePrediction(p.AsSpan(0,4))==null,"incomplete prediction");
        byte[] t = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(t,40);
        BinaryPrimitives.WriteUInt32LittleEndian(t.AsSpan(4),56);
        BinaryPrimitives.WriteInt16LittleEndian(t.AsSpan(8),80);
        BinaryPrimitives.WriteInt16LittleEndian(t.AsSpan(10),65);
        BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(12),2);
        BinaryPrimitives.WriteInt16LittleEndian(t.AsSpan(26),66);
        BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(40),1);
        BinaryPrimitives.WriteInt16LittleEndian(t.AsSpan(42),short.MinValue);
        var temp=HardwareHealth.ParseTemperatures(t);
        Require(temp is {Values.Length:1,Warning:65,Critical:80} && temp.Values[0]==new HealthTemperature(0,66),"signed sentinel ignored");
        Require(HardwareHealth.AtDeviceWarning(temp)==true && HardwareHealth.AtDeviceCritical(temp)==false,"device thresholds");
        Require(HardwareHealth.AtDeviceWarning(null)==null,"no unknown warning claim");
        Require(HardwareHealth.ParseTemperatures(t.AsSpan(0,55))==null,"truncated sensor");
        t[40]=0; Require(HardwareHealth.ParseTemperatures(t)==null,"duplicate index");t[40]=1;
        t[0]=48; Require(HardwareHealth.ParseTemperatures(t)==null,"unknown ABI version");t[0]=40;
        BinaryPrimitives.WriteInt16LittleEndian(t.AsSpan(8),50);
        Require(HardwareHealth.ParseTemperatures(t) is {Warning:null,Critical:null},"contradictory thresholds");
        Require(HardwareHealth.Percent(double.NaN)==null && HardwareHealth.Percent(101)==null &&
            HardwareHealth.Percent(0)==0 && HardwareHealth.GpuTemperature(uint.MaxValue)==null &&
            HardwareHealth.GpuWatts(double.PositiveInfinity)==null,"invalid GPU fields");
    }

    internal static void RunNative(string _)
    {
        if (!OperatingSystem.IsWindows() || IntPtr.Size!=8)
        {
            Console.WriteLine("HARDWARE_HEALTH_STORAGE=NOT_RUN_PLATFORM"); return;
        }
        HealthStorageReading r;
        try { r=StorageHealthNative.Read().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
        catch(TimeoutException) { Console.WriteLine("HARDWARE_HEALTH_STORAGE=NOT_AVAILABLE_TIMEOUT"); return; }
        if(r.State!=HealthStorageState.Mapped)
        {
            Console.WriteLine("HARDWARE_HEALTH_STORAGE=NOT_AVAILABLE_"+r.State);return;
        }
        Require(r.Volume.HasValue && r.Disk is <=1023,"mapped receipt");
        Console.WriteLine($"HARDWARE_HEALTH_STORAGE=MAPPED prediction={(r.PredictFailure.HasValue?"MEASURED":"NOT_AVAILABLE")} temperature_sensors={r.Temperatures?.Values.Length ?? 0}");
    }
}
