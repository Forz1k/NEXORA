using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    internal sealed record ArchiveComparison(PreviewScanReport Managed, PreviewScanReport Native,
        PreviewPlanComparison Comparison, long LogicalBytes);

    internal ArchiveComparison CompareArchivedLog(string profile, long cutoff, CancellationToken token)
    {
        const CareRegistry.Kind kind=CareRegistry.Kind.NexoraLogArchive;
        const int limit=CareArchiveObservation.EntryLimit;
        var engine=new PreviewCleanup(profile,kind,null);
        using var compare=new PagedPlanParity(kind,token);
        long bytes=0;
        var managed=engine.ObservePlanPages(cutoff,token,p=>{
            compare.Add(false,p);
            foreach(var fact in p) bytes=checked(bytes+fact.LogicalBytes);
        },limit:limit);
        token.ThrowIfCancellationRequested();
        var native=ObservePreviewPages(profile,cutoff,token,p=>compare.Add(true,p),kind:kind,limit:limit);
        token.ThrowIfCancellationRequested();
        var match=compare.Finish(managed,native);
        return new(managed,native,match,match.State==PreviewPlanState.Match?bytes:0);
    }

    private bool CompareV18ArchiveFixture(string parent)
    {
        string profile=Path.Combine(parent,"Диагностика V18","NEXORA");
        Directory.CreateDirectory(profile);
        string previous=Path.Combine(profile,CareArchiveObservation.Leaf);
        string active=Path.Combine(profile,"nexora.log"), unrelated=Path.Combine(profile,"settings.json");
        string[] paths=[previous,active,unrelated];
        // Same immutable format as LocalLog, without using any deployed log.
        byte[] valid=Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(
            "2024-02-29T23:59:58.1234567+00:00 preview_cache_clean_completed_2_1_100\n",2100)));
        byte[] unrelatedBytes="{\"keep\":true}"u8.ToArray();
        int made=0;
        void Write(string path,byte[] content,bool isOld)
        {
            using (var stream = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { made++; stream.Write(content); }
            if (isOld) File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-40));
        }
        try
        {
            // The active log and unrelated file are old too, so age is not what protects them.
            Write(previous,valid,true); Write(active,valid,true); Write(unrelated,unrelatedBytes,true);
            long cutoff=DateTime.UtcNow.AddDays(-30).ToFileTimeUtc();
            var old=CompareArchivedLog(profile,cutoff,CancellationToken.None);
            if(old.Managed is not {State:PreviewScanState.Complete,Visited:3,Selected:1,Excluded:2,Blocked:0} ||
                old.Managed!=old.Native || old.Comparison.State!=PreviewPlanState.Match ||
                old.LogicalBytes!=valid.Length || !File.ReadAllBytes(previous).AsSpan().SequenceEqual(valid)) return false;
            File.SetLastWriteTimeUtc(previous,DateTime.UtcNow);
            var fresh=CompareArchivedLog(profile,cutoff,CancellationToken.None);
            if (fresh.Managed is not {State:PreviewScanState.Complete,Visited:3,Selected:0,Excluded:3,Blocked:0} ||
                fresh.Managed!=fresh.Native || fresh.Comparison.State!=PreviewPlanState.Match) return false;
            byte[] truncated=valid[..^1];
            using(var file=new FileStream(previous,FileMode.Truncate,FileAccess.Write,FileShare.None)) file.Write(truncated);
            File.SetLastWriteTimeUtc(previous,DateTime.UtcNow.AddDays(-40));
            var invalid=CompareArchivedLog(profile,cutoff,CancellationToken.None);
            if(invalid.Managed!=fresh.Managed || invalid.Native!=fresh.Native || invalid.Comparison.State!=PreviewPlanState.Match ||
                !File.ReadAllBytes(previous).AsSpan().SequenceEqual(truncated) ||
                !File.ReadAllBytes(active).AsSpan().SequenceEqual(valid) ||
                !File.ReadAllBytes(unrelated).AsSpan().SequenceEqual(unrelatedBytes))return false;
            Console.WriteLine("NEXORA Care V18 archive: exact old closed archive matches; fresh, incomplete, active and unrelated leaves excluded and bytes unchanged by observers.");
            return true;
        }
        finally
        {
            for(int i=made-1;i>=0;i--)File.Delete(paths[i]);
            Directory.Delete(profile);
            Directory.Delete(Path.GetDirectoryName(profile)!);
        }
    }
}

public partial class MainWindow
{
    private static string CompareOwnedLogArchive(string profile,CancellationToken token)
    {
        using var pilot=NativePilot.OpenPackaged();
        var result=pilot.CompareArchivedLog(profile,DateTime.UtcNow.AddDays(-30).ToFileTimeUtc(),token);
        string message=result.Comparison.State switch
        {
            PreviewPlanState.Match when result.Managed.Selected==1 => $"Архив журнала старше 30 дней. Проверки C# и Rust совпали. Логический размер: {CareVolume(result.LogicalBytes)}.",
            PreviewPlanState.Match => "Подтверждённый архив старше 30 дней не найден. Он может отсутствовать, быть новым или иметь неподдерживаемый формат.",
            PreviewPlanState.Different => "Результаты C# и Rust различаются. Состояние архива не подтверждено.",
            _ => "Сверка неполная: архив занят, недоступен или достигнут лимит просмотра."
        };
        return message + " Активный журнал и настройки не читались. Удаление недоступно.";
    }
}
