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
                             (["--owner-setup","--synthetic-store-fixture"],2,b"--owner-setup")]:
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
    next_group=fn(user,"GetNextDlgGroupItem",P,P,P,I)
    post=fn(user,"PostMessageW",I,P,U,UP,LP)
    class GuiInfo(C.Structure):
        _fields_=[("size",U),("flags",U),("active",P),("focus",P),("capture",P),
                  ("menuOwner",P),("moveSize",P),("caret",P),("caretRect",W.RECT)]
    guiinfo=fn(user,"GetGUIThreadInfo",I,U,C.POINTER(GuiInfo))
    rect=fn(user,"GetClientRect",I,P,C.POINTER(W.RECT))
    callback=C.WINFUNCTYPE(I,P,LP);enum=fn(user,"EnumWindows",I,callback,LP)
    def run_case(case,action):
        with subprocess.Popen([a.dotnet,dll,"--owner-setup-ui-fixture",case],stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE) as proc:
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
                def text(id):
                    buf=C.create_unicode_buffer(512);n=send(child(id),0xd,len(buf),C.addressof(buf))
                    assert 0<=n<len(buf);return buf.value
                def put(id,value):
                    buf=C.create_unicode_buffer(value);assert send(child(id),0xc,0,C.addressof(buf))
                def click(id):
                    c=child(id);assert enabled(c);send(c,0xf5)
                def live():return proc.poll() is None and visible(w)
                empty=[text(i)=="" for i in [103,104,105,106]]
                unchecked=[send(child(i),0xf0)==0 for i in (101,102)]
                disabled=not enabled(child(103))
                print("NEXORA_OWNER_SETUP_BLANK_FLAGS="+json.dumps({"addressEmpty":empty[0],"caPathEmpty":empty[1],
                    "leafPinEmpty":empty[2],"caPinEmpty":empty[3],"localUnchecked":unchecked[0],
                    "lanUnchecked":unchecked[1],"addressDisabled":disabled},separators=(",",":")),flush=True)
                check("owned setup starts blank/no mode/no listener fixture",all(empty) and all(unchecked) and disabled)
                kinds=[style(child(i),-16)&0xf for i in (101,102)]
                tabs=[bool(style(child(i),-16)&0x10000) for i in (101,102)]
                groups=[bool(style(child(i),-16)&0x20000) for i in (101,102)]
                print("NEXORA_OWNER_SETUP_RADIO_FLAGS="+json.dumps({"kind":kinds,"tabStop":tabs,"groupStart":groups},separators=(",",":")),flush=True)
                # Win32 radio groups have ONE tab stop; system moves it
                # between members. Verify the actual group and reachable
                # path, not two independent WS_TABSTOP bits.
                check("manual radio group has one neutral keyboard entry",
                      kinds==[4,4] and tabs==[True,False] and groups==[True,False] and
                      next_tab(w,child(108),0)==child(101) and next_tab(w,child(101),0)==child(104) and
                      next_group(w,child(101),0)==child(102) and next_group(w,child(102),0)==child(101))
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
                    # Standard IsDialogMessage navigation should reach the
                    # first radio from a neutral initial focus, without any
                    # mode being checked until explicit keyboard activation.
                    for _ in range(8):
                        if current==child(101):break
                        before=current;key(current,9)
                        current=wait(lambda:focus() if focus()!=before else None,"owned Tab focus did not advance")
                    check("owned Tab reaches local radio without auto-selection",current==child(101) and send(child(101),0xf0)==send(child(102),0xf0)==0)
                    key(current,32)
                    wait(lambda:send(child(101),0xf0)==1,"owned Space did not select local radio")
                    check("owned Space explicitly selects local radio",send(child(102),0xf0)==0 and not enabled(child(103)))
                    # Manual radio style lets the arrow move focus inside
                    # the group without auto-checking; Space then explicitly
                    # chooses the LAN option. Tab leaves the group.
                    key(current,0x28)
                    current=wait(lambda:focus() if focus()==child(102) else None,"owned arrow did not reach LAN radio")
                    check("owned arrow reaches LAN without auto-selection",send(child(101),0xf0)==1 and send(child(102),0xf0)==0)
                    key(current,32)
                    wait(lambda:send(child(102),0xf0)==1,"owned Space did not select LAN radio")
                    check("owned Space explicitly selects LAN radio",send(child(101),0xf0)==0 and enabled(child(103)))
                    key(current,9)
                    wait(lambda:focus() if focus()==child(103) else None,"owned Tab did not exit radio group")
                    check("owned Tab exits selected LAN group to IP field",focus()==child(103))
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
    print("TOTAL",count)
    print("NEXORA_OWNER_SETUP_HOSTED_V46=PASS;form=OWNED_HWND;local_ca=EXACT_READ_ONLY;listener=NOT_RUN;actual_lan=NOT_RUN;physical=NOT_RUN",flush=True)
if __name__=="__main__":main()
