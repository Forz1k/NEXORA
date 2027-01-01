using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly ComboBox frameTarget=new(){ MinWidth=160,HorizontalAlignment=HorizontalAlignment.Left,DisplayMemberPath="Label" };
    private readonly Button frameMeasure=new(){ Content="Измерить FPS · 30 с",IsEnabled=false,Margin=new(0,4,0,4) };
    private readonly TextBlock frameReceipt=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,4)};
    private sealed record FrameChoice(Guid Session,string Label,GameProcessGeneration Generation,string Image);
    private FrameChoice? measuring;
    private CancellationTokenSource? measureToken;
    private bool frameControlsInstalled;

    partial void InstallFrameReportImport(StackPanel target)
    {
        if(frameControlsInstalled)return;frameControlsInstalled=true;InstallGamingIslandSource(target);
        target.Children.Add(new TextBlock{Text="Измерение PresentMon · только выбранная игра, без записи экрана. После запуска вернись в игру. Результат относится к этой выборке, а не ко всей сессии.",TextWrapping=TextWrapping.Wrap});
        target.Children.Add(frameTarget);target.Children.Add(frameMeasure);target.Children.Add(frameReceipt);
        frameTarget.SelectionChanged+=(_,_)=>frameMeasure.IsEnabled=measureToken!=null || frameTarget.SelectedItem is FrameChoice;
        Closed+=(_,_)=>measureToken?.Cancel();
        frameMeasure.Click+=async (_,_)=>{
            if(measureToken!=null){measureToken.Cancel();return;}
            if(frameTarget.SelectedItem is not FrameChoice pick || !FrameChoiceIsCurrent(pick))return;
            using var cancel=new CancellationTokenSource();measuring=pick;measureToken=cancel;
            frameMeasure.Content="Остановить измерение";frameTarget.IsEnabled=false;
            frameReceipt.Text="Измерение: "+pick.Label+". Переключись в окно игры.";
            try
            {
                var result=await PresentMonGameCapture.RunAsync(pick.Image,pick.Generation,cancel.Token);
                if(cancel.IsCancellationRequested || !FrameChoiceIsCurrent(pick))frameReceipt.Text="Измерение отменено. Данные не сохранены.";
                else if(result.Summary is {} s)
                {
                    static string Num(double? n)=>n is {} value?value.ToString("0.#"):"н/д";
                    frameReceipt.Text=$"{pick.Label} · вызовы Present (не показанные кадры)\n"+
                        $"Среднее {Num(s.AverageFps)} FPS · максимум за окно ≈1 с: {Num(s.PeakWindowFps)} FPS\n"+
                        $"1% Low: {Num(s.Low1Fps)} · 0,1% Low: {Num(s.Low01Fps)} FPS\n"+
                        $"Учтено {s.Frames} интервалов, {s.CoveredSeconds:0.0} с при наблюдаемом фокусе игры; исключено: {s.ExcludedIntervals}.";
                }
                else frameReceipt.Text=result.Status switch
                {
                    "install-location" or "provider-not-installed" or "provider-pin" =>
                        "FPS недоступен. Требуется оригинальный PresentMon 2.6.1 x64 в защищённом каталоге Program Files\\NEXORA-PresentMon. Приложение не устанавливает его самостоятельно.",
                    "ambiguous-swapchain"=>"FPS недоступен: несколько цепочек вывода. Они не объединены.",
                    "insufficient-foreground" or "focus-coverage"=>"FPS недоступен: недостаточно подтверждённых интервалов в окне игры.",
                    "target-changed"=>"Игровой процесс завершён или изменился. Замер не сохранён.",
                    _=>"FPS недоступен: "+result.Status+". Права Windows и параметры античита не изменялись."
                };
            }
            finally
            {
                measuring=null;measureToken=null;frameMeasure.Content="Измерить FPS · 30 с";frameTarget.IsEnabled=true;SyncFrameCaptureTargets();
            }
        };
        SyncFrameCaptureTargets();
    }

    private bool FrameChoiceIsCurrent(FrameChoice choice)=>CanEditGames && ArmedGames.Any(p=>p.RecordSessions &&
        p.Paths().Contains(choice.Image,StringComparer.OrdinalIgnoreCase)) && activeHub.Any(p=>p.Id==choice.Session &&
        p.Generation==choice.Generation && string.Equals(p.MatchedExecutable,choice.Image,StringComparison.OrdinalIgnoreCase));

    partial void SyncFrameCaptureTargets()
    {
        if(!frameControlsInstalled)return;PublishGamingIslandContext();
        if(measuring!=null && !FrameChoiceIsCurrent(measuring))measureToken?.Cancel();
        var previous=frameTarget.SelectedItem as FrameChoice;
        var now=activeHub.Where(s=>s.MatchedExecutable!=null).Select(s=>new FrameChoice(s.Id,s.Game+" · PID "+s.Generation.Pid,
            s.Generation,s.MatchedExecutable!)).Where(FrameChoiceIsCurrent).ToArray();
        if(!(frameTarget.ItemsSource as FrameChoice[] ?? []).SequenceEqual(now))
        {
            frameTarget.ItemsSource=now;
            frameTarget.SelectedItem=now.FirstOrDefault(x=>x.Session==previous?.Session) ?? (now.Length==1?now[0]:null);
        }
        frameMeasure.IsEnabled=measureToken!=null || frameTarget.SelectedItem is FrameChoice;
    }
}
