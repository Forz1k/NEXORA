"""Hosted-only smoke through the actual opt-in --island-session Windows entry point.
Requires only CPython stdlib. Captures *only* the owned app's printed client surface.
Does not read or capture desktop/other windows, move the cursor, alter power, or send
global input. Real HWND message dispatch is not equivalent to a physical mouse/test.
"""
import argparse, contextlib, ctypes as C, ctypes.wintypes as W, hashlib, json, os
import pathlib, struct, subprocess, sys, time, zlib


def run(exe, out):
    if not (sys.platform == "win32" and os.getenv("GITHUB_ACTIONS") == "true"
            and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"):
        raise RuntimeError("Only disposable hosted Windows; no owner PC or personal desktop")
    out.mkdir(parents=True, exist_ok=False)
    exe = exe.resolve(strict=True)
    u, g, k = (C.WinDLL(n, use_last_error=True) for n in ("user32", "gdi32", "kernel32"))
    P, I, U, UP = C.c_void_p, C.c_int, C.c_uint, C.c_size_t
    def fn(d, n, ret, *args):
        f = getattr(d, n); f.restype=ret; f.argtypes=args; return f
    find=fn(u,"FindWindowW",P,C.c_wchar_p,C.c_wchar_p)
    pidof=fn(u,"GetWindowThreadProcessId",U,P,C.POINTER(U))
    rect=fn(u,"GetWindowRect",I,P,C.POINTER(W.RECT)); client=fn(u,"GetClientRect",I,P,C.POINTER(W.RECT))
    style=fn(u,"GetWindowLongPtrW",C.c_ssize_t,P,I); fg=fn(u,"GetForegroundWindow",P)
    visible=fn(u,"IsWindowVisible",I,P); iswin=fn(u,"IsWindow",I,P)
    send=fn(u,"SendMessageTimeoutW",C.c_ssize_t,P,U,UP,C.c_ssize_t,U,U,C.POINTER(UP))
    text=fn(u,"GetWindowTextW",I,P,C.c_wchar_p,I)
    dpi=fn(u,"GetDpiForWindow",U,P); fn(u,"SetThreadDpiAwarenessContext",P,P)(P(-4))
    create_dc=fn(g,"CreateCompatibleDC",P,P); delete_dc=fn(g,"DeleteDC",I,P)
    select=fn(g,"SelectObject",P,P,P); delete=fn(g,"DeleteObject",I,P)
    dib=fn(g,"CreateDIBSection",P,P,P,U,C.POINTER(P),P,U)
    printw=fn(u,"PrintWindow",I,P,P,U); flush=fn(g,"GdiFlush",I)
    counters=fn(u,"GetGuiResources",U,P,U)
    handles=fn(k,"GetProcessHandleCount",I,P,C.POINTER(U))
    class Memory(C.Structure):
        _fields_=[("cb",U),("PageFaultCount",U)]+[(s,UP) for s in ("PeakWorkingSetSize","WorkingSetSize","QuotaPeakPagedPoolUsage","QuotaPagedPoolUsage","QuotaPeakNonPagedPoolUsage","QuotaNonPagedPoolUsage","PagefileUsage","PeakPagefileUsage","PrivateUsage")]
    meminfo=fn(k,"K32GetProcessMemoryInfo",I,P,C.POINTER(Memory),U)
    class TIMES(C.Structure):
        _fields_=[("low",U),("high",U)]
    proc_times=fn(k,"GetProcessTimes",I,P,*[C.POINTER(TIMES)]*4)
    def cpu(p):
        a,b,c,d=TIMES(),TIMES(),TIMES(),TIMES()
        assert proc_times(P(int(p._handle)),C.byref(a),C.byref(b),C.byref(c),C.byref(d))
        return ((c.high<<32)+c.low+(d.high<<32)+d.low)/1e7
    def owned(w,p):
        i=U(); return bool(w and pidof(w,C.byref(i)) and i.value==p.pid)
    def bounds(w):
        a=W.RECT(); assert rect(w,C.byref(a)); return (a.left,a.top,a.right-a.left,a.bottom-a.top)
    def label(w):
        buf=C.create_unicode_buffer(150);text(w,buf,len(buf));return buf.value
    def send_owned(p,w,m,a=0,b=0):
        assert owned(w,p); result=UP()
        assert send(w,m,a,b,2,2500,C.byref(result)), f"own message timeout {m:#x}"
        return result.value
    def capture(p,w,name):
        assert owned(w,p) and visible(w); r=W.RECT();assert client(w,C.byref(r))
        width,height=r.right,r.bottom; assert 30<=width<=3000 and 10<=height<=1500
        # 32bpp BI_RGB, top-down. Never gets a screen DC, desktop handle or external pixels.
        hdr=struct.pack("<IiiHHIIiiII",40,width,-height,1,32,0,width*height*4,0,0,0,0)
        bi=C.create_string_buffer(hdr); ptr=P();dc=create_dc(None);assert dc
        bm=dib(dc,bi,0,C.byref(ptr),None,0); assert bm and ptr.value
        old=select(dc,bm); assert old and old!=P(-1).value
        try:
            # Only an owned, freshly started public Island. A layered HWND may not
            # produce client pixels with plain PrintWindow; a blank/sentinel is never evidence.
            buf=None
            for flags in (1,3):  # PW_CLIENTONLY; additionally PW_RENDERFULLCONTENT
                assert owned(w,p) and visible(w)
                C.memset(ptr,0xA7,width*height*4)
                ok=bool(printw(w,dc,flags)); flush()
                current=C.string_at(ptr,width*height*4)
                colors=set(zip(current[2::4],current[1::4],current[0::4]))
                if ok and len(colors)>=5:
                    buf=current
                    break
            if buf is None:
                raise AssertionError(f"owned public client did not print five colors: {name} {width}x{height}")
        finally:
            select(dc,old);delete(bm);delete_dc(dc)
        rgb=bytearray(width*height*3)
        rgb[0::3]=buf[2::4];rgb[1::3]=buf[1::4];rgb[2::3]=buf[0::4]
        scan=b"".join(b"\0"+rgb[i:i+width*3] for i in range(0,len(rgb),width*3))
        def chunk(name,payload):
            return struct.pack(">I",len(payload))+name+payload+struct.pack(">I",zlib.crc32(name+payload)&0xffffffff)
        png=b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",width,height,8,2,0,0,0))+chunk(b"IDAT",zlib.compress(scan))+chunk(b"IEND",b"")
        (out/name).write_bytes(png)
        return {"surface":"owned PrintWindow client, no desktop read","print_flags":flags,"name":name,"size":[width,height],"sha256":hashlib.sha256(png).hexdigest()}
    checks=[]; images=[]; traces=[]
    def check(name,condition):
        if not condition: raise AssertionError(name)
        print("ISLAND_STAGE="+name,flush=True)
        checks.append(name)
    class_name="NEXORA.IntelligentDesktop.Island.1"
    if find(class_name,None): raise RuntimeError("Existing Island; refuse touching it")
    before=fg(); started=time.monotonic()
    p=subprocess.Popen([str(exe),"--island-session"],creationflags=subprocess.CREATE_NO_WINDOW)
    w=None
    def poll(predicate,timeout=4):
        t=time.monotonic()+timeout
        while time.monotonic()<t:
            if predicate(): return True
            if p.poll() is not None: return False
            time.sleep(.015)
        return False
    try:
        def located():
            nonlocal w
            w=find(class_name,None); return owned(w,p) and visible(w)
        check("own_visible_native_window",poll(located,10)); first_ms=(time.monotonic()-started)*1000
        d=dpi(w); check("actual_dpi",48<=d<=768)
        dp=lambda n:(n*d+48)//96
        # Exact restored-K public baseline, independently captured at 96 DPI:
        # 604x36 with opaque core x=208..396; Home 640x552, Timer 408x132.
        # Startup width alone is insufficient: the first morph step already has the destination width.
        compact=(604,36);home=(640,552);timer=(408,132)
        redraww=fn(u,"RedrawWindow",I,P,P,P,U)
        def paint():
            assert owned(w,p) and visible(w) and redraww(w,None,None,0x101)  # invalidate + synchronously paint owner
        def settle(wanted):
            start=time.monotonic(); samples=[]; since=None
            def enough():
                nonlocal since
                now=time.monotonic();x,y=bounds(w)[2:];samples.append([round((now-start)*1000,1),x,y])
                if abs(x-dp(wanted[0]))>1 or abs(y-dp(wanted[1]))>1:
                    since=None;return False
                if since is None: since=now
                return now-since>=.08
            ok=poll(enough)
            traces.append({"target_dip":wanted,"geometry_ms_px":samples})
            if not ok: print("ISLAND_GEOMETRY_MISS="+json.dumps({"expected_dip":wanted,"observed_px":samples[-3:],"dpi":d}),flush=True)
            if ok: paint()
            return ok
        check("compact_initial",settle(compact))
        check("noactivate_toolwindow_style",style(w,-20)&0x08000080==0x08000080)
        check("no_focus_on_launch",fg()==before and fg()!=w)
        check("refuses_mouse_activation",send_owned(p,w,0x21)==3)
        images.append(capture(p,w,"01-compact.png"))
        def click_px(x,y):
            width,height=bounds(w)[2:];assert 0<=x<width and 0<=y<height
            pt=(y<<16)|x
            send_owned(p,w,0x201,1,pt)
            send_owned(p,w,0x202,0,pt)
        def click(x,y): click_px(dp(x),dp(y))
        def core(): click_px(bounds(w)[2]//2,dp(18))
        core();check("real_hwnd_expands",settle(home))
        images.append(capture(p,w,"02-expanded.png"))
        # Restored-K home_bottom: four buttons in --island-session (no installed Studio route).
        # Enter Timer through the third visible Home button; never touch Power or outside the own HWND.
        click(400,519);check("real_timer_management_opens",settle(timer))
        click(211,93);check("visible_timer_started",poll(lambda:label(w).endswith("Таймер запущен")))
        paint();images.append(capture(p,w,"03-timer.png"))
        check("timer_changes_visible_scene",images[-1]["sha256"]!=images[-2]["sha256"])
        click(211,93);check("visible_timer_paused",poll(lambda:label(w).endswith("Таймер на паузе")))
        paint();images.append(capture(p,w,"03b-paused.png"))
        check("same_page_timer_paused_scene_changes",images[-1]["size"]==images[-2]["size"] and images[-1]["sha256"]!=images[-2]["sha256"])
        click(211,93);check("visible_timer_resumed",poll(lambda:label(w).endswith("Таймер запущен")))
        click(317,93);check("timer_cancelled",poll(lambda:label(w)=="NEXORA Island"))
        click(382,93);check("timer_back_to_home",settle(home))
        core();check("actual_hwnd_collapses",settle(compact))
        # Interrupt an active transition repeatedly (native, fixed-target messages).
        for _ in range(7):
            core();time.sleep(.020);core();time.sleep(.012)
        check("interruptions_settle_compact",settle(compact))
        check("no_focus_after_actions",fg()==before and fg()!=w)
        sample=cpu(p); a=time.monotonic();time.sleep(2); idle_wall=time.monotonic()-a;idle_cpu=cpu(p)-sample
        real_handle=P(int(p._handle)); mem=Memory();mem.cb=C.sizeof(mem);hc=U()
        has_mem=bool(meminfo(real_handle,C.byref(mem),mem.cb)); has_handles=bool(handles(real_handle,C.byref(hc)))
        resources={"working_set_bytes":mem.WorkingSetSize if has_mem else None,"private_bytes":mem.PrivateUsage if has_mem else None,"peak_ws_bytes":mem.PeakWorkingSetSize if has_mem else None,"handle_count":hc.value if has_handles else None,"cpu_seconds":idle_cpu,"idle_wall_seconds":idle_wall,"gdi_objects":counters(P(int(p._handle)),0),"user_objects":counters(P(int(p._handle)),1)}
        duplicate=subprocess.run([str(exe),"--island-session"],timeout=5,creationflags=subprocess.CREATE_NO_WINDOW)
        check("second_launch_refuses",duplicate.returncode==2 and owned(w,p))
        # Scoped messages to this application only; NOT real OS suspend or desktop manipulation.
        send_owned(p,w,0x218,4); check("synthetic_suspend_hides",not visible(w))
        send_owned(p,w,0x218,18); check("synthetic_resume_restores",poll(lambda:visible(w)))
        send_owned(p,w,0x10);check("normal_exit_zero",p.wait(5)==0)
        check("owned_hwnd_gone",not iswin(w) or not owned(w,p))
        data={"checks":checks,"count":len(checks),"head":os.getenv("GITHUB_SHA"),"exe_sha256":hashlib.sha256(exe.read_bytes()).hexdigest(),"backend":"GDI native Win32 / hosted only","input":"targeted real HWND messages, not physical input","dpi":d,"first_window_ms":first_ms,"idle":resources,"geometry_traces":traces,"images":images,"not_run":["physical Win10/11, iPhone","GSMTC/media playback","voice/Connect","mixed-DPI layouts, actual games, actual suspend, manual keyboard/UIA","true compositor frametimes, full tree/VRAM benchmarks"]}
        (out/"result.json").write_text(json.dumps(data,ensure_ascii=False,indent=2),encoding="utf-8")
        print("ISLAND_HOSTED_RESULT="+json.dumps(data,ensure_ascii=True))
    finally:
        if p.poll() is None:
            if owned(w,p):
                with contextlib.suppress(Exception):send_owned(p,w,0x10)
            try:p.wait(2)
            except subprocess.TimeoutExpired:p.kill();p.wait(3)
if __name__=="__main__":
    ap=argparse.ArgumentParser();ap.add_argument("--exe",required=True,type=pathlib.Path);ap.add_argument("--out",required=True,type=pathlib.Path);a=ap.parse_args();run(a.exe,a.out)
