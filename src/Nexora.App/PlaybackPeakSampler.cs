using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Nexora.App;

/// <summary>Samples only the scalar meter of the default render endpoint on a worker.</summary>
internal sealed class PlaybackPeakSampler
{
    private readonly object lifetime = new();
    private CancellationTokenSource? stop;
    private readonly Task work;
    private float peak;

    internal PlaybackPeakSampler()
    {
        var source = new CancellationTokenSource();
        stop = source;
        work = Task.Run(() =>
        {
            try { Sample(source.Token); }
            finally
            {
                lock (lifetime)
                {
                    stop = null;
                    source.Dispose();
                }
            }
        });
    }

    internal bool Complete => work.IsCompleted;
    internal float Peak => Volatile.Read(ref peak);
    internal void Cancel()
    {
        lock (lifetime) stop?.Cancel();
    }

    private void Sample(CancellationToken token)
    {
        IAudioMeter? meter = null;
        int reads = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (reads == 0)
                {
                    var previous = meter;
                    meter = null;
                    ReleaseCom(previous);
                    meter = OpenDefaultOutput();
                }
                float value = 0;
                if (meter is not null && meter.GetPeakValue(out value) < 0)
                {
                    ReleaseCom(meter);
                    meter = null;
                    value = 0;
                }
                Volatile.Write(ref peak, float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0);
                // Reopen periodically to follow default-device changes without keeping device identifiers.
                reads = (reads + 1) % 20;
                if (token.WaitHandle.WaitOne(100)) break;
            }
        }
        catch (COMException) { }
        catch (InvalidCastException) { }
        finally
        {
            Volatile.Write(ref peak, 0);
            ReleaseCom(meter);
        }
    }

    internal static bool HasDefaultRenderMeter()
    {
        var meter = OpenDefaultOutput();
        try { return meter is not null && meter.GetPeakValue(out _) >= 0; }
        catch (COMException) { return false; }
        finally { ReleaseCom(meter); }
    }

    private static IAudioMeter? OpenDefaultOutput()
    {
        object? enumerator = null, instance = null;
        IAudioDevice? device = null;
        try
        {
            // CLSID_MMDeviceEnumerator, eRender, eMultimedia, CLSCTX_INPROC_SERVER.
            var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (type is null) return null;
            enumerator = Activator.CreateInstance(type);
            if (enumerator is not IAudioDeviceEnumerator source ||
                source.GetDefaultAudioEndpoint(0, 1, out device) < 0 || device is null) return null;
            Guid meterId = typeof(IAudioMeter).GUID;
            if (device.Activate(ref meterId, 1, IntPtr.Zero, out instance) < 0 || instance is not IAudioMeter meter) return null;
            instance = null;
            return meter;
        }
        catch (COMException) { return null; }
        catch (InvalidCastException) { return null; }
        finally
        {
            ReleaseCom(instance);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    private static void ReleaseCom(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDeviceEnumerator
    {
        // Keep the COM vtable order, including the unused first method.
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IAudioDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeter
    {
        [PreserveSig] int GetPeakValue(out float value);
    }
}
