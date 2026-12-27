#if NEXORA_CONNECT_HOSTED_PREVIEW
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.App;
using Nexora.Core;

namespace Nexora.Connect;

// The actual WPF preview window uses EXACTLY the Studio presentation helper
// and typed built-in preset. No Studio launch, actual preferences/profile,
// SettingsStore, wallpaper, desktop integration, Apply or external action.
internal sealed class WpfPreviewPresenter : HostedPreviewPresenter
{
    internal const string Title="NEXORA Connect · Предпросмотр Ночь";
    private readonly object gate=new();
    private readonly CancellationTokenSource stop=new();
    private Task? active;

    internal override async Task<bool> OpenAsync(Pairing state,PreviewRequests.Permit permit,Func<bool> eligible,CancellationToken token)
    {
        TaskCompletionSource<bool> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate)
        {
            if(stop.IsCancellationRequested||token.IsCancellationRequested||active is {IsCompleted:false})
            {state.ClosePreview(permit);return false;}
            active=finished.Task;
            var thread=new Thread(()=>Run(state,permit,eligible,token,ready,finished))
                {IsBackground=true,Name="NEXORA Connect owned appearance preview"};
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        try{return await ready.Task.WaitAsync(TimeSpan.FromSeconds(8),token);}
        catch(Exception ex) when(ex is TimeoutException or OperationCanceledException)
        {state.ClosePreview(permit);return false;}
    }

    private void Run(Pairing state,PreviewRequests.Permit permit,Func<bool> eligible,CancellationToken token,
        TaskCompletionSource<bool> ready,TaskCompletionSource finished)
    {
        Window? window=null;
        DispatcherTimer? timer=null;
        bool closed=false,reported=false;
        var dispatcher=Dispatcher.CurrentDispatcher;
        bool Current()=>!stop.IsCancellationRequested&&!token.IsCancellationRequested&&eligible()&&state.PreviewCurrent(permit);
        void Close()
        {
            if(window!=null&&!closed)window.Close();
        }
        try
        {
            if(!Current())return;
            var preset=ModePresetCatalog.Find("night");
            var next=preset?.PreviewOn(new Preferences()); // synthetic default, NOT actual user settings
            if(preset==null||next==null||!ModeProfile.IsValid(preset))return;
            var name=new TextBlock{FontSize=26,FontWeight=FontWeights.SemiBold,Foreground=Brushes.White};
            var details=new TextBlock{FontSize=15,Foreground=new SolidColorBrush(Color.FromRgb(211,211,222)),TextWrapping=TextWrapping.Wrap};
            var swatch=new Border{Width=94,Height=54,CornerRadius=new CornerRadius(8),HorizontalAlignment=HorizontalAlignment.Left};
            ModePreviewView.Render(preset,next,name,details,swatch);
            System.Windows.Automation.AutomationProperties.SetAutomationId(name,"ConnectPreviewName");
            System.Windows.Automation.AutomationProperties.SetAutomationId(details,"ConnectPreviewDetails");
            System.Windows.Automation.AutomationProperties.SetAutomationId(swatch,"ConnectPreviewAccent");
            var content=new StackPanel{Margin=new Thickness(22)};
            content.Children.Add(new TextBlock{Text="ВСТРОЕННЫЙ ПРЕДПРОСМОТР",Foreground=Brushes.LightGray,FontSize=12,Margin=new Thickness(0,0,0,8)});
            content.Children.Add(name);details.Margin=new Thickness(0,8,0,10);content.Children.Add(details);
            content.Children.Add(swatch);
            content.Children.Add(new TextBlock{Text="Только синтетическая основа. Настройки не изменены.",Foreground=Brushes.LightGray,
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10),FontSize=13});
            var dismiss=new Button{Content="Закрыть предпросмотр",MinHeight=36,HorizontalAlignment=HorizontalAlignment.Stretch};
            System.Windows.Automation.AutomationProperties.SetAutomationId(dismiss,"ConnectPreviewClose");
            content.Children.Add(dismiss);
            window=new Window{Title=Title,Width=480,Height=320,ResizeMode=ResizeMode.NoResize,
                WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=new SolidColorBrush(Color.FromRgb(21,24,34)),
                Content=content,ShowInTaskbar=true,Topmost=false};
            dismiss.Click+=(_,_)=>Close();
            window.Closed+=(_,_)=>{
                closed=true;timer?.Stop();state.ClosePreview(permit);ready.TrySetResult(false);
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            };
            window.ContentRendered+=(_,_)=>{
                if(reported||closed)return;
                // The shared render helper has actually populated a live WPF
                // visual, not an echoed payload or just a created object.
                bool valid=Current()&&window.IsLoaded&&window.IsVisible&&new WindowInteropHelper(window).Handle!=IntPtr.Zero&&
                    name.Text=="Ночь"&&name.IsVisible&&details.IsVisible&&swatch.IsVisible&&
                    next.Theme=="Dark"&&next.Accent=="#F2B574"&&next.ReduceMotion&&
                    details.Text=="Тёмная · акцент #F2B574\nМеньше движения: да"&&
                    swatch.Background is SolidColorBrush {Color:var actual}&&actual==Color.FromRgb(242,181,116);
                if(!valid||!state.PreviewRendered(permit)){Close();return;}
                reported=true;
                Console.WriteLine("PREVIEW_RENDERED_FIXED_NIGHT;wpf=visible;accent=F2B574;settings=not_accessed");
                ready.TrySetResult(true);
            };
            timer=new DispatcherTimer(DispatcherPriority.Background,dispatcher){Interval=TimeSpan.FromMilliseconds(250)};
            timer.Tick+=(_,_)=>{if(!Current())Close();};
            void PostClose()
            {
                if(dispatcher.HasShutdownStarted||dispatcher.HasShutdownFinished)return;
                try{dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(Close));}
                catch(InvalidOperationException){} // the exact UI is already shutting down
            }
            using var onStop=stop.Token.Register(PostClose);
            using var onWorker=token.Register(PostClose);
            // Exact owner approval and visible window opening are serialized
            // against revoke/cancel/expiry. A later revoke closes this bounded
            // public built-in preview; never apply settings.
            if(!state.OpenPreview(permit,()=>{
                if(!Current())return false; // reentrant pairing gate, exact lease immediately before Show
                window.Show();return window.IsVisible&&new WindowInteropHelper(window).Handle!=IntPtr.Zero;
            })){Close();return;}
            if(!closed) {timer.Start();Dispatcher.Run();}
        }
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or NotSupportedException)
        {ready.TrySetResult(false);}
        finally
        {
            timer?.Stop();
            try{Close();}catch(InvalidOperationException){}
            state.ClosePreview(permit);
            ready.TrySetResult(false);
            finished.TrySetResult();
        }
    }

    internal override async Task<bool> StopAsync()
    {
        stop.Cancel();
        Task? lifetime;
        lock(gate)lifetime=active;
        if(lifetime!=null)
        {
            try{await lifetime.WaitAsync(TimeSpan.FromSeconds(4));}
            catch(TimeoutException){return false;}
        }
        stop.Dispose();return true;
    }
}
#endif
