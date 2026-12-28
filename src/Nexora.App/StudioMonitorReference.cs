using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;
public partial class MainWindow
{
    private sealed record StudioProcessRow(string Name,int Pid,string Cpu,double Ram);
    private IReadOnlyList<StudioProcessRow> visibleProcessRows=[];
    private readonly Queue<string> savedMonitorSnapshots=new();
    private CancellationTokenSource? activeProcessCapture;
    private bool MayReadProcessList=>ready&&MonitorProcessesPane.IsVisible&&!safeMode&&!readOnly&&!gaming&&!desktopSessionLocked&&WindowState!=WindowState.Minimized;
    private void ReferenceProcessTableSize(object sender,SizeChangedEventArgs e)
    {
        if(sender is ListView table&&table.View is GridView columns&&columns.Columns.Count==4){
            double width=Math.Max(390,e.NewSize.Width-28);
            columns.Columns[0].Width=width*.38;columns.Columns[1].Width=width*.18;
            columns.Columns[2].Width=width*.20;columns.Columns[3].Width=width*.24;
        }
    }
    private void LeaveMonitorProcesses()
    {
        activeProcessCapture?.Cancel();visibleProcessRows=[];
        if(ProcessReferenceTable==null)return;
        ProcessReferenceTable.ItemsSource=null;ProcessListFilter.Clear();ProcessListScope.SelectedIndex=0;
        ProcessListStatus.Text=TranslateStudio("Нет снимка. Нажми «Обновить», чтобы прочитать выбранную область.");
    }
    private void SelectMonitorReference(object sender,RoutedEventArgs e)
    {
        if(!DiagnosticsPage.IsVisible)return;
        var tabs=new[]{MonitorRouteOverview,MonitorRouteProcesses,MonitorRouteNetwork,MonitorRouteSelf,MonitorRouteHistory};
        int i=Array.IndexOf(tabs,sender);if(i<0)return;
        FrameworkElement[] pages=[MonitorOverviewPane,MonitorProcessesPane,MonitorNetworkPane,MonitorSelfPane,MonitorHistoryPane];
        for(int n=0;n<tabs.Length;n++){pages[n].Visibility=n==i?Visibility.Visible:Visibility.Collapsed;tabs[n].SetResourceReference(BorderBrushProperty,n==i?"Accent":"Ground");tabs[n].FontWeight=n==i?FontWeights.SemiBold:FontWeights.Normal;}
        if(i!=2){MonitorActiveProbe.IsExpanded=false;MonitorNetworkDetails.IsExpanded=false;}
        if(i!=1)LeaveMonitorProcesses();else ProcessListCapture.IsEnabled=MayReadProcessList&&activeProcessCapture==null;
        PageTitle.Text=TranslateStudio(i switch{1=>"Процессы",2=>"Сеть",3=>"Ресурсы NEXORA",4=>"История измерений",_=>"Мониторинг"});
        PageSubtitle.Text=TranslateStudio(i switch{1=>"Локальный снимок по запросу, без управления процессами.",2=>"Пассивные счётчики адаптера и отдельная диагностика по кнопке.",3=>"Показатели только процесса Studio.",4=>"Снимки этой сессии. Закрытие Studio очищает список.",_=>"Текущая нагрузка и история наблюдений в открытом окне."});
        UpdatePerformanceSampling();UpdateNetworkControls();RenderSavedMonitorSnapshots();PageScroll.ScrollToTop();
    }
    private void ReferenceProcessScopeChanged(object sender,SelectionChangedEventArgs e)
    {
        activeProcessCapture?.Cancel();visibleProcessRows=[];if(ProcessReferenceTable==null)return;
        ProcessReferenceTable.ItemsSource=null;ProcessListStatus.Text="";
    }
    private async void SnapshotMonitorProcesses(object sender,RoutedEventArgs e)
    {
        if(!MayReadProcessList||activeProcessCapture!=null)return;
        bool own=ProcessListScope.SelectedIndex==0;using var ticket=new CancellationTokenSource();activeProcessCapture=ticket;
        ProcessListCapture.IsEnabled=false;ProcessListStatus.Text=TranslateStudio("Измерение…");
        try{
            var token=ticket.Token;var data=await Task.Run(async()=>{
                var a=ProcessLoad.CaptureProcessRows(own,false,2048,token);await Task.Delay(750,token);var b=ProcessLoad.CaptureProcessRows(own,false,2048,token);
                return b.OrderByDescending(x=>x.Value.Ram).Take(100).Select(x=>{
                    var percent=a.TryGetValue(x.Key,out var previous)?ProcessCpuRate.FromSamples(previous.Cpu,x.Value.Cpu,Stopwatch.GetElapsedTime(previous.Captured,x.Value.Captured),Environment.ProcessorCount):null;
                    return new StudioProcessRow(new string(x.Value.Name.Take(72).Where(c=>!char.IsControl(c)).ToArray()),x.Key.Pid,percent is double cpu?$"{cpu:F1}%":"—",Math.Round(x.Value.Ram/1048576d,1));}).ToArray();},token);
            if(token.IsCancellationRequested||!MayReadProcessList||own!=(ProcessListScope.SelectedIndex==0))return;
            visibleProcessRows=data;FilterMonitorProcesses(this,null);ProcessListStatus.Text=TranslateStudio("До 100 строк по рабочему набору из первых 2048 доступных процессов. CPU приблизительный, от общей мощности логических процессоров.");
        }catch(OperationCanceledException)when(ticket.IsCancellationRequested){}
        catch(Exception ex)when(ex is Win32Exception or InvalidOperationException or NotSupportedException){if(MayReadProcessList)ProcessListStatus.Text=TranslateStudio("Снимок недоступен.");}
        finally{activeProcessCapture=null;ProcessListCapture.IsEnabled=MayReadProcessList;}
    }
    private void FilterMonitorProcesses(object? sender,TextChangedEventArgs? e)
    {
        if(ProcessReferenceTable==null)return;
        string query=ProcessListFilter.Text.Trim();ProcessReferenceTable.ItemsSource=visibleProcessRows.Where(x=>x.Name.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    private void KeepMonitorReading(object sender,RoutedEventArgs e)
    {
        if(!MonitorHistoryPane.IsVisible||safeMode||readOnly||gaming||desktopSessionLocked||WindowState==WindowState.Minimized)return;
        var values=new[]{MonitorCpuValue.Text,MonitorGpuValue.Text,MonitorRamValue.Text,MonitorVramValue.Text};if(values.All(x=>x=="—"))return;
        if(savedMonitorSnapshots.Count>=12)savedMonitorSnapshots.Dequeue();
        savedMonitorSnapshots.Enqueue($"{DateTime.Now:HH:mm:ss}   CPU {values[0]}   ·   GPU {values[1]}   ·   RAM {values[2]}   ·   VRAM {values[3]}");RenderSavedMonitorSnapshots();
    }
    private void ClearMonitorReadings(object sender,RoutedEventArgs e){if(!MonitorHistoryPane.IsVisible)return;savedMonitorSnapshots.Clear();RenderSavedMonitorSnapshots();}
    private void RefreshHistoryCaptureAvailability()
    {
        if(MonitorHistoryPane?.IsVisible!=true)return;
        MonitorKeepReading.IsEnabled=!safeMode&&!readOnly&&!gaming&&!desktopSessionLocked&&WindowState!=WindowState.Minimized&&
            new[]{MonitorCpuValue.Text,MonitorGpuValue.Text,MonitorRamValue.Text,MonitorVramValue.Text}.Any(x=>!string.IsNullOrEmpty(x)&&x!="—");
    }
    private void RenderSavedMonitorSnapshots()
    {
        if(MonitorHistoryPane?.IsVisible!=true)return;
        MonitorHistoryCount.Text=savedMonitorSnapshots.Count==0?TranslateStudio("Нет сохранённых измерений"):TranslateStudio("Снимки этой сессии")+": "+savedMonitorSnapshots.Count+" / 12";
        MonitorSavedRows.ItemsSource=savedMonitorSnapshots.Reverse().ToArray();MonitorClearReadings.IsEnabled=savedMonitorSnapshots.Count!=0;
        RefreshHistoryCaptureAvailability();
    }
}
