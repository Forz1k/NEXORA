[CmdletBinding()]
param(
    [switch]$CompileOnly,
    [switch]$DisposableMachine,
    [switch]$ShowSyntheticGif,
    [ValidateRange(4,10)][int]$Seconds = 6
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$CompileOnly -and !$DisposableMachine) { throw 'Use an isolated, disposable Windows 10 VM only.' }
if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Use Windows PowerShell 5.1.' }
if (!$CompileOnly) {
    $os = Get-CimInstance Win32_OperatingSystem
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if ([int]$os.ProductType -ne 1 -or [int]$os.BuildNumber -ne 19045 -or
        $env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or ![Environment]::UserInteractive -or
        [Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Requires Windows 10 19045 x64 in a standard local VM desktop session.'
    }
}
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$source = @'
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

public static class NexoraDesktopGifLab {
    private delegate bool EnumCallback(IntPtr hwnd, IntPtr param);
    [StructLayout(LayoutKind.Sequential)] private struct Rect {
        public int Left, Top, Right, Bottom;
        public bool Covers(Rect other) { return Left <= other.Left && Top <= other.Top && Right >= other.Right && Bottom >= other.Bottom; }
    }
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint flag);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maximum);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern bool GetUserObjectInformation(
        IntPtr obj, int index, StringBuilder name, uint bytes, out uint needed);

    private sealed class Host {
        public IntPtr Shell, Root, View, Layer;
        public int Width, Height;
    }
    private static string Class(IntPtr hwnd) {
        var b=new StringBuilder(80);
        return GetClassName(hwnd,b,b.Capacity)>0 ? b.ToString() : "";
    }
    private static uint Owner(IntPtr hwnd) {
        uint p; return GetWindowThreadProcessId(hwnd,out p)==0 ? 0u : p;
    }
    private static bool OnLocalInputDesktop() {
        if (SystemInformation.TerminalServerSession || Screen.AllScreens.Length!=1) return false;
        IntPtr d=OpenInputDesktop(0,false,1); // DESKTOP_READOBJECTS
        if(d==IntPtr.Zero) return false;
        try {
            var n=new StringBuilder(80); uint needed;
            return GetUserObjectInformation(d,2,n,160,out needed) &&
                String.Equals(n.ToString(),"Default",StringComparison.OrdinalIgnoreCase);
        } finally { CloseDesktop(d); }
    }
    private static Host Discover() {
        if(!OnLocalInputDesktop()) return null;
        IntPtr shell=GetShellWindow(); uint pid=Owner(shell);
        if(shell==IntPtr.Zero || pid==0 || Class(shell)!="Progman") return null;
        IntPtr icons=IntPtr.Zero, root=IntPtr.Zero;
        bool ambiguous=false;
        EnumWindows(delegate(IntPtr window,IntPtr data) {
            string cls=Class(window);
            if(Owner(window)!=pid || (cls!="Progman" && cls!="WorkerW") || !IsWindowVisible(window)) return true;
            IntPtr item=FindWindowEx(window,IntPtr.Zero,"SHELLDLL_DefView",null);
            if(item==IntPtr.Zero || Owner(item)!=pid || !IsWindowVisible(item)) return true;
            if(icons!=IntPtr.Zero) { ambiguous=true; return false; }
            root=window; icons=item; return true;
        },IntPtr.Zero);
        if(ambiguous || icons==IntPtr.Zero || !IsWindowVisible(icons)) return null;
        Rectangle s=Screen.PrimaryScreen.Bounds;
        var screen=new Rect { Left=s.Left,Top=s.Top,Right=s.Right,Bottom=s.Bottom };
        IntPtr layer=IntPtr.Zero, next=root;
        for(int i=0;i<256;i++) {
            next=GetWindow(next,2); // GW_HWNDNEXT: lower in the top-level z order.
            if(next==IntPtr.Zero) break;
            Rect window,client;
            if(Class(next)!="WorkerW" || Owner(next)!=pid || !IsWindowVisible(next) ||
               FindWindowEx(next,IntPtr.Zero,"SHELLDLL_DefView",null)!=IntPtr.Zero ||
               !GetWindowRect(next,out window) || !window.Covers(screen) ||
               !GetClientRect(next,out client) || client.Right!=s.Width || client.Bottom!=s.Height) continue;
            if(layer!=IntPtr.Zero) return null;
            layer=next;
        }
        if(next!=IntPtr.Zero || layer==IntPtr.Zero || GetWindowDpiAwarenessContext(layer)==IntPtr.Zero) return null;
        return new Host { Shell=shell,Root=root,View=icons,Layer=layer,Width=s.Width,Height=s.Height };
    }
    private static bool Same(Host a,Host b) {
        return b!=null && a.Shell==b.Shell && a.Root==b.Root && a.View==b.View && a.Layer==b.Layer &&
            a.Width==b.Width && a.Height==b.Height;
    }
    private static bool OtherFullScreen(Host h) {
        IntPtr foreground=GetForegroundWindow();
        if(foreground==IntPtr.Zero || foreground==h.Shell || foreground==h.Root)
            return false;
        Rect bounds; Rectangle s=Screen.PrimaryScreen.Bounds;
        return IsWindowVisible(foreground) && GetWindowRect(foreground,out bounds) &&
            bounds.Covers(new Rect { Left=s.Left,Top=s.Top,Right=s.Right,Bottom=s.Bottom });
    }

    private sealed class Surface : Control {
        private readonly Host host;
        public int Phase, Painted, LastPhase=-1;
        public Surface(Host h) {
            host=h; SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);
        }
        protected override CreateParams CreateParams {
            get {
                CreateParams p=base.CreateParams;
                p.Parent=host.Layer; p.X=0; p.Y=0; p.Width=host.Width; p.Height=host.Height;
                p.Style=(p.Style & ~unchecked((int)0x90000000))|0x48000000; // WS_CHILD | WS_DISABLED, not visible.
                p.ExStyle|=0x08000020; // WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
                return p;
            }
        }
        protected override void OnPaint(PaintEventArgs e) {
            e.Graphics.Clear(Color.FromArgb(29,38,53));
            using(var brush = new SolidBrush(Color.FromArgb(82,119,124))) {
                int x=Width/2-34+(Phase==0?0:34);
                e.Graphics.FillRectangle(brush,x,Height/2-12,24,24);
            }
            if(LastPhase!=Phase) { Painted++; LastPhase=Phase; }
        }
    }

    private static int[] DecodeSyntheticFrames() {
        // Two baked-in test frames, never arbitrary user media or a network source.
        byte[] gif={71,73,70,56,57,97,1,0,1,0,128,0,0,0,0,0,255,255,255,
            33,249,4,0,0,0,0,0,44,0,0,0,0,1,0,1,0,0,2,2,68,1,0,
            33,249,4,0,5,0,0,0,44,0,0,0,0,1,0,1,0,0,2,2,76,1,0,59};
        using(var s=new MemoryStream(gif,false))
        using(var img=Image.FromStream(s,true,true)) {
            if(img.GetFrameCount(FrameDimension.Time)!=2) throw new InvalidOperationException("Bad synthetic fixture.");
            var phases=new int[2];
            for(int i=0;i<2;i++) {
                img.SelectActiveFrame(FrameDimension.Time,i);
                using(var bitmap=new Bitmap(img)) phases[i]=bitmap.GetPixel(0,0).R>127?1:0;
            }
            if(phases[0]==phases[1]) throw new InvalidOperationException("Synthetic fixture did not decode two phases.");
            return phases;
        }
    }

    public static string Run(bool render,int seconds) {
        if(seconds<4 || seconds>10) throw new ArgumentOutOfRangeException("seconds");
        if(System.Threading.Thread.CurrentThread.GetApartmentState()!=System.Threading.ApartmentState.STA)
            return "Unsupported: launch Windows PowerShell in STA mode.";
        Host initial=Discover();
        if(initial==null) return "Unsupported: no unique existing Explorer layer below desktop icons; no window created.";
        if(!render) return "Found a candidate Explorer layer; no window created.";
        if(OtherFullScreen(initial)) return "Blocked by a fullscreen application; no window created.";
        int[] phases=DecodeSyntheticFrames();
        IntPtr dpi=GetWindowDpiAwarenessContext(initial.Layer);
        IntPtr previous=SetThreadDpiAwarenessContext(dpi);
        if(previous==IntPtr.Zero) return "Unsupported DPI context; no window created.";
        try {
            if(!Same(initial,Discover())) return "Desktop changed; no window created.";
            using(var window=new Surface(initial)) {
                if(GetParent(window.Handle)!=initial.Layer || !Same(initial,Discover()))
                    return "Unexpected window parent or desktop changed; test surface discarded.";
                window.Phase=phases[0];
                ShowWindow(window.Handle,4); // SW_SHOWNOACTIVATE
                if(GetForegroundWindow()==window.Handle) return "Unexpected focus; test surface discarded.";
                var start=Stopwatch.StartNew();
                while(start.Elapsed.TotalSeconds<seconds) {
                    if(!Same(initial,Discover()) || OtherFullScreen(initial) || GetParent(window.Handle)!=initial.Layer)
                        return "Stopped on fullscreen, session, monitor or Explorer change; test surface discarded.";
                    window.Phase=phases[(int)(start.ElapsedMilliseconds/750)%2];
                    window.Invalidate(); Application.DoEvents();
                    System.Threading.Thread.Sleep(125);
                }
                return "Probe complete: paint phases observed by owned surface="+window.Painted+
                    "; surface disposed on return. Visual behind-icons verification is separate.";
            }
        }finally{SetThreadDpiAwarenessContext(previous);}
    }
}
'@
Add-Type -TypeDefinition $source -ReferencedAssemblies System.Windows.Forms,System.Drawing,System
if ($CompileOnly) { 'VM probe compiled. No desktop API called.'; return }
[NexoraDesktopGifLab]::Run([bool]$ShowSyntheticGif,$Seconds)
