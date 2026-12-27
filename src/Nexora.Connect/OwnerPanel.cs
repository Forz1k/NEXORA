using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Nexora.Connect;

// An optional native local owner window within the already authenticated
// Connect process. No new HTTP endpoint, service, DLL package or application
// authority. All state mutations are the exact existing Pairing scope.
[SupportedOSPlatform("windows")]
internal sealed class OwnerPanel(Pairing pairing,PairingQr qr,Func<bool> eligible,CancellationToken cancel,MonitorCoordinator? monitor,bool windowed)
{
    internal enum Result { Console, Stop, Unavailable }
    internal const string ClassName="NEXORA.Connect.OwnerPanel.1";
    private const int InviteButton=101,ApproveButton=102,RevokeButton=103,AllButton=104,StopButton=105,CloseButton=106,
        DeviceList=110,CodeLabel=112,StatusLabel=113,SelectionLabel=114,MonitorGrantButton=115,MonitorRevokeButton=116;
    private const int Width=780;
    private bool Windowed=>windowed;
    private int Height=>monitor is null?480:532;
    private const uint BaseStyle=0x00CA0000, Child=0x50000000, Tab=0x10000;
    private static readonly Native.Procedure Procedure=WindowProc;
    [ThreadStatic] private static OwnerPanel? current;
    private static readonly object Opening=new();
    private static bool registered,active;

    private nint window,font,list;
    private int dpi=96;
    private string? code;
    private Pairing.OwnerRow[] rows=[];
    private readonly Dictionary<int,nint> controls=[];
    private readonly Dictionary<int,string> labels=[];
    private Result result=Result.Unavailable;
    private Task<bool>? pendingMonitor;
    private CancellationTokenSource? pendingMonitorCancel;
    private Pairing.OwnerRow? pendingMonitorTarget;
    private readonly Dictionary<int,(int X,int Y,int W,int H)> layout=[];

    internal static async Task<Result> ShowAsync(Pairing state,PairingQr qr,Func<bool> eligible,CancellationToken cancel,MonitorCoordinator? monitor=null,bool windowed=false)
    {
        lock(Opening){if(active)return Result.Unavailable;active=true;}
        try
        {
            var completed=new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread=new Thread(()=>
            {
                try{completed.TrySetResult(new OwnerPanel(state,qr,eligible,cancel,monitor,windowed).Run());}
                catch(Exception e) when(e is InvalidOperationException or ExternalException or ArgumentException or NotSupportedException)
                {completed.TrySetResult(Result.Unavailable);}
            }){IsBackground=true,Name="Nexora Connect owner panel"};
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return await completed.Task;
        }
        finally {lock(Opening)active=false;}
    }

    private Result Run()
    {
        nint instance=Native.GetModuleHandleW(null);
        lock(Opening)
        {
            if(!registered)
            {
                var cls=new Native.WindowClass{Instance=instance,Procedure=Procedure,Name=ClassName,
                    Cursor=Native.LoadCursorW(0,(nint)32512),Background=(nint)6};
                if(Native.RegisterClassW(ref cls)==0)return Result.Unavailable;
                registered=true;
            }
        }
        if(!Current())return Result.Stop;
        nint oldDpi=Native.SetThreadDpiAwarenessContext((nint)(-4));
        current=this;
        bool created=false;
        try
        {
            // Fixed logical layout; rely on native system colours, controls,
            // fonts, focus and UI Automation rather than a custom hit-test surface.
            window=Native.CreateWindowExW(0x10000,ClassName,"NEXORA Connect · Панель владельца",
                BaseStyle,unchecked((int)0x80000000),unchecked((int)0x80000000),Width,Height,0,0,instance,0);
            if(window==0)return Result.Unavailable;
            created=true;
            Add("STATIC","Открой только доверенный HTTPS-адрес. QR содержит только адрес, не код.",200,18,14,738,24);
            Add("STATIC",qr.Origin,201,18,42,738,27);
            Add("STATIC","Приглашение",202,310,78,440,22);
            Add("STATIC","Код ещё не выдан",CodeLabel,310,101,440,24);
            Add("BUTTON","Создать код (90 с)",InviteButton,310,130,220,34,Tab);
            Add("STATIC","Устройства · имя сообщено клиентом, это не его идентичность",203,310,180,450,42);
            list=Add("LISTBOX","",DeviceList,310,223,450,112,Tab|0x800000|1);
            Add("STATIC","Выбери запрос или устройство",SelectionLabel,310,337,450,36);
            Add("BUTTON","Одобрить совпавший ID",ApproveButton,310,380,211,32,Tab);
            Add("BUTTON","Отозвать выбранное",RevokeButton,530,380,230,32,Tab);
            Add("BUTTON","Отозвать все",AllButton,310,420,211,32,Tab);
            Add("STATIC",monitor is null?"Только статус и отключение":"Мониторинг — опционально",204,18,332,264,24);
            if(!windowed)Add("BUTTON","Вернуться в консоль",CloseButton,18,360,264,32,Tab);
            Add("BUTTON","Остановить Connect",StopButton,18,windowed?360:400,264,32,Tab);
            if(monitor is not null)
            {
                Add("BUTTON","Разрешить CPU/RAM (120 с)",MonitorGrantButton,310,462,211,32,Tab);
                Add("BUTTON","Отозвать монитор",MonitorRevokeButton,530,462,230,32,Tab);
            }
            Add("STATIC","",StatusLabel,18,monitor is null?453:505,742,26);
            dpi=(int)Math.Max(96,Native.GetDpiForWindow(window));
            Resize(0);
            Refresh();
            if(window==0)return result;
            // The panel is strictly bounded by the existing listener/identity
            // lease; 1 Hz only while the owner voluntarily keeps the panel open.
            if(Native.SetTimer(window,1,1000,0)==0)return Result.Unavailable;
            result=Result.Console;
            Native.ShowWindow(window,5);
            if(!Native.IsWindowVisible(window))return Result.Unavailable;
            Native.UpdateWindow(window);
            Native.SetFocus(controls[InviteButton]);
            int get;
            while((get=Native.GetMessageW(out var msg,0,0,0))>0)
            {
                if(!Native.IsDialogMessageW(window,ref msg)){
                    Native.TranslateMessage(ref msg);Native.DispatchMessageW(ref msg);
                }
            }
            return get<0?Result.Unavailable:result;
        }
        finally
        {
            // No hidden invitation or pending grant after leaving this window.
            // Established sessions remain exactly as they were unless explicitly revoked.
            CancelPendingMonitor();
            if(windowed)pairing.OwnerRevokeAll();
            else if(created)pairing.OwnerCancelUnclaimed();
            code=null;
            if(window!=0){Native.KillTimer(window,1);Native.DestroyWindow(window);}
            if(font!=0)Native.DeleteObject(font);
            current=null;
            if(oldDpi!=0)Native.SetThreadDpiAwarenessContext(oldDpi);
        }
    }
    private bool Current()=>!cancel.IsCancellationRequested&&eligible();
    private int Dip(int n)=> (int)Math.Round(n*dpi/96.0);
    private nint Add(string cls,string text,int id,int x,int y,int w,int h,uint style=0)
    {
        nint handle=Native.CreateWindowExW(0,cls,text,Child|style,0,0,1,1,window,(nint)id,Native.GetModuleHandleW(null),0);
        if(handle==0)throw new InvalidOperationException("Owner control unavailable");
        controls.Add(id,handle);layout.Add(id,(x,y,w,h));labels.Add(id,text);
        return handle;
    }
    private void Resize(nint suggested)
    {
        var rect=new Native.Rect{Right=Dip(Width),Bottom=Dip(Height+6)};
        Native.AdjustWindowRectExForDpi(ref rect,BaseStyle,false,0x10000,(uint)dpi);
        int x=0,y=0;uint flags=0x14;
        if(suggested!=0){var origin=Marshal.PtrToStructure<Native.Rect>(suggested);x=origin.Left;y=origin.Top;flags=0x14;}
        else flags|=2;
        Native.SetWindowPos(window,0,x,y,rect.Right-rect.Left,rect.Bottom-rect.Top,flags);
        var next=Native.CreateFontW(-Dip(15),0,0,0,400,0,0,0,1,0,0,5,0,"Segoe UI");
        nint used=next!=0?next:Native.GetStockObject(17);
        foreach(var (id,control) in controls)
        {
            var box=layout[id];
            Native.MoveWindow(control,Dip(box.X),Dip(box.Y),Dip(box.W),Dip(box.H),true);
            Native.SendMessageW(control,0x30,used,1);
        }
        if(font!=0)Native.DeleteObject(font);
        font=next;
        Native.InvalidateRect(window,0,true);
    }
    private void Text(int id,string value)
    {
        if(labels[id]==value)return;
        if(!Native.SetWindowTextW(controls[id],value))throw new InvalidOperationException("Owner label unavailable");
        labels[id]=value;
    }
    private Pairing.OwnerRow? Selected()
    {
        long index=Native.SendMessageW(list,0x188,0,0).ToInt64();
        return index>=0&&index<rows.Length?rows[index]:null;
    }
    private static string Phase(Pairing.OwnerPhase phase)=>phase switch
    {
        Pairing.OwnerPhase.Request=>"Запрос",
        Pairing.OwnerPhase.Approved=>"Разрешён, ожидается клиент",
        _=>"Подключён"
    };
    private void Refresh()
    {
        if(!Current()){End(Result.Stop);return;}
        CompletePendingMonitor();
        var view=pairing.OwnerSnapshot();
        var selected=Selected();
        // Keep focus and exact selection across refresh without rebuilding an
        // unchanged list for countdown-only updates. No raw credential in rows.
        bool changed=view.Rows.Length!=rows.Length||view.Rows.Where((r,i)=>!ReferenceEquals(r.Identity,rows[i].Identity)||r.Phase!=rows[i].Phase).Any();
        rows=view.Rows;
        if(changed)
        {
            Native.SendMessageW(list,0x184,0,0);
            for(int i=0;i<rows.Length;i++)
            {
                var row=rows[i];
                if(Native.SendTextW(list,0x180,0,$"{row.Id} · {row.Label} · {Phase(row.Phase)}")!=i)
                    throw new InvalidOperationException("Owner device list unavailable");
            }
            if(selected!=null)
            {
                int index=Array.FindIndex(rows,r=>ReferenceEquals(r.Identity,selected.Identity));
                if(Native.SendMessageW(list,0x186,(nint)index,0)!=index)
                    throw new InvalidOperationException("Owner device selection unavailable");
            }
        }
        if(view.InviteSeconds==0)code=null;
        Text(CodeLabel,view.InviteSeconds==0?"Нет активного приглашения":code==null?$"Код в консоли · {view.InviteSeconds} с":$"Код: {code} · {view.InviteSeconds} с");
        selected=Selected();
        bool monitorActive=monitor is not null&&selected is not null&&pairing.OwnerMonitorActive(selected,monitor.Current);
        Text(SelectionLabel,selected==null?"Проверь совпадение ID в браузере":$"{selected.Id} · {Phase(selected.Phase)} · {selected.Seconds} с"+
            (monitorActive?" · CPU/RAM разрешён":""));
        Native.EnableWindow(controls[InviteButton],rows.Count(r=>r.Phase==Pairing.OwnerPhase.Connected)<Pairing.Limit);
        Native.EnableWindow(controls[ApproveButton],selected?.Phase==Pairing.OwnerPhase.Request);
        Native.EnableWindow(controls[RevokeButton],selected!=null);
        Native.EnableWindow(controls[AllButton],rows.Length>0||view.InviteSeconds>0);
        if(monitor is not null)
        {
            Native.EnableWindow(controls[MonitorGrantButton],selected?.Phase==Pairing.OwnerPhase.Connected&&!monitorActive&&pendingMonitor==null);
            Native.EnableWindow(controls[MonitorRevokeButton],monitorActive||pendingMonitorTarget is {} target&&ReferenceEquals(target.Identity,selected?.Identity));
        }
    }

    private void StartMonitor(Pairing.OwnerRow exact)
    {
        if(monitor is null||pendingMonitor is not null||exact.Phase!=Pairing.OwnerPhase.Connected||
            pairing.OwnerMonitorActive(exact,monitor.Current))return;
        pendingMonitorCancel=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        pendingMonitorCancel.CancelAfter(TimeSpan.FromSeconds(5));
        pendingMonitorTarget=exact;
        Text(StatusLabel,"Проверяю существующий Runtime для выбранного устройства…");
        // No blocked window procedure, new timer, or device/Host launch.
        var requestToken=pendingMonitorCancel.Token;
        pendingMonitor=Task.Run(()=>monitor.Grant(exact,requestToken));
    }

    private void CompletePendingMonitor()
    {
        if(pendingMonitor is not {IsCompleted:true} task)return;
        var target=pendingMonitorTarget;
        bool accepted=task.Status==TaskStatus.RanToCompletion&&task.Result&&target is not null&&
            monitor is not null&&pairing.OwnerMonitorActive(target,monitor.Current);
        if(task.IsFaulted)_=task.Exception; // no path/metric/secret in diagnostics
        pendingMonitor=null;pendingMonitorTarget=null;
        pendingMonitorCancel?.Dispose();pendingMonitorCancel=null;
        Text(StatusLabel,accepted?"CPU/RAM разрешён выбранному устройству на 120 секунд.":"Runtime или разрешение недоступны.");
    }

    private void CancelPendingMonitor()
    {
        var task=pendingMonitor;var stop=pendingMonitorCancel;var exact=pendingMonitorTarget;
        pendingMonitor=null;pendingMonitorCancel=null;pendingMonitorTarget=null;
        if(stop is null)return;
        stop.Cancel();
        // Serialized with AllowMonitor's final cancellation check: either
        // a racing grant has already been published and is revoked, or the
        // cancellation prevents publication. Never revoke another row.
        if(exact is not null)pairing.OwnerRevokeMonitor(exact);
        if(task is null)stop.Dispose();
        else _=task.ContinueWith(t=>{if(t.IsFaulted)_=t.Exception;stop.Dispose();},CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }

    private void End(Result value)
    {
        result=value;
        CancelPendingMonitor();
        pairing.OwnerCancelUnclaimed();code=null;
        if(value==Result.Stop)pairing.OwnerRevokeAll();
        Native.DestroyWindow(window);
    }
    private void Command(int id,int notification,nint handle)
    {
        if(!controls.TryGetValue(id,out nint known)||known!=handle)return;
        if(!Current()){End(Result.Stop);return;}
        if(id==DeviceList&&notification==1)
        {
            if(pendingMonitorTarget is {} pending&&!ReferenceEquals(pending.Identity,Selected()?.Identity))CancelPendingMonitor();
            Refresh();return;
        }
        if(notification!=0)return;
        var selected=Selected();
        switch(id)
        {
            case InviteButton:code=pairing.InviteCode();Text(StatusLabel,code==null?"Достигнут лимит устройств":"Новый одноразовый код. Сверь ID клиента.");break;
            case ApproveButton:Text(StatusLabel,selected!=null&&pairing.OwnerApprove(selected)?"Разрешён этот запрос.":"Запрос устарел или недоступен.");break;
            case RevokeButton:
                if(pendingMonitorTarget is {} pending&&ReferenceEquals(pending.Identity,selected?.Identity))CancelPendingMonitor();
                Text(StatusLabel,selected!=null&&pairing.OwnerRevoke(selected)?"Доступ отозван.":"Устройство или запрос уже недоступны.");break;
            case AllButton:CancelPendingMonitor();pairing.OwnerRevokeAll();code=null;Text(StatusLabel,"Все подключения и приглашения отозваны.");break;
            case MonitorGrantButton:if(selected is not null)StartMonitor(selected);break;
            case MonitorRevokeButton:
                if(selected is not null)
                {
                    bool wasPending=ReferenceEquals(pendingMonitorTarget?.Identity,selected.Identity);
                    if(wasPending)CancelPendingMonitor();
                    bool revoked=pairing.OwnerRevokeMonitor(selected);
                    Text(StatusLabel,wasPending||revoked?"Разрешение CPU/RAM отозвано.":"Разрешение уже недоступно.");
                }
                break;
            case CloseButton:End(Result.Console);return;
            case StopButton:End(Result.Stop);return;
            default:return;
        }
        Refresh();
    }
    private void Paint()
    {
        nint dc=Native.BeginPaint(window,out var paint);
        if(dc==0)return;
        try {DrawQr(dc);}
        finally{Native.EndPaint(window,ref paint);}
    }
    private void DrawQr(nint dc)
    {
        if(dc==0)return;
        int side=qr.Rows.Length, module=Math.Max(1,Dip(250)/side);
        int x=Dip(18)+(Dip(264)-side*module)/2,y=Dip(78);
        nint white=Native.GetStockObject(0),black=Native.GetStockObject(4);
        var box=new Native.Rect{Left=x,Top=y,Right=x+side*module,Bottom=y+side*module};
        Native.FillRect(dc,ref box,white);
        for(int j=0;j<side;j++)
            for(int i=0;i<side;i++)if(qr.Rows[j][2*i]=='█')
            {
                box=new(){Left=x+i*module,Top=y+j*module,Right=x+(i+1)*module,Bottom=y+(j+1)*module};
                Native.FillRect(dc,ref box,black);
            }
    }

    private static nint WindowProc(nint hwnd,uint msg,nint wp,nint lp)
    {
        var p=current;
        if(p==null||p.window!=hwnd)return Native.DefWindowProcW(hwnd,msg,wp,lp);
        // All application data is accessed only on this owned panel thread or
        // through Pairing's lock. Catch errors at the native callback boundary.
        try
        {
            switch(msg)
            {
                case 0x0F:p.Paint();return 0;
                case 0x318:
                    // PrintWindow can request an owned client render without a screen DC.
                    if(wp!=0&&Native.GetClientRect(hwnd,out var area))
                    {Native.FillRect(wp,ref area,Native.GetSysColorBrush(5));p.DrawQr(wp);}
                    return 0;
                case 0x111:p.Command((int)(wp.ToInt64()&0xffff),(int)((wp.ToInt64()>>16)&0xffff),lp);return 0;
                case 0x113:if(wp==1)p.Refresh();return 0;
                case 0x02E0:p.dpi=(int)(wp.ToInt64()&0xffff);p.Resize(lp);return 0;
                case 0x10:p.End(p.Windowed||!p.Current()?Result.Stop:Result.Console);return 0;
                case 0x02:Native.KillTimer(hwnd,1);p.window=0;Native.PostQuitMessage(0);return 0;
            }
        }
        catch(Exception e) when(e is InvalidOperationException or ArgumentException or ExternalException or NotSupportedException)
        {p.End(Result.Unavailable);return 0;}
        return Native.DefWindowProcW(hwnd,msg,wp,lp);
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Rect{internal int Left,Top,Right,Bottom;}
        [StructLayout(LayoutKind.Sequential)] internal struct Point{internal int X,Y;}
        [StructLayout(LayoutKind.Sequential)] internal struct Message{internal nint Window;internal uint Id;internal nuint WParam;internal nint LParam;internal uint Time;internal Point Point;internal uint Private;}
        [StructLayout(LayoutKind.Sequential)] internal struct PaintStruct{
            internal nint DC;internal int Erase;internal Rect Rect;internal int Restore,IncUpdate;
            // 32 inline reserved bytes, no pointer.
            internal uint R0,R1,R2,R3,R4,R5,R6,R7;
        }
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate nint Procedure(nint hwnd,uint msg,nint wp,nint lp);
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] internal struct WindowClass
        {
            internal uint Style;internal Procedure Procedure;internal int ClassExtra,WindowExtra;
            internal nint Instance,Icon,Cursor,Background;internal string? Menu;internal string Name;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern nint GetModuleHandleW(string? name);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern ushort RegisterClassW(ref WindowClass cls);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern nint CreateWindowExW(uint ex,string cls,string text,uint style,int x,int y,int width,int height,nint parent,nint menu,nint instance,nint arg);
        [DllImport("user32.dll")] internal static extern nint LoadCursorW(nint instance,nint id);
        [DllImport("user32.dll")] internal static extern nint DefWindowProcW(nint w,uint msg,nint wp,nint lp);
        [DllImport("user32.dll")] internal static extern int GetMessageW(out Message msg,nint w,uint low,uint high);
        [DllImport("user32.dll")] internal static extern bool IsDialogMessageW(nint w,ref Message message);
        [DllImport("user32.dll")] internal static extern bool TranslateMessage(ref Message message);
        [DllImport("user32.dll")] internal static extern nint DispatchMessageW(ref Message message);
        [DllImport("user32.dll")] internal static extern bool DestroyWindow(nint w);
        [DllImport("user32.dll")] internal static extern void PostQuitMessage(int exit);
        [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowVisible(nint w);
        [DllImport("user32.dll")] internal static extern bool ShowWindow(nint w,int cmd);
        [DllImport("user32.dll")] internal static extern bool UpdateWindow(nint w);
        [DllImport("user32.dll")] internal static extern nint SetFocus(nint w);
        [DllImport("user32.dll")] internal static extern nint SetThreadDpiAwarenessContext(nint context);
        [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint w);
        [DllImport("user32.dll")] internal static extern bool AdjustWindowRectExForDpi(ref Rect rect,uint style,bool menu,uint ex,uint dpi);
        [DllImport("user32.dll")] internal static extern bool MoveWindow(nint w,int x,int y,int width,int height,bool repaint);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint w,nint after,int x,int y,int cx,int cy,uint flags);
        [DllImport("user32.dll")] internal static extern bool EnableWindow(nint w,bool enabled);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern bool SetWindowTextW(nint w,string text);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern int GetWindowTextLengthW(nint w);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern int GetWindowTextW(nint w,System.Text.StringBuilder text,int count);
        [DllImport("user32.dll")] internal static extern nint SendMessageW(nint w,uint msg,nint wp,nint lp);
        [DllImport("user32.dll",EntryPoint="SendMessageW",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern nint SendTextW(nint w,uint msg,nint wp,string text);
        [DllImport("user32.dll")] internal static extern nuint SetTimer(nint w,nuint id,uint ms,nint callback);
        [DllImport("user32.dll")] internal static extern bool KillTimer(nint w,nuint id);
        [DllImport("user32.dll")] internal static extern bool GetClientRect(nint w,out Rect rect);
        [DllImport("user32.dll")] internal static extern nint GetSysColorBrush(int id);
        [DllImport("user32.dll")] internal static extern bool InvalidateRect(nint w,nint rect,bool erase);
        [DllImport("user32.dll")] internal static extern nint BeginPaint(nint w,out PaintStruct paint);
        [DllImport("user32.dll")] internal static extern bool EndPaint(nint w,ref PaintStruct paint);
        [DllImport("user32.dll")] internal static extern int FillRect(nint dc,ref Rect rect,nint brush);
        [DllImport("gdi32.dll")] internal static extern nint GetStockObject(int id);
        [DllImport("gdi32.dll")] internal static extern bool DeleteObject(nint handle);
        [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern nint CreateFontW(int height,int width,int escapement,int orientation,int weight,uint italic,uint underline,uint strike,uint charset,uint outPrecision,uint clipPrecision,uint quality,uint pitch,string face);
    }
}
