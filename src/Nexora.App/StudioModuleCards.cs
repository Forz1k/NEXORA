using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private void LayoutModuleCards()
    {
        bool beside=StudioClientWidth>=1190;
        void Pair(FrameworkElement left,FrameworkElement right,ColumnDefinition column,int parts)
        {
            column.Width=beside ? new GridLength(parts,GridUnitType.Star) : new GridLength(0);
            Grid.SetRow(right,beside ? 0 : 1);
            Grid.SetColumn(right,beside ? 1 : 0);
            left.Margin=new Thickness(0,0,beside ? 6 : 0,10);
            right.Margin=new Thickness(beside ? 6 : 0,0,0,10);
        }
        Pair(CareVolumeCard,CareShortcuts,CareSideColumn,2);
        if(beside)CareSideColumn.Width=new GridLength(1.5,GridUnitType.Star);
        Pair(GamingHeroCard,GameLibraryCard,GameLibraryColumn,5);
        GameCardList.Tag=StudioClientWidth>=1190?3:StudioClientWidth>=850?2:1;
        WorkshopShortcuts.Columns=StudioClientWidth>=900?4:2;ReferenceMenuGrid.Columns=IslandReferenceGrid.Columns=StudioClientWidth>=890?2:1;
        Pair(GameRuleCard,GameRestoreCard,GameRestoreColumn,1);
        Pair(ProfilePreviewCard,ProfileParamCard,ProfileParamColumn,1);
        ProfileReferenceScene.Height=Math.Clamp((StudioClientWidth-Sidebar.Width-96)*(beside?.6667:1)/1.8,170,515);
        Pair(ProfileImportCard,ProfileExportCard,ProfileExportColumn,1);
        CareMetrics.Columns=StudioClientWidth<650?1:3;
        MonitoringCards.Columns=StudioClientWidth>=850 ? 2 : 1;
        MonitorTopTiles.Columns=StudioClientWidth>=1000?4:2;
        ReferenceDockCanvas.Height=Math.Clamp((StudioClientWidth-Sidebar.Width-100)*.36,180,520);
        StudioModeCards.Tag=StudioClientWidth>=1190 ? 3 : StudioClientWidth>=760 ? 2 : 1;
    }

    private void ReviewCareCategories(object sender,RoutedEventArgs e)
    {
        // Navigation only: no scan, consent, deletion, or change to selected categories.
        if (!SystemCarePage.IsVisible || careOptions.Children.Count==0) return;
        SelectCareRoute(30);if(!CareAnalysisPane.IsVisible)return;
        careOptions.BringIntoView();
        if (careOptions.Children[0] is Border {Child: CheckBox option} && option.IsEnabled) option.Focus();
    }

    // Existing visible-only performance timer drives these charts; retain only fresh, valid observations.
    // No interpolation across an unavailable sample, no fabricated seed history or idle subscription.
    private void PaintMonitor(TextBlock text,Polyline line,double? value)
    {
        if(line.Tag is not Queue<double> q) line.Tag=q=new();
        // Fill and line are derived from the exact same bounded observations, including unavailable gaps.
        Polygon area=line==MonitorCpuLine?MonitorCpuArea:line==MonitorRamLine?MonitorRamArea:line==MonitorVramLine?MonitorVramArea:MonitorGpuArea;
        area.Points.Clear();
        line.Points.Clear();
        if(value is not (>=0 and <=100))
        {
            q.Clear(); text.Text="—";RefreshHistoryCaptureAvailability();return;
        }
        text.Text=$"{value:F1} %";RefreshHistoryCaptureAvailability();
        if(q.Count==30) q.Dequeue();
        q.Enqueue(value.Value);
        if(q.Count<2) return;
        int n=0;
        foreach(double observation in q)
            line.Points.Add(new Point(n++*298d/(q.Count-1)+1,40-observation*.38));
        area.Points.Add(new Point(line.Points[0].X,41));
        foreach(Point point in line.Points) area.Points.Add(point);
        area.Points.Add(new Point(line.Points[line.Points.Count-1].X,41));
    }

    private WidgetResourceObservation<SystemCpuCounters?>? monitorCpuStamp;
    private WidgetResourceObservation<(ulong Total, ulong Available)?>? monitorRamStamp;
    private bool monitorGpuPending;
    private long monitorGeneration;
    private long? monitorGpuStamp;
    private async void ObserveMonitorGpu()
    {
        if(monitorGpuPending) return;
        long gen=monitorGeneration;
        monitorGpuPending=true;
        try
        {
            var sample=await ProcessLoad.SharedGpu.Read();
            if(gen!=monitorGeneration || !HardwareMonitorDemand || monitorGpuStamp==sample.Tick) return;
            monitorGpuStamp=sample.Tick;
            PaintMonitor(MonitorGpuValue,MonitorGpuLine,sample.Value.Usage);PaintMonitor(MonitorVramValue,MonitorVramLine,sample.Value.Vram);
        }
        catch(Exception ex) when(ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            if(gen==monitorGeneration){PaintMonitor(MonitorGpuValue,MonitorGpuLine,null);PaintMonitor(MonitorVramValue,MonitorVramLine,null);}
        }
        finally { monitorGpuPending=false; }
    }

    private void PaintMonitorCapacity(double? percent)
    {
        bool valid=percent is >=0 and <=100;
        MonitorDiskValue.Text=valid ? $"{percent:F1} %" : "—";
        MonitorDiskBar.Visibility=valid ? Visibility.Visible : Visibility.Hidden;
        MonitorDiskBar.Value=valid ? percent!.Value : 0;
    }
}
