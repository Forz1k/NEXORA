using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow{
    // Embedded synthetic fixture only; the fixed ordinary provider has already gone away. No route changes user permissions.
    private void ProveMeasuredLongPage(string output,HubRecord verified,ProfileWindowResult real){
        if(!systemReferencesIsolated||CanEditGames||IsHitTestVisible||ShowActivated||Environment.GetEnvironmentVariable("NEXORA_GAMING_PROFILE_ARM")!="history"||
           Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/feature/gaming-hub-v11-hardware-and-reports"||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
           !real.Quiet||real.Totals==null||verified.End!=HubEnd.NoLongerRunning||verified.Game!="Synthetic DXGI E10"||
           keepProfileFrames.IsChecked==true||keepProfileFrames.IsEnabled||CaptureLongPreference()!=Guid.Empty)
            throw new InvalidDataException("long-proof-scope");
        var r=LongFrameReceipt.From(verified.Id,real.Totals,real.Status)??throw new InvalidDataException("long-proof-no-valid-window");
        var store=new GameLibraryStore(output);store.SaveHubHistory([verified]);store.ReconcileLongFrames([r],[verified]);
        var oldHistory=savedHub;var oldRows=savedLong;var priorWidth=Width;var priorHeight=Height;
        try{
            var reopened=new GameLibraryStore(output);savedHub=reopened.LoadHubHistory();savedLong=reopened.ReadLongFrames();
            if(savedHub.Length!=1||savedHub[0]!=verified||savedLong.Length!=1||savedLong[0]!=r)throw new InvalidDataException("long-proof-reopen");
            GamingNav.IsChecked=true;hubSection.IsExpanded=true;RenderHubHistory();hubPast.SelectedIndex=0;
            reportDetails.IsExpanded=true;RefreshSessionReport();
            void Shot(string file){
                UpdateLayout();PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset+reportDetails.TranslatePoint(new Point(),PageScroll).Y-8);UpdateLayout();
                double y=longDetails.TranslatePoint(new Point(),PageScroll).Y;
                if(!longDetails.IsVisible||!reportGrid.IsVisible||reportMetricValues[0].Text!=r.Mean.ToString("0.#")||
                    !longDetails.Text.Contains("Не среднее за всю сессию")||y<0||y+longDetails.ActualHeight>PageScroll.ActualHeight||
                    hubActions.Any(x=>x.IsEnabled))throw new InvalidDataException("long-proof-render");
                CaptureWindow(Path.Combine(output,file));
            }
            DarkTheme.IsChecked=true;Shot("long-report-dark.png");LightTheme.IsChecked=true;Width=760;Height=620;Shot("long-report-light.png");
            File.WriteAllText(Path.Combine(output,"long-report.json"),FormatHubExport(false));File.WriteAllText(Path.Combine(output,"long-report.csv"),FormatHubExport(true));
            reopened.ReconcileLongFrames([],[],[verified]);reopened.SaveHubHistory([]);
            if(new GameLibraryStore(output).ReadLongFrames().Length!=0)throw new InvalidDataException("long-proof-clear");
            File.WriteAllText(Path.Combine(output,"long-reopen.json"),JsonSerializer.Serialize(new{kind="actual hosted own WARP external PresentMon; early completed prefix, not full lease or game",
                fresh_store_equal=true,cleared=true,ui_user_capture_disabled=true,real_session_ended=true,complete_source_coverage=r.Seconds,
                source_frames=r.Frames,source_low1=r.Low1,source_low01=r.Low01,source_mean=r.Mean,source_peak=r.MaxWindow,
                left_private_job_closed=real.Quiet,termination=real.Status,real_window_width=ActualWidth,real_window_height=ActualHeight}));
        }finally{Width=priorWidth;Height=priorHeight;savedLong=oldRows;savedHub=oldHistory;reportDetails.IsExpanded=false;RenderHubHistory();RefreshSessionReport();}
    }
}
