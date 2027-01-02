using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly UniformGrid reportGrid=new(){Columns=4,Margin=new(0,5,0,6)};
    private readonly List<TextBlock> reportMetricValues=[];
    private readonly List<string> reportMetricLabels=[];
    private readonly TextBlock reportSub=new(){TextWrapping=TextWrapping.Wrap},reportCoverage=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,3,0,9)};
    private readonly StackPanel eventList=new(){Margin=new(0,4,0,4)};
    private readonly TextBlock reportComparisonText=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Border reportComparison=new(){Padding=new(10),Margin=new(0,4,0,6),CornerRadius=new(8)};
    private static TextBlock ReportLabel(string text,double size,string brush,bool bold=false)
    {
        var t=new TextBlock{Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap};
        t.SetResourceReference(TextBlock.ForegroundProperty,brush);return t;
    }
    private void BuildMeasuredReportLayout(StackPanel target)
    {
        reportText.FontSize=20;reportText.FontWeight=FontWeights.SemiBold;reportText.Margin=new(0,5,0,2);
        reportSub.SetResourceReference(TextBlock.ForegroundProperty,"Muted");reportSub.Margin=new(0,0,0,7);
        foreach(var label in new[]{"Средний FPS","Пик за ~1 с","1% Low","Покрытие"}){
            var box=new StackPanel();box.Children.Add(ReportLabel(label,11.5,"Muted",true));
            var v=ReportLabel("",20,"Ink",true);System.Windows.Documents.Typography.SetNumeralAlignment(v,FontNumeralAlignment.Tabular);
            box.Children.Add(v);reportMetricLabels.Add(label);reportMetricValues.Add(v);
            var card=new Border{Child=box,Padding=new(9,7,9,7),Margin=new(0,2,6,2),CornerRadius=new(8)};
            card.SetResourceReference(Border.BackgroundProperty,"Elevated");reportGrid.Children.Add(card);
        }
        // A 760-DIP shell is a two-column surface even if the inner card still exceeds 480 DIP.
        // Changes to the host and the actual content can arrive in either measure/arrange order.
        void Reflow(){double available=reportGrid.ActualWidth;int cols=available<265?1:(StudioClientWidth<900||available<520?2:4);
            if(cols!=reportGrid.Columns)reportGrid.Columns=cols;}
        reportGrid.SizeChanged+=(_,_)=>Reflow();StudioRoot.SizeChanged+=(_,_)=>Reflow();
        chartLabel.FontWeight=FontWeights.SemiBold;chartLabel.Margin=new(0,5,0,0);reportCoverage.FontSize=12;
        reportCoverage.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        var compare=new StackPanel();compare.Children.Add(ReportLabel("Сравнение замеров",13,"Ink",true));compare.Children.Add(reportComparisonText);compare.Children.Add(sameConditions);
        reportComparison.Child=compare;reportComparison.SetResourceReference(Border.BackgroundProperty,"Elevated");
        foreach(var c in new FrameworkElement[]{reportText,reportSub,reportWindowChoice,reportGrid,chartLabel,reportChart,reportCoverage,longDetails,eventList,hardwareReceipt,comparePrevious,reportComparison})target.Children.Add(c);
        InstallGamingInsights(target);
        InstallBenchmarkLab(target);
    }
    private void ResetReportDetails(HubFrameWindow? w)
    {
        reportSub.Visibility=reportComparison.Visibility=reportCoverage.Visibility=Visibility.Collapsed;
        eventList.Children.Clear();eventList.Visibility=reportGrid.Visibility=w==null?Visibility.Collapsed:Visibility.Visible;
    }
    private void FillReportCards(HubFrameWindow w){
        reportMetricValues[0].Text=$"{w.MeanFps:0.#}";reportMetricValues[1].Text=w.Max1s?.ToString("0.#")??"—";
        reportMetricValues[2].Text=w.Low1?.ToString("0.#")??"—";reportMetricValues[3].Text=$"{w.Seconds:0.#} с";
        reportMetricValues[0].ToolTip="Средняя частота вызовов Present по измеренному foreground-участку, не частота показа монитором.";
        reportMetricValues[1].ToolTip="Максимальная частота Present по принятым секундным блокам, не максимум одного кадра.";
        reportMetricValues[2].ToolTip=w.Low1!=null?"1% Low по сырым принятым интервалам.":w.Frames<300?$"Недостаточно кадров: {w.Frames} из 300 принятых интервалов.":"1% Low не подтверждён источником.";
    }
    private void ShowReportEvents(HubFrameWindow w){
        eventList.Children.Add(ReportLabel("События замера",14,"Ink",true));
        if(w.Marks==null)eventList.Children.Add(ReportLabel("В этой записи время событий недоступно.",12,"Muted"));
        else if(w.Marks.Length==0)eventList.Children.Add(ReportLabel("В измеренных интервалах пороги не превышены.",12,"Muted"));
        else foreach(var point in w.Marks){
            var names=new List<string>();
            if(point.Kind.HasFlag(FrameIncident.SlowBegan))names.Add("Устойчивая просадка");
            if(point.Kind.HasFlag(FrameIncident.SlowEnded))names.Add("Кадровый ритм восстановился");
            if(point.Kind.HasFlag(FrameIncident.HitchCluster))names.Add("Повторяющиеся длинные интервалы");
            var r=ReportLabel($"+{point.AtMs/1000d:0.0} с    {string.Join(" · ",names)}",12.5,"Ink");r.Margin=new(0,3,0,0);eventList.Children.Add(r);
        }
        if(w.SlowRuns+w.RepeatedHitches>0)eventList.Children.Add(ReportLabel($"Подтверждённых просадок: {w.SlowRuns} · {w.SlowSeconds:0.#} с; групп длинных интервалов: {w.RepeatedHitches}. Причина по этим данным не установлена.",12,"Muted"));
    }
    private void DrawFrameHistory(HubFrameWindow? w)
    {
        reportChart.Children.Clear();var trend=w?.Trend??[];reportChart.Visibility=trend.Length>0?Visibility.Visible:Visibility.Collapsed;chartLabel.Visibility=reportChart.Visibility;
        if(trend.Length==0||reportChart.ActualWidth<108)return;
        chartLabel.Text="Время между Present · мс/кадр";
        const double left=44,top=8,h=79;double wide=reportChart.ActualWidth-left-32;
        double max=trend.Max(p=>p.MeanMs),end=trend[^1].EndMs;
        void TextAt(double x,double y,string s){var label=ReportLabel(s,10.5,"Muted");Canvas.SetLeft(label,x);Canvas.SetTop(label,y);reportChart.Children.Add(label);}
        foreach(var frac in new[]{0d,.5,1d}){
            double y=top+h*(1-frac);var rule=new Line{X1=left,Y1=y,X2=left+wide,Y2=y,StrokeThickness=1};rule.SetResourceReference(Shape.StrokeProperty,"Divider");
            reportChart.Children.Add(rule);TextAt(0,y-6,$"{max*frac:0.#}");TextAt(left+wide*frac-(frac==0?0:12),top+h+6,$"{end*frac/1000:0.#} с");
        }
        // Real source-relative offsets only. A missing window stays a hole, not an interpolated line.
        double px=Math.Max(1,Math.Min(12,wide*700/end));
        foreach(var point in trend){
            var bar=new Rectangle{Width=px,Height=Math.Max(1,h*point.MeanMs/max),RadiusX=1.5,RadiusY=1.5,
                ToolTip=$"+{point.EndMs/1000d:0.#} с · {point.MeanMs:0.##} мс/кадр"};
            bar.SetResourceReference(Shape.FillProperty,"Accent");
            Canvas.SetLeft(bar,left+Math.Clamp(wide*point.EndMs/end-px,0,wide-px));Canvas.SetTop(bar,top+h-bar.Height);reportChart.Children.Add(bar);
        }
        reportChart.ToolTip="Каждый столбец — среднее в измеренном блоке около одной секунды. Это не время вывода дисплея.";
    }
}
