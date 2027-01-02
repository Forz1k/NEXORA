using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

internal static class StorageHealthNative
{
    private const uint VolumeExtents = 0x00560000, PredictFailure = 0x002D1100, QueryProperty = 0x002D1400;
    private static readonly WidgetSampleBroker<HealthStorageReading> Broker = new(Capture, () => Environment.TickCount64, 0);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code,
        [In] byte[]? input, uint inputBytes, [Out] byte[] output, uint outputBytes,
        out uint returned, IntPtr overlapped);

    // One outstanding query even if the UI wait has expired. No raw disk reads, write
    // rights, passthrough, firmware commands, self-test, threshold changes or elevation.
    internal static Task<HealthStorageReading> Read() => Broker.Read();

    private static SafeFileHandle Open(string name) => CreateFileW(name, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
    private static byte[]? Query(SafeFileHandle handle, uint code, byte[]? input, int capacity)
    {
        var bytes = new byte[capacity];
        return !handle.IsInvalid && DeviceIoControl(handle,code,input,(uint)(input?.Length ?? 0),bytes,
            (uint)bytes.Length,out uint returned,IntPtr.Zero) && returned <= bytes.Length
            ? bytes[..(int)returned] : null;
    }

    private static HealthDiskExtent? Extent(SafeFileHandle volume)
    {
        var bytes = Query(volume, VolumeExtents, null, 32);
        return bytes == null ? null : HardwareHealth.ParseExtent(bytes);
    }

    private static HealthStorageReading Capture()
    {
        char? letter = null;
        HealthStorageReading Unknown(HealthStorageState state = HealthStorageState.Unavailable) => new(state,letter,null,null,null);
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8) return Unknown();
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (root is not { Length: 3 } || !char.IsAsciiLetter(root[0]) || root[1] != ':' ||
                root[2] != '\\' || new DriveInfo(root).DriveType != DriveType.Fixed) return Unknown();
            letter = char.ToUpperInvariant(root[0]);
            using var volume = Open($@"\\.\{letter}:");
            if (volume.IsInvalid) return Unknown();
            var original = Extent(volume);
            if (original is not { } extent) return Unknown(HealthStorageState.Ambiguous);
            using var disk = Open($@"\\.\PhysicalDrive{extent.Disk}");
            if (disk.IsInvalid) return new(HealthStorageState.Mapped,letter,extent.Disk,null,null);
            // Validate the volume mapping again before and after observing the opened disk.
            if (Extent(volume) != original) return Unknown(HealthStorageState.MappingChanged);
            var failure = Query(disk, PredictFailure, null, 516);
            // STORAGE_PROPERTY_QUERY: StorageDeviceTemperatureProperty (52),
            // PropertyStandardQuery (0), empty AdditionalParameters; zero-filled padding.
            var temp = Query(disk, QueryProperty, [52,0,0,0,0,0,0,0,0,0,0,0], 4096);
            if (Extent(volume) != original) return Unknown(HealthStorageState.MappingChanged);
            return new(HealthStorageState.Mapped,letter,extent.Disk,
                failure == null ? null : HardwareHealth.ParsePrediction(failure),
                temp == null ? null : HardwareHealth.ParseTemperatures(temp));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException or EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        { return Unknown(); }
    }
}
