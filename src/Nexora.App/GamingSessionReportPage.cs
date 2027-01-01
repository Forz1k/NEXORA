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
    private readonly Canvas reportChart=new(){Height=92,ClipToBounds=true,Margin=new(0,6,0,4)};
    private readonly ComboBox reportWindowChoice=new(){MinWidth=150,HorizontalAlignment=HorizontalAlignment.Left};
    private readonly TextBlock chartLabel=new(){TextWrapping=TextWrapping.Wrap};
    private readonly CheckBox comparePrevious=new(){Content="Сравнить измеренные окна с прошлой сессией той же игры"};
    private readonly Expander reportDetails=new(){Header="Подробная статистика и локальная диагностика",Margin=new(0,6,0,6)};
    private bool loadingReport;
    private void InstallSessionReport(StackPanel parent)
    {
        var controls=new StackPanel();
        foreach(var c in new FrameworkElement[]{reportText,reportWindowChoice,chartLabel,reportChart,comparePrevious})controls.Children.Add(c);
        var section=reportDetails;section.Content=controls;
        parent.Children.Add(section);
        hubPast.SelectionChanged+=(_,_)=>RefreshSessionReport();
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
           Environment.GetEnvironmentVariable("GITHUB_REF") is not ("refs/heads/feature/gaming-hub-v3-measured-reports" or "refs/heads/feature/gaming-hub-v5-live-alerts"))
            throw new InvalidOperationException("Isolated report smoke only");
        var temp=Environment.GetEnvironmentVariable("RUNNER_TEMP")??throw new InvalidOperationException();
        var source=new GameLibraryStore(Path.Combine(temp,"nx-gh-measured-report"));var before=savedHub;var prior=storedWindows;
        try{
            savedHub=source.LoadHubHistory();storedWindows=source.LoadFrameReports();
            if(savedHub.Length!=1 || storedWindows.Length!=1 || savedHub[0].Game!="Стенд DirectX 11 · WARP" ||
               storedWindows[0].Session!=savedHub[0].Id || storedWindows[0].Windows.Length!=1 || storedWindows[0].Windows[0].Frames<100)
                throw new InvalidDataException("Owned report evidence mismatch");
            RenderHubHistory();hubPast.SelectedIndex=0;reportDetails.IsExpanded=true;RefreshSessionReport();UpdateLayout();
            PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset+reportDetails.TranslatePoint(new Point(),PageScroll).Y-8);UpdateLayout();
            DrawFrameHistory(SelectedWindow);
            if(!reportChart.IsVisible || reportChart.Children.Count<1 || !reportText.Text.Contains("Стенд DirectX 11") ||
               !reportText.Text.Contains("1% Low") || hubActions.Any(b=>b.IsEnabled))throw new InvalidOperationException("Measured report UI missing or unsafe");
            CaptureWindow(Path.Combine(output,"smoke-gaming-measured-report.png"));
            File.WriteAllText(Path.Combine(output,"gaming-measured-report.json"),FormatHubExport(false));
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
        if(!csv)return System.Text.Json.JsonSerializer.Serialize(new{schema=2,kind="nexora_observed_game_sessions",
            fps_scope="Only retained measured foreground application-present windows; no whole-session or displayed FPS.",
            sessions=savedHub,measured_windows=reports.Values.ToArray()},new System.Text.Json.JsonSerializerOptions{WriteIndented=true});
        string head="game,start_utc,observed_span_seconds,sampled_foreground_seconds,end,window_count,measured_seconds,measured_present_fps";
        return head+"\r\n"+string.Join("\r\n",savedHub.Select(s=>{
            string prefix=string.Create(CultureInfo.InvariantCulture,$"{Quote(s.Game)},{s.StartUtc:O},{s.ElapsedSeconds},{s.ForegroundSeconds},{s.End},");
            if(!reports.TryGetValue(s.Id,out var r))return prefix+"0,,";
            var(mean,seconds)=HubFrameAnalysis.Weighted(r.Windows);
            return prefix+string.Create(CultureInfo.InvariantCulture,$"{r.Windows.Length},{seconds:0.######},{mean:0.######}");
        }));
    }
    private void RefreshSessionReport(bool fills=true)
    {
        if(loadingReport)return;loadingReport=true;
        try{
            var entry=SelectedReport;
            var windows=storedWindows.FirstOrDefault(x=>x.Session==entry?.Id)?.Windows??[];
            if(fills){
                reportWindowChoice.ItemsSource=windows.Select(x=>"Замер · "+x.EndUtc.ToLocalTime().ToString("HH:mm:ss")+" · "+x.Seconds.ToString("0.#")+" с").ToArray();
                reportWindowChoice.SelectedIndex=windows.Length>0?0:-1;
            }
            reportWindowChoice.Visibility=comparePrevious.Visibility=windows.Length>0?Visibility.Visible:Visibility.Collapsed;
            var w=SelectedWindow;DrawFrameHistory(w);
            if(reportDamaged){reportText.Text="Файл измерений недоступен. Исходные данные не изменены.";return;}
            if(entry==null){reportText.Text="Выбери завершённую сессию в истории.";return;}
            var duration=TimeSpan.FromSeconds(entry.ElapsedSeconds);
            string baseText=entry.Game+" · "+duration.ToString("g")+" между наблюдениями. Время в фокусе по выборке: "+TimeSpan.FromSeconds(entry.ForegroundSeconds).ToString("g")+".";
            if(w==null){reportText.Text=baseText+"\nДля этой сессии нет сохранённых замеров кадров. Вывод о FPS или стабильности невозможен.";return;}
            var(allFps,total)=HubFrameAnalysis.Weighted(windows);
            string metric(double? v)=>v?.ToString("0.#",CultureInfo.CurrentCulture)??"Недоступно";
            string text=baseText+$"\n{windows.Length} сохр. замер(а), {total:0.#} с принятых интервалов. Среднее только по этим кадрам: {allFps:0.#} FPS.";
            text+=$"\nВыбранный замер: {w.MeanFps:0.#} FPS в среднем, максимум на секундном окне: {metric(w.Max1s)}, 1% Low: {metric(w.Low1)}, 0,1% Low: {metric(w.Low01)}. Принято {w.Frames} интервалов, исключено {w.Excluded}.";
            text+=$"\nЛокальная диагностика: устойчивых замедлений {w.SlowRuns} ({w.SlowSeconds:0.#} с), групп длинных кадров {w.RepeatedHitches}.";
            if(w.SlowRuns+w.RepeatedHitches>0)text+=" Проверь, повторяется ли это в той же сцене. Без сопоставимых датчиков причины установить нельзя.";
            else text+=" В выбранном окне пороги не превышены. Это не оценка всей игры.";
            if(comparePrevious.IsChecked==true){
                var previous=savedHub.Where(x=>x.Id!=entry.Id&&x.StartUtc<entry.StartUtc&&string.Equals(x.Game,entry.Game,StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x=>x.StartUtc).Select(x=>storedWindows.FirstOrDefault(v=>v.Session==x.Id)).FirstOrDefault(x=>x!=null);
                if(previous==null)text+="\nПредыдущего замера с тем же названием игры нет.";
                else{var(fps,seconds)=HubFrameAnalysis.Weighted(previous.Windows);text+=$"\nПрошлые измеренные окна с тем же названием: {fps:0.#} FPS за {seconds:0.#} с; выбранная сессия: {allFps:0.#} FPS за {total:0.#} с. Сцены и настройки могли отличаться.";}
            }
            reportText.Text=text;
        }finally{loadingReport=false;}
    }
    private void DrawFrameHistory(HubFrameWindow? w)
    {
        reportChart.Children.Clear();var trend=w?.Trend??[];reportChart.Visibility=trend.Length>0?Visibility.Visible:Visibility.Collapsed;
        chartLabel.Visibility=reportChart.Visibility;
        if(trend.Length==0 || reportChart.ActualWidth<20)return;
        double max=trend.Max(p=>p.MeanMs),end=trend[^1].EndMs,wide=reportChart.ActualWidth-8;
        chartLabel.Text=$"Время кадра · среднее в измеренных блоках ~1 с · шкала 0–{max:0.#} мс";
        // Separate bars intentionally avoid drawing a line across missing / Alt+Tab intervals.
        foreach(var point in trend){
            var rect=new System.Windows.Shapes.Rectangle{Width=Math.Clamp(wide*700/end,2,12),Height=Math.Max(1,80*point.MeanMs/max),
                ToolTip=$"{point.EndMs/1000d:0.#} с: {point.MeanMs:0.##} мс/кадр"};
            rect.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Accent");
            Canvas.SetLeft(rect,Math.Clamp((point.EndMs/end)*wide,0,Math.Max(0,wide-rect.Width)));Canvas.SetTop(rect,84-rect.Height);reportChart.Children.Add(rect);
        }
    }
}
