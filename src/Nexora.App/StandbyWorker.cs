using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;
using Forms=System.Windows.Forms;

namespace Nexora.App;

// One narrowly scoped, session-local render lease shared with Studio. No
// persisted document or arbitrary caller can acquire runtime authority itself.
internal sealed class StandbyLiveLease : IDisposable
{
    private static readonly StandbyLeaseGuard ProcessGuard=new();
    private readonly Mutex mutex;
    private readonly IDisposable processLease;
    private bool released;
    private StandbyLiveLease(Mutex mutex,IDisposable processLease)
    {this.mutex=mutex;this.processLease=processLease;}
    internal static StandbyLiveLease? TryAcquire()
    {
        var processLease=ProcessGuard.TryEnter();
        if(processLease is null)return null;
        Mutex? m=null;bool acquired=false;
        try
        {
            m=new Mutex(false,"NEXORA.StandBy.Live.V1",new NamedWaitHandleOptions{CurrentUserOnly=true,CurrentSessionOnly=true});
            if(m.WaitOne(0)){var lease=new StandbyLiveLease(m,processLease);m=null;acquired=true;return lease;}
        }
        catch(AbandonedMutexException){m?.ReleaseMutex();} // explicit fresh arm required
        catch(Exception ex) when(ex is UnauthorizedAccessException or System.IO.IOException or InvalidOperationException){}
        finally{m?.Dispose();if(!acquired)processLease.Dispose();}
        return null;
    }
    public void Dispose()
    {
        if(released)return;
        // Never free process ownership if the original native release fails.
        mutex.ReleaseMutex();released=true;mutex.Dispose();processLease.Dispose();
    }
}

// Controller used solely by the verified Host-owned worker. Saved layouts are
// data, never permission. Arm is called only from the private ordered wire.
internal sealed class StandbyWorker : IDisposable
{
    private readonly StandbyStore store;
    private readonly SettingsStore preferences;
    private readonly bool isolated;
    private readonly Action fault;
    private readonly DispatcherTimer timer=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(250)};
    private StandbySnapshot? basis;
    private StandbyLiveLease? lease;
    private DesktopEffectDisplayAnchor[] anchors=[];
    private readonly List<StandbyWindow> windows=new();
    private uint? lastAttempt;
    private uint shownInput;
    private long checkedAt,updateAt;
    private bool armed,blocked,held,disposed;
    internal StandbyWorker(string root,bool isolated,Action fault)
    {
        preferences=new(root);store=new(preferences);this.isolated=isolated;this.fault=fault;
        timer.Tick+=Tick;
    }
    private static DesktopMonitorLayout[] Displays()=>Forms.Screen.AllScreens.OrderByDescending(s=>s.Primary).ThenBy(s=>s.DeviceName)
        .Select(s=>new DesktopMonitorLayout(s.DeviceName,new(s.Bounds.Left,s.Bounds.Top,s.Bounds.Right,s.Bounds.Bottom),
            new(s.WorkingArea.Left,s.WorkingArea.Top,s.WorkingArea.Right,s.WorkingArea.Bottom),s.Primary)).ToArray();
    internal bool Arm()
    {
        if(disposed||blocked||held||isolated)return false;
        if(!Disarm())return false;
        if(SystemParameters.HighContrast||!StandbyWindows.LocalActiveDesktop())return false;
        basis=store.Inspect().Snapshot;
        if(basis is null||basis.Version.Stamp is null||basis.Document.Screens.Length==0)return false;
        var displays=Displays();
        if(displays.Length is <1 or >StandbyLayout.MaximumScreens)return false;
        var targets=new List<DesktopEffectDisplayAnchor>();
        foreach(var screen in basis.Document.Screens)
        {
            if(DesktopEffectDisplayAnchor.TryCreate(screen.Display,displays) is not {} anchor)return false;
            targets.Add(anchor);
        }
        lease=StandbyLiveLease.TryAcquire();
        if(lease is null)return false;
        anchors=targets.ToArray();
        if(!CurrentProfile()||!TargetsCurrent()||!StandbyWindows.LocalActiveDesktop()){Disarm();return false;}
        checkedAt=Environment.TickCount64+2500;
        armed=true;lastAttempt=null;
        timer.Start();return true;
    }
    internal void Hold(bool value){held=value;if(value)_=Disarm();}
    internal void Boundary()=>Disarm();
    private bool CurrentProfile()=>basis is not null&&store.IsCurrent(basis);
    private bool TargetsCurrent(){var display=Displays();return anchors.Length>0&&anchors.All(a=>a.Matches(display));}
    private bool Safe()=>armed&&!held&&!disposed&&!blocked&&!SystemParameters.HighContrast&&StandbyWindows.LocalActiveDesktop()&&TargetsCurrent();
    private bool Gate(uint? last)=>Safe()&&StandbyAdmission.MayShow(true,true,true,StandbyWindows.AcceptsNotifications(),
        StandbyWindows.ForegroundSafe()&&anchors.All(a=>!MainWindow.FullScreenForeground(a.Selected.Name)),true,false,true,last,StandbyWindows.Tick,basis!.Document.IdleMinutes);
    private void Tick(object? sender,EventArgs e)
    {
        try
        {
            if(!Safe()){Boundary();return;}
            if(Environment.TickCount64>=checkedAt){if(!CurrentProfile()){Boundary();return;}checkedAt=Environment.TickCount64+2500;}
            var last=StandbyWindows.LastInput();
            if(last is null){Boundary();return;}
            if(windows.Count>0)
            {
                if(StandbyAdmission.MustRetire(Gate(last)&&windows.All(w=>w.Current()),last,shownInput))
                {
                    bool inputChanged=last!=shownInput;
                    if(!Retire()){Boundary();return;}
                    if(!inputChanged)Boundary();
                    return;
                }
                foreach(var window in windows){window.Surface.AnimateFrame();}
                if(Environment.TickCount64>=updateAt){updateAt=Environment.TickCount64+2500;foreach(var window in windows)window.Surface.Update(DateTime.Now,null);}
                return;
            }
            if(last==lastAttempt||!Gate(last))return;
            lastAttempt=shownInput=last.Value;
            foreach(var anchor in anchors)
            {
                if(!CurrentProfile()||!Gate(last)||StandbyWindows.LastInput()!=last){Boundary();return;}
                var screen=basis!.Document.Screens.Single(s=>s.Display==anchor.Selected.Name);
                var pref=preferences.Load();
                var w=new StandbyWindow(anchor,screen,pref.Status!=SettingsStatus.Loaded||pref.Value.ReduceMotion||!SystemParameters.ClientAreaAnimation);
                windows.Add(w);
                if(!w.TryShowPassThrough()||StandbyWindows.LastInput()!=last||!Gate(last)){Boundary();return;}
            }
        }
        catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {Disarm();}
    }
    private bool Retire()
    {
        foreach(var window in windows.ToArray())
        {
            try{if(!window.Retired)window.Close();if(window.NativeRetired)windows.Remove(window);}
            catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
            {try{if(window.IsVisible)window.Hide();}catch(Exception x)when(x is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException){}}
        }
        return windows.Count==0;
    }
    internal bool Disarm()
    {
        armed=false;timer.Stop();basis=null;anchors=[];lastAttempt=null;
        // Bound attempts, never announce success after hide-only. Keep lease
        // until exact own windows retire; a failed owner cannot re-arm.
        for(int i=0;i<4&&windows.Count>0;i++)Retire();
        if(windows.Count!=0)
        {
            // Terminal fault: notify the verified parent-owned worker loop
            // to unwind; it won't ACK a graceful STOP without retirement.
            // Retain the lease until full process exit, never auto-rearm.
            if(!blocked){blocked=true;fault();}
            return false;
        }
        lease?.Dispose();lease=null;return true;
    }
    public void Dispose()
    {
        disposed=true;timer.Tick-=Tick;
        if(!Disarm())throw new InvalidOperationException("StandBy retirement unconfirmed.");
    }
}
