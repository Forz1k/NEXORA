"""Exact hosted owner setup form and local selected-read fixture.
No listener, real adapter, private CA, account, cert store, desktop capture or
global input. Actual controls are addressed only after matching the owned PID.
"""
import argparse,ctypes as C,hashlib,json,os,struct,subprocess,tempfile,time,zlib
from ctypes import wintypes as W
from pathlib import Path

CLASS="NEXORA.Connect.OwnerSetup.1"
P=C.c_void_p;UP=C.c_size_t;LP=C.c_ssize_t;I=C.c_int;U=C.c_uint
TEXT=r"C:\Nexora UI fixture\root.pem";IP="192.168.77.42";LEAF="A"*64;CA="B"*64
DATA=b"NEXORA CONNECT OWNED PUBLIC READ PROOF (not a certificate)\n"

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--dotnet",default="dotnet");parser.add_argument("--checks",required=True)
    parser.add_argument("--exe",required=True);parser.add_argument("--evidence",type=Path)
    a=parser.parse_args()
    if os.name!="nt":
        print("NEXORA_OWNER_SETUP_HOSTED_NOT_RUN=requires_windows");return
    assert os.environ.get("GITHUB_ACTIONS")=="true" and os.environ.get("RUNNER_ENVIRONMENT")=="github-hosted" and os.environ.get("NEXORA_CONNECT_SETUP_HOSTED")=="1"
    dll=str(Path(a.checks).resolve());exe=str(Path(a.exe).resolve());count=0
    def check(name,ok):
        nonlocal count
        assert ok,name;count+=1;print("PASS",name,flush=True)
    for argv,code,marker in [([],0,b"--owner-setup"),(["--owner-setup"],3,b"OWNER_SETUP_REJECTED"),
                             (["--owner-setup-windowed"],3,b"OWNER_SETUP_REJECTED"),(["--owner-setup-windowed","--synthetic-store-fixture"],2,b"--owner-setup"),(["--owner-setup","--synthetic-store-fixture"],2,b"--owner-setup")]:
        r=subprocess.run([exe,*argv],stdin=subprocess.DEVNULL,capture_output=True,timeout=10)
        check("normal app-local EXE invocation has no listener (exit "+str(code)+")",r.returncode==code and marker in r.stdout and b"CONNECT " not in r.stdout)
    user=C.WinDLL("user32",use_last_error=True);gdi=C.WinDLL("gdi32",use_last_error=True)
    def fn(lib,name,restype,*argtypes):
        f=getattr(lib,name);f.restype=restype;f.argtypes=argtypes;return f
    fn(user,"SetThreadDpiAwarenessContext",P,P)(P(-4))
    pidof=fn(user,"GetWindowThreadProcessId",U,P,C.POINTER(U))
    cls=fn(user,"GetClassNameW",I,P,C.c_wchar_p,I)
    getchild=fn(user,"GetDlgItem",P,P,I);visible=fn(user,"IsWindowVisible",I,P);enabled=fn(user,"IsWindowEnabled",I,P)
    send_timeout=fn(user,"SendMessageTimeoutW",P,P,U,UP,LP,U,U,C.POINTER(UP))
    style=fn(user,"GetWindowLongPtrW",LP,P,I)
    next_tab=fn(user,"GetNextDlgTabItem",P,P,P,I)
    ctrl_id=fn(user,"GetDlgCtrlID",I,P)
    post=fn(user,"PostMessageW",I,P,U,UP,LP)
    class GuiInfo(C.Structure):
        _fields_=[("size",U),("flags",U),("active",P),("focus",P),("capture",P),
                  ("menuOwner",P),("moveSize",P),("caret",P),("caretRect",W.RECT)]
    guiinfo=fn(user,"GetGUIThreadInfo",I,U,C.POINTER(GuiInfo))
    rect=fn(user,"GetClientRect",I,P,C.POINTER(W.RECT))
    window_rect=fn(user,"GetWindowRect",I,P,C.POINTER(W.RECT))
    to_client=fn(user,"ScreenToClient",I,P,C.POINTER(W.POINT))
    class MonitorInfo(C.Structure):_fields_=[("size",U),("monitor",W.RECT),("work",W.RECT),("flags",U)]
    get_monitor=fn(user,"MonitorFromWindow",P,P,U);monitor_info=fn(user,"GetMonitorInfoW",I,P,C.POINTER(MonitorInfo))
    callback=C.WINFUNCTYPE(I,P,LP);enum=fn(user,"EnumWindows",I,callback,LP)
    def run_case(case,action,bind=False):
        with subprocess.Popen([a.dotnet,dll,"--owner-bind-ui-fixture" if bind else "--owner-setup-ui-fixture",case],stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE) as proc:
            try:
                def own(w):
                    p=U();return bool(w and pidof(w,C.byref(p)) and p.value==proc.pid)
                def windows():
                    found=[]
                    @callback
                    def cb(w,_):
                        if own(w):
                            name=C.create_unicode_buffer(128);cls(w,name,len(name))
                            if name.value==CLASS:found.append(w)
                        return 1
                    assert enum(cb,0);return found
                def wait(predicate,description):
                    end=time.monotonic()+7
                    while time.monotonic()<end:
                        value=predicate()
                        if value:return value
                        if proc.poll() is not None:break
                        time.sleep(.04)
                    raise AssertionError(description)
                def send(w,m,x=0,y=0):
                    assert own(w),"not an owned fixture control"
                    result=UP()
                    assert send_timeout(w,m,x,y,2,2000,C.byref(result)),f"owned message timeout {m:#x}"
                    return LP(result.value).value
                w=wait(lambda:next((h for h in windows() if visible(h)),None),"owned setup window absent")
                assert len(windows())==1
                def child(id):
                    c=getchild(w,id);assert own(c),f"missing owned control {id}";return c
                def verify_layout():
                    whole=W.RECT();info=MonitorInfo(C.sizeof(MonitorInfo));m=get_monitor(w,2)
                    assert m and monitor_info(m,C.byref(info)) and window_rect(w,C.byref(whole))
                    assert info.work.left<=whole.left<whole.right<=info.work.right and info.work.top<=whole.top<whole.bottom<=info.work.bottom
                    viewport=W.RECT();assert rect(w,C.byref(viewport))
                    ids=[107,108,109,200,201,202,203,207]
                    ids+=([110,208] if bind else [101,102,103,104,105,106,204,205,206])
                    boxes={}
                    for id in ids:
                        q=W.RECT();assert window_rect(child(id),C.byref(q))
                        p=W.POINT(q.left,q.top);end=W.POINT(q.right,q.bottom)
                        assert to_client(w,C.byref(p)) and to_client(w,C.byref(end))
                        assert 0<=p.x<end.x<=viewport.right and 0<=p.y<end.y<=viewport.bottom
                        boxes[id]=(p.x,p.y,end.x,end.y)
                    for i,(l,t,r,b) in boxes.items():
                        for j,(ll,tt,rr,bb) in boxes.items():
                            if i<j:assert l>=rr or ll>=r or t>=bb or tt>=b,f"owned setup controls overlap: {i}/{j}"
                    check("owned setup geometry and neutral actions"+(" (bind)" if bind else ""),
                        boxes[108][0]<boxes[107][0] and boxes[108][3]-boxes[108][1]>=30 and boxes[107][3]-boxes[107][1]>=30)
                verify_layout()
                def text(id):
                    buf=C.create_unicode_buffer(512);n=send(child(id),0xd,len(buf),C.addressof(buf))
                    assert 0<=n<len(buf);return buf.value
                def put(id,value):
                    buf=C.create_unicode_buffer(value);assert send(child(id),0xc,0,C.addressof(buf))
                def click(id):
                    c=child(id);assert enabled(c);send(c,0xf5)
                def live():return proc.poll() is None and visible(w)
                if bind:
                    check("owned bind starts blank and names exact synthetic address",text(110)=="" and IP in text(200))
                    action(w,send,child,text,put,click,live,None,None)
                    out,err=proc.communicate(timeout=10)
                    check("owned bind exact outcome "+case,proc.returncode==0 and ("OWNED_BIND_"+case.upper()).encode() in out and b"CONNECT " not in out and not windows())
                    return
                empty=[text(i)=="" for i in [103,104,105,106]]
                unchecked=[send(child(i),0xf0)==0 for i in (101,102)]
                disabled=not enabled(child(103))
                print("NEXORA_OWNER_SETUP_BLANK_FLAGS="+json.dumps({"addressEmpty":empty[0],"caPathEmpty":empty[1],
                    "leafPinEmpty":empty[2],"caPinEmpty":empty[3],"localUnchecked":unchecked[0],
                    "lanUnchecked":unchecked[1],"addressDisabled":disabled},separators=(",",":")),flush=True)
                check("owned setup starts blank/no mode/no listener fixture",all(empty) and all(unchecked) and disabled)
                kinds=[style(child(i),-16)&0xf for i in (101,102)]
                tabs=[bool(style(child(i),-16)&0x10000) for i in (101,102)]
                pushlike=[bool(style(child(i),-16)&0x1000) for i in (101,102)]
                print("NEXORA_OWNER_SETUP_MODE_FLAGS="+json.dumps({"kind":kinds,"tabStop":tabs,"pushLike":pushlike},separators=(",",":")),flush=True)
                check("manual mode choices have two keyboard tab stops",
                      kinds==[2,2] and tabs==[True,True] and pushlike==[True,True] and
                      next_tab(w,child(108),0)==child(101) and next_tab(w,child(101),0)==child(102) and
                      next_tab(w,child(102),0)==child(104))
                def keyboard_local():
                    # Only the owned worker's GUI thread and controls. Never
                    # attach input queues, foreground other windows, or send
                    # global keyboard input. If hosted focus is unavailable,
                    # explicitly report that keyboard evidence is not run.
                    pid=U();thread=pidof(w,C.byref(pid));assert pid.value==proc.pid
                    def focus():
                        g=GuiInfo();g.size=C.sizeof(g)
                        return g.focus if guiinfo(thread,C.byref(g)) and own(g.focus) else None
                    current=focus()
                    if not current:
                        print("NEXORA_OWNER_SETUP_KEYBOARD_NOT_RUN=owned_focus_unavailable",flush=True);return False
                    def key(target,k):
                        assert own(target)
                        assert post(target,0x100,k,1) and post(target,0x101,k,0xc0000001)
                    def diagnostic(stage):
                        f=focus()
                        safe_id=ctrl_id(f) if f and ctrl_id(f) in (101,102,103,104,105,106,107,108) else 0
                        print("NEXORA_OWNER_SETUP_KEYBOARD="+json.dumps({"stage":stage,"focus":safe_id,
                            "localChecked":send(child(101),0xf0)==1,"lanChecked":send(child(102),0xf0)==1,
                            "addressEnabled":bool(enabled(child(103)))},separators=(",",":")),flush=True)
                    def move(target):
                        nonlocal current
                        diagnostic("before_tab")
                        key(current,9)
                        try:current=wait(lambda:focus() if focus()==target else None,"owned Tab focus did not reach expected control")
                        finally:diagnostic("after_tab")
                    # An ordinary Tab path (not global input) reaches Local
                    # without choosing it. Check focus and state separately.
                    for _ in range(8):
                        if current==child(101):break
                        target=next_tab(w,current,0)
                        assert target and own(target) and target!=current
                        move(target)
                        assert send(child(101),0xf0)==send(child(102),0xf0)==0,"Tab changed a blank selection"
                    check("owned Tab reaches local choice without auto-selection",current==child(101) and send(child(101),0xf0)==send(child(102),0xf0)==0)
                    key(current,32)
                    wait(lambda:send(child(101),0xf0)==1,"owned Space did not select local choice")
                    diagnostic("space_local")
                    check("owned Space explicitly selects local choice",send(child(102),0xf0)==0 and not enabled(child(103)))
                    move(child(102))
                    check("owned Tab reaches LAN without changing selected mode",send(child(101),0xf0)==1 and send(child(102),0xf0)==0 and not enabled(child(103)))
                    key(current,32)
                    wait(lambda:send(child(102),0xf0)==1,"owned Space did not select LAN choice")
                    diagnostic("space_lan")
                    check("owned Space explicitly selects LAN choice",send(child(101),0xf0)==0 and enabled(child(103)))
                    move(child(103))
                    check("owned Tab exits choices to IP field without changing mode",send(child(102),0xf0)==1 and send(child(101),0xf0)==0)
                    # These fields are all syntactically valid, but Enter on
                    # the actual focused IP edit must NOT become a default
                    # Continue. The test form does not access any cert/file.
                    put(103,IP);put(104,TEXT);put(105,LEAF);put(106,CA)
                    assert focus()==child(103)
                    key(current,13)
                    # Queue a following Tab and observe its actual focus
                    # change, demonstrating the preceding Enter was handled
                    # rather than relying on a sleep/absence of output.
                    move(child(104))
                    check("owned focused field Enter does not submit valid-looking values",live() and focus()==child(104) and send(child(102),0xf0)==1)
                    return True
                def capture():
                    if not a.evidence:return
                    r=W.RECT();assert own(w) and rect(w,C.byref(r))
                    width,height=r.right,r.bottom;assert 600<=width<=3500 and 350<=height<=3000
                    dc=fn(gdi,"CreateCompatibleDC",P,P)(None)
                    dib=fn(gdi,"CreateDIBSection",P,P,C.c_void_p,U,C.POINTER(P),P,U)
                    sel=fn(gdi,"SelectObject",P,P,P);delete=fn(gdi,"DeleteObject",I,P);del_dc=fn(gdi,"DeleteDC",I,P)
                    printw=fn(user,"PrintWindow",I,P,P,U);flush=fn(gdi,"GdiFlush",I)
                    ptr=P();header=C.create_string_buffer(struct.pack("<IiiHHIIiiII",40,width,-height,1,32,0,width*height*4,0,0,0,0))
                    assert dc
                    bm=dib(dc,header,0,C.byref(ptr),None,0);assert bm and ptr.value
                    old=sel(dc,bm);assert old
                    try:
                        assert printw(w,dc,1);flush();pixels=C.string_at(ptr,width*height*4)
                    finally:sel(dc,old);delete(bm);del_dc(dc)
                    rgb=bytearray(width*height*3);rgb[0::3]=pixels[2::4];rgb[1::3]=pixels[1::4];rgb[2::3]=pixels[0::4]
                    assert len(set(rgb))>5,"owned setup capture appears blank"
                    scan=b"".join(b"\x00"+rgb[i:i+width*3] for i in range(0,len(rgb),width*3))
                    def chunk(n,v):return struct.pack(">I",len(v))+n+v+struct.pack(">I",zlib.crc32(n+v)&0xffffffff)
                    png=b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",width,height,8,2,0,0,0))+chunk(b"IDAT",zlib.compress(scan))+chunk(b"IEND",b"")
                    a.evidence.mkdir(exist_ok=True,parents=True);(a.evidence/"owned-setup-blank.png").write_bytes(png)
                    (a.evidence/"capture.json").write_text(json.dumps({"scope":"OWNED HWND PrintWindow blank synthetic form","size":[width,height],"sha256":hashlib.sha256(png).hexdigest()},indent=2))
                action(w,send,child,text,put,click,live,capture,keyboard_local)
                out,err=proc.communicate(timeout=10)
                expected={"cancel":b"OWNED_SETUP_CANCELLED","local":b"OWNED_SETUP_EXACT_LOCAL","lan":b"OWNED_SETUP_EXACT_LAN"}[case]
                check("owned setup outcome exact "+case,proc.returncode==0 and expected in out and b"CONNECT " not in out and not windows())
            finally:
                if proc.poll() is None:proc.terminate();proc.wait(timeout=5)
    def cancel(w,send,child,text,put,click,live,capture,keyboard):
        capture()
        click(107);check("continue without mode remains form",live() and "Сначала" in text(109))
        click(101);put(104,r"\\server\share\root.pem");put(105,LEAF);put(106,CA)
        click(107);check("actual rejected UNC form input does not submit",live() and "локальный" in text(109))
        click(108)
    def local(w,send,child,text,put,click,live,capture,keyboard):
        keyboard()
        click(102);check("LAN selection enables exact IP only",enabled(child(103)) and send(child(102),0xf0)==1 and send(child(101),0xf0)==0)
        put(103,IP);click(101)
        check("mode change clears hidden address",text(103)=="" and not enabled(child(103)) and send(child(101),0xf0)==1 and send(child(102),0xf0)==0)
        put(104,TEXT);put(105,LEAF);put(106,CA)
        check("valid-looking fields alone never submit",live());click(107)
    def lan(w,send,child,text,put,click,live,capture,keyboard):
        click(102);put(103,"127.0.0.1");put(104,TEXT);put(105,LEAF);put(106,CA)
        click(107);check("loopback is not a phone LAN choice",live() and "частный" in text(109))
        put(103,IP);put(106,"G"*64);click(107)
        check("malformed CA fingerprint does not submit",live() and "CA" in text(109))
        put(106,CA+"B");click(107)
        check("overlong pin is rejected, not a valid truncated prefix",live() and "CA" in text(109))
        put(106,CA);check("LAN selection still needs explicit submit",live());click(107)
    def close(w,send,*rest):send(w,0x10)
    run_case("cancel",cancel);run_case("local",local);run_case("lan",lan);run_case("cancel",close)
    def bind_confirm(w,send,child,text,put,click,live,*rest):
        click(107);check("blank bind never submits",live() and "не совпадает" in text(109))
        put(110,"BIND 192.168.77.43");click(107)
        check("wrong address bind never submits",live() and "не совпадает" in text(109))
        put(110,"BIND "+IP+" ");click(107)
        check("extra character bind never submits",live() and "не совпадает" in text(109))
        put(110,"BIND "+IP);check("exact typed bind still needs separate submit",live());click(107)
    def bind_cancel(w,send,child,text,put,click,live,*rest):
        put(110,"BIND "+IP);click(108)
    def bind_stale(w,send,child,text,put,click,live,*rest):
        put(110,"BIND "+IP) # timer closes when synthetic eligibility expires
    run_case("confirm",bind_confirm,True);run_case("cancel",bind_cancel,True);run_case("cancel",close,True);run_case("stale",bind_stale,True)
    # Actual selected file reader tests. No certificate, trust or network API.
    runner=Path(os.environ["RUNNER_TEMP"]).resolve()
    with tempfile.TemporaryDirectory(prefix="nexora-connect-setup-",dir=runner) as tmp:
        root=Path(tmp);(root/"root.pem").write_bytes(DATA);(root/"sub").mkdir();(root/"sub/root.pem").write_bytes(DATA)
        os.link(root/"root.pem",root/"hardlink.pem") # hardlink count must deny either alias
        (root/"oversized.pem").write_bytes(b"X"*16385);(root/"empty.pem").touch()
        def read(case,ok):
            r=subprocess.run([a.dotnet,dll,"--owner-setup-ca-fixture",str(root),case],stdin=subprocess.DEVNULL,capture_output=True,timeout=12)
            check("actual local CA reader "+case,r.returncode==0 and (b"OWNED_CA_EXACT" if ok else b"OWNED_CA_REJECTED") in r.stdout)
        read("hardlink",False);(root/"hardlink.pem").unlink()
        read("valid",True);read("nested",True)
        read("oversized",False);read("empty",False);read("missing",False)
        junction=root/"junction"
        try:
            r=subprocess.run(["cmd.exe","/d","/c","mklink","/J",str(junction),str(root/"sub")],capture_output=True,timeout=10)
            assert r.returncode==0 and junction.is_dir(),"owned junction fixture unavailable"
            read("junction",False)
        finally:
            if junction.exists():junction.rmdir()
        check("reader fixture unchanged", (root/"root.pem").read_bytes()==DATA and (root/"sub/root.pem").read_bytes()==DATA)
    check("owned setup CA scratch removed",not Path(tmp).exists())
    print("NEXORA_WINDOWED_BIND_FIXTURE=PASS;form=OWNED_HWND;exact_typed_consent;decline;stale;listener=NOT_RUN;actual_lan=NOT_RUN;physical=NOT_RUN",flush=True)
    print("TOTAL",count)
    print("NEXORA_OWNER_SETUP_HOSTED_V46=PASS;form=OWNED_HWND;local_ca=EXACT_READ_ONLY;listener=NOT_RUN;actual_lan=NOT_RUN;physical=NOT_RUN",flush=True)
if __name__=="__main__":main()
