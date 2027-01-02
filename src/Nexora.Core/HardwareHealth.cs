using System.Buffers.Binary;

namespace Nexora.Core;

internal readonly record struct HealthDiskExtent(uint Disk, long Offset, long Length);
internal readonly record struct HealthTemperature(ushort Sensor, short Celsius);
internal sealed record HealthTemperatures(HealthTemperature[] Values, short? Warning, short? Critical);
internal enum HealthStorageState { Unavailable, Ambiguous, MappingChanged, Mapped }
internal sealed record HealthStorageReading(HealthStorageState State, char? Volume, uint? Disk,
    bool? PredictFailure, HealthTemperatures? Temperatures);

internal static class HardwareHealth
{
    // Windows x64 VOLUME_DISK_EXTENTS: 8-byte header, 24-byte DISK_EXTENT.
    // Only a single ordinary extent is accepted; never guess a disk from a striped volume.
    internal static HealthDiskExtent? ParseExtent(ReadOnlySpan<byte> b)
    {
        if (b.Length != 32 || BinaryPrimitives.ReadUInt32LittleEndian(b) != 1) return null;
        uint disk = BinaryPrimitives.ReadUInt32LittleEndian(b[8..]);
        long offset = BinaryPrimitives.ReadInt64LittleEndian(b[16..]);
        long length = BinaryPrimitives.ReadInt64LittleEndian(b[24..]);
        return disk <= 1023 && offset >= 0 && length > 0 && offset <= long.MaxValue - length
            ? new(disk, offset, length) : null;
    }

    // STORAGE_PREDICT_FAILURE: ULONG + 512 vendor-specific bytes. Do not decode
    // arbitrary vendor attributes or expose this buffer outside the parser.
    internal static bool? ParsePrediction(ReadOnlySpan<byte> b) =>
        b.Length == 516 ? BinaryPrimitives.ReadUInt32LittleEndian(b) != 0 : null;

    private static short? Temperature(short x) => x is >= -40 and <= 150 ? x : null;
    private static short? Threshold(short x) => x is > 0 and <= 150 ? x : null;

    // STORAGE_TEMPERATURE_DATA_DESCRIPTOR v1: 24-byte prefix + 16 bytes per
    // STORAGE_TEMPERATURE_INFO. Version is sizeof(header + first element).
    internal static HealthTemperatures? ParseTemperatures(ReadOnlySpan<byte> b)
    {
        if (b.Length is < 40 or > 4096 || BinaryPrimitives.ReadUInt32LittleEndian(b) != 40 ||
            BinaryPrimitives.ReadUInt32LittleEndian(b[4..]) != (uint)b.Length) return null;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(b[12..]);
        if (count is < 1 or > 32 || b.Length != 24 + count * 16) return null;
        short? critical = Threshold(BinaryPrimitives.ReadInt16LittleEndian(b[8..]));
        short? warning = Threshold(BinaryPrimitives.ReadInt16LittleEndian(b[10..]));
        if (critical.HasValue && warning.HasValue && critical < warning) { critical = null; warning = null; }
        var seen = new HashSet<ushort>();
        var values = new List<HealthTemperature>();
        for (int i = 0; i < count; i++)
        {
            var row = b[(24 + 16 * i)..];
            ushort index = BinaryPrimitives.ReadUInt16LittleEndian(row);
            if (!seen.Add(index)) return null;
            if (Temperature(BinaryPrimitives.ReadInt16LittleEndian(row[2..])) is short c)
                values.Add(new(index,c));
        }
        return new(values.ToArray(),warning,critical);
    }

    internal static bool? AtDeviceWarning(HealthTemperatures? t) =>
        t is { Values.Length: > 0 } && t.Warning is short warning
        ? t.Values.Any(x => x.Celsius >= warning) : null;

    internal static bool? AtDeviceCritical(HealthTemperatures? t) =>
        t is { Values.Length: > 0 } && t.Critical is short critical
        ? t.Values.Any(x => x.Celsius >= critical) : null;

    internal static double? Percent(double? p) =>
        p is >= 0 and <= 100 && double.IsFinite(p.Value) ? p : null;
    internal static uint? GpuTemperature(uint? t) => t is <= 175 ? t : null;
    internal static double? GpuWatts(double? w) =>
        w is >= 0 and <= 5000 && double.IsFinite(w.Value) ? w : null;
}
