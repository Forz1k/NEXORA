using System;
using System.Windows;
using System.Windows.Media;

namespace Nexora.App;

// One app-local type family. The four font resources are exact, licensed
// upstream Inter static faces shared with the native Island source. Never
// register a Windows system font or resolve a network URL.
internal static class StudioTypography
{
    private static readonly Uri Base = new("pack://application:,,,/", UriKind.Absolute);
    private const string FamilyPath = "./Assets/Fonts/Inter/#Inter";
    private static readonly FontFamily Fallback = new("Segoe UI Variable, Segoe UI");
    private static readonly Lazy<(FontFamily Family, bool Packaged)> Resolved = new(Resolve);

    private static (FontFamily, bool) Resolve()
    {
        try { return ResolvePackaged(); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or System.IO.IOException or InvalidOperationException or NotSupportedException)
        { return (Fallback, false); }
    }
    private static (FontFamily, bool) ResolvePackaged()
    {
        var family = new FontFamily(Base, FamilyPath);
        foreach (var (weight, file) in new[]
        {
            (FontWeights.Normal,"Inter-Regular.ttf"), (FontWeights.Medium,"Inter-Medium.ttf"),
            (FontWeights.SemiBold,"Inter-SemiBold.ttf"), (FontWeights.Bold,"Inter-Bold.ttf")
        })
        {
            var face = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
            if (!face.TryGetGlyphTypeface(out var glyph) ||
                glyph.Weight.ToOpenTypeWeight() != weight.ToOpenTypeWeight() ||
                !glyph.FontUri.OriginalString.EndsWith(file, StringComparison.OrdinalIgnoreCase))
                return (Fallback, false);
        }
        return (new FontFamily(Base, FamilyPath + ", Segoe UI"), true);
    }
    internal static bool PackagedFacesSelected => Resolved.Value.Packaged;
    internal static FontFamily Current => SystemParameters.HighContrast
        ? SystemFonts.MessageFontFamily : Resolved.Value.Family;
}
