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
