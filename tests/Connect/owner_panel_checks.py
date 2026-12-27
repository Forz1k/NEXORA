"""Owned Windows HWND + HTTPS test only. Called by owner_store_smoke after synthetic
provisioning. No global input, other windows, real LAN, root trust, or user profile.
All private invite/proof values stay in test memory. Optional image is captured
before generating any code in this panel.
"""
import ctypes as C
from ctypes import wintypes as W
import hashlib
import json
from pathlib import Path
import re
import struct
import subprocess
import time
from urllib.parse import urlsplit
import zlib

CLASS_NAME = "NEXORA.Connect.OwnerPanel.1"
P = C.c_void_p
UP = C.c_size_t
LP = C.c_ssize_t
I = C.c_int
U = C.c_uint


def exercise(worker, command, read, out, post, existing_session, exact_url, check, dotnet, qr_dll, evidence=None):
    if worker.poll() is not None or not exact_url.startswith("https://127.0.0.1:"):
        raise ValueError("owned HTTPS loopback fixture required")
    user, gdi = C.WinDLL("user32", use_last_error=True), C.WinDLL("gdi32", use_last_error=True)
    def fn(lib,name,restype,*argtypes):
        f=getattr(lib,name);f.restype=restype;f.argtypes=argtypes;return f
    # Match the panel's per-monitor coordinates for owned-client capture.
    fn(user,"SetThreadDpiAwarenessContext",P,P)(P(-4))
    pidof=fn(user,"GetWindowThreadProcessId",U,P,C.POINTER(U))
    cls=fn(user,"GetClassNameW",I,P,C.c_wchar_p,I)
    getchild=fn(user,"GetDlgItem",P,P,I)
    visible=fn(user,"IsWindowVisible",I,P)
    enabled=fn(user,"IsWindowEnabled",I,P)
    send_timeout=fn(user,"SendMessageTimeoutW",P,P,U,UP,LP,U,U,C.POINTER(UP))
    rect=fn(user,"GetClientRect",I,P,C.POINTER(W.RECT))
    dpi=fn(user,"GetDpiForWindow",U,P)
    callback=C.WINFUNCTYPE(I,P,LP)
    enum=fn(user,"EnumWindows",I,callback,LP)
    def own(w):
        p=U();return bool(w and pidof(w,C.byref(p)) and p.value==worker.pid)
    def windows():
        found=[]
        @callback
        def cb(w,_):
            if own(w):
                name=C.create_unicode_buffer(128);cls(w,name,len(name))
                if name.value==CLASS_NAME:found.append(w)
            return 1
        assert enum(cb,0)
        return found
    def wait(predicate, label, timeout=6):
        end=time.monotonic()+timeout
        while time.monotonic()<end:
            value=predicate()
            if value:return value
            if worker.poll() is not None:break
            time.sleep(.04)
        raise AssertionError(label)
    def send(w,m,a=0,b=0):
        assert own(w),"not an owned control"
        result=UP()
        assert send_timeout(w,m,a,b,2,2000,C.byref(result)),f"owned message timeout {m:#x}"
        return LP(result.value).value
    def child(w,id):
        assert own(w)
        c=getchild(w,id);assert own(c),f"missing owned control {id}"
        return c
    def text(c):
        buf=C.create_unicode_buffer(512);n=send(c,0xd,len(buf),C.addressof(buf))
        assert n>=0 and n<len(buf)
        return buf.value
    def get_rows(w):
        c=child(w,110); count=send(c,0x18b)
        assert 0<=count<=5
        rows=[]
        for i in range(count):
            buf=C.create_unicode_buffer(180)
            assert 0<=send(c,0x189,i,C.addressof(buf))<len(buf)
            rows.append(buf.value)
        return rows
    def select(w,id):
        rows=wait(lambda:get_rows(w) if any(s.startswith(id+" · ") for s in get_rows(w)) else None,
                  "expected device row missing")
        idx=next(i for i,row in enumerate(rows) if row.startswith(id+" · "))
        c=child(w,110)
        assert send(c,0x186,idx)==idx
        # LB_SETCURSEL does not generate LBN_SELCHANGE. Deliver the corresponding
        # exact control notification to our own application, not global input.
        send(w,0x111,110|(1<<16),c)
        return rows[idx]
    def click(w,id):
        c=child(w,id);assert enabled(c),f"button {id} disabled unexpectedly"
        send(c,0xf5) # BM_CLICK only on this owned button
    def open_panel():
        command(worker,"panel")
        w=wait(lambda:next((h for h in windows() if visible(h)),None),"owner panel did not open")
        assert len(windows())==1 and text(child(w,201))==exact_url
        return w
    def close_panel(w):
        click(w,106)
        read(out,"PANEL_CLOSED")
        wait(lambda:not windows(),"owner panel did not close")
    def create_request(w,label):
        click(w,101)
        # Match only the format; never print the invite or include it in errors.
        found=wait(lambda:re.search(r"Код: (\d{8}) · ",text(child(w,112))),"invite code not displayed")
        code=found.group(1)
        rc,d=post("pair",{"code":code,"label":label});assert rc==200
        read(out,"REQUEST ")
        select(w,d["id"])
        return d["id"],d["ticket"]
    def rows_matrix():
        result=subprocess.run([dotnet,str(qr_dll),"--owner-qr-fixture",str(urlsplit(exact_url).port)],
                              text=True,capture_output=True,timeout=10)
        assert result.returncode==0
        data=json.loads(result.stdout)
        assert data["Origin"]==exact_url and 29<=len(data["Rows"])<=41
        return data["Rows"]

    def capture_qr(w):
        # PrintWindow client capture only; never obtain a screen or desktop DC.
        assert own(w) and visible(w)
        r=W.RECT();assert rect(w,C.byref(r))
        width,height=r.right,r.bottom
        assert 600<=width<=3500 and 350<=height<=3000
        dc=fn(gdi,"CreateCompatibleDC",P,P)(None)
        dib=fn(gdi,"CreateDIBSection",P,P,C.c_void_p,U,C.POINTER(P),P,U)
        selectobj=fn(gdi,"SelectObject",P,P,P)
        delete=fn(gdi,"DeleteObject",I,P)
        deletedc=fn(gdi,"DeleteDC",I,P)
        printw=fn(user,"PrintWindow",I,P,P,U)
        flush=fn(gdi,"GdiFlush",I)
        ptr=P();header=C.create_string_buffer(struct.pack("<IiiHHIIiiII",40,width,-height,1,32,0,width*height*4,0,0,0,0))
        assert dc
        bm=dib(dc,header,0,C.byref(ptr),None,0);assert bm and ptr.value
        old=selectobj(dc,bm);assert old
        try:
            assert printw(w,dc,1);flush()
            pixels=C.string_at(ptr,width*height*4)
        finally:
            selectobj(dc,old);delete(bm);deletedc(dc)
        expected=rows_matrix()
        scale=max(96,dpi(w))/96
        dip=lambda n:round(n*scale)
        n=len(expected);module=dip(250)//n
        x=dip(18)+(dip(264)-n*module)//2;y=dip(78)
        assert module>=1 and x+n*module<=width and y+n*module<=height
        for j,row in enumerate(expected):
            for i,cell in enumerate(row[::2]):
                offset=(width*(y+j*module+module//2)+x+i*module+module//2)*4
                rgb=pixels[offset:offset+3]
                assert rgb==(b"\x00"*3 if cell=="█" else b"\xff"*3),"rendered QR cell differs from exact URL matrix"
        if evidence:
            # At this point no invitation has been generated. No credentials in
            # this image; the public synthetic URL and IDs are permitted.
            assert not re.search(r"Код: \d{8}",text(child(w,112)))
            path=Path(evidence);path.mkdir(parents=True,exist_ok=True)
            rgb=bytearray(width*height*3);rgb[0::3]=pixels[2::4];rgb[1::3]=pixels[1::4];rgb[2::3]=pixels[0::4]
            scan=b"".join(b"\x00"+rgb[i:i+width*3] for i in range(0,len(rgb),width*3))
            def chunk(n,v):return struct.pack(">I",len(v))+n+v+struct.pack(">I",zlib.crc32(n+v)&0xffffffff)
            png=b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",width,height,8,2,0,0,0))+chunk(b"IDAT",zlib.compress(scan))+chunk(b"IEND",b"")
            (path/"owned-owner-panel.png").write_bytes(png)
            (path/"capture.json").write_text(json.dumps({"scope":"PrintWindow own synthetic client before invite","size":[width,height],"sha256":hashlib.sha256(png).hexdigest(),"qrCells":n*n},indent=2))
        return n*n

    first=open_panel()
    cells=capture_qr(first)
    check("owner_panel_actual_native_window_and_exact_qr_cells",cells>=29**2)
    assert not enabled(child(first,102))
    req,ticket=create_request(first,"Owner Panel Peer")
    check("owner_panel_request_waits_for_explicit_approval",post("claim",{},ticket)[1].get("status")=="waiting")
    click(first,102)
    result,data=post("claim",{},ticket);assert result==200
    session=data["session"]
    check("owner_panel_approved_exact_device_scope",post("status",{},session)[1]["capabilities"]==["connect.status","connect.disconnect"])
    req,ticket=create_request(first,"Pending close")
    click(first,102)
    close_panel(first)
    check("owner_panel_close_cancels_pending_preserves_connected",post("claim",{},ticket)[0]==403 and post("status",{},session)[0]==200 and post("status",{},existing_session)[0]==200)

    second=open_panel()
    click(second,101)
    code=wait(lambda:re.search(r"Код: (\d{8}) · ",text(child(second,112))),"invite before close").group(1)
    close_panel(second)
    check("owner_panel_close_cancels_unused_invite",post("pair",{"code":code,"label":"Expired Panel"})[0]==403)

    third=open_panel()
    # Find previously connected peer by public ID (retained from first request).
    rows=wait(lambda:get_rows(third) if any("Owner Panel Peer" in row for row in get_rows(third)) else None,"connected peer missing")
    peer_id=next(row.split(" · ",1)[0] for row in rows if " · Owner Panel Peer · " in row)
    select(third,peer_id);click(third,103)
    check("owner_panel_exact_revoke_preserves_other_session",post("status",{},session)[0]==403 and post("status",{},existing_session)[0]==200)
    click(third,104)
    check("owner_panel_revoke_all_explicit",post("status",{},existing_session)[0]==403)
    click(third,105)
    read(out,"PANEL_CLOSED")
    check("owner_panel_worker_stop_no_remaining_owned_window",worker.wait(timeout=8)==0 and not windows())
    print("CONNECT_OWNER_PANEL_V39=PASS;qr=OWNED_PRINTWINDOW_EXACT_ORIGIN_MATRIX;scope=TLS_LOOPBACK;ui=OWNED_HWND;device=synthetic;physical=NOT_RUN",flush=True)
