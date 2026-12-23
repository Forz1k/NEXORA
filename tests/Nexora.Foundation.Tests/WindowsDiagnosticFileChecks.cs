using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Nexora.Core;
using Kind = Nexora.Core.CareRegistry.Kind;

internal static class WindowsDiagnosticFileChecks
{
    internal static void Signatures()
    {
        Expect(Valid(Kind.Msi, Msi()), "closed ASCII-compatible installer log did not qualify");
        Expect(Valid(Kind.Msi, Msi(unicode: true)), "closed UTF-16LE installer log did not qualify");
        Expect(Valid(Kind.Msi, Msi(unicode: true, extra: 6500)), "UTF-16LE sampled tail did not qualify");
        Expect(!Valid(Kind.Msi, Msi(completed: false)), "unfinished MSI log qualified");
        Expect(!Valid(Kind.Msi, [..Msi(), .."unrelated tail"u8]), "additional content after the MSI footer qualified");
        Expect(!Valid(Kind.Msi, "=== Verbose logging started: Windows Installer " + new string('.', 100)),
            "MSI lookalike qualified");

        var dump = MakeDump();
        Expect(Valid(Kind.Dump, dump), "bounded normal local dump did not qualify");
        Expect(Valid(Kind.Dump, MakeDump(flags: 0x121)), "documented local custom flag subset did not qualify");
        Expect(!Valid(Kind.Dump, MakeDump(flags: 2)), "small full-memory dump qualified");
        Expect(!Valid(Kind.Dump, MakeDump(flags: 0x80000000)), "unknown dump mode qualified");
        Expect(!Valid(Kind.Dump, dump[..^1]), "truncated stream qualified");
        byte[] wrong = (byte[])dump.Clone();
        Set32(wrong, 32 + 8, uint.MaxValue - 3);
        Expect(!Valid(Kind.Dump, wrong), "overflowing RVA qualified");
        wrong = (byte[])dump.Clone();
        Set32(wrong, 32 + 8, 36);
        Expect(!Valid(Kind.Dump, wrong), "directory-overlapping stream qualified");
        wrong = (byte[])dump.Clone();
        Set32(wrong, 32 + 12, 9);
        Expect(!Valid(Kind.Dump, wrong), "memory64 stream qualified");
        wrong = (byte[])dump.Clone();
        Set32(wrong, 136, 0);
        Expect(!Valid(Kind.Dump, wrong), "empty module list qualified");
        wrong = (byte[])dump.Clone();
        Set32(wrong, 136, uint.MaxValue);
        Expect(!Valid(Kind.Dump, wrong), "invalid module count qualified");
        wrong = (byte[])dump.Clone();
        wrong.AsSpan(32, 36).Clear();
        Expect(!Valid(Kind.Dump, wrong), "zero-directory MDMP stub qualified");

        // A disagreement never gives the native probe authority: C# observes the exact same
        // bounded snapshot, original input rewinds for the receipt, and results remain aggregated.
        byte[] report = Msi(unicode: true);
        var nativeRefused = new CareFormatComparison((kind, name, bytes, size) =>
        {
            Expect(kind == Kind.Msi && name == "MSIABC1.log" && bytes.AsSpan(0, size).SequenceEqual(report),
                "comparison fed a different format, name, or byte range to native");
            return false;
        });
        using var sample = new MemoryStream(report);
        Expect(nativeRefused.Observe(Kind.Msi, "MSIABC1.log", sample, default) == true &&
            sample.Position == 0 &&
            nativeRefused.Counts is [{ Compared: 1, Mismatches: 1, Unavailable: 0 }],
            "native disagreement replaced the managed decision or hid the mismatch");

        var nativeUnavailable = new CareFormatComparison((_, _, _, _) => null);
        Expect(nativeUnavailable.Observe(Kind.Msi, "MSIABC1.log", sample, default) == true &&
            nativeUnavailable.Counts is [{ Compared: 0, Mismatches: 0, Unavailable: 1 }],
            "unavailable native comparison changed the managed outcome");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool observedCancellation = false;
        try { _ = nativeUnavailable.Observe(Kind.Msi, "MSIABC1.log", sample, cancelled.Token); }
        catch (OperationCanceledException) { observedCancellation = true; }
        Expect(observedCancellation, "comparison ignored cancellation");

        string leaf = "Сбой журнала " + new string('я', 180) + ".exe.481.dmp";
        Expect(CareFormatComparison.IsObservationOnlyDumpLeaf(leaf), "Unicode long dump leaf was out of comparison scope");
        foreach (var refused in new[] { "../" + leaf, "Устройство:поток.exe.7.dmp", "COM¹.exe.7.dmp",
            "CON.диагностика.exe.7.dmp", "Журнал.exe.011.dmp", "Журнал.exe.3.dmp ", "Жур\u202eнал.exe.7.dmp",
            "неверно\uD800.exe.1.dmp", new string('я', 250) + ".exe.1.dmp" })
            Expect(!CareFormatComparison.IsObservationOnlyDumpLeaf(refused), "unsafe Unicode diagnostic leaf accepted");
        var observed = new CareFormatComparison((_, name, memory, size) =>
            name == leaf && memory.AsSpan(0, size).SequenceEqual(dump));
        using var sampleDump = new MemoryStream(dump);
        Expect(observed.Observe(Kind.Dump, leaf, sampleDump, default, observationOnly: true) == true &&
            observed.Counts is [{ ObservationOnly: 1, Compared: 1, Mismatches: 0 }],
            "read-only diagnostic name was not distinguished from regular candidates");
        using var tooSmall = new MemoryStream(new byte[63]);
        Expect(observed.Observe(Kind.Dump, leaf, tooSmall, default, observationOnly: true) is null,
            "small input was incorrectly counted as compared");
        observed.NoteInaccessible(Kind.Dump, observationOnly: true, precheck: true);
        Expect(observed.Counts is [{ ObservationOnly: 3, Compared: 1, Unavailable: 2,
            InputBounds: 1, PrecheckUnverified: 1, SnapshotUnavailable: 0, NativeUnavailable: 0 }],
            "unexpected diagnostic comparison reason counters");
    }

    internal static void NativePlan(string dir)
    {
        if (!OperatingSystem.IsWindows()) return;
        var temp = Directory.CreateDirectory(Path.Combine(dir, "Temp")).FullName;
        var dumps = Directory.CreateDirectory(Path.Combine(dir, "CrashDumps")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(temp, "setup-workspace")).FullName;
        var untouched = new Dictionary<string, byte[]>();
        string Put(string root, string name, byte[] data, bool protect = false, bool fresh = false)
        {
            string path = Path.Combine(root, name);
            File.WriteAllBytes(path, data);
            if (!fresh) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-60));
            if (protect) untouched[path] = data;
            return path;
        }

        string oldMsi = Put(temp, "MSI1234.LOG", Msi(unicode: true));
        string oldDump = Put(dumps, "NexoraTest.exe.123.dmp", MakeDump());
        string lateEdit = Put(temp, "MSI5678.log", Msi());
        string becomesBusy = Put(dumps, "NexoraTest.exe.456.dmp", MakeDump());
        string excluded = Put(temp, "MSI0120.log", Msi(), protect: true);
        Put(temp, "MSI0121.log", Msi(completed: false), protect: true);
        Put(temp, "MSI0123.log", Msi(), protect: true, fresh: true);
        Put(temp, "keep.tmp", Msi(), protect: true);
        Put(temp, "bookmarks.log", Msi(), protect: true);
        Put(nested, "MSI0122.log", Msi(), protect: true);
        Put(dumps, "NexoraTest.exe.789.dmp", MakeDump(flags: 2), protect: true);
        Put(dumps, "kernel.dmp", MakeDump(), protect: true);

        string unicodeLeaf = "Сбой журнала " + new string('я', 180) + ".exe.481.dmp";
        Put(dumps, unicodeLeaf, MakeDump(), protect: true);

        bool ntfs = new DriveInfo(Path.GetPathRoot(dir)!).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
        const string streamSuffix = ":nexora-fixture";
        string? namedBefore = null;
        string? namedAfter = null;
        if (ntfs)
        {
            namedBefore = Put(temp, "MSI0124.log", Msi(), protect: true);
            namedAfter = Put(temp, "MSI0125.log", Msi(), protect: true);
            AttachNamedStream(namedBefore);
        }

        void AttachNamedStream(string path)
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            AddNamedStream(path + streamSuffix);
            File.SetLastWriteTimeUtc(path, stamp);
            Expect(File.GetLastWriteTimeUtc(path) == stamp, "ADS fixture changed the default stream's timestamp");
        }

        CareRegistry.Batch Plan() => CareRegistry.PrepareAt(dir, [2, 3], dir, dir, default, fixture: true);
        var plan = Plan();
        Expect(plan.Count == (ntfs ? 6 : 5), "unqualified diagnostic was offered or qualified fixture missing");
        var disagreement = new CareFormatComparison((kind, name, bytes, size) =>
        {
            using var replay = new MemoryStream(bytes, 0, size, writable: false);
            return !CareFormatComparison.Recognized(kind, name, replay);
        });
        var compared = CareRegistry.PrepareAt(dir, [2, 3], dir, dir, default, fixture: true, comparison: disagreement);
        Expect(compared.Files.OrderBy(f => f.Id, StringComparer.Ordinal).SequenceEqual(plan.Files.OrderBy(f => f.Id, StringComparer.Ordinal)) && compared.LogicalBytes == plan.LogicalBytes &&
            disagreement.Counts.Count == 2 && disagreement.Counts.All(x => x.Compared > 0 && x.Compared == x.Mismatches) &&
            disagreement.Counts.Single(x => x.Rule == Kind.Dump).ObservationOnly == 1 &&
            compared.Files.All(x => !x.Id.EndsWith(unicodeLeaf, StringComparison.Ordinal)),
            "System Care scan did not compare candidate formats or native output altered the plan");

        Expect(plan.Files.All(x => !x.Id.Contains(dir, StringComparison.OrdinalIgnoreCase)), "plan leaked absolute paths");
        var editedStamp = File.GetLastWriteTimeUtc(lateEdit);
        var editedBytes = Msi(extraMarker: 'b');
        File.WriteAllBytes(lateEdit, editedBytes);
        File.SetLastWriteTimeUtc(lateEdit, editedStamp);
        untouched[lateEdit] = editedBytes;
        untouched[becomesBusy] = MakeDump();
        if (namedAfter != null) AttachNamedStream(namedAfter);
        string appearedAfterPlan = Put(temp, "MSI1278.log", Msi(), protect: true);
        var omit = plan.Files.Where(x => x.Id.EndsWith(Path.GetFileName(excluded), StringComparison.Ordinal)).Select(x => x.Id).ToHashSet();
        Expect(omit.Count == 1, "file exclusion ID missing");
        using (var locked = File.Open(becomesBusy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = plan.Apply(default, omit);
            Expect(result.Removed == 2 && result.Skipped == (ntfs ? 3 : 2) &&
                result.LogicalBytes == Msi(unicode: true).Length + MakeDump().Length,
                "unexpected deletion, skipped count or logical byte tally");
        }
        Expect(!File.Exists(oldMsi) && !File.Exists(oldDump), "approved diagnostic remained");
        foreach (var (path, data) in untouched)
            Expect(File.ReadAllBytes(path).SequenceEqual(data), "unrelated, changed, or excluded fixture did not survive byte-for-byte");
        if (namedBefore != null && namedAfter != null)
            Expect(NamedStreamPresent(namedBefore + streamSuffix) && NamedStreamPresent(namedAfter + streamSuffix),
                "alternate stream did not survive cleanup");
        bool consumed = false;
        try { plan.Apply(default, omit); }
        catch (InvalidOperationException) { consumed = true; }
        Expect(consumed && File.Exists(appearedAfterPlan), "plan replayed or collected new file");
    }

    private static bool Valid(Kind kind, string input) => Valid(kind, Encoding.ASCII.GetBytes(input));
    private static bool Valid(Kind kind, byte[] data)
    {
        using var stream = new MemoryStream(data);
        bool match = CareRegistry.Header(kind, stream);
        Expect(stream.Position == 0, "parser did not rewind for the approved-file receipt");
        return match;
    }

    private static byte[] Msi(bool unicode = false, int extra = 100, bool completed = true, char extraMarker = 'a')
    {
        string log = "=== Verbose logging started: 1/1/2025  10:00:00  Build type: SHIP UNICODE 5.00  Calling process: msiexec.exe ===\r\n" +
            "MSI (c) (14:20) [10:00:00:000]: Fixture " + new string(extraMarker, extra) + "\r\n" +
            (completed ? "=== Verbose logging stopped: 1/1/2025  10:00:01 ===\r\n" : "");
        return unicode ? [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(log)] : Encoding.ASCII.GetBytes(log);
    }

    private static byte[] MakeDump(ulong flags = 0)
    {
        byte[] data = new byte[416];
        "MDMP"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 0xa793);
        Set32(data, 8, 3); Set32(data, 12, 32);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(24), flags);
        Set32(data, 32, 7); Set32(data, 36, 56); Set32(data, 40, 80);
        Set32(data, 44, 4); Set32(data, 48, 112); Set32(data, 52, 136);
        Set32(data, 56, 6); Set32(data, 60, 168); Set32(data, 64, 248);
        Set32(data, 136, 1);
        return data;
    }

    private static void Set32(byte[] data, int index, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(index), value);
    private static void Expect(bool pass, string message) { if (!pass) throw new InvalidOperationException(message); }

    private static void AddNamedStream(string path)
    {
        using var handle = CreateFileW(path, 0x40000000, 0, IntPtr.Zero, 1, 0x80, IntPtr.Zero);
        Expect(!handle.IsInvalid, "could not create fixture alternate stream");
        using var stream = new FileStream(handle, FileAccess.Write);
        stream.Write("preserve"u8);
    }

    private static bool NamedStreamPresent(string path)
    {
        using var handle = CreateFileW(path, 0x80000000, 0, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (handle.IsInvalid) return false;
        using var stream = new FileStream(handle, FileAccess.Read);
        Span<byte> data = stackalloc byte[8];
        stream.ReadExactly(data);
        return data.SequenceEqual("preserve"u8);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
}
