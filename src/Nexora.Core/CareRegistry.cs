using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexora.Core;

// Product roots and predicates are compiled in. A discovery record is never an execution request.
public static class CareRegistry
{
    internal sealed record Product(string Name, string Image, string Folder, bool Roaming, bool Profiles);
    internal static readonly Product[] Products =
    [
        new("Chrome", "chrome", @"Google\Chrome\User Data", false, true),
        new("Edge", "msedge", @"Microsoft\Edge\User Data", false, true),
        new("Brave", "brave", @"BraveSoftware\Brave-Browser\User Data", false, true),
        new("Яндекс Браузер", "browser", @"Yandex\YandexBrowser\User Data", false, true),
        new("Opera", "opera", @"Opera Software\Opera Stable", true, true),
        new("Opera GX", "opera", @"Opera Software\Opera GX Stable", true, true),
        new("Discord", "Discord", "discord", true, false),
        new("VS Code", "Code", "Code", true, false)
    ];
    internal static readonly string[] Stores = [@"Local Storage\leveldb", @"Service Worker\Database", "shared_proto_db"];
    public static IReadOnlyList<string> Labels { get; } = Array.AsReadOnly(
        new[] { "NEXORA · MP4 · 7 дней", "npm · debug · 30 дней", "Windows · журналы MSI · 30 дней",
            "Windows · минидампы приложений · 30 дней" }
        .Concat(Products.Select(p => $"{p.Name} · старые отчёты LevelDB · 30 дней")).Concat(new[] { "NuGet · HTTP · 30 дней", "pip · загрузки HTTP · 30 дней", "VS Code · журналы сеансов · 30 дней" }).ToArray());

    internal static bool Closed(string image)
    {
        try
        {
            var processes = Process.GetProcessesByName(image);
            foreach (var item in processes) item.Dispose();
            return processes.Length == 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return false; }
    }

    internal static IEnumerable<string> Profiles(string root, Product app)
    {
        WallpaperLibrary.RequireLocal(root, false);
        if (!Directory.Exists(root)) yield break;
        if (!app.Profiles || app.Image == "opera") yield return root;
        if (!app.Profiles) yield break;
        foreach (var dir in Directory.EnumerateDirectories(root).Take(256))
        {
            if (!Regex.IsMatch(Path.GetFileName(dir), @"\A(Default|Profile [1-9][0-9]{0,4})\z", RegexOptions.CultureInvariant)) continue;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            WallpaperLibrary.RequireLocal(dir);
            if (File.Exists(Path.Combine(dir, "Preferences"))) yield return dir;
        }
    }

    internal static bool Header(Kind kind, Stream input)
    {
        if (input.Length < 64 || input.Length > (kind is Kind.Dump or Kind.NuGet or Kind.Pip ? 32 : 2) * 1048576) return false;
        Span<byte> data = stackalloc byte[(int)Math.Min(input.Length, 512)];
        input.ReadExactly(data);
        input.Position = 0;
        if (kind == Kind.NuGet)
            return data.StartsWith("PK\u0003\u0004"u8) || data.StartsWith("{"u8) &&
                Regex.IsMatch(Encoding.UTF8.GetString(data), @"\A\{\s*""(versions|version|allRepositorySigned)""\s*:");
        if (kind == Kind.Pip)
            return data.StartsWith("PK\u0003\u0004"u8) || data.StartsWith("Metadata-Version: "u8) ||
                data.StartsWith(new byte[]{31,139,8});
        if (kind == Kind.Code)
            return Regex.IsMatch(Encoding.UTF8.GetString(data), @"\A20\d\d-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} \[(info|warning|error|trace|debug)\] ");
        if (kind == Kind.Dump)
        {
            uint streams = BitConverter.ToUInt32(data[8..]), offset = BitConverter.ToUInt32(data[12..]);
            return data.StartsWith("MDMP"u8) && BitConverter.ToUInt16(data[4..]) == 0xa793 &&
                streams is >= 1 and <= 256 && offset >= 32 && offset + streams * 12L <= input.Length;
        }
        if (kind == Kind.Npm) return data.StartsWith("0 verbose cli "u8);
        if (kind == Kind.Msi)
        {
            string log = data.StartsWith(new byte[]{255,254}) ? Encoding.Unicode.GetString(data[2..]) : Encoding.ASCII.GetString(data);
            return log.StartsWith("=== Verbose logging started:", StringComparison.Ordinal) && (log.Contains("Windows Installer", StringComparison.Ordinal) ||
                (log.Contains("Build type:", StringComparison.Ordinal) && log.Contains("Calling process:", StringComparison.Ordinal)));
        }
        return kind == Kind.Level && Regex.IsMatch(Encoding.ASCII.GetString(data),
            @"\A[0-9]{4}/[0-9]{2}/[0-9]{2} [0-9:.]{8,20} [a-fA-F0-9]+ (Recovering log #|Reusing MANIFEST|Delete type=|Creating DB |Level-0 table #)",
            RegexOptions.CultureInvariant);
    }

    internal enum Kind { Video, Npm, Msi, Dump, Level, NuGet, Pip, Code }
    internal const string NuGetFeed = @"NuGet\v3-cache\670c1461c29885f9aa22c281d8b7da90845b38e4$ps_api.nuget.org_v3_index.json";
    internal const string PipRoot = @"pip\Cache\http-v2";
    internal const string CodeRoot = @"Code\logs";

    private static IEnumerable<string> Leaves(string parent, int depth, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        WallpaperLibrary.RequireLocal(parent, false);
        if (!Directory.Exists(parent)) yield break;
        if (depth == 0) { yield return parent; yield break; }
        foreach (var next in Directory.EnumerateDirectories(parent).Take(16))
        {
            if (!Regex.IsMatch(Path.GetFileName(next), @"\A[a-f0-9]\z") ||
                File.GetAttributes(next).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var leaf in Leaves(next, depth - 1, token)) yield return leaf;
        }
    }

    private static void PrepareDeveloper(Batch batch, int i, string local, string roaming, CancellationToken token, bool fixture)
    {
        var kind = (Kind)((int)Kind.NuGet + i - 4 - Products.Length);
        string image = kind switch { Kind.NuGet => "dotnet", Kind.Pip => "python", _ => "Code" };
        if (!fixture && !Closed(image)) { batch.Notices.Add($"{image}: закрой приложение"); return; }
        string home = kind == Kind.Code ? roaming : local;
        if (!Path.IsPathFullyQualified(home)) throw new InvalidDataException();
        string root = Path.Combine(home, kind switch { Kind.NuGet => NuGetFeed, Kind.Pip => PipRoot, _ => CodeRoot });
        WallpaperLibrary.RequireLocal(root, false);
        if (!Directory.Exists(root)) return;
        IEnumerable<string> dirs = kind switch
        {
            Kind.NuGet => [root],
            Kind.Pip => Leaves(root, 5, token),
            _ => Directory.EnumerateDirectories(root).Where(p => Regex.IsMatch(Path.GetFileName(p), @"\A20\d{6}T\d{6}\z"))
        };
        int visited = 0;
        foreach (var dir in dirs)
        {
            token.ThrowIfCancellationRequested();
            if (++visited > 512 || batch.Scanned >= 4096 || batch.Count >= 512)
            { batch.Notices.Add($"{image}: просмотрена часть кэша"); break; }
            var relative = Path.GetRelativePath(home, dir);
            var plan = new PreviewCleanup(home, kind, fixture ? null : image, relative).Prepare(token);
            batch.Add(i, relative, plan);
        }
    }

    public static Batch Prepare(string profile, int[] categories, CancellationToken token) =>
        PrepareAt(profile, categories, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), token);

    internal static Batch PrepareAt(string profile, int[] categories, string local, string roaming,
        CancellationToken token, bool fixture = false)
    {
        var batch = new Batch();
        if (categories.Length == 0 || categories.Any(i => i < 0 || i >= Labels.Count)) throw new ArgumentOutOfRangeException();
        foreach (int i in categories.Distinct())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (i < 4)
                {
                    var cleaner = i switch
                    {
                        0 => new PreviewCleanup(profile),
                        1 => new PreviewCleanup(local, true),
                        2 => new PreviewCleanup(local, Kind.Msi, fixture ? null : "msiexec"),
                        _ => new PreviewCleanup(local, Kind.Dump, fixture ? null : "WerFault")
                    };
                    batch.Add(i, Labels[i], cleaner.Prepare(token));
                    continue;
                }
                if (i >= 4 + Products.Length)
                {
                    PrepareDeveloper(batch, i, local, roaming, token, fixture);
                    continue;
                }
                var product = Products[i-4];
                if (!fixture && !Closed(product.Image)) { batch.Notices.Add($"{product.Name}: закрой приложение"); continue; }
                var baseDir = product.Roaming ? roaming : local;
                if (!Path.IsPathFullyQualified(baseDir)) throw new InvalidDataException();
                string root = Path.Combine(baseDir, product.Folder);
                foreach (var folder in Profiles(root, product))
                foreach (var store in Stores)
                {
                    token.ThrowIfCancellationRequested();
                    var cleaner = new PreviewCleanup(folder, Kind.Level, fixture ? null : product.Image, store);
                    batch.Add(i, $"{product.Name} / {Path.GetFileName(folder)} / {store}", cleaner.Prepare(token));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            { batch.Notices.Add($"{Labels[i]}: нет безопасного доступа"); }
        }
        return batch;
    }

    public record CategorySummary(int Index, int Files, long LogicalBytes, int Scanned, bool Limited);

    public sealed class Batch
    {
        internal Batch() { }
        private readonly List<(int Category, string Prefix, PreviewCleanup.PreparedPlan Plan)> parts = [];
        private int consumed;
        public List<string> Notices { get; } = [];
        public int Count => parts.Sum(p => p.Plan.Count);
        public int Scanned => parts.Sum(p => p.Plan.Scanned);
        public bool Truncated => parts.Any(p => p.Plan.Truncated);
        public long LogicalBytes => parts.Sum(p => p.Plan.LogicalBytes);
        public IEnumerable<PreviewCleanup.PreviewItem> Files => parts.SelectMany(p =>
            p.Plan.Files.Select(f => f with { Id = p.Prefix + f.Id }));
        public IReadOnlyList<CategorySummary> Categories => parts.GroupBy(x => x.Category)
            .Select(g => new CategorySummary(g.Key, g.Sum(x => x.Plan.Count), g.Sum(x => x.Plan.LogicalBytes),
                g.Sum(x => x.Plan.Scanned), g.Any(x => x.Plan.Truncated))).ToArray();
        internal void Add(int category, string label, PreviewCleanup.PreparedPlan plan) =>
            parts.Add((category, label + " / ", plan));

        public PreviewCleanup.Result Apply(CancellationToken token, IReadOnlySet<string> excluded)
        {
            if (Interlocked.Exchange(ref consumed, 1) != 0) throw new InvalidOperationException("Plan consumed");
            int removed = 0, skipped = 0;
            long bytes = 0;
            foreach (var (_, prefix, plan) in parts)
            {
                if (token.IsCancellationRequested) return new(removed, skipped, bytes, true);
                var omit = plan.Files.Where(x => excluded.Contains(prefix + x.Id)).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
                var result = plan.Apply(token, omit);
                removed += result.Removed;
                skipped += result.Skipped;
                bytes += result.LogicalBytes;
                if (result.Cancelled) return new(removed, skipped, bytes, true);
            }
            return new(removed, skipped, bytes);
        }
    }
}
