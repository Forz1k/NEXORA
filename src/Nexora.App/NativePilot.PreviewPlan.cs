using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    private readonly OpenRulePlanDelegate? ruleOpen;
    private readonly NextPreviewPlanDelegate? previewNext;

    private const int PlanRowSize = 144;
    private const int PlanStatusSize = 72;
    private const int PlanBatch = 64;
    private const int PlanLimit = PreviewScanReport.MaxEntries;

    [StructLayout(LayoutKind.Sequential)]
    private struct PreviewPlanProgress
    {
        internal ScanProgress Summary;
        internal uint RowsWritten, Reserved;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private delegate int OpenRulePlanDelegate([MarshalAs(UnmanagedType.LPWStr)] string path, uint pathUnits,
        ulong maxEntries, ulong cutoff, uint kind, out ulong id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NextPreviewPlanDelegate(ulong id, uint maxEntries,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeConst = PlanBatch * PlanRowSize)] byte[] rows, uint capacity,
        out PreviewPlanProgress result, uint resultSize);

    internal PreviewPlanView ObservePreviewPlan(string profile, long cutoff, CancellationToken token,
        Action<ScanProgress>? progress = null)
    {
        var items = new List<PreviewPlanFact>();
        var report = ObservePreviewPages(profile,cutoff,token,items.AddRange,progress);
        return new(items,report.State == PreviewScanState.Complete,report.Blocked,report.Excluded);
    }

    internal PreviewScanReport ObservePreviewPages(string profile, long cutoff, CancellationToken token,
        Action<IReadOnlyList<PreviewPlanFact>> emit, Action<ScanProgress>? progress=null,
        CareRegistry.Kind kind=CareRegistry.Kind.Video, int limit=PlanLimit) => WithModule(() =>
    {
        if (ruleOpen is not { } open || previewNext is not { } next ||
            cancelScan is not { } cancel || closeScan is not { } close ||
            cutoff <= 0 || limit is < 1 or > PlanLimit || Marshal.SizeOf<PreviewPlanProgress>() != PlanStatusSize)
            throw new NotSupportedException("Normalized probe unavailable.");
        var folder = kind switch { CareRegistry.Kind.Video => "mp4-preview-cache", CareRegistry.Kind.Msi => "Temp",
            CareRegistry.Kind.Dump => "CrashDumps", CareRegistry.Kind.JavaFatal => "Temp",
            CareRegistry.Kind.MsbuildFailure => @"Temp\MSBuildTemp", CareRegistry.Kind.FirefoxThumb => "thumbnails",
            CareRegistry.Kind.ChromiumHttp => @"Cache\Cache_Data", CareRegistry.Kind.FirefoxHttp => @"cache2\entries",
            CareRegistry.Kind.NexoraLogArchive => "", _ => throw new ArgumentOutOfRangeException(nameof(kind)) };
        string path = Path.Combine(profile, folder);
        if (token.IsCancellationRequested) return new PreviewScanReport(PreviewScanState.Cancelled,0,0,0,0);
        if (open(path, (uint)path.Length, (ulong)limit, (ulong)cutoff, (uint)kind, out ulong id) != 0 || id == 0)
            return new PreviewScanReport(PreviewScanState.Partial,0,0,1,0);
        try
        {
            using var registration = token.Register(() => { _ = cancel(id); });
            var buffer = new byte[PlanBatch * PlanRowSize];
            long selected = 0;
            ulong previous = 0, previousEligible = 0, previousSkipped = 0, previousInaccessible = 0;
            while (true)
            {
                if (next(id, PlanBatch, buffer, PlanBatch, out var batch, PlanStatusSize) != 0)
                    return new PreviewScanReport(token.IsCancellationRequested ? PreviewScanState.Cancelled : PreviewScanState.Partial,
                        (long)previous,selected,(long)previousInaccessible+1,(long)(previous-previousInaccessible)-selected);
                if (batch.Reserved != 0 || batch.RowsWritten > PlanBatch)
                    throw new InvalidDataException("Could not read the normalized preview batch.");
                ScanProgress stats = batch.Summary;
                if (stats.Size != 64 || (uint)stats.State > (uint)ScanState.Cancelled ||
                    stats.Visited > (ulong)limit || stats.Visited < previous || stats.Visited - previous > PlanBatch ||
                    (stats.State == ScanState.More && stats.Visited == previous) ||
                    stats.Directories != 1 || stats.EnumerationErrors > 1 ||
                    stats.Eligible < previousEligible || stats.Skipped < previousSkipped || stats.Inaccessible < previousInaccessible ||
                    batch.RowsWritten > stats.Eligible - previousEligible || batch.RowsWritten > stats.Visited - previous ||
                    stats.Eligible > stats.Visited || stats.Skipped > stats.Visited ||
                    stats.Inaccessible > stats.Visited || stats.Eligible + stats.Skipped + stats.Inaccessible != stats.Visited ||
                    (ulong)selected + batch.RowsWritten > stats.Eligible)
                    throw new InvalidDataException("Invalid normalized preview summary.");
                var rows = new PreviewPlanFact[batch.RowsWritten];
                for (int i = 0; i < batch.RowsWritten; ++i)
                {
                    ReadOnlySpan<byte> row = buffer.AsSpan(i * PlanRowSize, PlanRowSize);
                    ulong fileId = BinaryPrimitives.ReadUInt64LittleEndian(row);
                    ulong size = BinaryPrimitives.ReadUInt64LittleEndian(row[8..]);
                    ulong when = BinaryPrimitives.ReadUInt64LittleEndian(row[16..]);
                    uint volume = BinaryPrimitives.ReadUInt32LittleEndian(row[24..]);
                    var encoded = row[32..];
                    int units = encoded.IndexOf((byte)0);
                    if (units is < 1 or > 109 || encoded[units..].IndexOfAnyExcept((byte)0) >= 0 ||
                        encoded[..units].IndexOfAnyInRange((byte)128,byte.MaxValue) >= 0)
                        throw new InvalidDataException("Invalid bounded name.");
                    string name = Encoding.ASCII.GetString(encoded[..units]);
                    if (fileId == 0 || !PreviewCleanup.IsNormalizedLeaf(kind,name) || when == 0 || when >= (ulong)cutoff ||
                        size < 64 || size > (kind == CareRegistry.Kind.FirefoxThumb ? 2UL * 1024 * 1024 : Mp4PreviewProbe.MaxBytes) ||
                        ((kind is CareRegistry.Kind.ChromiumHttp or CareRegistry.Kind.FirefoxHttp) && size > CareFormatsV9.MaxFile) ||
                        (kind == CareRegistry.Kind.NexoraLogArchive && size is < CareArchiveObservation.MinBytes or > CareArchiveObservation.MaxBytes) ||
                        BinaryPrimitives.ReadUInt32LittleEndian(row[28..]) != 0 || row[141..].IndexOfAnyExcept((byte)0) >= 0)
                        throw new InvalidDataException("Invalid normalized preview row.");
                    rows[i]=new PreviewPlanFact(name, volume, fileId, (long)when, (long)size);
                }
                if (rows.Length > 0) emit(rows);
                selected += rows.Length;
                previous = stats.Visited;
                previousEligible = stats.Eligible;
                previousSkipped = stats.Skipped;
                previousInaccessible = stats.Inaccessible;
                progress?.Invoke(stats);
                if (stats.State != ScanState.More)
                    return new PreviewScanReport(stats.State == ScanState.Cancelled && token.IsCancellationRequested
                        ? PreviewScanState.Cancelled : stats.State == ScanState.Complete && stats.Inaccessible + stats.EnumerationErrors == 0
                        ? PreviewScanState.Complete : PreviewScanState.Partial, (long)stats.Visited, selected,
                        (long)(stats.Inaccessible+stats.EnumerationErrors), (long)(stats.Visited-stats.Inaccessible)-selected);
            }
        }
        finally { _ = close(id); }
    });

    private bool CompareV16RuleFixtures(string parent)
    {
        foreach (var kind in new[] { CareRegistry.Kind.Msi, CareRegistry.Kind.Dump })
        {
            bool msi = kind == CareRegistry.Kind.Msi;
            string folder = Path.Combine(parent,msi ? "Temp" : "CrashDumps");
            var owned=new List<string>();
            byte[] good = msi ? "=== Verbose logging started: date Build type: SHIP UNICODE Calling process: app ===\nMSI (c) (00:00) data\n=== Verbose logging stopped: date ===\n"u8.ToArray() : OwnedDumpFixture();
            long cutoff=DateTime.UtcNow.AddDays(-30).ToFileTimeUtc();
            try
            {
                Directory.CreateDirectory(folder);
                for(int i=0;i<4;i++)
                {
                    string name = i==3 ? "сохранить.dat" : msi ? $"MSI{i:x4}.log" : $"NexoraQA.exe.{i+1}.dmp";
                    string path=Path.Combine(folder,name);
                    using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    { owned.Add(path); f.Write(i==1 ? new byte[good.Length] : good); }
                    if(i!=2) File.SetLastWriteTimeUtc(path,DateTime.FromFileTimeUtc(cutoff).AddDays(-1));
                }
                var cleaner=new PreviewCleanup(parent,kind,null);
                using var comparison=new PagedPlanParity(kind,CancellationToken.None);
                var a=cleaner.ObservePlanPages(cutoff,CancellationToken.None,p=>comparison.Add(false,p));
                var b=ObservePreviewPages(parent,cutoff,CancellationToken.None,p=>comparison.Add(true,p),kind:kind);
                if(a is not {State:PreviewScanState.Complete,Visited:4,Selected:1,Excluded:3,Blocked:0} || b!=a ||
                    comparison.Finish(a,b).State!=PreviewPlanState.Match || !File.ReadAllBytes(owned[0]).AsSpan().SequenceEqual(good))
                    return false;
            }
            finally
            {
                foreach(string file in owned) File.Delete(file);
                Directory.Delete(folder,false);
            }
        }
        if (!CompareV17Diagnostics(parent) || !CompareV18ThumbnailFixture(parent) || !CompareV18ArchiveFixture(parent)) return false;
        Console.WriteLine("NEXORA Care V16: full normalized MSI and application dump plans agree; malformed, fresh, unrelated leaves preserved.");
        return true;
    }


    // Real NTFS, existing WPF --qa-native-pilot entry point. The caller owns parent,
    // and no removal is delegated to the scanner. All fixture writes use CreateNew.
    private bool CompareV17Diagnostics(string parent)
    {
        var temp = Path.Combine(parent,"Temp");
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var kind in new[] { CareRegistry.Kind.MsbuildFailure, CareRegistry.Kind.JavaFatal })
            {
                bool ms = kind == CareRegistry.Kind.MsbuildFailure;
                string store = ms ? @"Temp\MSBuildTemp" : "Temp";
                string dir = Path.Combine(parent,store);
                if (ms) Directory.CreateDirectory(dir);
                string Leaf(int pid) => ms ? $"MSBuild_pid-{pid}_0123456789abcdef0123456789abcdef.failure.txt" : $"hs_err_pid{pid}.log";
                byte[] Sample(int pid) => Encoding.UTF8.GetBytes(ms ?
                    $"UNHANDLED EXCEPTIONS FROM PROCESS {pid}:\n=====================\nSystem.Exception: synthetic\n===================\n" :
                    $"#\n# A fatal error has been detected by the Java Runtime Environment:\n# EXCEPTION, pid={pid}, tid=1\n# JRE version: Test\nEND.\n");
                var owned=new List<(string Path,byte[] Bytes)>();
                var cutoff=DateTime.UtcNow.AddDays(-30);
                try
                {
                    for (int i=0;i<5;i++)
                    {
                        string path=Path.Combine(dir,i==4?"personal-keep.dat":Leaf(20+i));
                        byte[] bytes=i==1 ? new byte[128] : Sample(i==2?999:20+i);
                        using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        { owned.Add((path,bytes)); f.Write(bytes); }
                        if(i!=3) File.SetLastWriteTimeUtc(path,cutoff.AddDays(-1));
                    }
                    var cleaner=new PreviewCleanup(parent,kind,null,store);
                    using var index=new PagedPlanParity(kind,CancellationToken.None);
                    long when=cutoff.ToFileTimeUtc();
                    var m=cleaner.ObservePlanPages(when,CancellationToken.None,p=>index.Add(false,p));
                    var n=ObservePreviewPages(parent,when,CancellationToken.None,p=>index.Add(true,p),kind:kind);
                    if(m is not { State:PreviewScanState.Complete,Visited:5,Selected:1,Excluded:4,Blocked:0 } ||
                       n!=m || index.Finish(m,n).State!=PreviewPlanState.Match) return false;
                    foreach(var (path,bytes) in owned)
                        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return false;
                }
                finally
                {
                    foreach(var (path,_) in owned) File.Delete(path);
                    if(ms) Directory.Delete(dir,false);
                }
            }
        }
        finally { Directory.Delete(temp,false); }
        Console.WriteLine("NEXORA Care V17: matched two complete read-only NTFS diagnostic plans; all 10 fixture files preserved.");
        return true;
    }

    private bool ComparePreviewPlanFixture(string parent)
    {
        string profile = Path.Combine(parent, "Проверка MP4 " + new string('я', 92));
        string folder = Path.Combine(profile, "mp4-preview-cache");
        string old = Path.Combine(folder, $"preview-{new string('a',32)}-{new string('1',64)}.mp4");
        string fresh = Path.Combine(folder, $"preview-{new string('b',32)}-{new string('2',64)}.mp4");
        string unrelated = Path.Combine(folder, "Синтетический файл.bin");
        bool madeProfile = false, madeFolder = false, madeOld = false, madeFresh = false, madeUnrelated = false;
        byte[] expected = new byte[64];
        try
        {
            Directory.CreateDirectory(profile);
            madeProfile = true;
            Directory.CreateDirectory(folder);
            madeFolder = true;
            // Deliberately non-playable data: this proves only normalized metadata selection.
            using (var file = new FileStream(old, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { madeOld = true; file.Write(expected); }
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-40));
            using (var file = new FileStream(fresh, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { madeFresh = true; file.Write(expected); }
            using (var file = new FileStream(unrelated, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { madeUnrelated = true; file.Write(expected); }
            long cutoff = DateTime.UtcNow.AddDays(-7).ToFileTimeUtc();
            var managed = new PreviewCleanup(profile).ObservePreviewPlan(cutoff, CancellationToken.None);
            var native = ObservePreviewPlan(profile, cutoff, CancellationToken.None);
            if (managed.Files.Count != 1 || native.Files.Count != 1 ||
                managed.Excluded != 2 || native.Excluded != 2 ||
                PreviewPlanComparison.Compare(managed, native).State != PreviewPlanState.Match ||
                !File.ReadAllBytes(old).AsSpan().SequenceEqual(expected) ||
                !File.ReadAllBytes(fresh).AsSpan().SequenceEqual(expected) ||
                !File.ReadAllBytes(unrelated).AsSpan().SequenceEqual(expected))
                return false;
            Console.WriteLine("NEXORA Care V14 normalized preview plan proof: exact leaf, volume, file ID, mtime and size in a Unicode root; fixture bytes unchanged.");
            return true;
        }
        finally
        {
            if (madeUnrelated) File.Delete(unrelated);
            if (madeFresh) File.Delete(fresh);
            if (madeOld) File.Delete(old);
            if (madeFolder) Directory.Delete(folder);
            if (madeProfile) Directory.Delete(profile);
        }
    }

}

public partial class MainWindow
{
    private static string CompareOwnedPreviewPlans(string profile, CareRegistry.Kind kind,
        IProgress<NativePilot.ScanProgress> progress, CancellationToken token)
    {
        if (kind is CareRegistry.Kind.FirefoxHttp or CareRegistry.Kind.ChromiumHttp)
            return CompareBrowserHttp(kind,progress,token);
        if (kind == CareRegistry.Kind.FirefoxThumb)
            return CompareFirefoxThumbnails(progress,token);
        bool video = kind == CareRegistry.Kind.Video;
        long cutoff = DateTime.UtcNow.AddDays(video ? -7 : -30).ToFileTimeUtc();
        string parent = video ? profile : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string? process = kind switch { CareRegistry.Kind.Msi=>"msiexec", CareRegistry.Kind.Dump=>"WerFault", CareRegistry.Kind.MsbuildFailure=>"MSBuild", CareRegistry.Kind.JavaFatal=>"java", _=>null };
        bool Closed() => process == null || CareRegistry.Closed(process) &&
            (kind != CareRegistry.Kind.Dump || CareRegistry.Closed("WerFaultSecure")) &&
            (kind != CareRegistry.Kind.MsbuildFailure || CareRegistry.Closed("dotnet") && CareRegistry.Closed("devenv")) &&
            (kind != CareRegistry.Kind.JavaFatal || CareRegistry.Closed("javaw"));
        if (!Closed()) return "Приложение использует диагностические данные. Сверка не запущена.";
        using var pilot = NativePilot.OpenPackaged();
        using var compare = new PagedPlanParity(kind, token);
        long lastUpdate = Environment.TickCount64 - 200;
        void UiProgress(NativePilot.ScanProgress stats)
        {
            long now = Environment.TickCount64;
            if(now-lastUpdate<200) return;
            lastUpdate=now;
            progress.Report(stats);
        }
        string? storeFolder=kind switch { CareRegistry.Kind.JavaFatal => "Temp", CareRegistry.Kind.MsbuildFailure => @"Temp\MSBuildTemp", CareRegistry.Kind.FirefoxThumb => "thumbnails",
            CareRegistry.Kind.NexoraLogArchive => "", _ => null };
        long logicalBytes = 0;
        var managed = new PreviewCleanup(parent,kind,process,storeFolder).ObservePlanPages(cutoff,token,p => {
            compare.Add(false,p);
            foreach (var fact in p) logicalBytes=checked(logicalBytes+fact.LogicalBytes);
        },
            visited => UiProgress(new NativePilot.ScanProgress { Visited=(ulong)visited }));
        lastUpdate = Environment.TickCount64 - 200;
        token.ThrowIfCancellationRequested();
        if (!Closed()) return "Приложение запущено между проверками. Сверка неполная.";
        var native = pilot.ObservePreviewPages(parent,cutoff,token,p=>compare.Add(true,p),
            stats => { if (stats.State == NativePilot.ScanState.More) UiProgress(stats); },kind);
        token.ThrowIfCancellationRequested();
        if (!Closed()) return "Приложение запущено во время сверки. Сравнение не подтверждено.";
        var result = compare.Finish(managed,native);
        string meaning = result.State switch
        {
            PreviewPlanState.Match => "Полные списки кандидатов совпали.",
            PreviewPlanState.Different => "В наблюдаемых списках есть различия.",
            _ => "Результат неполный: совпадение не подтверждено."
        };
        return $"{meaning}" + (result.State==PreviewPlanState.Match ? $" Логический объём кандидатов: {logicalBytes:N0} Б (не освобождённое место)." : "") + $"\nC#: {managed.Selected:N0} кандидатов, исключено {managed.Excluded:N0}, не проверено {managed.Blocked:N0}. " +
            $"Rust: {native.Selected:N0} кандидатов, исключено {native.Excluded:N0}, не проверено {native.Blocked:N0}.\n" +
            $"Только C#: {result.OnlyManaged:N0}, только Rust: {result.OnlyNative:N0}, изменения метаданных: {result.MetadataMismatch:N0}, " +
            $"дубликаты или некорректные записи: {result.DuplicateOrInvalid:N0}.\n" +
            (video ? "Сверены метаданные MP4, содержимое не проверялось. " :
             kind == CareRegistry.Kind.MsbuildFailure ? "Проверены только завершённые отчёты в Temp/MSBuildTemp; другие каталоги MSBuild не сканировались. " :
             "Проверена структура диагностических файлов. ") +
            "Удаление в режиме сверки недоступно.";
    }
}
