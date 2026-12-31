"""Recompute all paired metrics from raw owned-window telemetry. Nothing is trimmed."""
import csv
import json
import math
import statistics
import sys
from pathlib import Path

PHASES = ("startup","open_close_off","tabs_off","reversal_off","expanded_idle_off","expanded_static","expanded_rgb","compact_recovery_off","teardown")
COUNTS = {"open_close_off":100, "tabs_off":50, "reversal_off":12}
COUNTERS = ("working_set_bytes","private_bytes","handles","user_objects","gdi_objects")
ORDERS = ("ab1","ba1","ba2","ab2")

def rank(values,p):
    return sorted(values)[math.ceil(p*len(values))-1] if values else None

def read_rows(path,limit,max_rows):
    if not path.is_file() or path.is_symlink() or not 0 < path.stat().st_size <= limit:
        raise ValueError(f"bad trace {path.name}")
    with path.open(encoding="utf-8-sig",newline="") as f:
        rows=list(csv.DictReader(f))
    if not 0<len(rows)<=max_rows or any(r["phase"] not in PHASES for r in rows):
        raise ValueError(f"invalid rows: {path.name}")
    return rows

def reduce_one(path):
    if {p.name for p in path.iterdir()} != {"presents.csv","resources.csv"}:
        raise ValueError(f"invalid trace inventory {path}")
    resources=read_rows(path/"resources.csv",102400,512)
    frames=read_rows(path/"presents.csv",2*1024**2,12000)
    if len(frames)<200:
        raise ValueError("incomplete frame stream")
    out={}
    for phase in PHASES:
        r=[v for v in resources if v["phase"]==phase]
        at=[int(x["at_us"]) for x in frames if x["phase"]==phase]
        if len(r)<2 or r[0]["sample"]!="begin" or r[-1]["sample"]!="end":
            raise ValueError(f"phase endpoints {phase}")
        t=[int(x["at_us"]) for x in r]
        c=[int(x["kernel_100ns"])+int(x["user_100ns"]) for x in r]
        if t!=sorted(t) or at!=sorted(at) or c!=sorted(c):
            raise ValueError(f"nonmonotonic raw {phase}")
        cpu_ms=(c[-1]-c[0])/10000; duration=t[-1]-t[0]
        intervals=[(b-a)/1000 for a,b in zip(at,at[1:])]
        value={"duration_ms":duration/1000,"cpu_ms":cpu_ms,"cpu_one_core_pct":100000*cpu_ms/duration if duration else None,
               "cpu_per_operation_ms":cpu_ms/COUNTS[phase] if phase in COUNTS else None,
               "samples":len(t),"presents":len(at)}
        for p in (50,95,99,100):
            value[f"frame_{p}_ms"]=rank(intervals,p/100)
        for k in COUNTERS:
            z=[int(x[k]) for x in r]
            value.update({k+"_first":z[0],k+"_last":z[-1],k+"_max":max(z),k+"_drift":z[-1]-z[0]})
        out[phase]=value
    return out

def write_csv(path,rows):
    with path.open("w",encoding="utf-8",newline="") as f:
        w=csv.DictWriter(f,fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)

def main(base,groups=None):
    env=json.loads((base/"environment.json").read_text(encoding="utf-8-sig"))
    if groups is None: groups=[("anchor","v314","d")]+([("final","d","cand")] if env["native_candidate_differs"] else [])
    rows=[]; paired=[]; summary=[]
    for group,a,b in groups:
        for pair in ORDERS:
            data={}
            for arm in (a,b):
                key=f"{group}-{pair}-{arm}"
                proc=json.loads((base/(key+"-process.json")).read_text(encoding="utf-8-sig"))
                if proc["exit_code"]!=0 or proc["timed_out"] or proc["arm"]!=arm or proc["slot"]!=f"{group}-{pair}" or "capture=OFF" not in proc["stdout"]:
                    raise ValueError(f"no verified subprocess: {key}")
                data[arm]=reduce_one(base/key)
                for phase,r in data[arm].items():
                    rows.append(dict(group=group,pair=pair,arm=arm,phase=phase,**r))
            for phase in PHASES:
                x,y=data[a][phase],data[b][phase]
                delta=lambda k: y[k]-x[k] if y[k] is not None and x[k] is not None else None
                paired.append(dict(group=group,pair=pair,phase=phase,arm_a=a,arm_b=b,cpu_a_ms=x["cpu_ms"],cpu_b_ms=y["cpu_ms"],
                    cpu_delta_ms=delta("cpu_ms"),cpu_delta_pct=100*delta("cpu_ms")/x["cpu_ms"] if x["cpu_ms"] else None,
                    cpu_per_op_delta_ms=delta("cpu_per_operation_ms"),p95_delta_ms=delta("frame_95_ms"),p99_delta_ms=delta("frame_99_ms"),
                    present_a=x["presents"],present_b=y["presents"]))
        for phase in PHASES:
            rs=[r for r in paired if r["group"]==group and r["phase"]==phase]
            z={"group":group,"phase":phase,"pairs":len(rs),"order":"AB/BA/BA/AB"}
            for k in ("cpu_delta_ms","cpu_delta_pct","cpu_per_op_delta_ms","p95_delta_ms","p99_delta_ms"):
                vals=[r[k] for r in rs if r[k] is not None]
                for metric,fn in (("median",statistics.median),("min",min),("max",max)):
                    z[f"{k}_{metric}"]=fn(vals) if vals else None
            summary.append(z)
    write_csv(base/"arms.csv",rows);write_csv(base/"pairs.csv",paired);write_csv(base/"summary.csv",summary)
    print(f"Arms={len(rows)//len(PHASES)}; complete pairs={len(paired)//len(PHASES)}; no run excluded.")
if __name__=="__main__":
    main(Path(sys.argv[1]))
