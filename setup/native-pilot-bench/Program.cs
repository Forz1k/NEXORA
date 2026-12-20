using System.Reflection;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Nexora.Core;

const int maxCorpus = 10 * 1024 * 1024;

try
{
    if (args is not [var file, var rawRepeats, var rawSamples] ||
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
        cases.Add(new(c[0], mode, c[3], new MemoryStream(Convert.FromHexString(c[4]), writable: false), expected));
    }
    if (cases.Count < 4 || !cases.Any(c => c.Expected) || !cases.Any(c => !c.Expected))
        throw new InvalidDataException("fixture must include successes and rejections");
    int accepted = 0;
    foreach (var c in cases)
    {
        bool actual = CareFormatsV9.Identifies(c.Mode, c.File, c.Data);
        if (actual != c.Expected) throw new InvalidDataException($"C# parity mismatch at {c.Id}");
        if (actual) accepted++;
    }

    int Work(int count)
    {
        int hits = 0;
        for (int r = 0; r < count; r++)
            foreach (var c in cases)
                if (CareFormatsV9.Identifies(c.Mode, c.File, c.Data)) hits++;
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
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        schema = "nexora.native-pilot.leg.v1", engine = "csharp",
        source = revision, cases = cases.Count, accepted, repeats, elapsed_ns = nanos
    }));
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

sealed record Fixture(string Id, CareRegistry.Kind Mode, string File, MemoryStream Data, bool Expected);
