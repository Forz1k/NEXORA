"""Exact hosted synthetic HTTPS -> separately owner-approved actual WPF preview.
No real LAN, owner profile, account, cert trust change, Studio/Host launch,
wallpaper, settings, or desktop capture. Only exact owned process HWNDs.
"""
import argparse,ctypes as C,hashlib,http.client,json,os,queue,struct,subprocess,threading,time,zlib
from ctypes import wintypes as W
from pathlib import Path
from urllib.parse import urlsplit
from tls_fixture import args,context,fixtures,FIXTURE_DLL

TITLE="NEXORA Connect · Предпросмотр Ночь"
CAP="connect.synthetic-night-preview"
RENDER="PREVIEW_RENDERED_FIXED_NIGHT;wpf=visible;accent=F2B574;settings=not_accessed"
P=C.c_void_p;UP=C.c_size_t;LP=C.c_ssize_t;I=C.c_int;U=C.c_uint

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--dotnet",default="dotnet")
    parser.add_argument("--dll",required=True);parser.add_argument("--normal-dll",required=True)
    parser.add_argument("--evidence",type=Path);a=parser.parse_args()
    if os.name!="nt":
        print("NEXORA_PREVIEW_HOSTED_NOT_RUN=requires_windows_wpf");return
    assert os.environ.get("GITHUB_ACTIONS")=="true" and os.environ.get("RUNNER_ENVIRONMENT")=="github-hosted" and os.environ.get("NEXORA_CONNECT_PREVIEW_HOSTED")=="1"
    dll=str(Path(a.dll).resolve());normal=str(Path(a.normal_dll).resolve())
    count=0
    def check(name,value):
        nonlocal count
        assert value,name;count+=1;print("PASS",name,flush=True)
    def key_files():
        root=Path(os.environ["APPDATA"])/"Microsoft"/"Crypto"
        return {str(p.relative_to(root)) for d in (root/"Keys",root/"RSA") if d.exists() for p in d.rglob("*") if p.is_file()}
    before=key_files()
    user=C.WinDLL("user32",use_last_error=True);gdi=C.WinDLL("gdi32",use_last_error=True)
    def fn(lib,name,restype,*argtypes):
        f=getattr(lib,name);f.restype=restype;f.argtypes=argtypes;return f
    fn(user,"SetThreadDpiAwarenessContext",P,P)(P(-4))
    pidof=fn(user,"GetWindowThreadProcessId",U,P,C.POINTER(U))
    title=fn(user,"GetWindowTextW",I,P,C.c_wchar_p,I)
    cls=fn(user,"GetClassNameW",I,P,C.c_wchar_p,I)
    visible=fn(user,"IsWindowVisible",I,P)
    rect=fn(user,"GetClientRect",I,P,C.POINTER(W.RECT))
    send=fn(user,"SendMessageTimeoutW",P,P,U,UP,LP,U,U,C.POINTER(UP))
    callback=C.WINFUNCTYPE(I,P,LP)
    enum=fn(user,"EnumWindows",I,callback,LP)
    with fixtures(a.dotnet) as f:
        def cert_absent():
            r=subprocess.run([a.dotnet,str(FIXTURE_DLL),"--assert-absent",f["leafPin"],f["caPin"]],text=True,capture_output=True,timeout=10)
            return r.returncode==0
        check("synthetic leaf and CA absent initially",cert_absent())
        def argv(path):return args(a.dotnet,path,f)+["--synthetic-preview-lab"]
        def denied(cmd):
            r=subprocess.run(cmd,input=f["password"]+"\n",text=True,capture_output=True,timeout=10)
            return r.returncode==3 and "PREVIEW_LAB_REJECTED" in r.stdout and "CONNECT " not in r.stdout
        check("ordinary build cannot activate preview lab",denied(argv(normal)))
        check("preview build cannot enter normal TLS",denied(args(a.dotnet,dll,f)))
        check("preview build cannot enter private LAN",denied([a.dotnet,dll,"--tls-private-lan","192.168.77.42",str(f["ca"]),f["leafPin"],f["caPin"]]))
        with subprocess.Popen(argv(dll),stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,bufsize=1,text=True) as worker:
            q=queue.Queue();threading.Thread(target=lambda:[q.put(x.rstrip()) for x in worker.stdout],daemon=True).start()
            def command(value):worker.stdin.write(value+"\n");worker.stdin.flush()
            def read(prefix,timeout=12):
                end=time.monotonic()+timeout
                while time.monotonic()<end:
                    try:x=q.get(timeout=.25)
                    except queue.Empty:continue
                    if x.startswith(prefix):return x
                raise AssertionError("Expected bounded worker marker absent: "+prefix)
            def own(h):
                pid=U();return bool(h and pidof(h,C.byref(pid)) and pid.value==worker.pid)
            def windows(include_hidden=False):
                found=[]
                @callback
                def cb(h,_):
                    if own(h):
                        t=C.create_unicode_buffer(128);c=C.create_unicode_buffer(128)
                        title(h,t,len(t));cls(h,c,len(c))
                        if t.value==TITLE and c.value.startswith("HwndWrapper[") and (include_hidden or visible(h)):found.append(h)
                    return 1
                assert enum(cb,0);return found
            def wait(predicate,reason,timeout=8):
                end=time.monotonic()+timeout
                while time.monotonic()<end:
                    value=predicate()
                    if value:return value
                    if worker.poll() is not None:break
                    time.sleep(.05)
                raise AssertionError(reason)
            def closed():wait(lambda:not windows(True),"owned preview window did not close")
            def close_hwnd(h):
                assert own(h) and h in windows()
                r=UP();assert send(h,0x10,0,0,2,2000,C.byref(r))
            def actual_visual(h):
                assert own(h) and h in windows()
                # Independently inspect exact WPF descendants on this owned
                # HWND only; no global automation root or personal windows.
                ps=r'''
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$e=[System.Windows.Automation.AutomationElement]::FromHandle([IntPtr][long]$env:NX_PREVIEW_HWND)
if($null -eq $e -or $e.Current.ProcessId -ne [int]$env:NX_PREVIEW_PID){throw 'Owned preview root mismatch'}
function Find([string]$id) {
  $c=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
  return $e.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$c)
}
$n=Find 'ConnectPreviewName';$d=Find 'ConnectPreviewDetails';$b=Find 'ConnectPreviewClose'
$ok=$null -ne $n -and $null -ne $d -and $null -ne $b -and $n.Current.ProcessId -eq $e.Current.ProcessId -and $d.Current.ProcessId -eq $e.Current.ProcessId -and $b.Current.ProcessId -eq $e.Current.ProcessId -and $n.Current.Name -eq 'Ночь' -and $d.Current.Name -match 'Тёмная' -and $d.Current.Name -match '#F2B574' -and $d.Current.Name -match 'Меньше движения: да' -and $b.Current.IsEnabled
if(!$ok){throw 'Actual owned preview text mismatch'}
'OWNED_PREVIEW_UIA_EXACT'
'''
                r=subprocess.run(["powershell.exe","-NoProfile","-NonInteractive","-Command",ps],
                                 env=dict(os.environ,NX_PREVIEW_HWND=str(h),NX_PREVIEW_PID=str(worker.pid)),
                                 capture_output=True,timeout=12)
                check("actual WPF owned UI Automation fixed Night text and close button",r.returncode==0 and b"OWNED_PREVIEW_UIA_EXACT" in r.stdout)
                if not a.evidence:return
                # PrintWindow on OWNED WPF client exclusively, not screen DC.
                rr=W.RECT();assert rect(h,C.byref(rr));width,height=rr.right,rr.bottom
                assert 300<=width<=3000 and 150<=height<=2000
                dc=fn(gdi,"CreateCompatibleDC",P,P)(None)
                dib=fn(gdi,"CreateDIBSection",P,P,C.c_void_p,U,C.POINTER(P),P,U)
                sel=fn(gdi,"SelectObject",P,P,P);delete=fn(gdi,"DeleteObject",I,P);del_dc=fn(gdi,"DeleteDC",I,P)
                printw=fn(user,"PrintWindow",I,P,P,U);flush=fn(gdi,"GdiFlush",I)
                ptr=P();header=C.create_string_buffer(struct.pack("<IiiHHIIiiII",40,width,-height,1,32,0,width*height*4,0,0,0,0))
                assert dc
                bm=dib(dc,header,0,C.byref(ptr),None,0);assert bm and ptr.value
                old=sel(dc,bm);assert old
                pixels=None
                try:
                    if printw(h,dc,3):flush();pixels=C.string_at(ptr,width*height*4)
                finally:sel(dc,old);delete(bm);del_dc(dc)
                if pixels is None:
                    print("NEXORA_PREVIEW_CAPTURE_NOT_RUN=owned_printwindow_unavailable",flush=True);return
                # Exact RGB swatch must be present in actual client output;
                # blank/occluded WPF PrintWindow is not visual evidence.
                swatch=sum(pixels[i:i+3]==b"\x74\xb5\xf2" for i in range(0,len(pixels),4))
                if swatch<100:
                    print("NEXORA_PREVIEW_CAPTURE_NOT_RUN=owned_printwindow_no_exact_swatch",flush=True);return
                rgb=bytearray(width*height*3);rgb[0::3]=pixels[2::4];rgb[1::3]=pixels[1::4];rgb[2::3]=pixels[0::4]
                scan=b"".join(b"\x00"+rgb[i:i+width*3] for i in range(0,len(rgb),width*3))
                def chunk(n,v):return struct.pack(">I",len(v))+n+v+struct.pack(">I",zlib.crc32(n+v)&0xffffffff)
                png=b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",width,height,8,2,0,0,0))+chunk(b"IDAT",zlib.compress(scan))+chunk(b"IEND",b"")
                a.evidence.mkdir(exist_ok=True,parents=True)
                (a.evidence/"owned-night-preview.png").write_bytes(png)
                (a.evidence/"capture.json").write_text(json.dumps({"scope":"OWNED_WPF_PRINTWINDOW_FIXED_PUBLIC_PRESET","size":[width,height],"sha256":hashlib.sha256(png).hexdigest(),"exactSwatchPixels":swatch},indent=2))
                check("actual owned WPF preview capture exact Night swatch",swatch>=100)
            try:
                command(f["password"]);url=read("CONNECT https://127.0.0.1:").split()[1];host=urlsplit(url).netloc
                read("Synthetic hosted Night preview only.")
                def post(path,body,proof=None,headers=None):
                    h={"Content-Type":"application/json","Origin":url}
                    if proof:h["X-Nexora-Proof"]=proof
                    if headers:h.update(headers)
                    packet=body if isinstance(body,bytes) else json.dumps(body).encode()
                    c=http.client.HTTPSConnection(host,context=context(f),timeout=7)
                    try:c.request("POST","/v1/"+path,packet,h);r=c.getresponse();data=r.read();return r.status,json.loads(data) if data else {}
                    finally:c.close()
                def pair(label):
                    command("invite");code=read("INVITE ").split()[1]
                    rc,d=post("pair",{"code":code,"label":label});assert rc==200
                    read("REQUEST ");command("approve "+d["id"]);read("APPROVED")
                    rc,x=post("claim",{},d["ticket"]);assert rc==200
                    return d["id"],x["session"]
                def grant(id):
                    command("allow-preview "+id);assert read("PREVIEW_ALLOWED")=="PREVIEW_ALLOWED"
                def request(proof):
                    rc,x=post("preview/request",{"kind":"night"},proof);assert rc==200 and x["phase"]=="pending" and x["kind"]=="night"
                    assert read("PREVIEW_REQUEST ").split()[1]==x["id"];return x["id"]
                def phase(proof,id,expected):
                    rc,x=post("preview/status",{"id":id},proof);return rc==200 and x=={"id":id,"kind":"night","phase":expected}
                def approve(id):
                    command("approve-preview "+id)
                    assert read("PREVIEW_RENDERED_FIXED_NIGHT")==RENDER
                    assert read("PREVIEW_SHOWN")=="PREVIEW_SHOWN"
                    return wait(lambda:windows()[0] if len(windows())==1 else None,"exact owned WPF preview absent")
                def revoke(id):
                    command("revoke-preview "+id);assert read("PREVIEW_REVOKED")=="PREVIEW_REVOKED"
                da,sa=pair("Preview A");db,sb=pair("Preview B")
                check("actual device pairing alone no preview capability",CAP not in post("status",{},sa)[1]["capabilities"] and post("preview/request",{"kind":"night"},sa)[0]==403 and not windows())
                grant(da)
                check("separate exact owner capability grant",CAP in post("status",{},sa)[1]["capabilities"] and CAP not in post("status",{},sb)[1]["capabilities"])
                check("closed remote preview request schema",post("preview/request",{"kind":"games"},sa)[0]==403 and post("preview/request",{"kind":"night","path":"x"},sa)[0]==400 and post("preview/request",{"kind":"night"},sb)[0]==403)
                check("foreign Origin denied before preview request",post("preview/request",{"kind":"night"},sa,{"Origin":"https://127.0.0.1:1"})[0]==403)
                id=request(sa)
                check("actual pending request never opens local preview",phase(sa,id,"pending") and not windows() and post("preview/request",{"kind":"night"},sa)[0]==403)
                check("cross-device preview status/cancel and remote owner endpoint denied",
                      post("preview/status",{"id":id},sb)[0]==403 and post("preview/cancel",{"id":id},sb)[0]==403 and post("preview/approve",{"id":id},sa)[0]==404)
                command("approve-preview 00000000000000000000000000000000")
                check("wrong local approval does not open preview",read("PREVIEW_DENIED")=="PREVIEW_DENIED" and not windows())
                grant(db)
                check("another granted device cannot open concurrent request",post("preview/request",{"kind":"night"},sb)[0]==403)
                h=approve(id)
                check("separately approved actual rendered WPF receipt",phase(sa,id,"shown") and own(h) and len(windows())==1)
                actual_visual(h)
                command("approve-preview "+id)
                check("approval replay cannot reopen",read("PREVIEW_DENIED")=="PREVIEW_DENIED" and post("preview/request",{"kind":"night"},sa)[0]==403)
                check("remote cancel received for exact preview",post("preview/cancel",{"id":id},sa)[0]==204 and phase(sa,id,"cancelled"));closed()
                check("cancel closes only owned preview and one-shot grant stays consumed",not windows() and post("preview/request",{"kind":"night"},sa)[0]==403)
                # Revoke while an actual WPF preview is visible.
                other=request(sb);h=approve(other);revoke(db);closed()
                check("owner capability revoke closes actual preview but pairing remains",not windows() and post("preview/status",{"id":other},sb)[0]==403 and CAP not in post("status",{},sb)[1]["capabilities"])
                revoke(da);grant(da)
                id=request(sa);command("reject-preview "+id)
                check("owner rejects pending request with no window",read("PREVIEW_REJECTED")=="PREVIEW_REJECTED" and phase(sa,id,"denied") and not windows())
                revoke(da);grant(da)
                id=request(sa);h=approve(id);close_hwnd(h);closed()
                wait(lambda:phase(sa,id,"closed"),"closed receipt not recorded")
                check("actual owner window close terminal receipt",phase(sa,id,"closed") and post("preview/request",{"kind":"night"},sa)[0]==403)
                revoke(da);grant(da)
                id=request(sa);h=approve(id)
                wait(lambda:not windows(True),"visible preview lease did not close",timeout=24)
                check("actual twenty-second preview expiry closes owned window",phase(sa,id,"expired"))
                # One more fresh grant tests process termination while shown.
                revoke(da);grant(da)
                id=request(sa);h=approve(id)
                command("quit");check("owned worker shutdown with active preview",worker.wait(timeout=10)==0 and not windows())
            finally:
                if worker.poll() is None:worker.terminate();worker.wait(timeout=5)
        end=time.monotonic()+5
        while key_files()-before and time.monotonic()<end:time.sleep(.1)
        check("synthetic cert and observed key cleanup",cert_absent() and not(key_files()-before))
    print("TOTAL",count)
    print("NEXORA_CONNECT_PREVIEW_HOSTED_V49=PASS;tls=loopback;wpf=owned_shared_studio_preview;action=preview_only;settings=NOT_ACCESSED;lan=NOT_RUN;physical=NOT_RUN",flush=True)
if __name__=="__main__":main()
