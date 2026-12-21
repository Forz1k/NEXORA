using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Nexora.Core;
using Kind = Nexora.Core.CareRegistry.Kind;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    private readonly AssetValidateDelegate? assetValidate;
    private readonly AssetValidateUtf16Delegate? assetValidateUtf16;
    private const uint AssetResultSize = 16;

    [StructLayout(LayoutKind.Sequential)]
    private struct AssetValidation
    {
        internal uint Size, Accepted, Width, Height;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AssetValidateDelegate(
        uint kind,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] name,
        uint nameLength,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 4)] byte[] input,
        uint inputLength, out AssetValidation output, uint outputSize);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private delegate int AssetValidateUtf16Delegate(
        uint kind, [MarshalAs(UnmanagedType.LPWStr)] string name, uint nameUnits,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 4)] byte[] input,
        uint inputLength, out AssetValidation output, uint outputSize);

    internal bool CanValidateAssets => assetValidateUtf16 is not null || assetValidate is not null;

    internal bool? CompareCareFormat(Kind kind, string name, byte[] input, int length)
    {
        uint format = kind switch
        {
            Kind.Msi => 1,
            Kind.Dump => 2,
            Kind.FirefoxThumb => 4,
            Kind.MsbuildFailure => 5,
            Kind.JavaFatal => 6,
            _ => 0
        };
        if (format == 0 || !TryValidateAsset(format, name, input, length, out var output))
            return null;
        return output.Accepted == 1;
    }

    private bool TryValidateAsset(uint kind, string name, byte[] input, int length, out AssetValidation output)
    {
        output = default;
        bool unicode = assetValidateUtf16 is not null;
        if (!CanValidateAssets || name.Length < 1 || name.Length > (unicode ? 255 : 256) ||
            length < 0 || length > input.Length || length > 32 * 1024 * 1024 ||
            Marshal.SizeOf<AssetValidation>() != AssetResultSize)
            return false;
        byte[]? ascii = null;
        if (!unicode)
        {
            foreach (char c in name)
                if (c is < '!' or > '~' or '/' or '\\' or ':') return false;
            ascii = Encoding.ASCII.GetBytes(name);
        }
        try
        {
            var result = WithModule(() =>
            {
                if (assetValidateUtf16 is { } wide)
                {
                    int code = wide(kind, name, (uint)name.Length, input, (uint)length, out var value, AssetResultSize);
                    return (code, value);
                }
                int oldCode = assetValidate!(kind, ascii!, (uint)ascii!.Length, input, (uint)length, out var oldValue, AssetResultSize);
                return (code: oldCode, value: oldValue);
            });
            output = result.value;
            return result.code == 0 && output.Size == AssetResultSize && output.Accepted <= 1 &&
                ((kind != 3 || output.Accepted == 0)
                    ? output.Width == 0 && output.Height == 0
                    : output.Width is > 0 and <= 8192 && output.Height is > 0 and <= 8192 &&
                      (ulong)output.Width * output.Height <= 16_777_216);
        }
        catch (Exception ex) when (IsUnavailable(ex) || ex is System.Security.SecurityException)
        { return false; }
    }

    private bool CompareAssetFixtures()
    {
        byte[] msi = "=== Verbose logging started: date Build type: SHIP UNICODE Calling process: app ===\nMSI (c) (00:00) data\n=== Verbose logging stopped: date ===\n"u8.ToArray();
        byte[] png = Convert.FromHexString("89504e470d0a1a0a0000000d49484452000000010000000208060000009981b6270000000b49444154789c6360800100000a00017f80745e0000000049454e44ae426082");
        using var sample = new MemoryStream(msi, writable: false);
        var comparison = new CareFormatComparison(CompareCareFormat);
        if (comparison.Observe(Kind.Msi, "MSI1234.log", sample, CancellationToken.None) != true ||
            comparison.Counts is not [{ Compared: 1, Mismatches: 0, Unavailable: 0 }] ||
            CompareCareFormat(Kind.Dump, "NexoraTest.exe.123.dmp", msi, msi.Length) != false ||
            CompareCareFormat(Kind.FirefoxThumb, "0123456789abcdef0123456789abcdef.png", png, png.Length) != false ||
            !TryValidateAsset(3, "fixture.png", png, png.Length, out var wall) ||
            wall.Accepted != 1 || wall.Width != 1 || wall.Height != 2)
            return false;
        Console.WriteLine("NEXORA Care validation proof: actual managed MSI rule agrees through checked FFI; thumbnail policy and wallpaper geometry remain distinct.");
        return true;
    }

    private bool CompareUnicodeCareFixture(string parent)
    {
        if (assetValidateUtf16 is null) return false;
        string folder = Path.Combine(parent, "CrashDumps");
        string leaf = "Сбой игры " + new string('я', 180) + ".exe.481.dmp";
        string fixture = Path.Combine(folder, leaf);
        byte[] bytes = OwnedDumpFixture();

        bool created = false;
        bool written = false;
        try
        {
            Directory.CreateDirectory(folder);
            created = true;
            using (var stream = new FileStream(fixture, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { written = true; stream.Write(bytes); }
            File.SetLastWriteTimeUtc(fixture, DateTime.UtcNow.AddDays(-60));

            var comparison = new CareFormatComparison(CompareCareFormat);
            var baseline = CareRegistry.PrepareAt(parent, [3], parent, parent, CancellationToken.None, fixture: true);
            var audit = CareRegistry.PrepareAt(parent, [3], parent, parent, CancellationToken.None, fixture: true, comparison: comparison);
            if (baseline.Count != 0 || audit.Count != 0 ||
                comparison.Counts is not [{ Rule: Kind.Dump, Compared: 1, Mismatches: 0, Unavailable: 0, ObservationOnly: 1 }] ||
                CompareCareFormat(Kind.Dump, leaf, bytes, bytes.Length) != true ||
                CompareCareFormat(Kind.Dump, "../" + leaf, bytes, bytes.Length) is not null ||
                !File.ReadAllBytes(fixture).AsSpan().SequenceEqual(bytes))
                return false;
            Console.WriteLine("NEXORA Care V13 Unicode and parity contract proof: matched the real read-only System Care predicate; no deletion-plan entry.");
            return true;
        }
        finally
        {
            // Remove only the two exact objects created by this disposable QA fixture, never recursively.
            if (written) File.Delete(fixture);
            if (created) Directory.Delete(folder);
        }
    }
    private static byte[] OwnedDumpFixture()
    {
        byte[] bytes = new byte[432];
        "MDMP"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 0xA793);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 32);
        uint[] streams = [4, 112, 96, 6, 168, 208, 7, 56, 376];
        for (int i = 0; i < streams.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(32 + i * 4), streams[i]);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(96), 1);

        return bytes;
    }

}
