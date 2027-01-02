using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly Dictionary<Guid,List<HubFrameWindow>> measuredWindows=new();
    private HubFrameReport[] storedWindows=[];
    private bool reportDamaged;
    private readonly TextBlock reportText=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,6)};
    private readonly Canvas reportChart=new(){Height=124,ClipToBounds=true,Margin=new(0,6,0,4)};
    private readonly ComboBox reportWindowChoice=new(){MinWidth=150,HorizontalAlignment=HorizontalAlignment.Left};
    private readonly TextBlock chartLabel=new(){TextWrapping=TextWrapping.Wrap};
    private readonly List<GameScopeReceipt> pendingScopes=[];
    private GameScopeReceipt[] scopeReceipts=[];
    private (Guid,Guid)? comparedPair;
    private readonly CheckBox sameConditions=new(){Content="Подтверждаю одинаковые сцену, сборку игры, настройки, железо и драйвер в обеих сессиях."};
    private void SyncComparisonReceipts(HubRecord[] rows){
        try{scopeReceipts=GameLibrary.SyncComparisonScopes(rows,pendingScopes);pendingScopes.Clear();}
        catch(Exception ex) when(HubError(ex)){scopeReceipts=[];log.Write("gaming_compare_index_unavailable");}
    }
    private readonly CheckBox comparePrevious=new(){Content="Сравнить измеренные окна с прошлой сессией той же игры"};
    private readonly Expander reportDetails=new(){Header="Подробная статистика и локальная диагностика",Margin=new(0,6,0,6)};
    private bool loadingReport;
    private void InstallSessionReport(StackPanel parent)
    {
        try{if(CanEditGames)scopeReceipts=GameLibrary.LoadComparisonScopes();}
        catch(Exception ex) when(HubError(ex)){scopeReceipts=[];}
        var controls=new StackPanel();
        BuildMeasuredReportLayout(controls);
        var section=reportDetails;section.Content=controls;
        parent.Children.Add(section);
        hubPast.SelectionChanged+=(_,_)=>RefreshSessionReport();
        sameConditions.Click+=(_,_)=>RefreshSessionReport(false);
        comparePrevious.Click+=(_,_)=>RefreshSessionReport(false);
        reportWindowChoice.SelectionChanged+=(_,_)=>{if(!loadingReport)RefreshSessionReport(false);};
        reportChart.SizeChanged+=(_,_)=>DrawFrameHistory(SelectedWindow);
        section.Expanded+=(_,_)=>RefreshSessionReport();
        if(CanEditGames)try{storedWindows=GameLibrary.LoadFrameReports();}
        catch(Exception e) when(HubError(e)){reportDamaged=true;}
        RefreshSessionReport();
    }
    private void VerifyMeasuredReportForSmoke(string output)
    {
        if(Environment.GetEnvironmentVariable("NEXORA_GAMING_REPORT_SCREENSHOT")!="1")return;
        if(!safeMode || CanEditGames || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA" ||
           Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
           Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push" ||
           Environment.GetEnvironmentVariable("GITHUB_REF") is not ("refs/heads/feature/gaming-hub-v3-measured-reports" or "refs/heads/feature/gaming-hub-v5-live-alerts" or "refs/heads/feature/gaming-hub-v6-guarded-capture" or "refs/heads/feature/gaming-hub-v9-profile-insights"))
            throw new InvalidOperationException("Isolated report smoke only");
        var temp=Environment.GetEnvironmentVariable("RUNNER_TEMP")??throw new InvalidOperationException();
        var source=new GameLibraryStore(Path.Combine(temp,"nx-gh-measured-report"));var before=savedHub;var prior=storedWindows;
        var stages=new List<string>();
        void Stage(string step){
            stages.Add(step);
            File.WriteAllText(Path.Combine(output,"gaming-measured-stages.json"),System.Text.Json.JsonSerializer.Serialize(new{schema=1,stages,
                own_window=new{width=ActualWidth,height=ActualHeight,client_width=StudioClientWidth,grid_width=reportGrid.ActualWidth,
                    columns=reportGrid.Columns,chart_width=reportChart.ActualWidth,chart_visible=reportChart.IsVisible,chart_nodes=reportChart.Children.Count,
                    values=reportMetricValues.Count,selected_window=reportWindowChoice.SelectedIndex,events=eventList.Children.Count,
                    exposed_actions=hubActions.Count(b=>b.IsEnabled)},history_rows=savedHub.Length,report_rows=storedWindows.Length}));
        }
        try{
            Stage("read-session-source");savedHub=source.LoadHubHistory();Stage("read-frame-source");storedWindows=source.LoadFrameReports();Stage("validate-closed-source");
            if(savedHub.Length!=1 || storedWindows.Length!=1 || savedHub[0].Game!="Стенд DirectX 11 · WARP" ||
               storedWindows[0].Session!=savedHub[0].Id || storedWindows[0].Windows.Length!=1 || storedWindows[0].Windows[0].Frames<100)
                throw new InvalidDataException("Owned report evidence mismatch");
            Stage("open-selected-real-report");RenderHubHistory();hubPast.SelectedIndex=0;reportDetails.IsExpanded=true;RefreshSessionReport();UpdateLayout();
            PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset+reportDetails.TranslatePoint(new Point(),PageScroll).Y-8);UpdateLayout();
            DrawFrameHistory(SelectedWindow);
            Stage("verify-real-scene");if(!reportChart.IsVisible || reportChart.Children.Count<1 || !reportText.Text.Contains("Стенд DirectX 11") ||
               !reportMetricLabels.Contains("1% Low") || hubActions.Any(b=>b.IsEnabled))throw new InvalidOperationException("Measured report UI missing or unsafe");
            Stage("verify-measured-cards");if(reportMetricValues.Count!=4||reportMetricValues[0].Text!=SelectedWindow!.MeanFps.ToString("0.#")||eventList.Children.Count==0)
                throw new InvalidOperationException("Real metric cards, chart or event list missing");
            var oldWidth=Width;var oldHeight=Height;bool dark=DarkTheme.IsChecked==true;
            void Shot(string filename){UpdateLayout();PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset+reportDetails.TranslatePoint(new Point(),PageScroll).Y-8);UpdateLayout();DrawFrameHistory(SelectedWindow);CaptureWindow(Path.Combine(output,filename));}
            try{Stage("capture-light");LightTheme.IsChecked=true;Shot("smoke-gaming-measured-report.png");Stage("capture-dark");DarkTheme.IsChecked=true;Shot("smoke-gaming-measured-dark.png");
                Stage("capture-compact");Width=760;Height=620;Shot("smoke-gaming-measured-compact.png");Stage("verify-760x620");
                if(Math.Abs(ActualWidth-760)>1||Math.Abs(ActualHeight-620)>1||reportGrid.Columns>2||reportGrid.ActualWidth<=0||reportChart.ActualWidth<=108)throw new InvalidOperationException("Compact measured layout unavailable");
            }finally{Width=oldWidth;Height=oldHeight;if(dark)DarkTheme.IsChecked=true;else LightTheme.IsChecked=true;UpdateLayout();}
            if(Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/feature/gaming-hub-v9-profile-insights"){
                Stage("review-selected-local-insight");
                bool was=insightPanel.IsExpanded;try{
                    insightPanel.IsExpanded=true;RefreshGamingInsight(SelectedReport);UpdateLayout();
                    if(SelectedWindow is not {} actual || draftInsight.IsEnabled || !insightEvidence.IsVisible ||
                       !insightEvidence.Text.Contains($"{actual.Frames} интервалов") || !insightEvidence.Text.Contains("не доказывают") ||
                       AuroraProposalInput.Text.Length!=0)throw new InvalidDataException("Unsafe or unrelated insight");
                    draftInsight.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(!GamingPage.IsVisible||AuroraProposalInput.Text.Length!=0)throw new InvalidOperationException("Safe smoke must never stage or send a draft");
                    PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset+insightEvidence.TranslatePoint(new Point(),PageScroll).Y-35);UpdateLayout();
                    double y=insightEvidence.TranslatePoint(new Point(),PageScroll).Y;
                    if(y<0||y+insightEvidence.ActualHeight>PageScroll.ActualHeight)throw new InvalidOperationException("Insight text clipped");
                    CaptureWindow(Path.Combine(output,"smoke-gaming-reviewed-insight.png"));
                }finally{insightPanel.IsExpanded=was;}
            }
            Stage("write-real-export");File.WriteAllText(Path.Combine(output,"gaming-measured-report.json"),FormatHubExport(false));Stage("report-complete");
        }finally{reportDetails.IsExpanded=false;savedHub=before;storedWindows=prior;RenderHubHistory();RefreshSessionReport();}
    }

    private HubRecord? SelectedReport=>hubPast.SelectedIndex is var i && i>=0 && i<savedHub.Length?savedHub[i]:null;
    private HubFrameWindow? SelectedWindow {
        get{var row=storedWindows.FirstOrDefault(x=>x.Session==SelectedReport?.Id);
            int i=reportWindowChoice.SelectedIndex;return row!=null && i>=0 && i<row.Windows.Length?row.Windows[i]:null;}
    }
    // Called only for a complete recognized provider window; this is intentionally not an automatic background capture.
    partial void OnHubMeasuredWindow(Guid session,GameProcessGeneration generation,PresentMonFrameSummary summary)
    {
        if(!CanEditGames||hubHistoryDamaged||reportDamaged||!activeHub.Any(x=>x.Id==session&&x.Generation==generation&&x.MatchedExecutable!=null))return;
        if(!measuredWindows.TryGetValue(session,out var list))measuredWindows[session]=list=[];
        try{list.Insert(0,HubFrameAnalysis.From(summary,DateTimeOffset.UtcNow));}
        catch(InvalidDataException){return;}
        if(list.Count>HubFrameAnalysis.PerSession)list.RemoveRange(HubFrameAnalysis.PerSession,list.Count-HubFrameAnalysis.PerSession);
    }
    private void RetainWindows(IEnumerable<Guid> live)
    {
        RetainLong(live);
        var keep=live.Concat(unsavedHub.Select(s=>s.Id)).Concat(savedHub.Select(s=>s.Id)).ToHashSet();
        foreach(var id in measuredWindows.Keys.Where(i=>!keep.Contains(i)).ToArray())measuredWindows.Remove(id);
    }
    private long nextWindowWrite;
    private void TryFlushSavedWindows(bool prune)
    {
        if((!prune && (measuredWindows.Count==0 || Environment.TickCount64<nextWindowWrite))||reportDamaged)return;
        nextWindowWrite=Environment.TickCount64+25000;
        try{FlushSavedWindows(savedHub,prune);RefreshSessionReport();}
        catch(Exception e) when(HubError(e)){hubNotice.Text="Сессия учтена. Сохранение её кадровых замеров не подтверждено.";}
    }
    private void FlushSavedWindows(HubRecord[] confirmed,bool prune)
    {
        if(reportDamaged||(!prune && measuredWindows.Count==0))return;
        var ids=confirmed.Select(r=>r.Id).ToHashSet();
        var ready=measuredWindows.Where(x=>ids.Contains(x.Key)&&x.Value.Count>0).Select(x=>new HubFrameReport(x.Key,x.Value.ToArray())).ToArray();
        if(ready.Length==0 && (!prune||storedWindows.All(x=>ids.Contains(x.Session))))return;
        var recent=ready.Concat(GameLibrary.LoadFrameReports()).Where(x=>ids.Contains(x.Session))
            .DistinctBy(x=>x.Session).OrderByDescending(x=>x.Windows.Max(w=>w.EndUtc)).Take(GameLibraryData.HistoryLimit).ToArray();
        storedWindows=GameLibrary.SaveFrameReports(recent);
        foreach(var r in ready)measuredWindows.Remove(r.Session);
    }
    private void RemoveFrameHistory(Guid? target)
    {
        if(reportDamaged)throw new InvalidDataException("report history unavailable");
        var current=GameLibrary.LoadFrameReports();
        if(target==null){if(current.Length!=0)storedWindows=GameLibrary.SaveFrameReports([]);else storedWindows=[];measuredWindows.Clear();}
        else{storedWindows=GameLibrary.SaveFrameReports(current.Where(x=>x.Session!=target.Value).ToArray());measuredWindows.Remove(target.Value);}
    }
    private string FormatHubExport(bool csv)
    {
        var ids=savedHub.Select(s=>s.Id).ToHashSet();
        var reports=storedWindows.Where(x=>ids.Contains(x.Session)).ToDictionary(x=>x.Session);
        if(!csv)return System.Text.Json.JsonSerializer.Serialize(new{schema=3,kind="nexora_observed_game_sessions",
            fps_scope="Only retained measured foreground application-present windows; no whole-session or displayed FPS.",
            sessions=savedHub,profile_frames_scope="One measured foreground-only profile lease per ID; separate from 30s windows, no combination or whole-game FPS.",profile_frames=savedLong.Where(r=>ids.Contains(r.Session)).Select(r=>new{session=r.Session,stop=r.End.ToString(),observed_prefix=r.ObservedPrefix,frames=r.Frames,excluded=r.Excluded,covered_seconds=r.Seconds,mean_present_fps=r.Mean,low_1_present_fps=r.Low1,low_01_present_fps=r.Low01,peak_meter_fps=r.MaxWindow,meter_windows=r.MeterWindows}),machine_scope="System-wide CPU and RAM; device-wide NVIDIA ordinal 0, not game process usage. Sampled seconds join adjacent fresh reads only.",
            machine_metrics=hardwareSaved.Where(x=>ids.Contains(x.Session)).Select(x=>new{session=x.Session,board_capacity_mib=x.BoardCapacityMiB,high_vram_samples=x.HighVramSamples,high_vram_sampled_seconds=x.HighVramSampledSeconds,metrics=x.Metrics.Select(m=>new{metric=m.Sensor.ToString(),samples=m.Samples,min=m.Minimum,max=m.Maximum,sampled_seconds=m.SampledSeconds})}).ToArray(),measured_windows=reports.Values.ToArray(),
            measured_event_offsets=reports.Values.SelectMany(r=>r.Windows.Where(w=>w.Marks!=null).Select(w=>new{session=r.Session,window=w.Key,events=w.Marks!.Select(e=>new{milliseconds=e.AtMs,kind=e.Kind.ToString()}).ToArray()})).ToArray()},new System.Text.Json.JsonSerializerOptions{WriteIndented=true});
        string head="game,start_utc,observed_span_seconds,sampled_foreground_seconds,end,window_count,measured_seconds,measured_present_fps,system_peak_cpu_percent,system_peak_ram_used_mib,nvml0_peak_gpu_percent,nvml0_peak_temp_c,nvml0_peak_clock_mhz,nvml0_peak_board_watts,nvml0_peak_vram_used_mib,profile_frames,profile_covered_seconds,profile_mean_present_fps,profile_low_1,profile_low_01,profile_peak_meter_fps,profile_excluded_intervals,profile_stop,profile_prefix";
        return head+"\r\n"+string.Join("\r\n",savedHub.Select(s=>{
            string prefix=string.Create(CultureInfo.InvariantCulture,$"{Quote(s.Game)},{s.StartUtc:O},{s.ElapsedSeconds},{s.ForegroundSeconds},{s.End},");
            var machine=hardwareSaved.FirstOrDefault(x=>x.Session==s.Id);
            var device=","+string.Join(",",Enum.GetValues<HubSensor>().Select(k=>machine?.Metrics.FirstOrDefault(m=>m.Sensor==k)?.Maximum.ToString("0.######",CultureInfo.InvariantCulture)??""));
            var profile=","+LongFrameReceipt.Csv(savedLong.FirstOrDefault(r=>r.Session==s.Id));
            if(!reports.TryGetValue(s.Id,out var r))return prefix+"0,,"+device+profile;
            var(mean,seconds)=HubFrameAnalysis.Weighted(r.Windows);
            return prefix+string.Create(CultureInfo.InvariantCulture,$"{r.Windows.Length},{seconds:0.######},{mean:0.######}")+device+profile;
        }));
    }
    private void RefreshSessionReport(bool fills=true)
    {
        if(loadingReport)return;loadingReport=true;
        try{
            var entry=SelectedReport;ShowLong(entry?.Id);RefreshGamingInsight(entry);
            var windows=storedWindows.FirstOrDefault(x=>x.Session==entry?.Id)?.Windows??[];
            if(fills){
                reportWindowChoice.ItemsSource=windows.Select(x=>"Замер · "+x.EndUtc.ToLocalTime().ToString("HH:mm:ss")+" · "+x.Seconds.ToString("0.#")+" с").ToArray();
                reportWindowChoice.SelectedIndex=windows.Length>0?0:-1;
            }
            reportWindowChoice.Visibility=comparePrevious.Visibility=windows.Length>0?Visibility.Visible:Visibility.Collapsed;
            var w=SelectedWindow;ShowMachineReceipt(entry?.Id);ResetReportDetails(w);DrawFrameHistory(w);
            if(reportDamaged){reportText.Text="Файл измерений недоступен. Исходные данные не изменены.";return;}
            if(entry==null){reportText.Text="Выбери завершённую сессию в истории.";return;}
            var duration=TimeSpan.FromSeconds(entry.ElapsedSeconds);
            string details=$"{entry.StartUtc.ToLocalTime():dd.MM · HH:mm}   ·   {duration:g} между наблюдениями   ·   {TimeSpan.FromSeconds(entry.ForegroundSeconds):g} в фокусе по выборке";
            reportText.Text=entry.Game;reportSub.Text=details;
            reportSub.Visibility=Visibility.Visible;
            if(w==null){var longOnly=savedLong.FirstOrDefault(r=>r.Session==entry.Id);if(longOnly!=null)UseLongMetricCards(longOnly);reportCoverage.Text=longOnly!=null?"Отдельных 30-секундных окон нет; ниже показан длинный замер.":"Сохранённых измерений кадров нет. FPS и стабильность оценить нельзя.";reportCoverage.Visibility=Visibility.Visible;return;}
            var(allFps,total)=HubFrameAnalysis.Weighted(windows);
            FillReportCards(w);
            reportCoverage.Text=$"Принято {w.Frames} интервалов, исключено {w.Excluded}. {windows.Length} зам. · {total:0.#} с суммарно · {allFps:0.#} Present FPS только за измеренные интервалы. "+
                (w.Low01 is {} lower?$"0,1% Low: {lower:0.#} FPS.":w.Frames<5000?$"0,1% Low: недостаточно кадров ({w.Frames} из 5000 принятых интервалов).":"0,1% Low не подтверждён источником.");
            reportCoverage.Visibility=Visibility.Visible;
            ShowReportEvents(w);
            if(comparePrevious.IsChecked==true){
                var scope=scopeReceipts.FirstOrDefault(r=>r.Session==entry.Id)?.Scope;
                var earlier=scope==null?null:savedHub.Where(r=>r.Id!=entry.Id&&r.StartUtc<entry.StartUtc&&scopeReceipts.Any(k=>k.Session==r.Id&&k.Scope==scope))
                    .OrderByDescending(r=>r.StartUtc).FirstOrDefault(r=>storedWindows.Any(x=>x.Session==r.Id));
                var current=storedWindows.FirstOrDefault(r=>r.Session==entry.Id);
                var other=storedWindows.FirstOrDefault(r=>r.Session==earlier?.Id);
                var pair=(entry.Id,earlier?.Id??Guid.Empty);if(comparedPair!=pair){sameConditions.IsChecked=false;comparedPair=pair;}
                sameConditions.Visibility=earlier==null?Visibility.Collapsed:Visibility.Visible;
                reportComparison.Visibility=Visibility.Visible;
                if(current==null||earlier==null||other==null)reportComparisonText.Text="Нет предыдущих измерений с подтверждённой локальной меткой профиля. Одинаковое название игры не подтверждает сопоставимость.";
                else{
                    var(fps,seconds)=HubFrameAnalysis.Weighted(other.Windows);
                    var cmp=GamingSessionComparison.Compare(entry,earlier,scopeReceipts,current,other,sameConditions.IsChecked==true);
                    reportComparisonText.Text=$"Сейчас: {allFps:0.#} Present FPS за {total:0.#} с\nРанее ({earlier.StartUtc.ToLocalTime():dd.MM HH:mm}): {fps:0.#} FPS за {seconds:0.#} с\n"+
                        (cmp!=null?$"Разница измеренных окон: {cmp.DifferencePct:+0.#;-0.#;0}%. Это наблюдение, не доказательство ускорения.":
                            "Процент не показан: нужны совпадающие условия и сопоставимое покрытие измерений.");
                }
            }else{sameConditions.IsChecked=false;comparedPair=null;}
        }finally{loadingReport=false; RefreshBenchmarkLab();}
    }
}
