"""Recompute the evidence from the real fixture's Windows counter readings, not a second API."""
import json, math, sys
from pathlib import Path
a=json.loads(Path(sys.argv[1]).read_text(encoding="utf-8-sig"))
assert a["schema"]==1 and a["foreground_confirmed"] and a["wrong_generation_refused"] and a["ordinary_profile_gate_unchanged"] and not a["physical"]
rows=a["readings"]; assert len(rows)==5
found={v["metric"]:v for v in a["metrics"]}; expected={}
def add(metric,tick,value):
    if value is not None and tick>=0:
        expected.setdefault(metric,{})[tick]=value
last=None
for r in rows:
    raw,tick=r["cpu"],r["cpu_tick"]
    if raw and tick>=0 and last and 500<=tick-last[0]<=8000:
        before=last[1]
        k=raw["KernelIncludingIdle"]-before["KernelIncludingIdle"];u=raw["User"]-before["User"];i=raw["Idle"]-before["Idle"]
        if 0<=i<=k and u>=0 and k+u>0: add("CpuPercent",tick,100*(k+u-i)/(k+u))
    last=(tick,raw) if raw and tick>=0 else None
    add("RamUsedMiB",r["memory_tick"],r["used_mib"])
    for key,metric in (("gpu_usage","GpuBusyPercent"),("gpu_temperature","GpuTemperatureC"),("gpu_watts","BoardWatts"),("gpu_mhz","GraphicsMHz")):
        add(metric,r["gpu_tick"],r[key])
    u,c=r["gpu_used_bytes"],r["gpu_total_bytes"]
    if u is not None and c and 0<=u<=c: add("VramUsedMiB",r["gpu_tick"],u/1048576)
assert set(found)==set(expected) and {"CpuPercent","RamUsedMiB"}<=set(found)
for key,times in expected.items():
    real=found[key];stamps=sorted(times);values=times.values()
    sec=sum(b-a for a,b in zip(stamps,stamps[1:]) if b-a<=9000)/1000
    assert real["count"]==len(times) and all(math.isclose(x,y,abs_tol=1e-8) for x,y in [(min(values),real["min"]),(max(values),real["max"]),(sec,real["sampled_seconds"])]),key
print("Verified",len(found),"observed metrics across",len(rows),"real synthetic-window reads; physical qualification NOT_RUN")

# New v11 raw readings include total capacity; reproduce whether a genuine sustained condition was observable.
if rows and "ram_capacity" in rows[0]:
    assert a["pressure_scope_withdrawn"]
    def lane(rows,stamp,used,total):
        run=[];last=None;capacity=None;high=False;old_notice=None;sent=None;epoch=0;out=[]
        for r in rows:
            now,at,u,cap=r["now_ms"],r[stamp],r[used],r[total]
            if None in (u,cap) or not 0<cap<=2**48 or not 0<=u<=cap or not epoch<=at<=now or now-at>5000:
                run=[];last=None;high=False;old_notice=None;epoch=now
            elif last!=at:
                if last is not None and (at-last>9000 or capacity!=cap):
                    run=[];high=False;old_notice=None
                capacity=cap;last=at
                qualifies=(u*100<=cap*88 if high else u*100>=cap*95)
                if qualifies:
                    run.append(at)
                    if len(run)>=(2 if high else 3) and at-run[0]>=(6000 if high else 12000):
                        if high or sent is None or at-sent>=45000:
                            old_notice=(high,at)
                            if not high:sent=at
                        high=not high;run=[]
                else:run=[]
            out.append(old_notice if old_notice and now-old_notice[1]<4000 and last is not None and now-last<=5000 else None)
        return out
    gpu=lane(rows,"gpu_tick","gpu_used_bytes","gpu_total_bytes");ram=lane(rows,"memory_tick","ram_bytes","ram_capacity")
    for r,g,m in zip(rows,gpu,ram):
        watch=(1,g) if g and not g[0] else (2,m) if m and not m[0] else (1,g) if g else (2,m) if m else None
        kind=(2*watch[0]-(0 if watch[1][0] else 1)) if watch else 0
        assert r["pressure_kind"]==kind and r["pressure_stamp"]==(watch[1][1] if watch else None)
    print("Independently reconstructed all real RAM/device-pressure decisions; no fabricated up/down event.")

if rows and "board_temperature" in rows[0]:
    for r in rows:
        t=r["gpu_tick"];fresh=0<=t<=r["now_ms"] and r["now_ms"]-t<5000
        c,b,u,cap=(r[k] for k in ["gpu_temperature","gpu_usage","gpu_used_bytes","gpu_total_bytes"])
        c=c if fresh and c is not None and 0<=c<=130 else None
        b=int(b) if fresh and b is not None and 0<=b<=100 and int(b)==b else None
        if not (fresh and u is not None and cap and 0<cap<=2**48 and 0<=u<=cap):u,cap=None,None
        assert [c,b,u,cap]==[r[k] for k in ("board_temperature","board_busy","board_used","board_capacity")]
        assert [255 if c is None else c,255 if b is None else b,u or 0,cap or 0]==[r[k] for k in ("board_wire_temp","board_wire_busy","board_wire_used","board_wire_capacity")]
        assert r["board_tick"]==(t if any(v is not None for v in (c,b,cap)) else None)
    print("Independently checked native wire sensor representation against real Windows vendor source (unsupported is not measured zero).")
