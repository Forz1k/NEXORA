using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Native=Nexora.Connect.OwnerPanel.Native;
using Mode=Nexora.Connect.OwnerSetupSelection.Mode;

namespace Nexora.Connect;

// This window collects an explicit selection only. It never opens a file,
// queries adapters/credentials, creates a listener, pairs, or enrolls trust.
[SupportedOSPlatform("windows")]
internal sealed class OwnerSetupPanel
{
    internal const string ClassName="NEXORA.Connect.OwnerSetup.1";
    internal enum Status { Cancelled, Unavailable, Submitted }
    internal readonly record struct Outcome(Status Status,OwnerSetupSelection? Selection=null);
    private const int Local=101,Lan=102,Address=103,CaPath=104,LeafPin=105,CaPin=106,
        Continue=107,Cancel=108,Message=109;
    private const int Width=740,Height=446;
    private const uint BaseStyle=0x00CA0000,Child=0x50000000,Tab=0x10000;
    private static readonly Native.Procedure Procedure=WindowProc;
    private static readonly object Opening=new();
    [ThreadStatic] private static OwnerSetupPanel? current;
    private static bool registered,active;

    private nint window,font;
    private int dpi=96;
    private Mode mode=Mode.None;
    private Outcome outcome=new(Status.Unavailable);
    private readonly Dictionary<int,nint> controls=[];
    private readonly Dictionary<int,(int X,int Y,int W,int H)> layout=[];

    internal static async Task<Outcome> ShowAsync()
    {
        lock(Opening){if(active)return new(Status.Unavailable);active=true;}
        try
        {
            var completed=new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread=new Thread(()=>
            {
                try{completed.TrySetResult(new OwnerSetupPanel().Run());}
                catch(Exception e) when(e is InvalidOperationException or ExternalException or ArgumentException or NotSupportedException)
                {completed.TrySetResult(new(Status.Unavailable));}
            }){IsBackground=true,Name="Nexora Connect owner setup"};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();
            return await completed.Task;
        }
        finally{lock(Opening)active=false;}
    }
    private Outcome Run()
    {
        nint instance=Native.GetModuleHandleW(null);
        lock(Opening)
        {
            if(!registered)
            {
                var cls=new Native.WindowClass{Instance=instance,Procedure=Procedure,Name=ClassName,
                    Cursor=Native.LoadCursorW(0,(nint)32512),Background=(nint)6};
                if(Native.RegisterClassW(ref cls)==0)return new(Status.Unavailable);
                registered=true;
            }
        }
        nint oldDpi=Native.SetThreadDpiAwarenessContext((nint)(-4));
        current=this;
        try
        {
            window=Native.CreateWindowExW(0x10000,ClassName,"NEXORA Connect · Подготовка подключения",
                BaseStyle,unchecked((int)0x80000000),unchecked((int)0x80000000),Width,Height,0,0,instance,0);
            if(window==0)return new(Status.Unavailable);
            Label(200,"Выбери режим подключения. Сейчас сервер выключен.",18,14,704,26);
            Label(201,"Требуется заранее подготовленный сертификат владельца и два независимо полученных SHA-256 отпечатка.",18,42,704,42);
            // Manual radio buttons: focus or dialog navigation must not
            // synthesize a default check. Only our exact BN_CLICKED handler
            // selects a mode and synchronizes its visual check.
            Add("BUTTON","Локальный браузер (только этот ПК)",Local,18,89,704,28,Tab|0x20000|4);
            Add("BUTTON","Телефон / частная сеть (экспериментально, отдельное подтверждение)",Lan,18,116,704,28,4);
            Add("STATIC","Точный IPv4 для сети:",202,18,158,200,26,0x20000); // end radio group
            Edit(Address,220,154,502,27,16);
            Label(203,"Локальный PEM-файл CA:",18,194,200,26);
            Edit(CaPath,220,190,502,27,241);
            Label(204,"SHA-256 сертификата:",18,230,200,26);
            Edit(LeafPin,220,226,502,27,65);
            Label(205,"SHA-256 CA:",18,266,200,26);
            Edit(CaPin,220,262,502,27,65);
            Label(206,"Не устанавливаем сертификаты, не доверяем новым CA и не меняем брандмауэр. Не игнорируй предупреждения TLS. QR откроет только адрес.",18,307,704,52);
            Label(Message,"Выбери режим и введи данные существующего сертификата.",18,361,704,34);
            Add("BUTTON","Проверить и продолжить",Continue,18,401,352,34,Tab);
            Add("BUTTON","Отмена",Cancel,382,401,340,34,Tab);
            Native.SendMessageW(controls[Local],0xF1,0,0);
            Native.SendMessageW(controls[Lan],0xF1,0,0);
            // Native BM_SETCHECK can move/clear WS_TABSTOP. With neither
            // option checked there must still be a keyboard entry to the
            // group, without preselecting a mode.
            RadioTabAnchor(Local);
            Native.EnableWindow(controls[Address],false);
            dpi=(int)Math.Max(96,Native.GetDpiForWindow(window));
            Resize(0);
            outcome=new(Status.Cancelled);
            Native.ShowWindow(window,5);Native.UpdateWindow(window);
            // Safe neutral initial focus, distinct from either choice. Tab
            // advances into the manual radio group; Space activates a choice.
            Native.SetFocus(controls[Cancel]);
            int get;
            while((get=Native.GetMessageW(out var msg,0,0,0))>0)
                if(!Native.IsDialogMessageW(window,ref msg)){Native.TranslateMessage(ref msg);Native.DispatchMessageW(ref msg);}
            return get<0?new(Status.Unavailable):outcome;
        }
        finally
        {
            if(window!=0)Native.DestroyWindow(window);
            if(font!=0)Native.DeleteObject(font);
            controls.Clear();layout.Clear();current=null;
            if(oldDpi!=0)Native.SetThreadDpiAwarenessContext(oldDpi);
        }
    }
    private nint Add(string cls,string text,int id,int x,int y,int w,int h,uint style=0,uint ex=0)
    {
        nint handle=Native.CreateWindowExW(ex,cls,text,Child|style,0,0,1,1,window,(nint)id,Native.GetModuleHandleW(null),0);
        if(handle==0)throw new InvalidOperationException("Owner setup control unavailable");
        controls.Add(id,handle);layout.Add(id,(x,y,w,h));return handle;
    }
    private void Label(int id,string text,int x,int y,int w,int h)=>Add("STATIC",text,id,x,y,w,h);
    private void Edit(int id,int x,int y,int w,int h,int limit)
    {
        var handle=Add("EDIT","",id,x,y,w,h,Tab|0x80,0x200);
        // One extra character beyond the valid bound is intentional: a
        // too-long paste remains invalid instead of truncating into a valid
        // prefix of a fingerprint, address or path.
        Native.SendMessageW(handle,0xC5,limit,0); // EM_LIMITTEXT
    }
    private int Dip(int n)=>(int)Math.Round(n*dpi/96.0);
    private void Resize(nint suggested)
    {
        var rect=new Native.Rect{Right=Dip(Width),Bottom=Dip(Height)};
        Native.AdjustWindowRectExForDpi(ref rect,BaseStyle,false,0x10000,(uint)dpi);
        int x=0,y=0;uint flags=0x14;
        if(suggested!=0){var origin=Marshal.PtrToStructure<Native.Rect>(suggested);x=origin.Left;y=origin.Top;}
        else flags|=2;
        Native.SetWindowPos(window,0,x,y,rect.Right-rect.Left,rect.Bottom-rect.Top,flags);
        var next=Native.CreateFontW(-Dip(16),0,0,0,400,0,0,0,1,0,0,5,0,"Segoe UI");
        nint used=next!=0?next:Native.GetStockObject(17);
        foreach(var (id,control) in controls)
        {
            var box=layout[id];
            Native.MoveWindow(control,Dip(box.X),Dip(box.Y),Dip(box.W),Dip(box.H),true);
            Native.SendMessageW(control,0x30,used,1);
        }
        if(font!=0)Native.DeleteObject(font);font=next;
        Native.InvalidateRect(window,0,true);
    }
    private void Text(int id,string value)
    {if(!Native.SetWindowTextW(controls[id],value))throw new InvalidOperationException("Owner setup text unavailable");}
    private string Read(int id,int limit)
    {
        var control=controls[id];int size=Native.GetWindowTextLengthW(control);
        if(size<0||size>limit)throw new InvalidOperationException("Owner setup input length invalid");
        var text=new StringBuilder(size+1);
        if(Native.GetWindowTextW(control,text,text.Capacity)!=size)throw new InvalidOperationException("Owner setup input unavailable");
        return text.ToString();
    }
    private void End(Outcome result)
    {outcome=result;Native.DestroyWindow(window);}
    private void RadioTabAnchor(int anchor)
    {
        // Standard Win32 grouped radio navigation: only the first (when
        // blank) or selected radio is a tab stop; arrows reach its sibling.
        // Set only WS_TABSTOP on the two known child HWNDs, never check them.
        foreach(int id in new[]{Local,Lan})
        {
            nint button=controls[id];
            long old=GetWindowLongPtrW(button,-16).ToInt64();
            if((old&0xf)!=4)throw new InvalidOperationException("Owner setup radio control unavailable");
            long desired=id==anchor?old|Tab:old&~(long)Tab;
            if(old!=desired)
            {
                _=SetWindowLongPtrW(button,-16,(nint)desired);
                if(GetWindowLongPtrW(button,-16).ToInt64()!=desired)
                    throw new InvalidOperationException("Owner setup radio navigation unavailable");
            }
        }
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern nint GetWindowLongPtrW(nint window,int index);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern nint SetWindowLongPtrW(nint window,int index,nint value);
    private void Select(Mode next)
    {
        mode=next;
        Native.SendMessageW(controls[Local],0xF1,next==Mode.Local?1:0,0);
        Native.SendMessageW(controls[Lan],0xF1,next==Mode.PrivateLan?1:0,0);
        RadioTabAnchor(next==Mode.Local?Local:Lan);
        if(next!=Mode.PrivateLan)Text(Address,""); // no stale hidden IP
        Native.EnableWindow(controls[Address],next==Mode.PrivateLan);
        Text(Message,next==Mode.Local?"Локальный HTTPS после проверки сертификата. Телефон не подключится к этому адресу.":
            "После проверки сети и сертификата отдельно введи BIND в консоли.");
    }
    private void Command(int id,int notification,nint handle)
    {
        if(notification!=0||!controls.TryGetValue(id,out nint known)||known!=handle)return;
        switch(id)
        {
            case Local:Select(Mode.Local);break;
            case Lan:Select(Mode.PrivateLan);break;
            case Cancel:End(new(Status.Cancelled));break;
            case Continue:
                var selection=OwnerSetupSelection.Validate(mode,Read(Address,16),Read(CaPath,241),Read(LeafPin,65),Read(CaPin,65),out var error);
                if(selection!=null){End(new(Status.Submitted,selection));return;}
                Text(Message,error switch{
                    OwnerSetupSelection.Error.ModeRequired=>"Сначала выбери режим.",
                    OwnerSetupSelection.Error.AddressRequired=>"Укажи точный частный IPv4 выбранного адаптера.",
                    OwnerSetupSelection.Error.PublicCaPath=>"Нужен канонический локальный абсолютный путь к PEM-файлу.",
                    OwnerSetupSelection.Error.LeafPin=>"Отпечаток сертификата: ровно 64 шестнадцатеричных символа.",
                    _=>"Отпечаток CA: ровно 64 шестнадцатеричных символа."
                });
                break;
        }
    }
    private static nint WindowProc(nint hwnd,uint msg,nint wp,nint lp)
    {
        var p=current;
        if(p==null||p.window!=hwnd)return Native.DefWindowProcW(hwnd,msg,wp,lp);
        try
        {
            switch(msg)
            {
                case 0x111:p.Command((int)(wp.ToInt64()&0xffff),(int)((wp.ToInt64()>>16)&0xffff),lp);return 0;
                case 0x02E0:p.dpi=(int)(wp.ToInt64()&0xffff);p.Resize(lp);return 0;
                case 0x10:p.End(new(Status.Cancelled));return 0;
                case 0x02:p.window=0;Native.PostQuitMessage(0);return 0;
            }
        }
        catch(Exception e) when(e is InvalidOperationException or ArgumentException or ExternalException or NotSupportedException)
        {p.End(new(Status.Unavailable));return 0;}
        return Native.DefWindowProcW(hwnd,msg,wp,lp);
    }
}
