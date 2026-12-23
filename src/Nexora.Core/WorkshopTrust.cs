using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkshopAsset
{
    [JsonRequired] public string Path { get; init; } = "";
    [JsonRequired] public int Size { get; init; }
    [JsonRequired] public string Sha256 { get; init; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkshopManifest
{
    [JsonRequired] public int Schema { get; init; }
    [JsonRequired] public string Id { get; init; } = "";
    [JsonRequired] public string Title { get; init; } = "";
    [JsonRequired] public string MinimumApp { get; init; } = "";
    [JsonRequired] public WorkshopAsset[]? Assets { get; init; }
}

public enum WorkshopVerdict { Accepted, InvalidMetadata, Untrusted, Incompatible }
public sealed record WorkshopVerifiedMetadata(string Id, string Title, Version MinimumApp, IReadOnlyList<WorkshopAsset> Assets);
public readonly record struct WorkshopTrustResult(WorkshopVerdict Verdict, WorkshopVerifiedMetadata? Metadata = null);

/// <summary>Validation only. No fetching, archive extraction, installation, or execution.</summary>
public static class WorkshopTrust
{
    public const int MaximumManifestBytes = 16_384;
    private const int MaximumAssetBytes = 8 * 1024 * 1024, MaximumPackageBytes = 24 * 1024 * 1024;
    private const int MaximumAssets = 12;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        { PropertyNameCaseInsensitive = false };

    // The trust key comes from the caller, never from content supplied by a package.
    public static WorkshopTrustResult Verify(ReadOnlyMemory<byte> exactManifest, ReadOnlySpan<byte> signature,
        ReadOnlySpan<byte> trustedPublicKey, Version appVersion)
    {
        if (exactManifest.Length is < 2 or > MaximumManifestBytes) return new(WorkshopVerdict.InvalidMetadata);
        if (signature.Length is < 256 or > 512 || trustedPublicKey.Length is < 256 or > 1024)
            return new(WorkshopVerdict.Untrusted);
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(trustedPublicKey, out int used);
            if (used != trustedPublicKey.Length || rsa.KeySize is < 2048 or > 4096 ||
                signature.Length != rsa.KeySize / 8 ||
                !rsa.VerifyData(exactManifest.Span, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                return new(WorkshopVerdict.Untrusted);
        }
        catch (CryptographicException) { return new(WorkshopVerdict.Untrusted); }

        try
        {
            _ = StrictUtf8.GetCharCount(exactManifest.Span);
            using var document = JsonDocument.Parse(exactManifest, new JsonDocumentOptions { MaxDepth = 5 });
            if (document.RootElement.ValueKind != JsonValueKind.Object || !UniqueProperties(document.RootElement))
                return new(WorkshopVerdict.InvalidMetadata);
            var manifest = document.RootElement.Deserialize<WorkshopManifest>(Options);
            if (manifest is not { Schema: 1, Id: { } id, Title: { Length: > 0 and <= 72 } title, Assets: { } assets } ||
                !Slug(id, 64) || title != title.Trim() || title.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.Format) ||
                !ParseVersion(manifest.MinimumApp, out Version? minimum) || minimum is null || !ValidAssets(assets))
                return new(WorkshopVerdict.InvalidMetadata);
            if (appVersion.CompareTo(minimum) < 0) return new(WorkshopVerdict.Incompatible);
            return new(WorkshopVerdict.Accepted, new(id, title, minimum, Array.AsReadOnly(assets.ToArray())));
        }
        catch (JsonException) { return new(WorkshopVerdict.InvalidMetadata); }
        catch (DecoderFallbackException) { return new(WorkshopVerdict.InvalidMetadata); }
    }

    public static bool VerifyAsset(WorkshopAsset asset, ReadOnlySpan<byte> bytes) =>
        asset.Size == bytes.Length && asset.Size is > 0 and <= MaximumAssetBytes && IsSha256(asset.Sha256) &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(asset.Sha256));

    private static bool ValidAssets(WorkshopAsset[] assets)
    {
        if (assets.Length is < 1 or > MaximumAssets) return false;
        long total = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in assets)
        {
            if (asset is null || !AssetPath(asset.Path) || !paths.Add(asset.Path) ||
                asset.Size is <= 0 or > MaximumAssetBytes || !IsSha256(asset.Sha256)) return false;
            total += asset.Size;
            if (total > MaximumPackageBytes) return false;
        }
        return true;
    }

    private static bool AssetPath(string? path)
    {
        if (path is null || !path.StartsWith("assets/", StringComparison.Ordinal)) return false;
        string file = path[7..];
        int dot = file.IndexOf('.');
        if (dot < 1) return false;
        string stem = file[..dot];
        bool reserved = stem is "con" or "prn" or "aux" or "nul" ||
            (stem.Length == 4 && (stem.StartsWith("com", StringComparison.Ordinal) ||
                stem.StartsWith("lpt", StringComparison.Ordinal)) && stem[3] is >= '0' and <= '9');
        return !reserved && Slug(stem, 64) && (file[dot..] is ".png" or ".webp" or ".json");
    }

    private static bool Slug(string text, int limit) =>
        text.Length > 0 && text.Length <= limit && text[0] is >= 'a' and <= 'z' &&
        text.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    private static bool ParseVersion(string? text, out Version? version)
    {
        version = null;
        if (text is null || text.Length > 17) return false;
        string[] fields = text.Split('.');
        return fields.Length == 3 && fields.All(p => p.Length is >= 1 and <= 5 && p.All(c => c is >= '0' and <= '9')) &&
            Version.TryParse(text, out version);
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.AsSpan().IndexOfAnyExcept("0123456789abcdefABCDEF".AsSpan()) < 0;

    private static bool UniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array) return element.EnumerateArray().All(UniqueProperties);
        if (element.ValueKind != JsonValueKind.Object) return true;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        return element.EnumerateObject().All(p => keys.Add(p.Name) && UniqueProperties(p.Value));
    }
}
