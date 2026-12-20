using System;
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

    internal bool CanValidateAssets => assetValidate is not null;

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
        if (assetValidate is not { } native || name.Length is < 1 or > 256 ||
            length < 0 || length > input.Length || length > 32 * 1024 * 1024 ||
            Marshal.SizeOf<AssetValidation>() != AssetResultSize)
            return false;
        foreach (char c in name)
            if (c is < '!' or > '~' or '/' or '\\' or ':') return false;
        byte[] ascii = Encoding.ASCII.GetBytes(name);
        try
        {
            var result = WithModule(() =>
            {
                int code = native(kind, ascii, (uint)ascii.Length, input, (uint)length, out var value, AssetResultSize);
                return (code, value);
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
}
