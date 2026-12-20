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
    private readonly OpenPreviewPlanDelegate? previewOpen;
    private readonly NextPreviewPlanDelegate? previewNext;

    private const int PlanRowSize = 144;
    private const int PlanStatusSize = 72;
    private const int PlanBatch = 64;
    private const int PlanLimit = 4096;

    [StructLayout(LayoutKind.Sequential)]
    private struct PreviewPlanProgress
    {
        internal ScanProgress Summary;
        internal uint RowsWritten, Reserved;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private delegate int OpenPreviewPlanDelegate([MarshalAs(UnmanagedType.LPWStr)] string path, uint pathUnits,
        ulong maxEntries, ulong cutoff, out ulong id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NextPreviewPlanDelegate(ulong id, uint maxEntries,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeConst = PlanBatch * PlanRowSize)] byte[] rows, uint capacity,
        out PreviewPlanProgress result, uint resultSize);

    internal PreviewPlanView ObservePreviewPlan(string profile, long cutoff, CancellationToken token,
        Action<ScanProgress>? progress = null) => WithModule(() =>
    {
        if (previewOpen is not { } open || previewNext is not { } next ||
            cancelScan is not { } cancel || closeScan is not { } close ||
            cutoff <= 0 || Marshal.SizeOf<PreviewPlanProgress>() != PlanStatusSize)
            throw new NotSupportedException("Normalized probe unavailable.");
        string path = Path.Combine(profile, "mp4-preview-cache");
        token.ThrowIfCancellationRequested();
        if (open(path, (uint)path.Length, PlanLimit, (ulong)cutoff, out ulong id) != 0 || id == 0)
            throw new InvalidDataException("Owned preview directory unavailable.");
        try
        {
            using var registration = token.Register(() => { _ = cancel(id); });
            var buffer = new byte[PlanBatch * PlanRowSize];
            var observations = new List<PreviewPlanFact>();
            ulong previous = 0, previousEligible = 0, previousSkipped = 0, previousInaccessible = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (next(id, PlanBatch, buffer, PlanBatch, out var batch, PlanStatusSize) != 0 ||
                    batch.Reserved != 0 || batch.RowsWritten > PlanBatch)
                    throw new InvalidDataException("Could not read the normalized preview batch.");
                ScanProgress stats = batch.Summary;
                if (stats.Size != 64 || (uint)stats.State > (uint)ScanState.Cancelled ||
                    stats.Visited > PlanLimit || stats.Visited < previous || stats.Visited - previous > PlanBatch ||
                    (stats.State == ScanState.More && stats.Visited == previous) ||
                    stats.Directories != 1 || stats.EnumerationErrors > 1 ||
                    stats.Eligible < previousEligible || stats.Skipped < previousSkipped || stats.Inaccessible < previousInaccessible ||
                    batch.RowsWritten > stats.Eligible - previousEligible || batch.RowsWritten > stats.Visited - previous ||
                    stats.Eligible > stats.Visited || stats.Skipped > stats.Visited ||
                    stats.Inaccessible > stats.Visited || stats.Eligible + stats.Skipped + stats.Inaccessible != stats.Visited ||
                    (ulong)observations.Count + batch.RowsWritten > stats.Eligible)
                    throw new InvalidDataException("Invalid normalized preview summary.");
                for (int i = 0; i < batch.RowsWritten; ++i)
                {
                    ReadOnlySpan<byte> row = buffer.AsSpan(i * PlanRowSize, PlanRowSize);
                    ulong fileId = BinaryPrimitives.ReadUInt64LittleEndian(row);
                    ulong size = BinaryPrimitives.ReadUInt64LittleEndian(row[8..]);
                    ulong when = BinaryPrimitives.ReadUInt64LittleEndian(row[16..]);
                    uint volume = BinaryPrimitives.ReadUInt32LittleEndian(row[24..]);
                    string name = Encoding.ASCII.GetString(row.Slice(32, 109));
                    if (fileId == 0 || !PreviewCleanup.IsManaged(name) || when == 0 || when >= (ulong)cutoff ||
                        size is < 64 or > Mp4PreviewProbe.MaxBytes ||
                        BinaryPrimitives.ReadUInt32LittleEndian(row[28..]) != 0 || row[141..].IndexOfAnyExcept((byte)0) >= 0)
                        throw new InvalidDataException("Invalid normalized preview row.");
                    observations.Add(new PreviewPlanFact(name, volume, fileId, (long)when, (long)size));
                }
                previous = stats.Visited;
                previousEligible = stats.Eligible;
                previousSkipped = stats.Skipped;
                previousInaccessible = stats.Inaccessible;
                token.ThrowIfCancellationRequested();
                progress?.Invoke(stats);
                if (stats.State != ScanState.More)
                    return new PreviewPlanView(observations.AsReadOnly(), stats.State == ScanState.Complete,
                        (long)(stats.Inaccessible + stats.EnumerationErrors),
                        (long)(stats.Visited - stats.Inaccessible) - observations.Count);
            }
        }
        finally { _ = close(id); }
    });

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
    private static string CompareOwnedPreviewPlans(string profile, IProgress<NativePilot.ScanProgress> progress, CancellationToken token)
    {
        long cutoff = DateTime.UtcNow.AddDays(-7).ToFileTimeUtc();
        var managed = new PreviewCleanup(profile).ObservePreviewPlan(cutoff, token);
        using var pilot = NativePilot.OpenPackaged();
        var native = pilot.ObservePreviewPlan(profile, cutoff, token,
            value => { if (value.State == NativePilot.ScanState.More) progress.Report(value); });
        var result = PreviewPlanComparison.Compare(managed, native);
        string meaning = result.State switch
        {
            PreviewPlanState.Match => "Наблюдаемые метаданные кандидатов совпали.",
            PreviewPlanState.Different => "В наблюдаемых списках есть различия.",
            _ => "Результат неполный: совпадение не подтверждено."
        };
        return $"{meaning}\nC#: {managed.Files.Count:N0} кандидатов, исключено {managed.Excluded:N0}, не проверено {managed.Blocked:N0}. " +
            $"Rust: {native.Files.Count:N0} кандидатов, исключено {native.Excluded:N0}, не проверено {native.Blocked:N0}.\n" +
            $"Только C#: {result.OnlyManaged:N0}, только Rust: {result.OnlyNative:N0}, изменения метаданных: {result.MetadataMismatch:N0}, " +
            $"дубликаты или некорректные записи: {result.DuplicateOrInvalid:N0}.\n" +
            "Сверяются только метаданные локальных копий MP4. Содержимое не проверялось, удаления нет.";
    }
}
