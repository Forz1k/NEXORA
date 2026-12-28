using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Native=Nexora.Connect.OwnerPanel.Native;

namespace Nexora.Connect;

// A per-window palette. Native owner-drawn push buttons retain BUTTON HWNDs,
// their UIA roles, focus, enabled state and exact existing command IDs. Fields,
// list selection and the manual checked mode controls remain native controls.
// No process/global theme or desktop state is changed.
[SupportedOSPlatform("windows")]
internal sealed class OwnerVisuals : IDisposable
{
    internal enum Surface { Ground, Card, Raised, Well }
    internal enum TextRole { Ink, Muted, Accent, Disabled }
    internal enum ButtonRole { Ordinary, Primary, Danger }
    private static readonly uint[] SurfaceRgb=[0x090b12,0x141824,0x1d2233,0x0b0d16];
    private readonly nint[] brushes=new nint[4];
    private nint[] fonts=new nint[3];
    private int dpi=96;
    private bool highContrast;
    internal OwnerVisuals()
    {
        for(int i=0;i<brushes.Length;i++)brushes[i]=CreateSolidBrush(Rgb(SurfaceRgb[i]));
        ReloadContrast();
    }
    internal void ReloadContrast()
    {
        var info=new HighContrast{Size=(uint)Marshal.SizeOf<HighContrast>()};
        // If a supported preference cannot be read, use system colours, not
        // a guessed appearance or light-on-dark custom control.
        highContrast=!SystemParametersInfoW(0x42,info.Size,ref info,0)||(info.Flags&1)!=0||brushes.Any(b=>b==0);
    }
    private bool SystemMode=>highContrast||brushes.Any(b=>b==0);
    internal int Dip(int n)=>(int)Math.Round(n*dpi/96.0);
    private static uint Rgb(uint rgb)=>((rgb>>16)&255)|(rgb&0xff00)|((rgb&255)<<16);
    private nint Brush(Surface surface)=>SystemMode?Native.GetSysColorBrush(5):brushes[(int)surface];
    private uint Background(Surface surface)=>SystemMode?GetSysColor(5):Rgb(SurfaceRgb[(int)surface]);
    private uint Fore(TextRole role)=>SystemMode?GetSysColor(role==TextRole.Disabled?17:8):Rgb(role switch{TextRole.Muted=>0xa7afc5,TextRole.Accent=>0xb9a7ff,TextRole.Disabled=>0x858da3,_=>0xf3f5ff});
    internal static bool PlaceWindow(nint window,uint style,uint dpi,int width,int height,nint suggested)
    {
        if(window==0||dpi is <48 or >768)return false;
        var size=new Native.Rect{Right=width,Bottom=height};
        if(!Native.AdjustWindowRectExForDpi(ref size,style,false,0x10000,dpi))return false;
        Native.Rect preferred;
        if(suggested!=0)preferred=Marshal.PtrToStructure<Native.Rect>(suggested);
        else if(!GetWindowRect(window,out preferred))return false;
        nint monitor=MonitorFromRect(ref preferred,2); // nearest actual monitor, not primary by assumption
        var info=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>()};
        if(monitor==0||!GetMonitorInfoW(monitor,ref info))return false;
        int w=size.Right-size.Left,h=size.Bottom-size.Top;
        if(!OwnerWindowPlacement.TryFit(w,h,info.Work.Left,info.Work.Top,info.Work.Right,info.Work.Bottom,
            preferred.Left,preferred.Top,out var position))return false;
        // SWP_NOZORDER | SWP_NOACTIVATE. Failure is reported as Unavailable; no clipped grant/revoke UI.
        if(!Native.SetWindowPos(window,0,position.X,position.Y,w,h,0x14)||
            !Native.GetClientRect(window,out var actual)||actual.Right-actual.Left<width||actual.Bottom-actual.Top<height||
            !GetWindowRect(window,out var placed))return false;
        return placed.Left>=info.Work.Left&&placed.Top>=info.Work.Top&&placed.Right<=info.Work.Right&&placed.Bottom<=info.Work.Bottom;
    }
    internal static bool IsPushButton(string cls,uint style)=>cls=="BUTTON"&&(style&0x0f)==0;
    internal void AssignFonts(int scale,IReadOnlyDictionary<int,nint> controls,Func<int,int> level)
    {
        dpi=scale;
        nint[] next=[Font(14,400),Font(17,600),Font(23,650)];
        foreach(var (id,control) in controls)
        {
            var font=next[level(id)];
            Native.SendMessageW(control,0x30,font!=0?font:Native.GetStockObject(17),1);
        }
        foreach(nint old in fonts)if(old!=0)Native.DeleteObject(old);
        fonts=next;
    }
    private nint Font(int size,int weight)=>Native.CreateFontW(-Dip(size),0,0,0,weight,0,0,0,1,0,0,5,0,"Segoe UI");
    internal nint Colors(nint dc,Surface surface,TextRole role=TextRole.Ink)
    {
        if(dc==0)return 0;
        SetBkColor(dc,Background(surface));SetTextColor(dc,Fore(role));return Brush(surface);
    }
    internal void BackgroundPaint(nint dc,Native.Rect area)=>Native.FillRect(dc,ref area,Brush(Surface.Ground));
    internal void Card(nint dc,int left,int top,int width,int height,Surface surface=Surface.Card,int radius=12)
    {
        var box=new Native.Rect{Left=Dip(left),Top=Dip(top),Right=Dip(left+width),Bottom=Dip(top+height)};
        if(SystemMode)
        {
            Native.FillRect(dc,ref box,Brush(surface));FrameRect(dc,ref box,Native.GetSysColorBrush(8));return;
        }
        Round(dc,box,Math.Max(1,Dip(radius*2)),Background(surface),Rgb(0x2c3447));
    }
    internal void Divider(nint dc,int left,int top,int width)
    {
        var box=new Native.Rect{Left=Dip(left),Top=Dip(top),Right=Dip(left+width),Bottom=Dip(top)+1};
        nint brush=SystemMode?Native.GetSysColorBrush(8):CreateSolidBrush(Rgb(0x2c3447));
        if(brush==0)return;
        Native.FillRect(dc,ref box,brush);
        if(!SystemMode)Native.DeleteObject(brush);
    }
    private static void Round(nint dc,Native.Rect r,int diameter,uint fill,uint edge)
    {
        nint pen=CreatePen(0,1,edge),brush=CreateSolidBrush(fill);
        nint oldPen=0,oldBrush=0;
        try
        {
            if(pen==0||brush==0)return;
            oldPen=SelectObject(dc,pen);oldBrush=SelectObject(dc,brush);
            if(oldPen!=0&&oldPen!=-1&&oldBrush!=0&&oldBrush!=-1)
                RoundRect(dc,r.Left,r.Top,r.Right,r.Bottom,diameter,diameter);
        }
        finally
        {
            if(oldBrush!=0&&oldBrush!=-1)SelectObject(dc,oldBrush);
            if(oldPen!=0&&oldPen!=-1)SelectObject(dc,oldPen);
            if(brush!=0)Native.DeleteObject(brush);
            if(pen!=0)Native.DeleteObject(pen);
        }
    }
    internal bool PaintButton(nint info,IReadOnlyDictionary<int,nint> controls,Func<int,ButtonRole> style)
    {
        if(info==0)return false;
        var item=Marshal.PtrToStructure<DrawItem>(info);
        if(item.Type!=4||item.Dc==0||!controls.TryGetValue((int)item.Id,out var own)||own!=item.Window)return false;
        var role=style((int)item.Id);bool disabled=(item.State&4)!=0,pressed=(item.State&1)!=0,focused=(item.State&16)!=0;
        var r=item.Rect;
        uint fore;
        if(SystemMode)
        {
            uint state=0x10|(disabled?0x100u:0)|(pressed?0x200u:0);
            DrawFrameControl(item.Dc,ref r,4,state);fore=GetSysColor(disabled?17:18);
        }
        else
        {
            Native.FillRect(item.Dc,ref r,Brush(Surface.Card));
            uint fill=disabled?0x1d2233u:role==ButtonRole.Primary?pressed?0x8870e8u:0x9d87ffu:role==ButtonRole.Danger?pressed?0x40303fu:0x2d2332u:pressed?0x293045u:0x1d2233u;
            uint edge=disabled?0x2c3447u:role==ButtonRole.Primary?0x9d87ffu:role==ButtonRole.Danger?0x754d62u:0x424c66u;
            Round(item.Dc,r,Dip(16),Rgb(fill),Rgb(edge));
            fore=Rgb(disabled?0x858da3u:role==ButtonRole.Primary?0x130e29u:role==ButtonRole.Danger?0xffbac9u:0xf3f5ffu);
        }
        var title=new StringBuilder(160);
        Native.GetWindowTextW(own,title,title.Capacity);
        nint font=Native.SendMessageW(own,0x31,0,0),old=font!=0?SelectObject(item.Dc,font):0;
        try
        {
            SetBkMode(item.Dc,1);SetTextColor(item.Dc,fore);
            var text=r;text.Left+=Dip(8);text.Right-=Dip(8);
            DrawTextW(item.Dc,title.ToString(),-1,ref text,0x0001|0x0004|0x0020|0x0800|0x8000);
            if(focused)
            {
                var focus=r;focus.Left+=Dip(4);focus.Top+=Dip(4);focus.Right-=Dip(4);focus.Bottom-=Dip(4);
                DrawFocusRect(item.Dc,ref focus);
            }
        }
        finally{if(old!=0&&old!=-1)SelectObject(item.Dc,old);}
        return true;
    }
    public void Dispose()
    {
        foreach(nint brush in brushes)if(brush!=0)Native.DeleteObject(brush);
        foreach(nint font in fonts)if(font!=0)Native.DeleteObject(font);
    }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo{internal uint Size;internal Native.Rect Monitor,Work;internal uint Flags;}
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window,out Native.Rect rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Native.Rect rect,uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(nint monitor,ref MonitorInfo info);
    [StructLayout(LayoutKind.Sequential)] private struct HighContrast{internal uint Size,Flags;internal nint DefaultScheme;}
    [StructLayout(LayoutKind.Sequential)] private struct DrawItem{internal uint Type,Id,ItemId,Action,State;internal nint Window,Dc;internal Native.Rect Rect;internal nuint Data;}
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint action,uint size,ref HighContrast data,uint flags);
    [DllImport("user32.dll")] private static extern uint GetSysColor(int index);
    [DllImport("user32.dll")] private static extern int FrameRect(nint dc,ref Native.Rect rect,nint brush);
    [DllImport("user32.dll")] private static extern bool DrawFocusRect(nint dc,ref Native.Rect rect);
    [DllImport("user32.dll")] private static extern bool DrawFrameControl(nint dc,ref Native.Rect rect,uint kind,uint state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int DrawTextW(nint dc,string text,int len,ref Native.Rect rect,uint format);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint fill);
    [DllImport("gdi32.dll")] private static extern nint CreatePen(int style,int width,uint color);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(nint dc,int l,int t,int r,int b,int x,int y);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint dc,int mode);
    [DllImport("gdi32.dll")] private static extern uint SetBkColor(nint dc,uint color);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint dc,uint color);
}

// Pure placement arithmetic also exercised on Linux. Only a separate measured
// work area supplied by the actual window can permit an on-screen placement.
internal static class OwnerWindowPlacement
{
    internal static bool TryFit(int width,int height,int left,int top,int right,int bottom,int x,int y,out (int X,int Y) position)
    {
        position=default;
        if(width<=0||height<=0||(long)right-left<width||(long)bottom-top<height)return false;
        position=((int)Math.Clamp((long)x,left,(long)right-width),(int)Math.Clamp((long)y,top,(long)bottom-height));
        return true;
    }
}
