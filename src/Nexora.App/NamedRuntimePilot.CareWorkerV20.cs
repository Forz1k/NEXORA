using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;

namespace Nexora.App;

internal static partial class NamedRuntimePilot
{
    internal static async Task<CareWorkerWire> RunCareWorkerV20(byte rule, CancellationToken token,
        IProgress<uint>? progress=null, Func<bool>? inactive=null, string? hostedFixture=null, Action? afterFirstBatch=null)
    {
        if(inactive?.Invoke()==false)throw new IOException("Inactive scanner scope required.");
        token.ThrowIfCancellationRequested();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        using var exact=new VerifiedHost();
        var start=new ProcessStartInfo(exact.PathName)
        {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true,
            RedirectStandardOutput=true, StandardInputEncoding=new UTF8Encoding(false),
            StandardOutputEncoding=new UTF8Encoding(false)
        };
        start.WorkingDirectory=Path.GetDirectoryName(exact.PathName)!;
        start.ArgumentList.Add("--care-scan-v20");
        if(hostedFixture is not null)
        {
            // Hosted fixtures are created under .NET's expanded temp path. Prevent a
            // Windows runner's short 8.3 TMP/TEMP spelling from reaching the NTFS
            // cursor, whose pinned final-path checks correctly reject aliases.
            string fixtureTemp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            start.Environment["TMP"]=fixtureTemp;
            start.Environment["TEMP"]=fixtureTemp;
            start.ArgumentList.Add("--hosted-fixture="+hostedFixture);
        }
        using var worker=Process.Start(start)??throw new IOException("Scanner did not start.");
        using var command=worker.StandardInput.BaseStream;
        using var rows=worker.StandardOutput.BaseStream;
        try
        {
            await command.WriteAsync(CareWorkerWire.Request(rule),limit.Token).ConfigureAwait(false);
            await command.FlushAsync(limit.Token).ConfigureAwait(false);
            var checker=new CareWorkerWire(rule);
            var header=new byte[CareWorkerWire.Header];
            var body=new byte[CareWorkerWire.Page*CareWorkerWire.Row];
            long refresh=Environment.TickCount64, checkedActivity=refresh;
            bool first=true;
            while(checker.Status==0)
            {
                // Anonymous redirected pipes need not interrupt an underlying Windows read immediately.
                await rows.ReadExactlyAsync(header,limit.Token).AsTask().WaitAsync(limit.Token).ConfigureAwait(false);
                int count=checker.Next(header);
                await rows.ReadExactlyAsync(body.AsMemory(0,count*CareWorkerWire.Row),limit.Token).AsTask().WaitAsync(limit.Token).ConfigureAwait(false);
                for(int i=0;i<count;i++)checker.Add(body.AsSpan(i*CareWorkerWire.Row,CareWorkerWire.Row));
                if(first){first=false;afterFirstBatch?.Invoke();
                    limit.Token.ThrowIfCancellationRequested();}
                long current=Environment.TickCount64;
                if(current-checkedActivity>=1000)
                {
                    if(inactive?.Invoke()==false)throw new IOException("Scope became active during scan.");
                    checkedActivity=current;
                }
                if(current-refresh>=250){progress?.Report(checker.Visited);refresh=current;}
            }
            if(await rows.ReadAsync(header.AsMemory(0,1),limit.Token).AsTask().WaitAsync(limit.Token).ConfigureAwait(false)!=0)
                throw new InvalidDataException("Unexpected data after System Care scan.");
            await worker.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            if(worker.ExitCode!=0 || checker.Status==3 || inactive?.Invoke()==false)
                throw new IOException("Scanner stopped without a usable result.");
            progress?.Report(checker.Visited);
            return checker;
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {
            throw new TimeoutException("System Care Worker timed out.");
        }
        finally
        {
            if(!worker.HasExited)
            {
                // Transport cancellation is EOF, not a PID-based terminate request. Give the
                // private worker a bounded cooperative exit, then terminate only this owned handle.
                command.Close();
                rows.Close();
                if(!worker.WaitForExit(1500))
                {
                    try {worker.Kill();}catch(InvalidOperationException) when(worker.HasExited) { }
                    if(!worker.WaitForExit(1500))throw new IOException("Own scanner did not stop.");
                }
            }
        }
    }

    internal static int CheckCareWorkerHostedV20()
    {
        if(!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows")return 2;
        try
        {
            string key=Guid.NewGuid().ToString("N");
            string home=Path.Combine(Path.GetTempPath(),"NEXORA-care-v20-"+key);
            string staging=Path.Combine(home,"NEXORA","wallpapers");
            string cache=Path.Combine(home,"NEXORA","mp4-preview-cache");
            Directory.CreateDirectory(staging);
            Directory.CreateDirectory(cache);
            void Add(string p,byte[] content,bool age=true){
                using var f=new FileStream(p,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                f.Write(content);f.Flush();
                if(age)File.SetLastWriteTimeUtc(f.SafeFileHandle,DateTime.UtcNow.AddDays(-40));
            }
            var image=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAYAAABzenr0AAAAGklEQVR4nO3BAQEAAACCIP+vbkhAAQAAAO8GECAAARlDNO4AAAAASUVORK5CYII=");
            string accepted=Path.Combine(staging,$".import-{1:x32}.tmp");
            string fresh=Path.Combine(staging,$".import-{2:x32}.tmp");
            string invalid=Path.Combine(staging,$".import-{3:x32}.tmp");
            Add(accepted,image);Add(fresh,image,false);Add(invalid,new byte[image.Length]);
            Add(Path.Combine(staging,"unrelated.png"),image);
            var scan=RunCareWorkerV20(7,CancellationToken.None,hostedFixture:key).GetAwaiter().GetResult();
            if(scan is not {Status:1,Visited:4,Count:1} || scan.Bytes!=image.Length ||
                scan.Preview[0].Id!=Path.GetFileName(accepted) || !File.ReadAllBytes(accepted).AsSpan().SequenceEqual(image) ||
                !File.ReadAllBytes(fresh).AsSpan().SequenceEqual(image))return 1;
            const int count=10_000;
            for(int i=0;i<count;i++)Add(Path.Combine(cache,$"preview-{i:x32}-{i:x64}.mp4"),new byte[64],i%4!=0);
            var longPlan=RunCareWorkerV20(1,CancellationToken.None,hostedFixture:key).GetAwaiter().GetResult();
            if(longPlan is not {Status:1,Visited:count,Count:7500} || longPlan.Bytes!=7500*64 ||
                longPlan.Preview.Count!=CareWorkerWire.PreviewLimit || Directory.GetFiles(cache).Length!=count)return 1;
            using var cancelled=new CancellationTokenSource();
            try { _=RunCareWorkerV20(1,cancelled.Token,hostedFixture:key,afterFirstBatch:cancelled.Cancel).GetAwaiter().GetResult(); return 1;}
            catch(OperationCanceledException) when(cancelled.IsCancellationRequested) { }
            var missing=RunCareWorkerV20(3,CancellationToken.None,hostedFixture:key).GetAwaiter().GetResult();
            if(missing is not {Status:4,Visited:0,Count:0})return 1;
            Console.WriteLine("NEXORA_V20_CARE Worker=standalone transport=stdio-v1 importedPng=1 excluded=3 selected=7500 visited=10000 preview=40 readOnly=true cancellation=after-first-batch unavailable=reported");
            return 0;
            // Keep disposable hosted fixture; never reopen names to delete on the caller's behalf.
        }
        catch(Exception ex) when(NativePilot.IsUnavailable(ex) || ex is TimeoutException || ex is System.Security.SecurityException ||
             ex is System.ComponentModel.Win32Exception) { return 1; }
    }
}

public partial class MainWindow
{
    private async Task RunSystemCareWorkerV20(byte rule,CancellationTokenSource cancel)
    {
        bool Inactive()=>rule switch {
            2=>CareRegistry.Closed("msiexec"),
            3=>CareRegistry.Closed("WerFault")&&CareRegistry.Closed("WerFaultSecure"),
            4=>CareRegistry.Closed("java")&&CareRegistry.Closed("javaw"),
            5=>CareRegistry.Closed("MSBuild")&&CareRegistry.Closed("dotnet")&&CareRegistry.Closed("devenv"),
            _=>true
        };
        var updates=new Progress<uint>(visited=>{
            if(ReferenceEquals(cacheCareOperation,cancel)&&!cancel.IsCancellationRequested)
                CareReport.Text=$"Отдельный Rust-процесс: просмотрено {visited:N0}. Файлы не изменяются.";
        });
        try
        {
            var report=await Task.Run(()=>NamedRuntimePilot.RunCareWorkerV20(rule,cancel.Token,updates,Inactive));
            cancel.Token.ThrowIfCancellationRequested();
            if(report.Status==1)
            {
                CachePlanItems.ItemsSource=report.Preview.Select(x=>new PlanRow(x.Id,x.LogicalBytes)).ToArray();
                careSize.Text=CareVolume(report.Bytes);
                string boundary=rule==7?" Только завершённые временные PNG старше 14 дней; исходники и готовые обои не открываются.":" Свежие, занятые, связанные и неподтверждённые записи не включены.";
                CareReport.Text=$"Наблюдение завершено: {report.Count:N0} подходящих, {report.Visited-report.Count:N0} исключено. Логический объём: {report.Bytes:N0} Б. Предпросмотр: {report.Preview.Count} из {report.Count:N0}. Удаление недоступно."+boundary;
            }
            else CareReport.Text=report.Status==4?"Каталог отсутствует или недоступен. Итоговый объём не определён.":
                $"Проверка неполная: просмотрено {report.Visited:N0}, недоступно {report.Blocked:N0}, ошибок перечисления: {report.EnumerationErrors:N0}. Общий объём не подтверждён: лимит или недоступные файлы.";
        }
        catch(Exception ex) when(NativePilot.IsUnavailable(ex) || ex is TimeoutException || ex is System.Security.SecurityException ||
             ex is System.ComponentModel.Win32Exception)
        {
            CareReport.Text="Отдельный сканер недоступен либо категория используется приложением. Для штатного анализа выбери C#. Ничего не удалено.";
        }
    }
}
