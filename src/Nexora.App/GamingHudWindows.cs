using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Nexora.Core;
namespace Nexora.App;
// Reads only public geometry for the exact monitored foreground HWND. No title, pixels, game memory or key state.
internal static class GamingHudWindows{
    [StructLayout(LayoutKind.Sequential)]private struct P{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]private struct R{public int L,T,Rt,B;public GamingScreenRect Value=>new(L,T,Rt,B);}
    [StructLayout(LayoutKind.Sequential)]private struct M{public uint Size;public R Monitor,Work;public uint Flags;}
    [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetWindowRect(nint w,out R rect);
    [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetClientRect(nint w,out R rect);
    [DllImport("user32.dll",ExactSpelling=true)]private static extern bool ClientToScreen(nint w,ref P pt);
    [DllImport("user32.dll",ExactSpelling=true)]private static extern nint MonitorFromWindow(nint w,uint flags);
    [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetMonitorInfoW(nint m,ref M info);
    [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsIconic(nint w);
    [DllImport("user32.dll",ExactSpelling=true)]private static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32.dll",ExactSpelling=true)]private static extern bool AreDpiAwarenessContextsEqual(nint a,nint b);
    internal static GamingScreenFootprint Read(GameProcessGeneration generation){
        var fg=GameProcessProbe.Foreground();if(!generation.IsVerified || fg.Pid!=generation.Pid || !GameProcessProbe.IsSameForegroundGeneration(generation))return GamingScreenFootprint.Unknown;
        try{
            if(!AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(),new(-4))||IsIconic(fg.Window)||!GetWindowRect(fg.Window,out var w)||!GetClientRect(fg.Window,out var c))return GamingScreenFootprint.Unknown;
            P tl=new(){X=c.L,Y=c.T},br=new(){X=c.Rt,Y=c.B};nint mon=MonitorFromWindow(fg.Window,0);M m=new(){Size=(uint)Marshal.SizeOf<M>()};
            if(mon==0||!GetMonitorInfoW(mon,ref m)||!ClientToScreen(fg.Window,ref tl)||!ClientToScreen(fg.Window,ref br)||
               fg!=GameProcessProbe.Foreground()||!GameProcessProbe.IsSameForegroundGeneration(generation))return GamingScreenFootprint.Unknown;
            return GamingScreenFootprints.Classify(w.Value,new(tl.X,tl.Y,br.X,br.Y),m.Monitor.Value,true,true);
        }catch(EntryPointNotFoundException){return GamingScreenFootprint.Unknown;}
    }
}
// The only OS input registration is one removable user-selected chord on Studio's own message loop.
// No keyboard hook, raw input, injection, polling or game-window subclass. This cannot start telemetry.
internal sealed class GamingHudHotkey:IDisposable{
    private const int Id=0x5E18; internal const uint Mods=0x4000|2|4; // NOREPEAT, Control, Shift
    [DllImport("user32.dll",SetLastError=true,ExactSpelling=true)]private static extern bool RegisterHotKey(nint w,int id,uint modifiers,uint key);
    [DllImport("user32.dll",SetLastError=true,ExactSpelling=true)]private static extern bool UnregisterHotKey(nint w,int id);
    internal static uint Key(byte slot)=>slot is >=1 and <=3?(uint)(0x77+slot-1):0; // F8..F10
    internal bool Registered{get;private set;}internal bool Conflict{get;private set;}
    private HwndSource? host,listener;private nint owner;private Guid session;private GameProcessGeneration generation;private byte slot;private readonly Action pressed;
    internal GamingHudHotkey(Action onPress){pressed=onPress;}
    internal void Update(HwndSource? target,Guid id,GameProcessGeneration gen,byte selected){
        if(target==null||target.IsDisposed||target.Handle==0||id==Guid.Empty||!gen.IsVerified||Key(selected)==0){Dispose();return;}
        if(host==target && session==id && generation==gen && slot==selected)return; // don't retry every sample after a conflict
        Dispose();host=target;session=id;generation=gen;slot=selected;
        // A message-only window has no pixels, cannot activate, and destroying it releases its registration.
        try{
            listener=new HwndSource(new HwndSourceParameters("Nexora owned gaming shortcut"){ParentWindow=new(-3),WindowStyle=0,Width=0,Height=0});
            owner=listener.Handle;
            Registered=RegisterHotKey(owner,Id,Mods,Key(slot));Conflict=!Registered && Marshal.GetLastWin32Error()==1409;
            if(Registered)listener.AddHook(Message);else{listener.Dispose();listener=null;owner=0;}
        }catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or ExternalException){
            if(Registered&&owner!=0)UnregisterHotKey(owner,Id);listener?.Dispose();listener=null;owner=0;Registered=Conflict=false;
            // Keep the failed scope fenced, so a denied registration is not retried on each source heartbeat.
        }
    }
    private nint Message(nint hwnd,int message,nint w,nint lp,ref bool handled){
        if(Registered && hwnd==owner && message==0x312 && w==Id && (unchecked((ulong)lp.ToInt64())&0xffffffff)==((ulong)Key(slot)<<16|6)){
            handled=true;pressed(); // caller re-verifies exact foreground/generation/scope; designation affects only HUD display
        }return 0;
    }

    public void Dispose(){
        if(Registered && owner!=0){if(listener is {IsDisposed:false})listener.RemoveHook(Message);UnregisterHotKey(owner,Id);}
        listener?.Dispose();listener=null;Registered=false;Conflict=false;host=null;owner=0;session=default;generation=default;slot=0;
    }
}
