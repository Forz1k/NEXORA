"""Hosted no-listener UI proof of the actual OwnerPanel HWND (friend assembly only)."""
import argparse
import ctypes as C
from ctypes import wintypes as W
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import time
import zlib

P=C.c_void_p;UP=C.c_size_t;LP=C.c_ssize_t;I=C.c_int;U=C.c_uint


def main():
    a=argparse.ArgumentParser();a.add_argument('--checks',type=Path,required=True);a.add_argument('--evidence',type=Path,required=True);a=a.parse_args()
    env=os.environ
    assert os.name=='nt' and all(env.get(k)==v for k,v in {
        'GITHUB_ACTIONS':'true','RUNNER_ENVIRONMENT':'github-hosted','RUNNER_OS':'Windows','GITHUB_REPOSITORY':'Forz1k/NEXORA',
        'GITHUB_EVENT_NAME':'push','GITHUB_REF':'refs/heads/design/liquid-reference-rc','NEXORA_CONNECT_SETUP_HOSTED':'1'}.items())
    commit=env['GITHUB_SHA'];assert re.fullmatch('[a-f0-9]{40}',commit)
    event=json.loads(Path(env['GITHUB_EVENT_PATH']).read_text(encoding='utf-8'))
    assert event['repository']['full_name']==env['GITHUB_REPOSITORY'] and event['after']==commit and not event['deleted'] and event['ref']==env['GITHUB_REF']
    assert subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()==commit
    assert not subprocess.check_output(['git','status','--porcelain','--untracked-files=no']).strip()
    assert a.evidence.parent.resolve(strict=True)==Path(env['RUNNER_TEMP']).resolve(strict=True)
    a.evidence.mkdir(exist_ok=False)
    fixture_path=a.checks.resolve(strict=True)
    qr=subprocess.run(['dotnet',str(fixture_path),'--owner-qr-fixture','43210'],capture_output=True,check=True,timeout=10)
    matrix=json.loads(qr.stdout);assert matrix['Origin']=='https://127.0.0.1:43210' and 29<=len(matrix['Rows'])<=41
    user=C.WinDLL('user32',use_last_error=True);gdi=C.WinDLL('gdi32',use_last_error=True)
    def fn(lib,name,result,*args):
        f=getattr(lib,name);f.restype=result;f.argtypes=args;return f
    fn(user,'SetThreadDpiAwarenessContext',P,P)(P(-4))
    pidof=fn(user,'GetWindowThreadProcessId',U,P,C.POINTER(U));cls=fn(user,'GetClassNameW',I,P,C.c_wchar_p,I)
    visible=fn(user,'IsWindowVisible',I,P);enabled=fn(user,'IsWindowEnabled',I,P);getchild=fn(user,'GetDlgItem',P,P,I)
    send_timeout=fn(user,'SendMessageTimeoutW',P,P,U,UP,LP,U,U,C.POINTER(UP));post=fn(user,'PostMessageW',I,P,U,UP,LP)
    rect=fn(user,'GetClientRect',I,P,C.POINTER(W.RECT));window_rect=fn(user,'GetWindowRect',I,P,C.POINTER(W.RECT))
    to_client=fn(user,'ScreenToClient',I,P,C.POINTER(W.POINT));dpi=fn(user,'GetDpiForWindow',U,P)
    callback=C.WINFUNCTYPE(I,P,LP);enum=fn(user,'EnumWindows',I,callback,LP)
    class GuiInfo(C.Structure):
        _fields_=[('size',U),('flags',U),('active',P),('focus',P),('capture',P),('menuOwner',P),('moveSize',P),('caret',P),('caretRect',W.RECT)]
    guiinfo=fn(user,'GetGUIThreadInfo',I,U,C.POINTER(GuiInfo))
    class Hc(C.Structure):_fields_=[('size',U),('flags',U),('scheme',P)]
    class MonitorInfo(C.Structure):_fields_=[('size',U),('monitor',W.RECT),('work',W.RECT),('flags',U)]
    get_monitor=fn(user,'MonitorFromWindow',P,P,U);monitor_info=fn(user,'GetMonitorInfoW',I,P,C.POINTER(MonitorInfo))
    hc=Hc(C.sizeof(Hc));assert fn(user,'SystemParametersInfoW',I,U,U,P,U)(0x42,hc.size,C.byref(hc),0)
    # No listener or live server: this process calls only an existing friend test API and synthetic model.
    proc=subprocess.Popen(['dotnet',str(fixture_path),'--owner-panel-ui-fixture'],stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE)
    def own(w):
        p=U();return bool(w and pidof(w,C.byref(p)) and p.value==proc.pid)
    def wait(predicate,label):
        limit=time.monotonic()+7
        while time.monotonic()<limit and proc.poll() is None:
            if value:=predicate():return value
            time.sleep(.04)
        raise AssertionError(label)
    def windows():
        found=[]
        @callback
        def cb(w,_):
            if own(w):
                b=C.create_unicode_buffer(128);cls(w,b,len(b))
                if b.value=='NEXORA.Connect.OwnerPanel.1':found.append(w)
            return 1
        assert enum(cb,0);return found
    def send(w,m,a=0,b=0):
        assert own(w),'not an owned fixture control';result=UP()
        assert send_timeout(w,m,a,b,2,2000,C.byref(result)),f'owned message {m:#x}'
        return LP(result.value).value
    captures=[]
    try:
        w=wait(lambda:next((h for h in windows() if visible(h)),None),'owned panel absent')
        assert len(windows())==1
        def child(id):
            c=getchild(w,id);assert own(c),f'missing owned control {id}';return c
        def text(id):
            buf=C.create_unicode_buffer(512);n=send(child(id),0xd,len(buf),C.addressof(buf));assert 0<=n<len(buf);return buf.value
        def rows():
            l=child(110);n=send(l,0x18b);assert 0<=n<=2;result=[]
            for i in range(n):
                b=C.create_unicode_buffer(180);assert 0<=send(l,0x189,i,C.addressof(b))<len(b);result.append(b.value)
            return result
        def focus():
            info=GuiInfo(C.sizeof(GuiInfo));assert guiinfo(pidof(w,None),C.byref(info));return info.focus
        def click(id):
            b=child(id);assert enabled(b);send(b,0xf5)
        def geom():
            whole=W.RECT();info=MonitorInfo(C.sizeof(MonitorInfo));m=get_monitor(w,2)
            assert m and monitor_info(m,C.byref(info)) and window_rect(w,C.byref(whole))
            assert info.work.left<=whole.left<whole.right<=info.work.right and info.work.top<=whole.top<whole.bottom<=info.work.bottom
            r=W.RECT();assert rect(w,C.byref(r));boxes={}
            for id in (101,102,103,104,105,106,110,112,113,114,200,201,202,203,204,205,207,208):
                c=child(id);q=W.RECT();assert window_rect(c,C.byref(q))
                l=W.POINT(q.left,q.top);rr=W.POINT(q.right,q.bottom)
                assert to_client(w,C.byref(l)) and to_client(w,C.byref(rr));assert 0<=l.x<rr.x<=r.right and 0<=l.y<rr.y<=r.bottom
                boxes[id]=(l.x,l.y,rr.x,rr.y)
            for id in (101,102,103,104,105,106):assert boxes[id][3]-boxes[id][1]>=30
            for i,(l,t,r,b) in boxes.items():
                for j,(ll,tt,rr,bb) in boxes.items():
                    if i<j:assert l>=rr or ll>=r or t>=bb or tt>=b,f'owned controls overlap: {i}/{j}'
        geom();wait(lambda:focus()==child(110),'initial read-only list focus');assert not enabled(child(102))
        selected=wait(lambda:rows() if len(rows())==2 else None,'synthetic rows missing')
        idx=next(i for i,row in enumerate(selected) if ' · Synthetic Waiting · Запрос' in row)
        l=child(110);assert send(l,0x186,idx)==idx;send(w,0x111,110|(1<<16),l)
        assert enabled(child(102)) and 'Запрос' in text(114)
        # Enter in the read-only list must not approve the request; a following real queued
        # Tab proves the previous key was processed. No global input or foreground manipulation.
        assert post(l,0x100,13,0) and post(l,0x101,13,0)
        assert post(l,0x100,9,0) and post(l,0x101,9,0)
        wait(lambda:focus()==child(102),'queued Enter/Tab not observed');assert any(' · Synthetic Waiting · Запрос' in r for r in rows())
        # Auto-repeat from a held key may arrive on the exact enabled Approve control.
        # Only a fresh Enter is an action; bit30 previous-key-state must be rejected.
        approve=child(102);assert focus()==approve and enabled(approve)
        assert post(approve,0x100,13,0x40000001) and post(approve,0x101,13,0xc0000001)
        assert post(approve,0x100,9,1) and post(approve,0x101,9,0xc0000001)
        wait(lambda:focus()==child(103),'repeated Enter / queued Tab not observed')
        assert any(' · Synthetic Waiting · Запрос' in r for r in rows()),'held Enter approved request'

        def capture(name):
            assert name in ('owner-panel-pending.png','owner-panel-approved.png') and own(w) and visible(w)
            assert text(201)==matrix['Origin'] and not re.search(r'Код: \d{8}',text(112)) and text(112)=='Нет активного приглашения'
            r=W.RECT();assert rect(w,C.byref(r));width,height=r.right,r.bottom;assert 640<=width<=3500 and 450<=height<=3000
            dc=fn(gdi,'CreateCompatibleDC',P,P)(None);assert dc
            dib=fn(gdi,'CreateDIBSection',P,P,P,U,C.POINTER(P),P,U);sel=fn(gdi,'SelectObject',P,P,P)
            delete=fn(gdi,'DeleteObject',I,P);del_dc=fn(gdi,'DeleteDC',I,P);printw=fn(user,'PrintWindow',I,P,P,U);flush=fn(gdi,'GdiFlush',I)
            ptr=P();header=C.create_string_buffer(struct.pack('<IiiHHIIiiII',40,width,-height,1,32,0,width*height*4,0,0,0,0))
            bm=dib(dc,header,0,C.byref(ptr),None,0);assert bm and ptr.value;old=sel(dc,bm);assert old
            try:
                assert printw(w,dc,1);flush();pixels=C.string_at(ptr,width*height*4)
            finally:sel(dc,old);delete(bm);del_dc(dc)
            rows_=matrix['Rows'];n=len(rows_);scale=max(96,dpi(w))/96;dip=lambda k:round(k*scale)
            module=dip(250)//n;x=dip(18)+(dip(264)-n*module)//2;y=dip(78)
            for j,row in enumerate(rows_):
                for i,cell in enumerate(row[::2]):
                    off=4*(width*(y+j*module+module//2)+x+i*module+module//2)
                    assert pixels[off:off+3]==(b'\0'*3 if cell=='█' else b'\xff'*3),'actual QR module mismatch'
            # Exact colour sample from the real owned client at a background-only point.
            if not hc.flags&1:assert pixels[4*(width*dip(4)+dip(4)):4*(width*dip(4)+dip(4))+3]==bytes([0x12,0x0b,0x09])
            rgb=bytearray(width*height*3);rgb[0::3]=pixels[2::4];rgb[1::3]=pixels[1::4];rgb[2::3]=pixels[0::4]
            scan=b''.join(b'\x00'+rgb[i:i+width*3] for i in range(0,len(rgb),width*3))
            def chunk(n,v):return struct.pack('>I',len(v))+n+v+struct.pack('>I',zlib.crc32(n+v)&0xffffffff)
            png=b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',width,height,8,2,0,0,0))+chunk(b'IDAT',zlib.compress(scan))+chunk(b'IEND',b'')
            with (a.evidence/name).open('xb') as f:f.write(png)
            captures.append({'name':name,'sha256':hashlib.sha256(png).hexdigest(),'size':[width,height],'qrCells':n*n})
        capture('owner-panel-pending.png');click(102)
        assert wait(lambda:any(' · Synthetic Waiting · Разрешён, ожидается клиент' in r for r in rows()),'exact approval not visible')
        assert not enabled(child(102));capture('owner-panel-approved.png');click(103)
        assert wait(lambda:len(rows())==1 and ' · Synthetic Connected · Подключён' in rows()[0],'exact revoke did not preserve connected row')
        click(106);stdout,stderr=proc.communicate(timeout=6)
        assert proc.returncode==0 and b'OWNED_OWNER_PANEL_NO_LISTENER=PASS;' in stdout and not windows()
        assert len(captures)==2 and len({c['sha256'] for c in captures})==2
        (a.evidence/'manifest.json').write_text(json.dumps({'head':commit,'tree':subprocess.check_output(['git','rev-parse','HEAD^{tree}'],text=True).strip(),'source':'actual owned PrintWindow client, exact QR at inert fixture origin, no invite','highContrast':bool(hc.flags&1),'listener':False,'physical':False,'frames':captures},indent=2))
        print('NEXORA_OWNER_PANEL_OWNED_VISUAL=PASS;frames=2;QR=EXACT_SYNTHETIC_MATRIX;approval=EXACT;revoke=EXACT;default_enter=INERT;repeat_enter=INERT;work_area=CONTAINED;listener=NOT_RUN;physical=NOT_RUN')
    finally:
        if proc.poll() is None:proc.kill();proc.wait(timeout=6)


if __name__=='__main__':main()
