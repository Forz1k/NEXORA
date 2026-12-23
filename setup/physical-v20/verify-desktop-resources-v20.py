"""Audit the V20 recorder's exact-run counters. Never asserts functional/physical acceptance."""
import argparse
import json
from pathlib import Path
import re
import statistics
import stat


def require(ok, issue):
    if not ok:
        raise ValueError(issue)


def object_only(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "duplicate JSON field")
        result[key] = value
    return result


def integer(x, lower=0):
    return type(x) is int and x >= lower


def role_facts(row, role, identity=None):
    ensure = ("cpu100ns", "workingSetBytes", "privateBytes", "handles", "threads")
    require(row["role"] == role and integer(row["pid"], 1) and
            re.fullmatch(r"[0-9]{16,19}", row["creationFileTime"]) and
            all(integer(row[k]) for k in ensure), "invalid process metrics")
    pair = row["pid"], row["creationFileTime"]
    require(identity is None or pair == identity, "process generation changed")
    require(row["gpuLoad"] is None and row["vramBytes"] is None and
            row["gpuStatus"] == "NOT_MEASURED_BY_THIS_SAMPLER", "unauthenticated GPU sampling claim")
    return pair


def audit(rows, source, tree, run, requested, step):
    require(all(re.fullmatch(r"[a-f0-9]{40}", x) for x in (source, tree)) and
            re.fullmatch(r"[a-f0-9]{32}",run), "invalid external identity")
    require(len(rows) >= 3, "missing final receipt")
    header, *samples, footer = rows
    require(header["kind"] == "header" and header["schema"] == "nexora.desktop.resource-observation.v20" and
            (header["sourceCommit"], header["sourceTree"], header["runId"]) == (source, tree, run),
            "different test identity")
    require(header["physicalAcceptance"] is False and header["gpuStatus"] == "NOT_MEASURED" and
            header["decoderFramesStatus"] == "SEPARATE_RENDER_TRACE_REQUIRED" and
            (header["secondsRequested"],header["stepSeconds"]) == (requested,step) and
            2 <= step <= 30 and 10 <= requested <= 3600 and step < requested, "unexpected duration or unauthorized evidence")
    require(footer["kind"] == "footer" and footer["status"] in {"COMPLETE_SAMPLING_ONLY","INCOMPLETE"} and
            footer["physicalAcceptance"] is False and integer(footer["elapsedMs"]) and integer(footer["missed"]) and
            footer["samples"] == len(samples), "broken footer")
    host = header["hostPid"],header["hostGeneration"]
    worker = header["workerPid"],header["workerGeneration"]
    require(host[0] != worker[0], "Host and Worker share a PID")
    ids = {}; active = 0; complete = True
    perf = {key:[] for key in ("nativeHost","desktopWorker","studio","sumObserved")}
    max_fields = ("workingSetBytes","privateBytes","handles","threads")
    before = elapsed = -1
    for i, row in enumerate(samples):
        t = row["elapsedMs"]
        require(row["kind"] == "sample" and row["seq"] == i and integer(t) and t > elapsed and
                integer(row["missed"]) and row["missed"] >= before, "out-of-order sample or clock")
        if abs(t - i*step*1000) >= step*1000:
            complete = False
        studio = row["studio"]
        require(isinstance(studio,list) and len(studio) <= 1, "duplicate Studio role")
        role_facts(row["nativeHost"], "native-host", host)
        role_facts(row["desktopWorker"], "desktop-worker", worker)
        if studio:
            p = role_facts(studio[0], "studio")
            require(p[0] not in {host[0],worker[0]}, "Studio conflicts with another role")
        owned = [row["nativeHost"],row["desktopWorker"],*studio]
        for proc in owned:
            k = (proc["pid"],proc["creationFileTime"])
            cpu = proc["cpu100ns"]
            require(cpu >= ids.get(k,0), "owned process CPU clock moved backwards")
            ids[k] = cpu
        for role in ("nativeHost","desktopWorker"):
            perf[role].append(row[role])
        if studio:
            perf["studio"].extend(studio)
            active += 1
        perf["sumObserved"].append({k:sum(p[k] for p in owned) for k in max_fields})
        elapsed, before = t, row["missed"]
    require(footer["elapsedMs"] >= elapsed and footer["missed"] >= before, "inconsistent footer")
    if (footer["status"] != "COMPLETE_SAMPLING_ONLY" or footer["missed"] != 0 or
            elapsed < requested*1000 or len(samples) < (requested+step-1)//step):
        complete = False
    def metrics(values):
        return {key:{"peakSample":max(x[key] for x in values),"medianSample":statistics.median(x[key] for x in values)}
                for key in max_fields} if values else None
    return dict(schema="nexora.desktop.resource-audit.v20",status="COMPLETE_SAMPLING_ONLY" if complete else "INCOMPLETE",
                sourceCommit=source, sourceTree=tree, runId=run, physicalAcceptance=False, sourceSamples=len(samples),
                secondsRequested=requested, stepSeconds=step, lastSampleMs=elapsed, studioPresentSamples=active,
                withoutStudioSamples=len(samples)-active, counters={k:metrics(v) for k,v in perf.items()},
                gamingActions="SEPARATE_PHASE_EVIDENCE_REQUIRED", videoWallRendering="SEPARATE_VISUAL_AND_TECHNICAL_EVIDENCE_REQUIRED",
                cpuDelta100ns={p:samples[-1][p]["cpu100ns"]-samples[0][p]["cpu100ns"] for p in ("nativeHost","desktopWorker")},
                gpu="NOT_MEASURED", note="Sum is observed participants only, not a system tree capture; summed working sets can count shared pages twice.")


def main():
    arg = argparse.ArgumentParser(description=__doc__)
    arg.add_argument("trace",type=Path)
    for k in ("source","tree","run"):
        arg.add_argument("--"+k,required=True)
    arg.add_argument("--seconds",type=int,required=True)
    arg.add_argument("--step",type=int,required=True)
    a = arg.parse_args()
    try:
        # A local, post-run input only. Bound the total and every row; no path comes from its data.
        info=a.trace.lstat()
        require(stat.S_ISREG(info.st_mode) and not getattr(info,"st_file_attributes",0)&0x400 and
                0 < info.st_size <= 16*1024**2,"invalid trace input")
        with a.trace.open("rb") as f:
            data=f.read(16*1024**2+1)
        require(0 < len(data) == info.st_size <= 16*1024**2,"trace length changed")
        lines=data.split(b"\n")
        require(lines.pop() == b"" and len(lines) <= 1810 and all(0 < len(l) <= 16*1024 for l in lines),"truncated or excessive trace")
        result=audit([json.loads(l,object_pairs_hook=object_only) for l in lines],a.source,a.tree,a.run,a.seconds,a.step)
    except (ValueError,TypeError,KeyError,OSError):
        # Schema messages are local literals; unexpected JSON keys/paths are not echoed.
        print(json.dumps({"status":"BLOCKED","reason":"Invalid or incomplete trace identity or schema","physicalAcceptance":False}))
        return 2
    print(json.dumps(result,indent=2))
    return 0 if result["status"]=="COMPLETE_SAMPLING_ONLY" else 1


if __name__=="__main__":
    raise SystemExit(main())
