using Nexora.Core;

var tests = new (string Name, Action<string> Run)[]
{
    ("Offline RGB palettes bound brightness and never confuse case with peripherals", _ =>
    {
        var keyboard = RgbPalettePreview.Get(RgbPreviewProfile.NorthernLights, RgbPreviewGroup.Peripherals, RgbPreviewZone.Keyboard, 50);
        Check(keyboard.InGroup && keyboard.Color.Hex == "#397370", "keyboard swatch was scaled incorrectly");
        var excluded = RgbPalettePreview.Get(RgbPreviewProfile.Sunset, RgbPreviewGroup.Peripherals, RgbPreviewZone.Case, 100);
        Check(!excluded.InGroup && excluded.Color == default, "outside zone was included");
        Check(RgbPalettePreview.Get(RgbPreviewProfile.Focus, RgbPreviewGroup.Case, RgbPreviewZone.Case, 1000).Color.Hex == "#D57643" &&
            RgbPalettePreview.Get(RgbPreviewProfile.Frost, RgbPreviewGroup.All, RgbPreviewZone.Mouse, -5).Color == default &&
            RgbPalettePreview.Get(RgbPreviewProfile.Blackout, RgbPreviewGroup.All, RgbPreviewZone.Keyboard, 100).Color == default,
            "brightness and blackout limits were not enforced");
        Check(!RgbPalettePreview.Get((RgbPreviewProfile)100, RgbPreviewGroup.All, RgbPreviewZone.Mouse, 100).InGroup,
            "unknown palette defaulted to a live-looking color");
    }),
    ("OpenRGB read-only count accepts bounded frames and rejects malformed ones", _ =>
    {
        var request = OpenRgbLocalProbe.CreateCountRequest();
        Check(request.AsSpan(0, 4).SequenceEqual("ORGB"u8) && request.Skip(4).All(b => b == 0),
            "request attempted something other than a controller count");
        byte[] Notice() { byte[] h = [.. request]; h[8] = 100; return h; }
        byte[] Count(byte value) { byte[] h = [.. request, value, 0, 0, 0]; h[12] = 4; return h; }
        uint Read(byte[] data) => OpenRgbLocalProbe.ReadControllerCountAsync(new MemoryStream(data), CancellationToken.None)
            .GetAwaiter().GetResult();
        Check(Read(Count(0)) == 0 && Read([.. Notice(), .. Count(12)]) == 12, "valid count or notice was mishandled");
        var bad = Count(5); bad[12] = 255;
        try { Read(bad); throw new Exception("accepted oversized length"); } catch (InvalidDataException) { }
        var tooMany = Count(0); tooMany[17] = 2;
        try { Read(tooMany); throw new Exception("accepted excessive count"); } catch (InvalidDataException) { }
        try { Read(Count(1)[..18]); throw new Exception("accepted truncated count"); } catch (EndOfStreamException) { }
        try { Read([.. Notice(), .. Notice(), .. Notice(), .. Count(3)]); throw new Exception("accepted notice flood"); }
        catch (InvalidDataException) { }
    }),
    ("OpenRGB inventory negotiates on a real loopback fixture and drops stale or legacy details", _ =>
    {
        foreach (var scenario in new[] { "native-v6", "changed-list", "legacy" })
            ExerciseLoopback(scenario).GetAwaiter().GetResult();

        static async Task ExerciseLoopback(string scenario)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            async Task SimulateSdk()
            {
                using (var client = await listener.AcceptTcpClientAsync(timeout.Token))
                using (var wire = client.GetStream())
                {
                    await ExpectRequest(wire, 40, 0, 5, timeout.Token);
                    if (scenario != "legacy")
                    {
                        await wire.WriteAsync(Reply(40, [6, 0, 0, 0]), timeout.Token);
                        await ExpectRequest(wire, 0, 0, null, timeout.Token);
                        await wire.WriteAsync(Reply(0, [1, 0, 0, 0]), timeout.Token);
                        await ExpectRequest(wire, 1, 0, 5, timeout.Token);
                        if (scenario == "changed-list")
                        {
                            await wire.WriteAsync(Reply(100, []), timeout.Token);
                        }
                        else
                        {
                            byte[] name = System.Text.Encoding.UTF8.GetBytes("Test\u202e RGB\0");
                            byte[] vendor = System.Text.Encoding.UTF8.GetBytes("Fixture\0");
                            byte[] body = [0, 0, 0, 0, 0, 0, 0, 0, (byte)name.Length, 0, .. name,
                                (byte)vendor.Length, 0, .. vendor, 0, 0, 0, 0];
                            body[0] = (byte)body.Length;
                            byte[] frame = Reply(1, body);
                            await wire.WriteAsync(frame.AsMemory(0, 7), timeout.Token);
                            await wire.WriteAsync(frame.AsMemory(7), timeout.Token);
                        }
                        return;
                    }
                    // Old SDK ignores a protocol request. Closing is enough to mark it unconfirmed.
                }
                using var legacy = await listener.AcceptTcpClientAsync(timeout.Token);
                using var legacyWire = legacy.GetStream();
                await ExpectRequest(legacyWire, 0, 0, null, timeout.Token);
                await legacyWire.WriteAsync(Reply(0, [3, 0, 0, 0]), timeout.Token);
            }

            Task server = SimulateSdk();
            var actual = await OpenRgbLocalProbe.CheckLoopbackAsync(port, timeout.Token);
            await server;
            switch (scenario)
            {
                case "native-v6":
                    Check(actual is { Status: OpenRgbCheckStatus.Connected, ServerProtocol: 6, ControllerCount: 1, SummariesComplete: true } &&
                        actual.Summaries is [{ Name: "Test RGB", Vendor: "Fixture" }], "read-only negotiated metadata was incorrect");
                    break;
                case "changed-list":
                    Check(actual is { Status: OpenRgbCheckStatus.Connected, ControllerCount: 1, Summaries: null },
                        "a changing list was used for details");
                    break;
                default:
                    Check(actual is { Status: OpenRgbCheckStatus.Connected, ControllerCount: 3, ServerProtocol: null, Summaries: null },
                        "legacy fallback inferred unsupported compatibility");
                    break;
            }
        }

        static byte[] Reply(byte command, byte[] body)
        {
            byte[] header = OpenRgbLocalProbe.CreateCountRequest();
            header[8] = command;
            header[12] = (byte)body.Length;
            return [.. header, .. body];
        }

        static async Task ExpectRequest(Stream wire, byte command, byte device, byte? argument, CancellationToken token)
        {
            byte[] expected = OpenRgbLocalProbe.CreateCountRequest();
            expected[4] = device;
            expected[8] = command;
            if (argument is byte value) { expected[12] = 4; expected = [.. expected, value, 0, 0, 0]; }
            byte[] raw = new byte[expected.Length];
            await wire.ReadExactlyAsync(raw, token);
            Check(raw.AsSpan().SequenceEqual(expected), "SDK fixture received an unexpected or non-read-only operation");
        }
    }),
    ("Profile files are bounded, local and never overwrite an existing export", directory =>
    {
        var path = Path.Combine(directory, "test-profile.json");
        var profile = ModePresetCatalog.Find("night")!;
        Check(ModeProfileFiles.ExportNew(path, profile) && ModeProfileFiles.Import(path) == profile, "file profile did not round-trip");
        Check(!ModeProfileFiles.ExportNew(path, ModePresetCatalog.Find("games")!) && ModeProfileFiles.Import(path) == profile,
            "export overwrote another file");
        var wrong = Path.Combine(directory, "wrong.txt");
        Check(!ModeProfileFiles.ExportNew(wrong, profile) && !File.Exists(wrong), "wrong file extension was accepted");
        File.WriteAllBytes(Path.Combine(directory, "oversize.json"), new byte[ModeProfileDocument.MaximumBytes + 1]);
        Check(ModeProfileFiles.Import(Path.Combine(directory, "oversize.json")) is null &&
            ModeProfileFiles.Import("relative.json") is null &&
            !Directory.EnumerateFiles(directory, ".nexora-profile-*.tmp").Any(), "invalid path, data or temp leak");
    }),
    ("Applying and undoing a profile preserves concurrent and failed local changes", directory =>
    {
        var store = new SettingsStore(directory);
        var original = new Preferences();
        var night = ModePresetCatalog.Find("night")!;
        Check(ModeProfileTransaction.Apply(night, original, store.SaveIfUnchanged, out var undo) == ModeWriteStatus.Saved &&
            undo is not null && store.Load().Value == undo.Applied, "initial profile was not saved");
        var saved = undo ?? throw new Exception("missing undo receipt");
        Check(ModeProfileTransaction.Undo(saved, saved.Applied, store.SaveIfUnchanged) == ModeWriteStatus.Saved &&
            store.Load().Value == original, "undo failed to restore original preferences");
        var other = original with { Accent = "#123456" };
        store.Save(other);
        Check(ModeProfileTransaction.Apply(night, original, store.SaveIfUnchanged, out var blocked) == ModeWriteStatus.Conflict &&
            blocked is null && store.Load().Value == other, "stale apply replaced another change");
        Check(ModeProfileTransaction.Undo(saved, saved.Applied, store.SaveIfUnchanged) == ModeWriteStatus.Conflict &&
            store.Load().Value == other, "stale undo replaced another change");
        Check(ModeProfileTransaction.Apply(night, other, (_, _) => throw new UnauthorizedAccessException(), out var failed) ==
            ModeWriteStatus.Unavailable && failed is null && store.Load().Value == other, "failed persistence created an undo record");
    }),
    ("Built-in mode preview always maps to a valid appearance profile", _ =>
    {
        Check(new[] { "games", "work", "stream", "night", "music" }.All(id => ModeProfile.IsValid(ModePresetCatalog.Find(id))) &&
            ModePresetCatalog.Find("untrusted") is null, "unexpected built-in profiles");
        Check(ModePresetCatalog.Simulate(new(true, true, new(23, 0)))?.Name == "Игра" &&
            ModePresetCatalog.Simulate(new(null, true, new(3, 0)))?.Name == "Ночь" &&
            ModePresetCatalog.Simulate(new(null, true, new(15, 0)))?.Name == "Работа" &&
            ModePresetCatalog.Simulate(new(null, null, null)) is null,
            "simple examples did not correspond to their priorities");
    }),
    ("Portable profiles validate scope, version and duplicate JSON", _ =>
    {
        var before = new Preferences { Theme = "System", Accent = "#9D87FF" };
        var profile = new ModeProfile { Name = "Ночной", Theme = "Dark", Accent = "#FFE0AA", ReduceMotion = true };
        var bytes = ModeProfileDocument.Write(profile);
        Check(bytes is not null && ModeProfileDocument.Read(bytes) == profile, "profile did not round-trip");
        var preview = profile.PreviewOn(before);
        Check(preview is { Theme: "Dark", Accent: "#FFE0AA", ReduceMotion: true } && before.Theme == "System",
            "preview mutated the original preferences");
        static ModeProfile? Read(string json) => ModeProfileDocument.Read(System.Text.Encoding.UTF8.GetBytes(json));
        Check(Read("""{"schema":1,"name":"X","theme":"Dark","accent":"#000000","reduceMotion":false,"startup":true}""") is null &&
            Read("""{"schema":1,"name":"X","theme":"Dark","theme":"Light","accent":"#000000","reduceMotion":false}""") is null &&
            Read("""{"schema":2,"name":"X","theme":"Dark","accent":"#000000","reduceMotion":false}""") is null &&
            Read("""{"schema":1,"name":"X","theme":"Dark","accent":"#000000"}""") is null,
            "unsafe, ambiguous, newer or incomplete document was accepted");
        Check(ModeProfileDocument.Read(new byte[ModeProfileDocument.MaximumBytes + 1]) is null &&
            ModeProfileDocument.Write(profile with { Name = " x " }) is null, "document limits were not enforced");
    }),
    ("Smart mode preview is deterministic, handles midnight and does not infer unavailable facts", _ =>
    {
        var night = new ModePreviewRule("night", ModeTrigger.LocalTime, 20, new(22, 0), new(6, 0));
        var game = new ModePreviewRule("games", ModeTrigger.Fullscreen, 80);
        var work = new ModePreviewRule("work", ModeTrigger.OnBattery, 80);
        Check(ModeRulePreview.Select([night], new(null, null, new(23, 45))) == "night" &&
            ModeRulePreview.Select([night], new(null, null, new(5, 59))) == "night" &&
            ModeRulePreview.Select([night], new(null, null, new(6, 0))) is null,
            "midnight or exclusive end was handled incorrectly");
        Check(ModeRulePreview.Select([night, work, game], new(true, true, new(23, 0))) == "games" &&
            ModeRulePreview.Select([game, work], new(null, null, null)) is null,
            "conflicting or unknown input was mishandled");
        Check(ModeRulePreview.Select([game, work with { ProfileId = "launch-shell" }], new(true, true, null)) is null &&
            ModeRulePreview.Select([night with { EndsAt = new(22, 0) }], new(null, null, new(22, 0))) is null,
            "unsafe or ambiguous rule set was not rejected");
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
    ("Shell contribution registry rejects collisions and scopes QA declarations", _ =>
    {
        var shell = new ShellComposition(
            [new("overview", "foundation", true), new("effects", "effects", false)],
            [new("--qa-effects-motion", "effects", QaExecutionScope.HostedIsolated),
             new("--qa-effects-secondary", "effects", QaExecutionScope.LocalSecondary)]);
        Check(shell.FindVisible("overview") is { Module: "foundation" } && shell.FindVisible("effects") is null &&
            shell.FindVisible("unknown") is null, "unregistered or hidden route appeared");
        Check(shell.MatchQa("--qa-effects-motion", QaExecutionScope.HostedIsolated) is not null &&
            shell.MatchQa("--qa-effects-motion", QaExecutionScope.LocalSecondary) is null &&
            shell.MatchQa("--QA-effects-secondary", QaExecutionScope.LocalSecondary) is null,
            "a QA command escaped its declared exact matching scope");
        Throws<InvalidOperationException>(() => new ShellComposition(
            [new("effects", "effects", true), new("effects", "foundation", true)], []));
        Throws<InvalidOperationException>(() => new ShellComposition([],
            [new("--qa-effects-motion", "effects", QaExecutionScope.HostedIsolated),
             new("--qa-effects-motion", "other", QaExecutionScope.LocalSecondary)]));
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
