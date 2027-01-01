using System.Globalization;
namespace Nexora.Core;

// A bounded read-only interpretation of selected local receipts. No identifiers, user/game text,
// endpoint, process, clock, title or settings. The DTO neither owns nor starts any provider.
internal sealed record GamingInsight(int Windows,long Frames,double Seconds,double? PresentFps,int? SustainedDrops,
    double? DropSeconds,int? HitchClusters,double? BoardPressureSeconds,double? BoardCapacityMiB,bool QuietObserved)
{
    internal static GamingInsight? From(Guid session,HubFrameReport? report,MachineSummary? machine)
    {
        if(session==Guid.Empty)return null;
        HubFrameWindow[] a=report?.Session==session && report.Windows is {Length:>0 and <=HubFrameAnalysis.PerSession} ws &&
            ws.All(HubFrameAnalysis.Valid) && ws.Select(w=>w.Key).Distinct().Count()==ws.Length?ws:[];
        var m=machine?.Session==session && MachineCapture.Valid(machine)?machine:null;
        var v=m?.Metrics.FirstOrDefault(x=>x.Sensor==HubSensor.VramUsedMiB);
        bool pressure=v!=null && m!.BoardCapacityMiB is {} cap && m.HighVramSampledSeconds>=12 &&
            m.HighVramSamples>=3 && v.Maximum>=0.95*cap && m.HighVramSampledSeconds<=v.SampledSeconds;
        if(a.Length==0 && !pressure)return null;
        long n=a.Sum(w=>(long)w.Frames);double t=a.Sum(w=>w.Seconds);
        int drops=a.Sum(w=>w.SlowRuns),hitches=a.Sum(w=>w.RepeatedHitches);
        // No "stable session" verdict: demand useful coverage in at least one measured window.
        bool quiet=a.Any(w=>w.Seconds>=15&&w.Trend.Length>=12)&&drops==0&&hitches==0;
        return new(a.Length,n,t,a.Length>0?n/t:null,a.Length>0?drops:null,a.Length>0?a.Sum(w=>w.SlowSeconds):null,
            a.Length>0?hitches:null,pressure?m!.HighVramSampledSeconds:null,pressure?m!.BoardCapacityMiB:null,quiet);
    }
    internal string Describe()
    {
        static string F(double x)=>x.ToString("0.#",CultureInfo.GetCultureInfo("ru-RU"));
        List<string> lines=[];
        if(PresentFps is {} f){
            lines.Add($"В измеренных окнах ({Windows}): {Frames} интервалов за {F(Seconds)} с, в среднем {F(f)} Present FPS. Это частота вызовов Present в фокусе, не FPS дисплея или всего сеанса.");
            if(SustainedDrops>0 || HitchClusters>0)lines.Add($"Устойчивые просадки: {SustainedDrops} ({F(DropSeconds!.Value)} с); серии длинных кадров: {HitchClusters}. Повтори тот же эпизод и сравни время кадра при одном изменённом параметре.");
            else lines.Add(QuietObserved?"В измеренных интервалах не сработали пороги устойчивых просадок и серий длинных кадров. Это не оценка всей игры.":"Измерения слишком кратки или разрежены для оценки стабильности.");
        }else lines.Add("Кадры не измерены. Оценивать FPS и просадки нельзя.");
        if(BoardPressureSeconds is {} p)lines.Add($"На видеокарте с {F(BoardCapacityMiB!.Value)} МиБ использование VRAM было ≥95% суммарно {F(p)} с между соседними замерами. Это общая память платы, не расход игры. Сравни тот же эпизод с более низким качеством текстур.");
        lines.Add("Эти данные не доказывают упор в CPU/GPU, троттлинг или сетевую проблему.");return string.Join("\n",lines);
    }
}
