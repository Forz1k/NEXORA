using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Nexora.App;

public partial class MainWindow
{
    // Disposable hosted HWND only. Exercise queued-operation cancellation and then the *actual* scene.
    // No OS mouse input, forced rendering, direct execution of Tick, or extra heartbeat during the 850 ms observation.
    private async Task VerifyReferenceFramePumpAsync(Func<bool> owned,Action<bool,string> check)
    {
        if(!owned()||desktopAllowed||EffectRunning||new WindowInteropHelper(this).Handle==IntPtr.Zero)throw new InvalidOperationException("Expected isolated stopped preview");
        int observed=0;using(var specimen=new EffectsFramePump(Dispatcher,()=>observed++){Interval=TimeSpan.FromMilliseconds(12)}){
            specimen.Start();
            // Deliberately hold only this disposable test UI for one scheduling slot. The producer must post exactly once and then park, not queue a backlog.
            if(!SpinWait.SpinUntil(()=>specimen.Snapshot().Pending,TimeSpan.FromSeconds(2)))throw new InvalidOperationException("No real producer post for held UI");
            Thread.Sleep(55);var parked=specimen.Snapshot();check(parked is {Pulses:1,Posts:1,Dispatches:0,Pending:true}&&observed==0,"effects pump: one pending UI operation, zero catch-up burst on blocked fixture dispatcher");
            specimen.Stop();await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);check(observed==0&&!specimen.IsEnabled&&!specimen.Snapshot().Pending,"effects pump: stopped generation never delivers the queued operation");
            specimen.Start();await Task.Delay(180);specimen.Stop();int after=observed;await Task.Delay(80);check(after>0&&observed==after&&!specimen.Snapshot().Pending,"effects pump: fresh generation dispatches, stop parks it");
        }
        var motion=prefs.ReduceMotion;var prevProbe=hostedMotionProbe;var quality=EffectQualitySelection.SelectedIndex;var oldPointer=EffectPointerToggle.IsChecked;
        EffectSurface.MouseMove-=EffectPointerMoved;EffectSurface.MouseLeave-=EffectPointerLeft;hostedMotionProbe=true;
        try{
            Change(prefs with{ReduceMotion=false});EffectsNav.IsChecked=true;await Dispatcher.InvokeAsync(()=>UpdateLayout(),DispatcherPriority.ApplicationIdle);
            EffectQualitySelection.SelectedIndex=2;EffectPointerToggle.IsChecked=true;EffectToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(EffectRunning&&CanAnimateEffects&&owned(),"effects pump: explicit scene start on own HWND");
            for(int i=1;i<=3;i++){
                UpdatePointerTarget(new Point(EffectSurface.ActualWidth*.9,EffectSurface.ActualHeight*.8));await Task.Delay(350);
                check(pointerOffset.X>.25&&pointerOffset.Y>.20,"effects pump: actual pointer moved "+i);
                var before=effectsTimer!.Snapshot();EffectPointerLeft(EffectSurface,null!);await Task.Delay(850);var after=effectsTimer.Snapshot();
                check(Math.Abs(pointerOffset.X)<.08&&Math.Abs(pointerOffset.Y)<.08&&after.Pulses>before.Pulses&&after.Posts>before.Posts&&after.Dispatches>before.Dispatches,
                    "effects pump: real 850ms return "+i+" pulses="+(after.Pulses-before.Pulses)+" delivered="+(after.Dispatches-before.Dispatches));
            }
            SetWallpaperSessionLocked(true);check(!EffectRunning&&!effectsTimer!.Snapshot().Pending,"effects pump: lock disarms and drops pending UI work");
            SetWallpaperSessionLocked(false);await Task.Delay(100);check(!EffectRunning,"effects pump: unlock does not start preview");
        }finally{
            StopEffects();hostedMotionProbe=prevProbe;EffectSurface.MouseMove+=EffectPointerMoved;EffectSurface.MouseLeave+=EffectPointerLeft;
            EffectQualitySelection.SelectedIndex=quality;EffectPointerToggle.IsChecked=oldPointer;Change(prefs with{ReduceMotion=motion});HomeNav.IsChecked=true;
        }
    }
}
