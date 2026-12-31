"""Reconcile numeric-only output. Flag, do not discard, slow or noisy arms."""
import csv
import json
import statistics
import sys
from pathlib import Path
import importlib.util

sys.dont_write_bytecode = True
src = Path(__file__).resolve().parents[1] / "island316/analyze.py"
spec = importlib.util.spec_from_file_location("reduce316", src)
base = importlib.util.module_from_spec(spec)
spec.loader.exec_module(base)
ROUTES = ("route_pc_ready", "route_pc_unavailable", "route_tools", "route_widgets", "route_aurora")
base.PHASES += ROUTES + ("expanded_rgb09",)
base.COUNTS.update(dict.fromkeys(ROUTES, 5))
def run(out):
    base.main(out, groups=[("final", "v316", "cand")])
    arms = list(csv.DictReader((out/"arms.csv").open(newline="", encoding="utf-8")))
    if len(arms) != 8*len(base.PHASES):
        raise ValueError("Incomplete paired reduction")
    extra=[]
    for p in base.PHASES:
        by_pair=[]
        for pair in base.ORDERS:
            subset = [r for r in arms if r["phase"]==p and r["pair"]==pair]
            a,b = (next(r for r in subset if r["arm"]==arm) for arm in ("v316","cand"))
            n1,n2 = (int(r["presents"]) for r in (a,b))
            d1,d2 = (float(r["duration_ms"]) for r in (a,b))
            c1,c2 = (float(r["cpu_ms"]) for r in (a,b))
            if p in ("expanded_idle_off", "expanded_static", "compact_recovery_off") and n2>n1:
                idle="MORE_PRESENTS_REVIEW"
            else:
                idle="NO_EXTRA" if p in ("expanded_idle_off","expanded_static","compact_recovery_off") else "N/A"
            if p in ROUTES and min(n1,n2)<10:raise ValueError("Missing route motion")
            if p in ("expanded_rgb","expanded_rgb09") and (min(n1,n2)<30 or min(d1,d2)<5500):raise ValueError("RGB workload shortened")
            def diff(key):
                return float(b[key])-float(a[key]) if a[key] and b[key] else None
            extra.append(dict(pair=pair,phase=p,op=base.COUNTS.get(p),base_presents=n1,candidate_presents=n2,
                base_present_hz=1000*n1/d1 if d1 else None,candidate_present_hz=1000*n2/d2 if d2 else None,
                base_cpu_per_present_ms=c1/n1 if n1 else None,candidate_cpu_per_present_ms=c2/n2 if n2 else None,
                delta_cpu_pct=100*(c2-c1)/c1 if c1 else None,delta_p95_ms=diff("frame_95_ms"),delta_p99_ms=diff("frame_99_ms"),
                delta_max_ms=diff("frame_100_ms"),idle_gate=idle))
            by_pair.append(extra[-1])
    base.write_csv(out/"normalized.csv",extra)
    report={}
    for p in base.PHASES:
        rows=[r for r in extra if r["phase"]==p]
        flags=[]
        for metric,threshold in (("delta_cpu_pct",5),("delta_p95_ms",1)):
            values=[r[metric] for r in rows if r[metric] is not None]
            if values and statistics.median(values)>threshold:flags.append(metric)
        if any(r["idle_gate"]=="MORE_PRESENTS_REVIEW" for r in rows):flags.append("idle_extra")
        report[p]={"investigate":flags,"p99_max_resource_tail":"manual review required"}
    (out/"investigation.json").write_text(json.dumps(report,indent=2)+"\n",encoding="utf-8")
if __name__=="__main__":
    run(Path(sys.argv[1]))
