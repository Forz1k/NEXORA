"""V319 diagnostic reduction: raw actual progress, arm and band reconciliation.
Numeric process CPU is independent of synchronous thread wall spans. No final gate."""
from collections import Counter
import csv,importlib.util,json,struct,sys
from pathlib import Path
src=Path(__file__).resolve().parents[2]/'island318/profile/reduce.py'
loader=importlib.util.spec_from_file_location('v318_profile_reducer',src)
old=importlib.util.module_from_spec(loader);loader.loader.exec_module(old)
require=old.require
bands=['0-.25','.25-.5','.5-.75','.75-.9','.9-.98','.98-1']
def f32(n):return struct.unpack('!f',struct.pack('!f',n))[0]
def check_raw(p):
    spans=old.rows(p/'profile-spans.csv');bs=old.rows(p/'progress-bands.csv');fs=old.rows(p/'frame-geometry.csv')
    keys=['calls','inclusive_wall_ns','exclusive_wall_ns']
    totals={};by_band={}; seen=set()
    for row in bs:
        phase,b,s=row['phase'],row['band'],row['section']
        require((phase,b,s)not in seen,'duplicate band row');seen.add((phase,b,s))
        require(b in ['outside','no_geometry','settled','compact',*bands],'bad band')
        vals=tuple(int(row[k])for k in keys)
        require(vals[0]>0 and 0<=vals[2]<=vals[1],'invalid band stats')
        total=totals.setdefault((phase,s),[0,0,0])
        for i in range(3):total[i]+=vals[i]
        if s=='frame':by_band[phase,b]=vals[0]
    expected={(x['phase'],x['section']):[int(x[k]) for k in keys] for x in spans if x['kind']!='phase'}
    require(expected==totals,'band spans do not conserve phase spans')
    actual=Counter();shape_keys={};last={};changes=Counter()
    for i,x in enumerate(fs):
        require(int(x['frame'])==i,'lost frame row')
        p32=struct.unpack('!f', bytes.fromhex(x['progress_bits']))[0]
        require(0<=p32<=1 and x['border'] in ('true','false'),'invalid raw geometry')
        b=x['band']
        if b in bands:
            require(b==bands[sum(p32>=f32(n) for n in [.25,.5,.75,.9,.98])],'wrong band from actual bits')
        elif b=='compact':require(p32==0,'bad compact')
        else:require(b in ('no_geometry','settled'),'bad frame band')
        key=(x['phase'],b);actual[key]+=1
        g=tuple(x[n] for n in ['l','t','r','b','source','border'])
        shape_keys.setdefault(key,set()).add(g);changes[key]+=g!=last.get(key);last[key]=g
    require(actual==Counter(by_band),'frame entry count mismatch')
    return [dict(phase=key[0],band=key[1],frame_entries=count,distinct_panel_rect_source_border=len(shape_keys[key]),band_local_geometry_state_runs=changes[key])for key,count in actual.items()]
def main(root):
    env=json.loads((root/'environment.json').read_text(encoding='utf-8-sig'))
    require(env['capture']=='OFF'and env['physical']=='NOT_RUN','bad scope')
    phases=[];sections=[];probes=[];shape=[]
    for slot in ('profile-ab','profile-ba'):
        for v in ('v316','f','k'):
            p=root/f'{slot}-{v}'
            pr,se,prob=old.reduce_arm(p,slot,v);phases+=pr;sections+=se;probes.append(prob)
            shape.extend(dict(slot=slot,variant=v,**row) for row in check_raw(p))
    for name,data in [('phase-arms',phases),('section-arms',sections),('probe-overhead',probes),('geometry-arms',shape)]:old.dump(root/f'profile-{name}.csv',data)
    paired=[]
    for s in ('profile-ab','profile-ba'):
        for phase in old.OPS:
            for v in ('v316','f'):
                a,b=(next(x for x in phases if x['slot']==s and x['phase']==phase and x['variant']==which) for which in (v,'k'))
                d=lambda key: b[key]-a[key] if None not in (b[key],a[key]) else None
                paired.append(dict(slot=s,phase=phase,baseline=v,candidate='k',cpu_delta_ms=d('process_cpu_ms'),cpu_delta_ms_per_op=d('process_cpu_ms_per_op'),cpu_delta_ms_per_present=d('process_cpu_ms_per_present'),present_delta=d('presents'),p95_gap_delta_ms=d('p95_gap_ms')))
    old.dump(root/'profile-paired-phase.csv',paired)
    print(f'V319 profile only: six instrumented arms, {len(phases)} phases, {len(paired)} paired rows; exact-band/bookkeeping reconciliation passed. Not uninstrumented timing, not physical hardware.')
if __name__=='__main__':main(Path(sys.argv[1]))
