using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Nexora.App;

public partial class MainWindow
{
    // Native servicing is NOT a byte-exact scan plan. Never include it in Smart Clean,
    // start it during navigation, reboot, end its process or attempt a privilege bypass.
    private readonly Button componentCare = new() {
        Content="Обслужить хранилище компонентов Windows…",
        HorizontalAlignment=HorizontalAlignment.Left, Margin=new(0,0,0,6)
    };

    private bool buildingComponentPlan;
    private async void ServiceComponentStore(object sender,RoutedEventArgs args)
    {
        if(buildingComponentPlan || cacheCareBusy || diskScan!=null || gaming || readOnly || safeMode ||
            !OperatingSystem.IsWindowsVersionAtLeast(10,0,19045) || !Environment.Is64BitProcess || !SystemCarePage.IsVisible) return;
        var result=MessageBox.Show(this,
            "Запустить штатный DISM для устаревших компонентов Windows? Это отдельная необратимая операция для всего компьютера. " +
            "Удаляются заменённые версии компонентов без обычной 30-дневной отсрочки. Перечня файлов и точного размера заранее нет. " +
            "Может потребоваться много времени. После запуска не прерывай его. Windows отдельно запросит права администратора. " +
            "NEXORA не использует ResetBase и не будет перезагружать ПК.",
            "Обслуживание Windows", MessageBoxButton.YesNo, MessageBoxImage.Warning,MessageBoxResult.No);
        if(result!=MessageBoxResult.Yes || cacheCareBusy || diskScan!=null || safeMode || readOnly || gaming)return;
        buildingComponentPlan=true;
        DiscardCacheCarePlan();
        SetCacheCareBusy(true);
        CancelCacheCare.Visibility=Visibility.Collapsed;
        try {
            string sys=Environment.GetFolderPath(Environment.SpecialFolder.System);
            if(!Path.IsPathFullyQualified(sys))throw new IOException();
            var exe=Path.Combine(sys,"Dism.exe");
            if(!File.Exists(exe))throw new IOException();
            using var p=Process.Start(new ProcessStartInfo {
                FileName=exe, WorkingDirectory=sys, Arguments="/Online /Cleanup-Image /StartComponentCleanup /NoRestart",
                UseShellExecute=true, Verb="runas"
            });
            if(p==null)throw new IOException();
            CareReport.Text="Идёт штатное обслуживание Windows. NEXORA не прерывает службу обслуживания.";
            await p.WaitForExitAsync();
            CareReport.Text=p.ExitCode switch {
                0=>"DISM сообщил об успешном завершении. Объём освобождённого места не измерен.",
                3010=>"Обслуживание завершено. Windows рекомендует перезапуск, NEXORA его не выполняет.",
                _=>$"DISM завершился с кодом {p.ExitCode}. Освобождённое место не подтверждено."
            };
        } catch(Win32Exception ex) when(ex.NativeErrorCode==1223) {CareReport.Text="Запуск отменён в окне UAC. NEXORA не начинала обслуживание.";}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException or NotSupportedException)
        {CareReport.Text="Обслуживание Windows недоступно или результат не подтверждён.";}
        finally { buildingComponentPlan=false; SetCacheCareBusy(false); }
    }
}
