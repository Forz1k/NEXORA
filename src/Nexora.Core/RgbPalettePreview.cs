namespace Nexora.Core;

public enum RgbPreviewProfile { NorthernLights, Frost, Sunset, Focus, Blackout }
public enum RgbPreviewGroup { All, Peripherals, Case }
public enum RgbPreviewZone { Keyboard, Mouse, Case }
public readonly record struct RgbPreviewColor(byte Red, byte Green, byte Blue)
{
    public string Hex => $"#{Red:X2}{Green:X2}{Blue:X2}";
}
public readonly record struct RgbPreviewSwatch(RgbPreviewZone Zone, RgbPreviewColor Color, bool InGroup);

public static class RgbPalettePreview
{
    private static readonly uint[][] Palettes =
    [
        [0x71E5DF, 0xB29FFF, 0x297EC8],
        [0xA7DFFF, 0xE2F8FF, 0x466ED5],
        [0xFF8872, 0xF5C979, 0xC357A1],
        [0xFECE91, 0xFFDAB2, 0xD57643],
        [0, 0, 0]
    ];

    public static RgbPreviewSwatch Get(RgbPreviewProfile profile, RgbPreviewGroup group, RgbPreviewZone zone, int brightness)
    {
        if ((uint)profile >= (uint)Palettes.Length || (uint)zone >= 3 || (uint)group >= 3)
            return new(zone, default, false);
        bool inGroup = group == RgbPreviewGroup.All ||
            (group == RgbPreviewGroup.Case && zone == RgbPreviewZone.Case) ||
            (group == RgbPreviewGroup.Peripherals && zone != RgbPreviewZone.Case);
        uint color = inGroup ? Palettes[(int)profile][(int)zone] : 0;
        int intensity = Math.Clamp(brightness, 0, 100);
        byte Scale(int shift) => (byte)(((int)((color >> shift) & 255) * intensity + 50) / 100);
        return new(zone, new(Scale(16), Scale(8), Scale(0)), inGroup);
    }
}
