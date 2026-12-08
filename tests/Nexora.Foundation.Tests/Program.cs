using Nexora.Core;

var tests = new (string Name, Action<string> Run)[]
{
    ("Workshop archive requires trusted exact assets and rejects extras without unpacking", _ =>
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var key = rsa.ExportSubjectPublicKeyInfo();
        byte[] data = [1, 2, 3];
        byte[] manifest = System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = 1, id = "qa-package", title = "Synthetic preview", minimumApp = "0.8.0",
            assets = new[] { new { path = "assets/sample.png", size = data.Length,
                sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)) } }
        }));
        byte[] signature = rsa.SignData(manifest, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pss);

        WorkshopArchiveResult CheckArchive(byte[] resource, string? extra = null, bool link = false, bool append = false)
        {
            using var zipData = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(zipData, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                void Add(string name, byte[] bytes, bool isLink = false)
                {
                    var item = zip.CreateEntry(name);
                    if (isLink) item.ExternalAttributes = unchecked((int)0xA1FF0000U);
                    using var stream = item.Open();
                    stream.Write(bytes);
                }
                Add("manifest.json", manifest);
                Add("manifest.sig", signature);
                Add("assets/sample.png", resource, link);
                if (extra is not null) Add(extra, [0]);
            }
            if (append) zipData.WriteByte(0);
            return WorkshopArchive.Verify(zipData, key, new(0, 8, 0));
        }

        Check(CheckArchive(data) is { Verdict: WorkshopArchiveVerdict.Accepted, Metadata.Id: "qa-package" },
            "valid signed archive was refused");
        Check(CheckArchive([1, 2, 4]).Verdict == WorkshopArchiveVerdict.IncorrectAsset &&
            CheckArchive(data, "extra.json").Verdict == WorkshopArchiveVerdict.IncorrectAsset,
            "changed or unexpected resources passed validation");
        Check(CheckArchive(data, "ASSETS/SAMPLE.PNG").Verdict == WorkshopArchiveVerdict.InvalidArchive &&
            CheckArchive(data, link: true).Verdict == WorkshopArchiveVerdict.InvalidArchive &&
            CheckArchive(data, append: true).Verdict == WorkshopArchiveVerdict.InvalidArchive,
            "duplicate name, link metadata, or unbounded archive tail was accepted");
    }),
    ("Offline Workshop combines text, category and compatibility filters", _ =>
    {
        var current = new Version(0, 8, 0);
        Check(WorkshopOfflineCatalog.Search("  МОРОЗ ", WorkshopSampleKind.Appearance, true, current)
            is [{ Sample.Title: "Морозный вечер", Compatible: true }], "catalog search or category selection was wrong");
        Check(WorkshopOfflineCatalog.Search(null, WorkshopSampleKind.Widgets, false, current) is [{ Compatible: false }] &&
            WorkshopOfflineCatalog.Search(null, WorkshopSampleKind.Widgets, true, current).Count == 0 &&
            WorkshopOfflineCatalog.Search(null, WorkshopSampleKind.Widgets, true, new(0, 9, 0)).Count == 1,
            "compatibility filter did not consult the version");
        Check(WorkshopOfflineCatalog.Search(new string('f', 81), WorkshopSampleKind.All, false, current).Count == 0,
            "search input cap was not applied");
    }),
    ("Workshop authenticates exact metadata and checks matching assets offline", _ =>
    {
        using var signer = System.Security.Cryptography.RSA.Create(2048);
        using var other = System.Security.Cryptography.RSA.Create(2048);
        byte[] key = signer.ExportSubjectPublicKeyInfo();
        byte[] asset = [1, 2, 3];
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(asset));
        byte[] Manifest(string path = "assets/sample.png", string minimum = "0.8.0") =>
            System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new
            {
                schema = 1, id = "qa-sample", title = "Sample", minimumApp = minimum,
                assets = new[] { new { path, size = 3, sha256 = hash } }
            }));
        byte[] Sign(byte[] data) => signer.SignData(data, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pss);
        var original = Manifest();
        var signature = Sign(original);
        var verified = WorkshopTrust.Verify(original, signature, key, new(0, 8, 0));
        Check(verified is { Verdict: WorkshopVerdict.Accepted, Metadata: { Id: "qa-sample" } } &&
            WorkshopTrust.VerifyAsset(verified.Metadata.Assets[0], asset) &&
            !WorkshopTrust.VerifyAsset(verified.Metadata.Assets[0], [1, 2, 4]), "asset identity was not checked");
        Check(WorkshopTrust.Verify(original, signature, other.ExportSubjectPublicKeyInfo(), new(0, 8, 0)).Verdict == WorkshopVerdict.Untrusted &&
            WorkshopTrust.Verify(Manifest(minimum: "0.8.1"), signature, key, new(0, 8, 0)).Verdict == WorkshopVerdict.Untrusted,
            "a different key or altered manifest was accepted");
        byte[] wrongPath = Manifest("assets/../sample.png");
        byte[] future = Manifest(minimum: "0.9.0");
        byte[] reserved = Manifest("assets/con.png");
        Check(WorkshopTrust.Verify(wrongPath, Sign(wrongPath), key, new(0, 8, 0)).Verdict == WorkshopVerdict.InvalidMetadata &&
            WorkshopTrust.Verify(reserved, Sign(reserved), key, new(0, 8, 0)).Verdict == WorkshopVerdict.InvalidMetadata &&
            WorkshopTrust.Verify(future, Sign(future), key, new(0, 8, 0)).Verdict == WorkshopVerdict.Incompatible,
            "unsafe path or incompatible version passed despite signing");
    }),
    ("Fresh settings use safe defaults", dir =>
    {
        var settings = new SettingsStore(dir).Load();
        Check(settings.Status == SettingsStatus.Default, settings.Status.ToString());
        Check(settings.Value.Schema == 1, "Fresh settings schema must be 1.");
        Check(settings.Value.Theme == "System", "Fresh settings should follow the system theme.");
    }),
    ("Settings round-trip independently of store instance", dir =>
    {
        var expected = new Preferences { Theme = "Dark", Accent = "#9D87FF", ReduceMotion = true };
        new SettingsStore(dir).Save(expected);
        var actual = new SettingsStore(dir).Load();
        Check(actual.Status == SettingsStatus.Loaded, actual.Status.ToString());
        Check(expected == actual.Value, "Preferences changed across instances.");
    }),
    ("Corrupt primary recovers the previous valid settings", dir =>
    {
        var store = new SettingsStore(dir);
        var previous = new Preferences { Theme = "Light", Accent = "#593AC4" };
        store.Save(previous);
        store.Save(new Preferences { Theme = "Dark" });
        File.WriteAllText(store.FilePath, "{truncated");
        var recovered = new SettingsStore(dir).Load();
        Check(recovered.Status == SettingsStatus.RestoredBackup, recovered.Status.ToString());
        Check(previous == recovered.Value, "Recovery did not return the previous valid settings.");
    }),
    ("Corrupt settings without a backup are reported", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences());
        File.WriteAllText(store.FilePath, "{truncated");
        var recovered = new SettingsStore(dir).Load();
        Check(recovered.Status == SettingsStatus.Invalid, recovered.Status.ToString());
        Check(recovered.Value.Theme == "System", "Invalid settings must fall back to default.");
    }),
    ("Future schema is detected and not overwritten by reading", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences());
        const string future = """{"schema":999,"theme":"Dark","accent":"#9D87FF"}""";
        File.WriteAllText(store.FilePath, future);
        var result = new SettingsStore(dir).Load();
        Check(result.Status == SettingsStatus.NewerVersion, result.Status.ToString());
        Throws<InvalidOperationException>(() => store.Save(new Preferences()));
        Check(File.ReadAllText(store.FilePath) == future, "A downgraded write changed an unsupported schema.");
    }),
    ("Future backup blocks writes without changing either file", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences { Theme = "Light" });
        store.Save(new Preferences { Theme = "Dark" });
        var before = File.ReadAllText(store.FilePath);
        var backup = store.FilePath + ".bak";
        const string future = """{"schema":999}""";
        File.WriteAllText(backup, future);
        Throws<InvalidOperationException>(() => store.Save(new Preferences()));
        Check(File.ReadAllText(store.FilePath) == before, "Blocked write changed the primary.");
        Check(File.ReadAllText(backup) == future, "Blocked write changed the future backup.");
    }),
    ("Replacing corrupt primary preserves the valid backup", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences { Theme = "Light" });
        store.Save(new Preferences { Theme = "Dark" });
        var backup = store.FilePath + ".bak";
        var before = File.ReadAllText(backup);
        const string damaged = "{damaged";
        File.WriteAllText(store.FilePath, damaged);
        store.Save(new Preferences { Theme = "Dark", ReduceMotion = true });
        Check(new SettingsStore(dir).Load().Value.ReduceMotion, "New preferences were not saved.");
        Check(File.ReadAllText(backup) == before, "Known-good backup was overwritten with damaged primary.");
        Check(File.ReadAllText(store.FilePath + ".damaged") == damaged, "Damaged file was not preserved.");
    }),
    ("Oversized input is rejected before use", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences { Theme = "Dark" });
        File.AppendAllText(store.FilePath, new string(' ', 17000));
        var result = store.Load();
        Check(result.Status == SettingsStatus.Invalid, result.Status.ToString());
        Check(result.Value.Theme == "System", "Oversized preferences were applied.");
    }),
    ("Invalid settings are rejected before creating a file", dir =>
    {
        var store = new SettingsStore(dir);
        Throws<ArgumentException>(() => store.Save(new Preferences { Accent = "#XZY123" }));
        Check(!File.Exists(store.FilePath), "Validation happened after writing settings.");
    }),
    ("Logger creates a local event record", dir =>
    {
        const string eventName = "foundation-test-event";
        new LocalLog(dir).Write(eventName);
        Check(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Any(file => File.ReadAllText(file).Contains(eventName, StringComparison.Ordinal)),
            "Expected event was not recorded.");
    })
};

var sandbox = Path.Combine(Path.GetTempPath(), "nexora-foundation-tests", Guid.NewGuid().ToString("N"));
var failures = 0;
try
{
    for (var index = 0; index < tests.Length; index++)
    {
        var test = tests[index];
        var dir = Path.Combine(sandbox, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        try
        {
            test.Run(dir);
            Console.WriteLine($"PASS {test.Name}");
        }
        catch (Exception exception)
        {
            failures++;
            Console.Error.WriteLine($"FAIL {test.Name}: {exception}");
        }
    }
}
finally
{
    if (Directory.Exists(sandbox)) Directory.Delete(sandbox, recursive: true);
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} foundation checks passed.");
return failures == 0 ? 0 : 1;

static void Check(bool success, string failure)
{
    if (!success) throw new InvalidOperationException(failure);
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}
