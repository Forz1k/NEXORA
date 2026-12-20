using System.Reflection;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Nexora.Core;

const int maxCorpus = 10 * 1024 * 1024;

try
{
    bool ffiMode = args is ["--ffi", _, _, _, _, _];
    using var ffi = ffiMode ? new NativeBenchBridge(args[1], args[2]) : null;
    string[] command = ffiMode ? args[3..] : args;
    if (command is not [var file, var rawRepeats, var rawSamples] ||
        !int.TryParse(rawRepeats, NumberStyles.None, CultureInfo.InvariantCulture, out int repeats) || repeats is < 1 or > 16_384 ||
        !int.TryParse(rawSamples, NumberStyles.None, CultureInfo.InvariantCulture, out int samples) || samples is < 1 or > 32)
        throw new InvalidDataException("usage: Nexora.NativePilotBench.dll <shared-diagnostic-parity.tsv> <repeats> <samples>");

    using var input = File.OpenRead(file);
    if (input.Length > maxCorpus) throw new InvalidDataException("fixture exceeds byte limit");
    using var reader = new StreamReader(new MemoryStream(ReadCorpus(input), writable: false), new UTF8Encoding(false, true),
        detectEncodingFromByteOrderMarks: false);
    if (reader.ReadLine() != "case\tformat\texpected\tfilename\tpayload_hex")
        throw new InvalidDataException("invalid TSV header");
    var cases = new List<Fixture>();
    while (reader.ReadLine() is { } line)
    {
        string[] c = line.Split('\t');
        if (c.Length != 5 || c[0].Length == 0 || c[0].Any(v => !char.IsAsciiLetterOrDigit(v) && v is not ('_' or '-')) ||
            c[3].Length > 256 || c[3].Any(v => !char.IsAscii(v)) || cases.Count >= 512)
            throw new InvalidDataException("invalid fixture row");
        var mode = c[1] switch
        {
            "msbuild" => CareRegistry.Kind.MsbuildFailure,
            "hotspot" => CareRegistry.Kind.JavaFatal,
            _ => throw new InvalidDataException("invalid fixture kind"),
        };
        bool expected = c[2] switch
        {
            "0" => false, "1" => true,
            _ => throw new InvalidDataException("invalid expected result"),
        };
        if (c[4].Any(v => v is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidDataException("invalid fixture payload");
        byte[] raw = Convert.FromHexString(c[4]);
        cases.Add(new(c[0], mode, c[3], new MemoryStream(raw, writable: false), raw, expected));
    }
    if (cases.Count < 4 || !cases.Any(c => c.Expected) || !cases.Any(c => !c.Expected))
        throw new InvalidDataException("fixture must include successes and rejections");
    bool Validate(Fixture c) => ffi is null
        ? CareFormatsV9.Identifies(c.Mode, c.File, c.Data)
        : ffi.Identifies(c.Mode, c.File, c.Bytes);
    int accepted = 0;
    foreach (var c in cases)
    {
        bool actual = Validate(c);
        if (actual != c.Expected) throw new InvalidDataException($"C# parity mismatch at {c.Id}");
        if (actual) accepted++;
    }

    int Work(int count)
    {
        int hits = 0;
        for (int r = 0; r < count; r++)
            foreach (var c in cases)
                if (Validate(c)) hits++;
        return hits;
    }
    long warmup = Stopwatch.GetTimestamp();
    for (int batch = 0; batch < 256; batch++)
    {
        if (Work(32) != accepted * 32) throw new InvalidDataException("C# warm-up parity mismatch");
        if (Stopwatch.GetElapsedTime(warmup).TotalMilliseconds >= 300) break;
    }
    var nanos = new long[samples];
    for (int i = 0; i < samples; i++)
    {
        long start = Stopwatch.GetTimestamp();
        int hits = Work(repeats);
        long end = Stopwatch.GetTimestamp();
        nanos[i] = (long)((end - start) * (1_000_000_000d / Stopwatch.Frequency));
        if (hits != accepted * repeats || nanos[i] <= 0) throw new InvalidDataException("C# sample failed parity or timing");
    }
    string? revision = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(x => x.Key == "NexoraSourceCommit").Value;
    using (Stream output = Console.OpenStandardOutput())
    {
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WriteString("schema", "nexora.native-pilot.leg.v1");
            writer.WriteString("engine", ffiMode ? "rust_ffi_from_csharp" : "csharp");
            writer.WriteString("source", revision);
            writer.WriteNumber("cases", cases.Count);
            writer.WriteNumber("accepted", accepted);
            writer.WriteNumber("repeats", repeats);
            writer.WriteStartArray("elapsed_ns");
            foreach (long value in nanos) writer.WriteNumberValue(value);
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.Flush();
        }
        output.WriteByte((byte)'\n');
    }
    return 0;
}
catch (Exception e) when (e is IOException or ArgumentException or FormatException or UnauthorizedAccessException or InvalidDataException)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

static byte[] ReadCorpus(Stream input)
{
    using var buff = new MemoryStream();
    byte[] chunk = new byte[16 * 1024];
    int n;
    while ((n = input.Read(chunk)) != 0)
    {
        if (buff.Length + n > maxCorpus) throw new InvalidDataException("fixture exceeds byte limit");
        buff.Write(chunk.AsSpan(0, n));
    }
    return buff.ToArray();
}

sealed record Fixture(string Id, CareRegistry.Kind Mode, string File, MemoryStream Data, byte[] Bytes, bool Expected);


sealed class NativeBenchBridge : IDisposable
{
    private readonly nint module;
    private readonly Compare compare;
    [StructLayout(LayoutKind.Sequential)]
    struct Evidence { public uint Size, Accepted, Width, Height; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    delegate int Compare(uint kind, [MarshalAs(UnmanagedType.LPWStr)] string name, uint units,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=4)] byte[] input, uint length,
        out Evidence output, uint outputSize);

    internal NativeBenchBridge(string path, string expectedHash)
    {
        if (!Path.IsPathFullyQualified(path) || expectedHash.Length != 64 || !expectedHash.All(char.IsAsciiHexDigit) ||
            Path.GetFileName(path) is not ("libnexora_native_ffi.so" or "nexora_native_ffi.dll"))
            throw new InvalidDataException("benchmark requires an exact local native fixture library and SHA-256");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(expectedHash)))
            throw new InvalidDataException("fixture DLL did not match the caller-pinned artifact");
        var loaded = NativeLibrary.Load(path);
        try { compare = Marshal.GetDelegateForFunctionPointer<Compare>(NativeLibrary.GetExport(loaded, "nexora_validate_asset_utf16_v2")); }
        catch { NativeLibrary.Free(loaded); throw; }
        module=loaded;
    }

    internal bool Identifies(CareRegistry.Kind kind, string file, byte[] bytes)
    {
        uint format = kind == CareRegistry.Kind.MsbuildFailure ? 5u : 6u;
        uint size = (uint)Marshal.SizeOf<Evidence>();
        if (compare(format,file,(uint)file.Length,bytes,(uint)bytes.Length,out var result,size)!=0 ||
            result.Size!=size || result.Accepted>1 || result.Width!=0 || result.Height!=0)
            throw new InvalidDataException("native fixture failed the bounded format contract");
        return result.Accepted==1;
    }

    public void Dispose() => NativeLibrary.Free(module);
}
