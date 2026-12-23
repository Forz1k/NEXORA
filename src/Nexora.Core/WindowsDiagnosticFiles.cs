using System.Buffers.Binary;
using System.Text;

namespace Nexora.Core;

// Positive recognition for two existing diagnostic-file rules, not a general
// Temp/Dump classifier. An unrecognized Windows or language variant is skipped.
internal static class WindowsDiagnosticFiles
{
    internal static bool IsCompletedMsiLog(Stream input)
    {
        if (input.Length is < 64 or > 2 * 1048576) return false;
        int sampleSize = (int)Math.Min(input.Length, 4096);
        Span<byte> sample = stackalloc byte[sampleSize];
        input.Position = 0;
        input.ReadExactly(sample);
        bool unicode = sample.StartsWith(new byte[] { 0xff, 0xfe });
        if (unicode && (input.Length & 1) != 0) return false;
        var encoding = unicode ? Encoding.Unicode : Encoding.Latin1;
        string head = encoding.GetString(unicode ? sample[2..] : sample);
        int newline = head.IndexOf('\n');
        if (newline < 0 || head.Contains('\0')) return false;
        ReadOnlySpan<char> first = head.AsSpan(0, newline).TrimEnd();
        const string start = "=== Verbose logging started:";
        int build = first.IndexOf(" Build type:", StringComparison.Ordinal);
        int caller = first.IndexOf(" Calling process:", StringComparison.Ordinal);
        if (!first.StartsWith(start, StringComparison.Ordinal) || !first.EndsWith(" ===", StringComparison.Ordinal) ||
            build <= start.Length || caller <= build + " Build type:".Length ||
            caller + " Calling process:".Length >= first.Length - " ===".Length ||
            (!head.AsSpan(newline).Contains("\nMSI (c) (", StringComparison.Ordinal) &&
             !head.AsSpan(newline).Contains("\nMSI (s) (", StringComparison.Ordinal))) return false;

        input.Position = input.Length - sampleSize;
        input.ReadExactly(sample);
        string tail = encoding.GetString(unicode && input.Length == sampleSize ? sample[2..] : sample);
        if (tail.Contains('\0')) return false;
        ReadOnlySpan<char> trimmed = tail.AsSpan().TrimEnd();
        int lastNewline = trimmed.LastIndexOf('\n');
        if (lastNewline < 0) return false;
        var last = trimmed[(lastNewline + 1)..];
        const string end = "=== Verbose logging stopped: ";
        return last.StartsWith(end, StringComparison.Ordinal) &&
            last.EndsWith(" ===", StringComparison.Ordinal) && last.Length > end.Length + " ===".Length;
    }

    internal static bool IsApplicationMiniDump(Stream input)
    {
        long length = input.Length;
        const int headerSize = 32, directorySize = 12;
        if (length is < 64 or > 32 * 1048576) return false;
        input.Position = 0;
        Span<byte> header = stackalloc byte[headerSize];
        input.ReadExactly(header);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        uint directory = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(header[24..]);
        // Normal dump or the documented local custom flag subset. No full-memory
        // or unrecognized dump modes, even when their file happens to be small.
        if (!header.StartsWith("MDMP"u8) || BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) != 0xa793 ||
            count is < 3 or > 256 || directory < headerSize || (flags & ~0x121UL) != 0) return false;
        long directoryEnd = directory + count * (long)directorySize;
        if (directoryEnd > length) return false;
        input.Position = directory;
        Span<byte> item = stackalloc byte[directorySize];
        bool system = false, modules = false, exception = false;
        for (int i = 0; i < count; i++)
        {
            input.ReadExactly(item);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(item);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(item[4..]);
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(item[8..]);
            if (type == 0 && size == 0 && offset == 0) continue; // Reserved padding entry.
            long end = offset + (long)size;
            if (type is 0 or 9 || size == 0 || offset < headerSize || end > length ||
                (offset < directoryEnd && end > directory)) return false;
            switch (type)
            {
                case 4: // ModuleListStream, count plus at least one MINIDUMP_MODULE.
                    if (modules || size < 112) return false;
                    long next = input.Position;
                    input.Position = offset;
                    input.ReadExactly(item[..4]);
                    input.Position = next;
                    uint moduleCount = BinaryPrimitives.ReadUInt32LittleEndian(item);
                    if (moduleCount == 0 || 4 + moduleCount * 108L > size) return false;
                    modules = true;
                    break;
                case 6: // ExceptionStream.
                    if (exception || size < 168) return false;
                    exception = true;
                    break;
                case 7: // SystemInfoStream.
                    if (system || size < 56) return false;
                    system = true;
                    break;
            }
        }
        return system && modules && exception;
    }
}
