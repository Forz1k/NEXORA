using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    internal static bool IsOwnedLabBuild => IsPackaged && typeof(NativePilot).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Any(x=>x.Key=="NexoraOwnedLabBuild" && x.Value=="v19");
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int OwnedDiagnosticsLabDelegate(uint confirmation);
    private readonly OwnedDiagnosticsLabDelegate? ownedDiagnosticsLab;

    private static int RunExactOwnedLab()
    {
        if(!IsOwnedLabBuild)throw new NotSupportedException();
        using var pilot=OpenPackaged(); // ABI, exact final path and compiled-in digest are verified before resolving symbol.
        return pilot.WithModule(()=>{
            if(pilot.ownedDiagnosticsLab is not {} run)throw new NotSupportedException();
            return run(0x1903);
        });
    }

    private static bool ValidReceipt(int value)=>value>=0 && (value&~0xfffff)==0 && (value&0xffff)<=1024;

    internal static string RunConfirmedOwnedDiagnostics()
    {
        using var owner=WindowsIdentity.GetCurrent();
        if(new WindowsPrincipal(owner).IsInRole(WindowsBuiltInRole.Administrator))
            return "Для лабораторной проверки запусти Studio без прав администратора.";
        long? Free(){try {return new DriveInfo(Path.GetPathRoot(Path.GetTempPath())!).AvailableFreeSpace;}catch(IOException){return null;}}
        long? before=Free();int r=RunExactOwnedLab();long? after=Free();
        if(!ValidReceipt(r))return "Лаборатория не смогла подтвердить итог. Реальные каталоги не проверялись.";
        int removed=((r>>16)&1)+((r>>17)&1);
        string delta=before.HasValue&&after.HasValue?$" Изменение свободного места тома: {after.Value-before.Value:+#,0;-#,0;0} Б (включает другие процессы).":" Свободное место тома не измерено.";
        return $"Синтетические MSI / Java: подтверждено удалений {removed} из 2, логический объём {r&0xffff:N0} Б. " +
            ((r&0x40000)!=0?"Контрольный файл до завершения не изменён. ":"Сохранность контрольного файла не подтверждена. ")+
            ((r&0x80000)!=0?"Пустой каталог оставлен намеренно; других объектов не обнаружено.":"Пустота каталога не подтверждена.")+delta;
    }

    internal static int CheckOwnedLabHosted()
    {
        if(!IsOwnedLabBuild)return 2;
        try{
            bool hosted=Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" && Environment.GetEnvironmentVariable("RUNNER_OS")=="Windows";
            if(!hosted)return 2; // real PC uses an ordinary-user explicit confirmation in System Care
            using(var pilot=OpenPackaged()){
                var root=Directory.CreateTempSubdirectory("NEXORA-v19-hosted-browser-fixture-").FullName;
                if(!pilot.CompareV19BrowserFixture(root))return 1;
            }
            int r=RunExactOwnedLab();
            if(!ValidReceipt(r) || (r&0xf0000)!=0xf0000 || (r&0xffff)==0)return 1;
            Console.WriteLine($"NEXORA_V19_OWNED_LAB selected=2 removed=2 preserved=1 emptyDirectoryRetained=1 logicalBytes={r&0xffff}");
            return 0;
        }catch(Exception e) when(IsUnavailable(e)){return 1;}
    }
}
