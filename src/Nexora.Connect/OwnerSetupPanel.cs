using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Native=Nexora.Connect.OwnerPanel.Native;
using Mode=Nexora.Connect.OwnerSetupSelection.Mode;

namespace Nexora.Connect;

// This window collects an explicit selection only. It never opens a file,
// queries adapters/credentials, creates a listener, pairs, or enrolls trust.
[SupportedOSPlatform("windows")]
internal sealed class OwnerSetupPanel(bool windowed=false,uint? bindAddress=null,int prefix=0,Func<bool>? eligible=null)
{
    internal const string ClassName="NEXORA.Connect.OwnerSetup.1";
    internal enum Status { Cancelled, Unavailable, Submitted, BindConfirmed }
    internal readonly record struct Outcome(Status Status,OwnerSetupSelection? Selection=null);
    private const int Local=101,Lan=102,Address=103,CaPath=104,LeafPin=105,CaPin=106,
        Continue=107,Cancel=108,Message=109,BindAnswer=110;
    private const int Width=740,Height=534;
    private const uint BaseStyle=0x00CA0000,Child=0x50000000,Tab=0x10000;
    private static readonly Native.Procedure Procedure=WindowProc;
    private static readonly object Opening=new();
    [ThreadStatic] private static OwnerSetupPanel? current;
    private static bool registered,active;

    private nint window;
    private OwnerVisuals? visuals;
    private int dpi=96;
    private Mode mode=Mode.None;
    private Outcome outcome=new(Status.Unavailable);
    private readonly Dictionary<int,nint> controls=[];
    private readonly Dictionary<int,(int X,int Y,int W,int H)> layout=[];

    internal static Task<Outcome> ShowAsync(bool windowed=false)=>Show(new OwnerSetupPanel(windowed));
    internal static async Task<bool> ConfirmBindAsync(uint address,int prefix,Func<bool> eligible)
    {
        if(!PrivateLanPolicy.IsPrivate(address)||prefix is <24 or >30||!eligible())return false;
        var result=await Show(new OwnerSetupPanel(true,address,prefix,eligible));
        return result.Status==Status.BindConfirmed&&eligible();
    }
    private static async Task<Outcome> Show(OwnerSetupPanel panel)
    {
        lock(Opening){if(active)return new(Status.Unavailable);active=true;}
        try
        {
            var completed=new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread=new Thread(()=>
            {
                try{completed.TrySetResult(panel.Run());}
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
            visuals=new OwnerVisuals();
            window=Native.CreateWindowExW(0x10000,ClassName,bindAddress.HasValue?"NEXORA Connect · Подтверждение сети":"NEXORA Connect · Подготовка подключения",
                BaseStyle,unchecked((int)0x80000000),unchecked((int)0x80000000),Width,Height,0,0,instance,0);
            if(window==0)return new(Status.Unavailable);
            if(bindAddress is {} exact)
            {
                string address=PrivateLanPolicy.AddressOf(exact).ToString();
                Label(207,"Подтвердить частную сеть",18,12,704,28);
                Label(200,$"Частная сеть: https://{address} (случайный порт), подсеть /{prefix}. Сервер выключен.",28,59,684,40);
                Label(201,"Не более 15 минут от момента проверки адаптера. Только устройства в той же подсети. Адрес не является доказательством доверия.",28,113,684,54);
                Label(202,"Убедись, что выбран нужный домашний адаптер и доверие CA проверено независимо на клиенте. Брандмауэр и хранилища доверия не меняются.",28,174,684,66);
                Label(208,"Явное подтверждение",28,257,684,26);
                Label(203,"Введи точно: BIND "+address,28,291,684,27);
                Edit(BindAnswer,30,328,680,27,21);
                Label(Message,"",28,393,684,34);
                Add("BUTTON","Подтвердить запуск HTTPS",Continue,370,477,342,36,Tab);
                Add("BUTTON","Отмена",Cancel,28,477,330,36,Tab);
                if(eligible?.Invoke()!=true||Native.SetTimer(window,1,1000,0)==0)return new(Status.Unavailable);
            }
            else
            {
            Label(207,"Подготовка подключения",18,12,704,28);
            Label(200,"Выбери режим подключения. Сейчас сервер выключен.",28,59,684,22);
            Label(201,"Требуется заранее подготовленный сертификат владельца и два независимо полученных SHA-256 отпечатка.",28,83,684,40);
            // Both native manual checked mode controls remain distinct tab stops.
            Add("BUTTON","Локальный браузер (только этот ПК)",Local,28,128,684,32,Tab|0x1000|2);
            Add("BUTTON","Телефон / частная сеть (экспериментально, отдельное подтверждение)",Lan,28,165,684,32,Tab|0x1000|2);
            Label(202,"Точный IPv4 для сети:",28,220,202,26);
            Edit(Address,242,219,468,27,16);
            Label(203,"Локальный PEM-файл CA:",28,256,202,26);
            Edit(CaPath,242,255,468,27,241);
            Label(204,"SHA-256 сертификата:",28,292,202,26);
            Edit(LeafPin,242,291,468,27,65);
            Label(205,"SHA-256 CA:",28,328,202,26);
            Edit(CaPin,242,327,468,27,65);
            Label(206,"Не устанавливаем сертификаты, не доверяем новым CA и не меняем брандмауэр. Не игнорируй предупреждения TLS. QR откроет только адрес.",28,371,684,49);
            Label(Message,"Выбери режим и введи данные существующего сертификата.",28,426,684,38);
            Add("BUTTON","Проверить и продолжить",Continue,370,477,342,36,Tab);
            Add("BUTTON","Отмена",Cancel,28,477,330,36,Tab);
            Native.SendMessageW(controls[Local],0xF1,0,0);
            Native.SendMessageW(controls[Lan],0xF1,0,0);
            Native.EnableWindow(controls[Address],false);
            }
            dpi=(int)Math.Max(96,Native.GetDpiForWindow(window));
            if(!Resize(0))return new(Status.Unavailable);
            outcome=new(Status.Cancelled);
            Native.ShowWindow(window,5);
            if(!Native.IsWindowVisible(window))return new(Status.Unavailable);
            Native.UpdateWindow(window);
            // Safe neutral initial focus, distinct from either choice. Tab
            // traverses both independent mode controls; Space/click activates.
            Native.SetFocus(controls[Cancel]);
            int get;
            while((get=Native.GetMessageW(out var msg,0,0,0))>0)
            {
                if(HandleNavigation(msg))continue;
                if(!Native.IsDialogMessageW(window,ref msg)){Native.TranslateMessage(ref msg);Native.DispatchMessageW(ref msg);}
            }
            return get<0?new(Status.Unavailable):outcome;
        }
        finally
        {
            if(window!=0){if(bindAddress.HasValue)Native.KillTimer(window,1);Native.DestroyWindow(window);}
            visuals?.Dispose();visuals=null;
            controls.Clear();layout.Clear();current=null;
            if(oldDpi!=0)Native.SetThreadDpiAwarenessContext(oldDpi);
        }
    }
    private nint Add(string cls,string text,int id,int x,int y,int w,int h,uint style=0,uint ex=0)
    {
        if(OwnerVisuals.IsPushButton(cls,style))style|=0x0B; // native BUTTON still owns keyboard and click
        nint handle=Native.CreateWindowExW(ex,cls,text,Child|style,0,0,1,1,window,(nint)id,Native.GetModuleHandleW(null),0);
        if(handle==0)throw new InvalidOperationException("Owner setup control unavailable");
        controls.Add(id,handle);layout.Add(id,(x,y,w,h));return handle;
    }
    private void Label(int id,string text,int x,int y,int w,int h)=>Add("STATIC",text,id,x,y,w,h);
    private void Edit(int id,int x,int y,int w,int h,int limit)
    {
        var handle=Add("EDIT","",id,x,y,w,h,Tab|0x80);
        // One extra character beyond the valid bound is intentional: a
        // too-long paste remains invalid instead of truncating into a valid
        // prefix of a fingerprint, address or path.
        Native.SendMessageW(handle,0xC5,limit,0); // EM_LIMITTEXT
    }
    private int Dip(int n)=>(int)Math.Round(n*dpi/96.0);
    private bool Resize(nint suggested)
    {
        int scale=dpi;
        if(!OwnerVisuals.PlaceWindow(window,BaseStyle,(uint)scale,Dip(Width),Dip(Height),suggested)||window==0||dpi!=scale)return false;
        foreach(var (id,control) in controls)
        {
            var box=layout[id];
            if(!Native.MoveWindow(control,Dip(box.X),Dip(box.Y),Dip(box.W),Dip(box.H),true)||window==0||dpi!=scale)return false;
            if(id is Address or CaPath or LeafPin or CaPin or BindAnswer)
            {int margin=Dip(6);Native.SendMessageW(control,0xD3,3,(nint)(margin|(margin<<16)));}
        }
        visuals?.AssignFonts(dpi,controls,id=>id==207?2:id==208?1:0);
        Native.InvalidateRect(window,0,true);
        return true;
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
    private bool HandleNavigation(Native.Message msg)
    {
        // This form contains only ordinary single-line fields and buttons.
        // Traverse its own actual Tab stops explicitly; a focus movement can
        // never activate a mode. Enter starts only when Continue itself has
        // focus (or cancels on Cancel); no implicit/default submit from edits.
        if(msg.Id is not (0x100 or 0x101)||msg.WParam is not (9 or 13 or 27))return false;
        if(msg.Id==0x101)return true;
        if(msg.WParam==13&&(msg.LParam.ToInt64()&0x40000000L)!=0)return true;
        nint focused=GetFocus();
        if(msg.Window!=focused||!controls.ContainsValue(focused))return true;
        if(msg.WParam==9)
        {
            nint next=GetNextDlgTabItem(window,focused,(GetKeyState(0x10)&0x8000)!=0);
            if(next!=0&&controls.ContainsValue(next))Native.SetFocus(next);
        }
        else if(msg.WParam==27)End(new(Status.Cancelled));
        else if(focused==controls[Continue])Command(Continue,0,focused);
        else if(focused==controls[Cancel])Command(Cancel,0,focused);
        return true;
    }
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetNextDlgTabItem(nint window,nint control,[MarshalAs(UnmanagedType.Bool)] bool previous);
    private void Select(Mode next)
    {
        mode=next;
        Native.SendMessageW(controls[Local],0xF1,next==Mode.Local?1:0,0);
        Native.SendMessageW(controls[Lan],0xF1,next==Mode.PrivateLan?1:0,0);
        if(next!=Mode.PrivateLan)Text(Address,""); // no stale hidden IP
        Native.EnableWindow(controls[Address],next==Mode.PrivateLan);
        Text(Message,next==Mode.Local?"Выбран локальный HTTPS. Телефон не подключится к этому адресу.":
            (windowed?"Выбрана частная сеть. После проверки отдельно подтверди BIND в окне.":"Выбрана частная сеть. После проверки отдельно введи BIND в консоли."));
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
                if(bindAddress is {} exact)
                {
                    if(eligible?.Invoke()!=true){End(new(Status.Unavailable));return;}
                    if(PrivateLanPolicy.Confirm(exact,Read(BindAnswer,21))){End(new(Status.BindConfirmed));return;}
                    Text(Message,"Подтверждение не совпадает. Сервер не запущен.");
                    return;
                }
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
    private void CheckBind(){if(bindAddress.HasValue&&eligible?.Invoke()!=true)End(new(Status.Unavailable));}
    private void Paint()
    {
        nint dc=Native.BeginPaint(window,out var paint);
        if(dc==0)return;
        try{PaintScene(dc);}
        finally{Native.EndPaint(window,ref paint);}
    }
    private void PaintScene(nint dc)
    {
        if(dc==0||visuals is null||!Native.GetClientRect(window,out var area))return;
        visuals.BackgroundPaint(dc,area);
        if(bindAddress.HasValue)
        {
            visuals.Card(dc,14,47,712,196);
            visuals.Card(dc,14,249,712,118);
        }
        else
        {
            visuals.Card(dc,14,47,712,158);
            visuals.Card(dc,14,211,712,149);
        }
        visuals.Card(dc,14,bindAddress.HasValue?373:363,712,bindAddress.HasValue?93:103);
        visuals.Card(dc,14,471,712,50);
        foreach(var id in new[]{Address,CaPath,LeafPin,CaPin,BindAnswer})if(layout.TryGetValue(id,out var box))
            visuals.Card(dc,box.X-2,box.Y-3,box.W+4,box.H+6,OwnerVisuals.Surface.Well,6);
    }
    private OwnerVisuals.ButtonRole ButtonStyle(int id)=>id==Continue?OwnerVisuals.ButtonRole.Primary:OwnerVisuals.ButtonRole.Ordinary;
    private nint ControlColors(nint dc,nint control,uint msg)
    {
        if(visuals is null||!controls.ContainsValue(control))return 0;
        int id=controls.First(x=>x.Value==control).Key;
        var surface=id==207?OwnerVisuals.Surface.Ground:
            id is Address or CaPath or LeafPin or CaPin or BindAnswer?OwnerVisuals.Surface.Well:OwnerVisuals.Surface.Card;
        var role=!Native.IsWindowEnabled(control)?OwnerVisuals.TextRole.Disabled:id is 201 or 206 or Message?OwnerVisuals.TextRole.Muted:OwnerVisuals.TextRole.Ink;
        return visuals.Colors(dc,surface,role);
    }
    private void InvalidateControls()
    {
        Native.InvalidateRect(window,0,true);
        foreach(var control in controls.Values)Native.InvalidateRect(control,0,true);
    }
    private static nint WindowProc(nint hwnd,uint msg,nint wp,nint lp)
    {
        var p=current;
        if(p==null||p.window!=hwnd)return Native.DefWindowProcW(hwnd,msg,wp,lp);
        try
        {
            switch(msg)
            {
                case 0x0F:p.Paint();return 0;
                case 0x14:return 1;
                case 0x318:p.PaintScene(wp);return 0;
                case 0x2B:if(p.visuals?.PaintButton(lp,p.controls,p.ButtonStyle)==true)return 1;break;
                case 0x133:case 0x134:case 0x135:case 0x138:
                    var brush=p.ControlColors(wp,lp,msg);if(brush!=0)return brush;break;
                case 0x1A:p.visuals?.ReloadContrast();if(!p.Resize(0)){p.End(new(Status.Unavailable));return 0;}p.InvalidateControls();break;
                case 0x7E:case 0x232: // display/work-area change or end of same-DPI monitor move
                    if(!p.Resize(0))p.End(new(Status.Unavailable));return 0;
                case 0x111:p.Command((int)(wp.ToInt64()&0xffff),(int)((wp.ToInt64()>>16)&0xffff),lp);return 0;
                case 0x113:if(wp==1)p.CheckBind();return 0;
                case 0x02E0:p.dpi=Math.Clamp((int)(wp.ToInt64()&0xffff),48,768);if(!p.Resize(lp))p.End(new(Status.Unavailable));return 0;
                case 0x10:p.End(new(Status.Cancelled));return 0;
                case 0x02:Native.KillTimer(hwnd,1);p.window=0;Native.PostQuitMessage(0);return 0;
            }
        }
        catch(Exception e) when(e is InvalidOperationException or ArgumentException or ExternalException or NotSupportedException)
        {p.End(new(Status.Unavailable));return 0;}
        return Native.DefWindowProcW(hwnd,msg,wp,lp);
    }
}
