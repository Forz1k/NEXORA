"""Offline-only four-arm Gaming Hub benchmark reader. Never starts programs, probes hardware or runs commands."""
from __future__ import annotations

import argparse
import csv
import hashlib
import io
import json
import math
import re
import statistics
import sys
from pathlib import Path
from analyze_presentmon import (InvalidBenchmark, MAX_CSV_BYTES, analyze, bounded_read,
                               finite_float, require, strict_json, swap_address)

MODES = ('off', 'hidden', 'compact', 'expanded')
PIN = '809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a'
FORMAT = 'nexora-gaming-ab-1'
FRAME_METRICS = ('mean_fps','low_1pct_fps','low_0_1pct_fps','p50_frame_ms','p95_frame_ms',
                 'p99_frame_ms','over_50ms_per_min','over_100ms_per_min')
# Optional, time-weighted *context*, deliberately no GPU-per-process approximation.
HARDWARE = {'system_cpu_pct':100, 'adapter_gpu_pct':100, 'system_used_ram_mib':2**31,
            'game_working_set_mib':2**31, 'nexora_private_mib':2**31,
            'nexora_cpu_one_core_pct':100*1024}
WITNESS = ('same_scene','foreground_only','no_loading','mode_observed','no_collector_loss',
           'same_hardware_settings','same_observation_tool_in_all_arms')
CONTROL_KEYS = ('scene_sha256','settings_sha256','driver_and_machine_sha256','game_binary_sha256','observer_sha256')
def require_keys(obj, keys, what):
    require(type(obj) is dict and obj.keys()==set(keys),'invalid '+what+' fields')
def whole(n, lo, hi):
    return type(n) is int and lo<=n<=hi
def digest(b):
    return hashlib.sha256(b).hexdigest()
def require_hash(value):
    require(type(value) is str and re.fullmatch('[a-f0-9]{64}',value) is not None,'SHA256 missing or malformed')

def schedule(seed, blocks):
    require(whole(seed,0,2**32-1) and whole(blocks,5,16),'need a 32-bit seed and 5–16 complete blocks')
    # Balanced Williams rows: each arm appears once at each position and each ordered transition
    # once every four complete blocks. Fixed SHA sorts make schedules repeatable across runtimes.
    def key(*parts): return hashlib.sha256((':'.join(map(str,(seed,*parts)))).encode('ascii')).digest()
    labels=sorted(MODES,key=lambda x:key('arm',x))
    rows=((0,1,3,2),(1,2,0,3),(2,3,1,0),(3,0,2,1))
    return [[labels[x] for x in rows[row]] for cycle in range((blocks+3)//4)
            for row in sorted(range(4),key=lambda j:key('row',cycle,j))][:blocks]

def plan(seed,blocks,duration):
    require(whole(duration,30,300),'window must be 30–300 seconds')
    controls={k:None for k in CONTROL_KEYS}
    controls['observer_sha256']=PIN
    runs=[]
    for i, arms in enumerate(schedule(seed,blocks),1):
        for arm in arms:
            runs.append(dict(block=i,mode=arm,csv=f'b{i:02}-{arm}.csv',csv_sha256=None,
              control_receipt_sha256=None,pid=None,creation_start_filetime=None,creation_end_filetime=None,
              swap_chain=None,measured_start_epoch_ms=None,start_s=None,
              witness={k:False for k in WITNESS},hardware_csv=None,hardware_sha256=None,hardware_time_basis=None))
    return dict(schema=FORMAT,kind='operator_external',game_exe=None,candidate_commit=None,seed=seed,
                blocks=blocks,duration_s=duration,controls=controls,runs=runs)

def local_read(directory, leaf, limit, ext):
    # A single basename, no devices, links/reparse points, traversal, reserved characters or globbing.
    require(type(leaf) is str and re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9_-]{0,62}'+re.escape(ext),leaf) is not None,
            'expected a local ordinary filename')
    require(leaf.split('.')[0].casefold() not in {'aux','nul','prn','con',*[f'com{i}' for i in range(10)],
            *[f'lpt{i}' for i in range(10)]},'reserved filename')
    f=directory/leaf
    require(not f.is_symlink() and (getattr(f.lstat(),'st_file_attributes',0)&0x400)==0 and
            f.resolve(strict=True).parent==directory,'input link/reparse refused')
    return bounded_read(f,limit)

def hardware(raw,start,duration):
    rows=csv.reader(io.StringIO(raw.decode('utf-8-sig')),strict=True)
    require(next(rows,None)==['t_s',*HARDWARE],'hardware header/units')
    lo,hi=start,start+duration
    accum={k:[0.,0.,None] for k in HARDWARE};previous=None
    for i,row in enumerate(rows):
        require(i<10000 and len(row)==1+len(HARDWARE),'hardware rows')
        t=finite_float(row[0]);require(0<=t<=86400,'invalid hardware timestamp')
        vals={k:finite_float(v) if v else None for k,v in zip(HARDWARE,row[1:])}
        require(all(v is None or 0<=v<=HARDWARE[k] for k,v in vals.items()),'hardware value outside its unit range')
        if previous is not None:
            pt,pv=previous;dt=t-pt;require(dt>0,'non-monotonic hardware time')
            a,b=max(pt,lo),min(t,hi)
            if a<b and dt<=3:  # no extension or interpolation across a stale/gapped sensor
                for k,v in vals.items():
                    v0=pv[k]
                    if v is None or v0 is None:continue
                    va=v0+(v-v0)*(a-pt)/dt;vb=v0+(v-v0)*(b-pt)/dt
                    agg=accum[k];agg[0]+=(b-a)*(va+vb)/2;agg[1]+=b-a
                    agg[2]=max(va,vb,agg[2] if agg[2] is not None else -1)
        previous=t,vals
    return {k:dict(coverage_pct=100*n/duration,mean_time_weighted=s/n if n>=.98*duration else None,
                    max_observed=m if n>=.98*duration else None) for k,(s,n,m) in accum.items()}

def median_interval(values, families=6):
    """Exact order-statistic interval for median of paired block deltas (iid block assumption).
    Conservative two-sided Bonferroni 95% family coverage across 3 arms × 2 primary endpoints.
    None when insufficient observations; no arbitrary bootstrap confidence at n=5."""
    n=len(values);ordered=sorted(values)
    rank=max((r for r in range(1,(n+1)//2+1)
              if 2*sum(math.comb(n,j) for j in range(r))*20*families<=2**n),default=0)
    return [ordered[rank-1],ordered[-rank]] if rank else None

def analyze_run(raw,app,run,duration):
    # More restrictive than V16: even if a swap-chain was selected, do not silently omit a second
    # target swap-chain inside the measured window. The trace is explicitly filtered to this game.
    rows=csv.reader(io.StringIO(raw.decode('utf-8-sig'),newline=''),strict=True)
    head=[n.strip().casefold() for n in next(rows,[])]
    from analyze_presentmon import REQUIRED, MAX_ROWS
    require(all(n in head for n in REQUIRED) and len(head)==len(set(head)),'missing PM v1 seconds fields')
    appcol,pidcol,chaincol,tcol,_=[head.index(x) for x in REQUIRED]
    chain=swap_address(run['swap_chain']);start=run['start_s']
    for i,row in enumerate(rows):
        require(i<MAX_ROWS and len(row)==len(head),'frame rows')
        require(row[appcol].casefold()==app.casefold() and row[pidcol]==str(run['pid']),'CSV not scoped to one target')
        if start<=finite_float(row[tcol])<=start+duration:
            require(swap_address(row[chaincol])==chain,'ambiguous swap chain in measurement')
    data=analyze(raw,app,run['pid'],chain,start,duration)
    if data['samples']<5000:data['low_0_1pct_fps']=None
    for threshold in (50,100):
        data[f'over_{threshold}ms_per_min']=60*data[f'long_intervals_over_{threshold}ms']/data['sampled_seconds']
    return data

def manifest_bytes(path):
    require(not str(path).startswith(('//','\\\\')),'network paths are not local evidence')
    path=Path(path).absolute()
    require(not path.is_symlink() and not (getattr(path.lstat(),'st_file_attributes',0)&0x400),'manifest link refused')
    return bounded_read(path,256*1024)

def evaluate(path):
    path=Path(path);rawspec=manifest_bytes(path);directory=path.parent.resolve(strict=True)
    s=json.loads(rawspec.decode('utf-8-sig'),object_pairs_hook=strict_json)
    require_keys(s,('schema','kind','game_exe','candidate_commit','seed','blocks','duration_s','controls','runs'),'manifest')
    require(s['schema']==FORMAT and s['kind'] in ('operator_external','synthetic_fixture'),'unsupported evidence type')
    app=s['game_exe'];require(type(app) is str and re.fullmatch(r'[\w .()-]{1,120}\.exe',app,re.I) is not None,'executable basename only')
    require(type(s['candidate_commit']) is str and re.fullmatch(r'[0-9a-f]{40}',s['candidate_commit']) is not None,'candidate identity')
    controls=s['controls'];require_keys(controls,CONTROL_KEYS,'controls')
    for h in controls.values():require_hash(h)
    require(controls['observer_sha256']==PIN,'observer not pinned PresentMon 2.6.1 x64')
    required=plan(s['seed'],s['blocks'],s['duration_s'])
    controls_id=digest(json.dumps(controls,sort_keys=True,separators=(',',':')).encode('ascii'))
    require(type(s['runs']) is list and len(s['runs'])==len(required['runs']),'incomplete arms/blocks')
    duration=s['duration_s'];seen=set();sensor_seen=set();paths=set();last_end=0;all_runs=[]
    for i,(r,template) in enumerate(zip(s['runs'],required['runs'])):
        try:
            require_keys(r,template,'run');require(whole(r['block'],1,16) and r['block']==template['block'] and r['mode']==template['mode'],'reordered block/arm')
            require(r['control_receipt_sha256']==controls_id,'control receipt mismatch')
            require_keys(r['witness'],WITNESS,'scope receipt');require(all(v is True for v in r['witness'].values()),'scope not attested')
            require(whole(r['pid'],1,2**32-1) and whole(r['creation_start_filetime'],1,2**63-1) and
                    whole(r['creation_end_filetime'],1,2**63-1) and r['creation_start_filetime']==r['creation_end_filetime'],'process generation mismatch')
            epoch=r['measured_start_epoch_ms']
            require(whole(epoch,946684800000,7258118400000) and epoch>=last_end and
                    r['creation_start_filetime']//10000-11644473600000<=epoch,'measurement overlaps/chronology invalid')
            last_end=epoch+duration*1000
            require(type(r['start_s']) in (int,float) and 0<=r['start_s']<=3600 and type(r['swap_chain']) is str,'invalid window')
            require_hash(r['csv_sha256']);data=local_read(directory,r['csv'],MAX_CSV_BYTES,'.csv');h=digest(data)
            require(h==r['csv_sha256'] and h not in seen and r['csv'] not in paths,'duplicate/altered frame capture')
            seen.add(h);paths.add(r['csv']);record=analyze_run(data,app,r,duration)
            hs=r['hardware_sha256'];hf=r['hardware_csv'];sensors=None
            require((hf is None)==(hs is None) and r['hardware_time_basis']==(None if hf is None else 'aligned-to-csv-seconds'),'hardware source or time alignment incomplete')
            if hf is not None:
                require_hash(hs);hw=local_read(directory,hf,1024*1024,'.csv')
                require(digest(hw)==hs and hf not in paths and hs not in sensor_seen,'hardware capture reused/altered')
                sensor_seen.add(hs);paths.add(hf);sensors=hardware(hw,r['start_s'],duration)
            all_runs.append(dict(block=r['block'],mode=r['mode'],frame_csv_sha256=h,hardware_csv_sha256=hs,
                                 frame=record,hardware=sensors))
        except (InvalidBenchmark,OSError,UnicodeError,csv.Error) as exc:
            reason=str(exc) if isinstance(exc,InvalidBenchmark) else type(exc).__name__
            raise InvalidBenchmark('block %s / %s: %s'%(template['block'],template['mode'],reason)) from None
    by=[{r['mode']:r for r in all_runs[i:i+4]} for i in range(0,len(all_runs),4)];contrasts={}
    for mode in MODES[1:]:
        trends={}
        for metric in FRAME_METRICS:
            deltas=[]
            for b in by:
                x,y=b['off']['frame'][metric],b[mode]['frame'][metric]
                # Spike counts are compared as an additive rate: a genuine zero baseline is meaningful.
                deltas.append(None if x is None or y is None else y-x if metric.startswith('over_') else 100*(y/x-1))
            clean=all(v is not None for v in deltas)
            out=dict(paired=deltas,unit='events/min difference' if metric.startswith('over_') else 'percent difference',
                     median=statistics.median(deltas) if clean else None)
            if metric in ('mean_fps','low_1pct_fps'):
                ci=median_interval(deltas) if clean else None;floor=-2 if metric=='mean_fps' else 0
                state='inconclusive' if ci is None else ('within' if ci[0]>=floor else 'outside' if ci[1]<floor else 'inconclusive')
                out.update(interval_family95=ci,predeclared_floor_pct=floor,interpretation=state)
            trends[metric]=out
        hwtrends={}
        for key in HARDWARE:
            ds=[]
            for b in by:
                def value(arm):
                    d=b[arm]['hardware'];return None if d is None else d[key]['mean_time_weighted']
                x,y=value('off'),value(mode);ds.append(None if x is None or y is None else y-x)
            hwtrends[key]=dict(paired_differences=ds,median=statistics.median(ds) if None not in ds else None)
        contrasts[mode]=dict(frame_vs_off=trends,hardware_vs_off=hwtrends)
    return dict(schema=FORMAT,kind=s['kind'],physical_qa='not established by offline analysis',
                source='single target inter-Present-call intervals; not displayed/application/FG FPS',
                seed=s['seed'],blocks=s['blocks'],duration_s=duration,manifest_sha256=digest(rawspec),
                candidate_commit=s['candidate_commit'],controls=controls,controls_id=controls_id,
                runs=all_runs,contrasts=contrasts,anti_cheat_compatibility='NOT_VERIFIED')

def main():
    parser=argparse.ArgumentParser(description=__doc__);cmd=parser.add_subparsers(dest='cmd',required=True)
    gen=cmd.add_parser('plan');gen.add_argument('--seed',type=int,required=True);gen.add_argument('--blocks',type=int,default=8)
    gen.add_argument('--seconds',type=int,default=60);a=cmd.add_parser('analyze');a.add_argument('manifest',type=Path)
    ctrl=cmd.add_parser('controls-id');ctrl.add_argument('manifest',type=Path)
    args=parser.parse_args()
    if args.cmd=='plan':result=plan(args.seed,args.blocks,args.seconds)
    elif args.cmd=='controls-id':
        c=json.loads(manifest_bytes(args.manifest).decode('utf-8-sig'),object_pairs_hook=strict_json)['controls']
        require_keys(c,CONTROL_KEYS,'controls')
        for h in c.values():require_hash(h)
        result=digest(json.dumps(c,sort_keys=True,separators=(',',':')).encode('ascii'))
    else:result=evaluate(args.manifest)
    print(result if type(result) is str else json.dumps(result,indent=2,allow_nan=False))
if __name__=='__main__':
    try:main()
    except (ValueError,TypeError,KeyError,OSError,UnicodeError,csv.Error) as exc:
        # Never echo unsanitized filenames or operator input on fatal errors.
        print(str(exc) if isinstance(exc,InvalidBenchmark) else type(exc).__name__,file=sys.stderr);sys.exit(2)
