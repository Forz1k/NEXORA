"""Actual monitor owner buttons on our own synthetic TLS worker HWND only."""
import ctypes as C
import time

P=C.c_void_p
UP=C.c_size_t
LP=C.c_ssize_t
U=C.c_uint
I=C.c_int

def exercise_monitor_panel(worker, closed_marker, cap, first_session, second_id, second_session, check):
    assert worker.poll() is None
    user=C.WinDLL("user32",use_last_error=True)
    def fn(name,result,*args):
        f=getattr(user,name);f.restype=result;f.argtypes=args;return f
    pidof=fn("GetWindowThreadProcessId",U,P,C.POINTER(U))
    name=fn("GetClassNameW",I,P,C.c_wchar_p,I)
    child=fn("GetDlgItem",P,P,I)
    enabled=fn("IsWindowEnabled",I,P)
    visible=fn("IsWindowVisible",I,P)
    send_timeout=fn("SendMessageTimeoutW",P,P,U,UP,LP,U,U,C.POINTER(UP))
    callback=C.WINFUNCTYPE(I,P,LP)
    enum=fn("EnumWindows",I,callback,LP)
    def own(w):
        p=U();return bool(w and pidof(w,C.byref(p)) and p.value==worker.pid)
    def windows():
        found=[]
        @callback
        def cb(w,_):
            if own(w):
                buf=C.create_unicode_buffer(128);name(w,buf,len(buf))
                if buf.value=="NEXORA.Connect.OwnerPanel.1":found.append(w)
            return 1
        assert enum(cb,0)
        return found
    def wait(predicate,msg,timeout=8):
        end=time.monotonic()+timeout
        while time.monotonic()<end:
            result=predicate()
            if result:return result
            if worker.poll() is not None:break
            time.sleep(.15)
        raise AssertionError(msg)
    def control(w,id):
        assert own(w)
        c=child(w,id);assert own(c)
        return c
    def send(w,m,a=0,b=0):
        assert own(w)
        result=UP()
        assert send_timeout(w,m,a,b,2,2000,C.byref(result)),"owned monitor control timeout"
        return LP(result.value).value
    def select(w,id):
        rows=control(w,110);count=send(rows,0x18b);assert 0<=count<=5
        for i in range(count):
            buf=C.create_unicode_buffer(180)
            assert 0<=send(rows,0x189,i,C.addressof(buf))<len(buf)
            if buf.value.startswith(id+" · "):
                assert send(rows,0x186,i)==i;send(w,0x111,110|(1<<16),rows);return True
        return False
    def text(w,id):
        c=control(w,id);length=send(c,0xe)
        assert 0<=length<=512
        buf=C.create_unicode_buffer(length+1)
        assert send(c,0xd,length+1,C.addressof(buf))==length
        return buf.value
    def click(w,id):
        c=control(w,id);assert enabled(c);send(c,0xf5)
    worker.stdin.write("panel\n");worker.stdin.flush()
    w=wait(lambda:next((h for h in windows() if visible(h)),None),"owned monitor panel missing")
    assert len(windows())==1
    try:
        # Existing paired device without separate monitor grant is selected,
        # not a new pairing or automatically authorized telemetry.
        wait(lambda:select(w,second_id),"exact connected owner row missing")
        check("actual monitor grant button scoped to selected connected row",
            enabled(control(w,115)) and not enabled(control(w,116)) and not cap(second_session))
        click(w,115)
        wait(lambda:text(w,113)=="CPU/RAM разрешён выбранному устройству на 120 секунд." and
            enabled(control(w,116)) and not enabled(control(w,115)),"actual owner grant not confirmed")
        check("actual owner button grants only selected synthetic device",cap(second_session) and cap(first_session))
        click(w,116)
        wait(lambda:enabled(control(w,115)) and not enabled(control(w,116)),"actual monitor revoke not confirmed")
        check("actual owner monitor-only revoke preserves other grant",not cap(second_session) and cap(first_session))
    finally:
        if own(w) and visible(w):click(w,106)
        closed_marker();wait(lambda:not windows(),"owned monitor panel did not close")
    check("actual owner panel exit preserves exact established other grant",cap(first_session) and not cap(second_session))
