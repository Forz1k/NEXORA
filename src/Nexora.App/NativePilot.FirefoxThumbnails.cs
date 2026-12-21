using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    internal sealed record ThumbnailComparison(PreviewScanReport Managed, PreviewScanReport Native,
        PreviewPlanComparison Comparison, long LogicalBytes);

    internal ThumbnailComparison CompareThumbnailDirectory(string profile, long cutoff, CancellationToken token,
        Action<ScanProgress>? progress = null, Func<bool>? stillInactive = null)
    {
        const CareRegistry.Kind kind = CareRegistry.Kind.FirefoxThumb;
        const int limit = CareRegistry.FirefoxThumbnailEntryLimit;
        using var parity = new PagedPlanParity(kind, token);
        var managed = new PreviewCleanup(profile,kind,stillInactive is null ? null : "firefox","thumbnails");
        long logicalBytes = 0;
        var left = managed.ObservePlanPages(cutoff,token,p => {
            parity.Add(false,p);
            foreach (var fact in p) logicalBytes=checked(logicalBytes+fact.LogicalBytes);
        }, visited => progress?.Invoke(new ScanProgress {Visited=(ulong)visited}),limit);
        token.ThrowIfCancellationRequested();
        // This observer is never used to authorize deletion. If the browser
        // is known to have reopened, avoid even starting the native observer.
        if (stillInactive is not null && !stillInactive())
            return new(left, new(PreviewScanState.Partial,0,0,1,0),
                new(PreviewPlanState.Incomplete,0,0,0,0),0);
        var right = ObservePreviewPages(profile,cutoff,token,p=>parity.Add(true,p),progress,kind,limit);
        token.ThrowIfCancellationRequested();
        var result = parity.Finish(left,right);
        return new(left,right,result,result.State == PreviewPlanState.Match ? logicalBytes : 0);
    }

    private bool CompareV18ThumbnailFixture(string parent)
    {
        string local = Path.Combine(parent,"Локальный Firefox V18");
        string roaming = Path.Combine(parent,"Настройки Firefox V18");
        const string prefix = @"Mozilla\Firefox\Profiles";
        const string profileA = "abcd1234.default-release";
        const string profileB = "wxyz9876.default";
        const string orphan = "zxyw9876.no-marker";
        const string badDir = "NoCustomProfile";
        byte[] valid = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAYAAABzenr0AAAAGklEQVR4nO3BAQEAAACCIP+vbkhAAQAAAO8GECAAARlDNO4AAAAASUVORK5CYII=");
        byte[] badCrc = (byte[])valid.Clone();
        badCrc[^1] ^= 1;
        DateTime age = DateTime.UtcNow.AddDays(-40);
        var owned = new List<(string Path,byte[] Bytes)>();
        var directories = new List<string>();
        string Add(string root, string relative, byte[] bytes, bool old = true)
        {
            string path=Path.Combine(root,relative);
            string dir=Path.GetDirectoryName(path)!;
            for (string? p=dir; p is not null && !Directory.Exists(p); p=Path.GetDirectoryName(p))
                if (!directories.Contains(p)) directories.Add(p);
            Directory.CreateDirectory(dir);
            using (var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { owned.Add((path,bytes)); file.Write(bytes); }
            if(old)File.SetLastWriteTimeUtc(path,age);
            return path;
        }

        try
        {
            foreach (string profile in new[]{profileA,profileB})
            {
                Add(roaming,Path.Combine(prefix,profile,"prefs.js"),"test only; not parsed"u8.ToArray());
                Add(roaming,Path.Combine(prefix,profile,"cookies.sqlite"),"protected fixture cookie bytes"u8.ToArray());
                string thumbnails = Path.Combine(prefix,profile,"thumbnails");
                Add(local,Path.Combine(thumbnails,new string('a',32)+".png"),valid);
                Add(local,Path.Combine(thumbnails,new string('b',32)+".png"),badCrc);
                Add(local,Path.Combine(thumbnails,new string('c',32)+".png"),valid,old:false);
                Add(local,Path.Combine(thumbnails,"not-a-thumbnail.png"),valid);
            }
            Add(local,Path.Combine(prefix,orphan,"thumbnails",new string('a',32)+".png"),valid);
            Add(local,Path.Combine(prefix,badDir,"thumbnails",new string('a',32)+".png"),valid);
            var profiles=CareRegistry.FindThumbnailProfiles(local,roaming,CancellationToken.None);
            if (profiles is not { Unverified:1, Limited:false } || profiles.Roots.Count!=2) return false;
            long cutoff=DateTime.UtcNow.AddDays(-30).ToFileTimeUtc();
            foreach (string profile in profiles.Roots)
            {
                var result=CompareThumbnailDirectory(profile,cutoff,CancellationToken.None);
                if (result.Managed is not { State:PreviewScanState.Complete, Visited:4, Selected:1, Excluded:3, Blocked:0 } ||
                    result.Native != result.Managed || result.Comparison.State != PreviewPlanState.Match ||
                    result.LogicalBytes != valid.Length) return false;
                using var cancelled=new CancellationTokenSource();
                cancelled.Cancel();
                if (ObservePreviewPages(profile,cutoff,cancelled.Token,_=>throw new InvalidOperationException("Cancelled scan emitted rows"),
                    kind:CareRegistry.Kind.FirefoxThumb,limit:8).State!=PreviewScanState.Cancelled) return false;

                // Budget smaller than the fixture may not be reported complete.
                var limited=ObservePreviewPages(profile,cutoff,CancellationToken.None,_=>{},
                    kind:CareRegistry.Kind.FirefoxThumb,limit:2);
                if(limited.State!=PreviewScanState.Partial || limited.Visited!=2)return false;
            }
            if (ObservePreviewPages(Path.Combine(local,prefix,badDir),cutoff,CancellationToken.None,
                _=>throw new InvalidOperationException("Invalid profile emitted rows"),kind:CareRegistry.Kind.FirefoxThumb,
                limit:8) is not { State:PreviewScanState.Partial, Visited:0, Selected:0 }) return false;
            if (owned.Any(f=>!File.ReadAllBytes(f.Path).AsSpan().SequenceEqual(f.Bytes)))return false;
            Console.WriteLine("NEXORA Care V18: two complete Firefox thumbnail plans match; 14 synthetic files unchanged; bounded, cancelled and unauthorized-scope outcomes verified.");
            return true;
        }
        finally
        {
            foreach(var file in owned) File.Delete(file.Path);
            foreach(string dir in directories.OrderByDescending(x=>x.Length)) Directory.Delete(dir,false);
        }
    }
}

public partial class MainWindow
{
    private static string CompareFirefoxThumbnails(IProgress<NativePilot.ScanProgress> progress, CancellationToken token)
    {
        const string boundary = "\nПроверены только миниатюры старше 30 дней в стандартных локальных профилях. HTTP-кэш и данные профиля не читаются. Удаление недоступно.";
        bool Closed() => CareRegistry.Closed("firefox");
        const string busy = "Firefox запущен или его состояние неизвестно. Закрой Firefox и запусти сверку снова.";
        if (!Closed()) return busy;
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var profiles=CareRegistry.FindThumbnailProfiles(local,roaming,token);
        if (profiles.Roots.Count==0)
            return (profiles.Limited || profiles.Unverified>0
                ? "Сверка неполная: местоположение одного или нескольких кэшей не подтверждено."
                : "Стандартные локальные кэши миниатюр Firefox не найдены.")+boundary;
        int matched=0,different=0,incomplete=0;
        long bytes=0,managed=0,native=0, excludedManaged=0,excludedNative=0, blockedManaged=0,blockedNative=0, visited=0;
        long cutoff=DateTime.UtcNow.AddDays(-30).ToFileTimeUtc();
        long lastUpdate=Environment.TickCount64-200;
        using var pilot=NativePilot.OpenPackaged();
        foreach(string profile in profiles.Roots)
        {
            token.ThrowIfCancellationRequested();
            if (!Closed()) return busy;
            var result=pilot.CompareThumbnailDirectory(profile,cutoff,token,stats=>{
                long now=Environment.TickCount64;
                if(now-lastUpdate<200)return;
                lastUpdate=now;
                progress.Report(new NativePilot.ScanProgress { Visited=(ulong)visited+stats.Visited });
            },Closed);
            if (!Closed()) return busy;
            managed+=result.Managed.Selected;
            native+=result.Native.Selected;
            excludedManaged+=result.Managed.Excluded;
            excludedNative+=result.Native.Excluded;
            blockedManaged+=result.Managed.Blocked;
            blockedNative+=result.Native.Blocked;
            visited+=Math.Max(result.Managed.Visited,result.Native.Visited);
            switch(result.Comparison.State)
            {
                case PreviewPlanState.Match: matched++; bytes+=result.LogicalBytes; break;
                case PreviewPlanState.Different: different++; break;
                default: incomplete++; break;
            }
        }
        var final=CareRegistry.FindThumbnailProfiles(local,roaming,token);
        if (!Closed()) return busy;
        bool changed=final.Unverified!=profiles.Unverified || final.Limited!=profiles.Limited ||
            !new HashSet<string>(profiles.Roots,StringComparer.OrdinalIgnoreCase).SetEquals(final.Roots);
        bool partial=changed || final.Unverified>0 || final.Limited || incomplete>0;
        string verdict=partial ? "Сверка неполная: совпадение всех списков не подтверждено." :
            different>0 ? "Полные списки миниатюр не совпали." : "Полные списки миниатюр совпали.";
        return $"{verdict} Профили: совпали {matched}, различаются {different}, неполные {incomplete}, не подтверждены {final.Unverified}." +
            (profiles.Limited || final.Limited ? " Достигнут предел проверки профилей." : "") +
            (changed ? " Состав мест проверки изменился." : "") +
            $"\nC#: {managed:N0} кандидатов, исключено {excludedManaged:N0}, не проверено {blockedManaged:N0}. " +
            $"Rust: {native:N0} кандидатов, исключено {excludedNative:N0}, не проверено {blockedNative:N0}." +
            (partial || different>0 ? "" : $" Логический объём кандидатов: {bytes:N0} Б (не освобождённое место).") + boundary;
    }
}
