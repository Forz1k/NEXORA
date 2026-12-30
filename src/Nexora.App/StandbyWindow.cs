using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Nexora.Core;

namespace Nexora.App;

// No hook, shell parenting, input capture, display/power changes, or
// screen-lock emulation. The owned layered window is deliberately pass-through.
internal sealed class StandbyWindow : Window
{
    internal StandbySurface Surface {get;}
    internal DesktopEffectDisplayAnchor Anchor {get;}
    internal bool Retired {get;private set;}
    internal bool NativeRetired=>Retired&&(handle==IntPtr.Zero||!IsWindow(handle));
    private IntPtr handle;
    private const long Layered=0x80000,Transparent=0x20,NoActivate=0x08000000,ToolWindow=0x80;
    private const long Required=Layered|Transparent|NoActivate|ToolWindow;

    internal StandbyWindow(DesktopEffectDisplayAnchor anchor,StandbyScreen layout,bool reducedMotion)
    {
        Anchor=anchor;
        Title="NEXORA StandBy (не экран блокировки)";
        WindowStyle=WindowStyle.None;
        AllowsTransparency=true;
        ResizeMode=ResizeMode.NoResize;
        ShowActivated=false;ShowInTaskbar=false;Topmost=true;
        WindowStartupLocation=WindowStartupLocation.Manual;
        Width=100;Height=100;Left=0;Top=0;
        Surface=new(layout,false,reducedMotion);Surface.IsHitTestVisible=false;
        Content=Surface;
        Closed+=(_,_)=>Retired=true;
    }
    internal bool TryShowPassThrough()
    {
        if(!Environment.Is64BitProcess)return false;
        handle=new WindowInteropHelper(this).EnsureHandle();
        if(handle==IntPtr.Zero)return false;
        // Don't set WS_EX_LAYERED ourselves: WPF owns its layer. Fail closed
        // if WPF didn't create the required type of surface.
        long before=GetWindowLongPtrW(handle,-20).ToInt64();
        if((before&Layered)==0)return false;
        _=SetWindowLongPtrW(handle,-20,new IntPtr(before|Transparent|NoActivate|ToolWindow));
        var b=Anchor.Selected.Bounds;
        if(!HasPassThrough()||!Position(b))return false;
        Show();
        // WPF can renegotiate its bounds at Show; verify the exact physical
        // rectangle rather than confusing Win32 pixels with WPF DIPs.
        return Position(b)&&Current();
    }
    internal bool Current()=>handle!=IntPtr.Zero&&IsVisible&&HasPassThrough()&&
        DockPlacement.GetWindowRect(handle,out var actual)&&actual.Left==Anchor.Selected.Bounds.Left&&
        actual.Top==Anchor.Selected.Bounds.Top&&actual.Right==Anchor.Selected.Bounds.Right&&actual.Bottom==Anchor.Selected.Bounds.Bottom;
    private bool HasPassThrough()=>(GetWindowLongPtrW(handle,-20).ToInt64()&Required)==Required;
    private bool Position(DesktopPixelRect b)=>SetWindowPos(handle,new IntPtr(-1),b.Left,b.Top,b.Right-b.Left,b.Bottom-b.Top,0x0010);
    [DllImport("user32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd,int index);
    [DllImport("user32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd,int index,IntPtr value);
    [DllImport("user32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
}

internal static class StandbyWindows
{
    internal static uint? LastInput()
    {
        var value=new LastInputInfo{Size=(uint)Marshal.SizeOf<LastInputInfo>()};
        return GetLastInputInfo(ref value)?value.Tick:null;
    }
    internal static uint Tick=>unchecked((uint)Environment.TickCount);
    internal static bool LocalActiveDesktop()
    {
        if(!DesktopWorkerWallpaper.InputDesktopIsDefault()||!ProcessIdToSessionId((uint)Environment.ProcessId,out uint session)||
            session==0||session!=WTSGetActiveConsoleSessionId())return false;
        if(!WTSQuerySessionInformationW(IntPtr.Zero,session,8,out IntPtr memory,out uint length))return false;
        try{return memory!=IntPtr.Zero&&length==sizeof(int)&&Marshal.ReadInt32(memory)==0;}
        finally{if(memory!=IntPtr.Zero)WTSFreeMemory(memory);}
    }
    // Only ACCEPTS_NOTIFICATIONS, not presentation, fullscreen, D3D,
    // busy, quiet time, app background, not-present, or a failed call.
    internal static bool AcceptsNotifications()=>SHQueryUserNotificationState(out int state)==0&&state==5;
    internal static bool ForegroundSafe()
    {
        var foreground=DockPlacement.GetForegroundWindow();
        if(foreground==IntPtr.Zero)return false;
        IntPtr shell=GetShellWindow();
        if(shell==IntPtr.Zero)return false;
        // No general heuristic treating arbitrary Explorer windows as
        // desktop. A worker/icon root must genuinely belong to the shell.
        if(foreground==shell)return true;
        IntPtr icons=DesktopWidgetHost.IconRoot();
        if(icons==IntPtr.Zero||foreground!=icons)return false;
        GetWindowThreadProcessId(shell,out uint shellPid);
        GetWindowThreadProcessId(icons,out uint iconsPid);
        return shellPid!=0&&shellPid==iconsPid;
    }
    [StructLayout(LayoutKind.Sequential)] private struct LastInputInfo {internal uint Size,Tick;}
    [DllImport("user32.dll",ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetLastInputInfo(ref LastInputInfo value);
    [DllImport("kernel32.dll",ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool ProcessIdToSessionId(uint pid,out uint session);
    [DllImport("kernel32.dll",ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll",ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool WTSQuerySessionInformationW(IntPtr server,uint session,int cls,out IntPtr buffer,out uint length);
    [DllImport("wtsapi32.dll",ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("shell32.dll",ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll",ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll",ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(IntPtr handle,out uint pid);
}
