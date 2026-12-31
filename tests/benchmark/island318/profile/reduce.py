#!/usr/bin/env python3
"""Independent numeric profile reduction. No wall-span-as-CPU interpretation."""
from pathlib import Path
import csv,json,sys,statistics,math
OPS={'startup':1,'open_close_off':12,'tabs_off':10,'reversal_off':6,'expanded_idle_off':None,'expanded_static':None,'expanded_rgb':None,'compact_recovery_off':None,
     'route_pc_ready':3,'route_pc_unavailable':3,'route_tools':3,'route_widgets':3,'route_aurora':3,'expanded_rgb09':None,'teardown':1}
SLOTS=('profile-ab','profile-ba'); VARIANTS=('v316','f')
def require(c,why):
    if not c:raise ValueError(why)
def rows(path):
    with path.open(encoding='utf-8-sig',newline='')as f:return list(csv.DictReader(f))
def quantile(a,p):
    if not a:return None
    a=sorted(a);return a[math.ceil(p*len(a))-1]
def div(n,d):return n/d if d else None
def dump(path,table):
    require(bool(table),f'empty output {path.name}')
    with path.open('w',encoding='utf-8',newline='')as f:w=csv.DictWriter(f,fieldnames=list(table[0]));w.writeheader();w.writerows(table)
def reduce_arm(path,slot,v):
    res=rows(path/'resources.csv'); pres=rows(path/'presents.csv'); spans=rows(path/'profile-spans.csv')
    require(list(dict.fromkeys(r['phase'] for r in res))==list(OPS),'phase order/identity')
    require(all(x['phase'] in OPS for x in pres),'unexpected present interval')
    require(all(int(b['at_us'])>=int(a['at_us']) and int(b['kernel_100ns'])>=int(a['kernel_100ns']) and int(b['user_100ns'])>=int(a['user_100ns']) for a,b in zip(res,res[1:])),'nonmonotonic process counters')
    require(set(x['phase']for x in spans)==set(OPS)|{'empty_probe'},'profile phase inventory')
    phases=[];sections=[]
    for phase,ops in OPS.items():
        rr=[r for r in res if r['phase']==phase];p=[r for r in pres if r['phase']==phase];ss=[r for r in spans if r['phase']==phase]
        require(len(rr)>=2 and rr[0]['sample']=='begin' and rr[-1]['sample']=='end' and all(r['sample']=='periodic'for r in rr[1:-1]),f'{phase}: interval markers')
        a,b=rr[0],rr[-1];begin,end=int(a['at_us']),int(b['at_us']);wall=end-begin
        cpu=(int(b['kernel_100ns'])-int(a['kernel_100ns'])+int(b['user_100ns'])-int(a['user_100ns']))/10
        require(wall>=0 and cpu>=0,'process interval')
        times=[int(r['at_us'])for r in p];require(all(begin<=t<=end for t in times)and times==sorted(times),'presents outside explicit interval')
        gaps=[(y-x)/1000 for x,y in zip(times,times[1:])];n=len(p)
        require(len({x['section']for x in ss})==len(ss),'duplicate section')
        total=next(x for x in ss if x['section']=='phase_wall');pw=int(total['phase_wall_ns']); require(pw<=wall*1000+1000 and pw>=0,'phase wall exceeds measured interval')
        successes=next((int(x['calls'])for x in ss if x['section']=='present_success'),0)
        require(phase in ('startup','teardown') or successes==n,f'{phase}: successful own presents mismatch')
        if phase in ('expanded_idle_off','expanded_static','compact_recovery_off'):require(n==0,f'{phase}: unexpected presents')
        if phase in ('expanded_rgb','expanded_rgb09'):require(n>15,f'{phase}: no meaningful RGB profile')
        phases.append(dict(slot=slot,variant=v,phase=phase,operations=ops,process_cpu_ms=cpu/1000,process_cpu_ms_per_op=div(cpu/1000,ops),process_cpu_ms_per_present=div(cpu/1000,n),wall_ms=wall/1000,profile_wall_ms=pw/1e6,presents=n,p50_gap_ms=quantile(gaps,.5),p95_gap_ms=quantile(gaps,.95),p99_gap_ms=quantile(gaps,.99),max_gap_ms=max(gaps)if gaps else None))
        for s in ss:
            name=s['section'];kind=s['kind'];calls,inc,exc,mx,secwall=(int(s[x])for x in ('calls','inclusive_wall_ns','exclusive_wall_ns','max_inclusive_wall_ns','phase_wall_ns'))
            require(calls>0 and secwall==pw and 0<=exc<=inc and 0<=mx<=inc and mx<=pw,'invalid wall span')
            require(kind in ('phase','span','count'),'span kind')
            require(kind!='count' or inc==exc==mx==0,'count has time')
            if kind=='phase':require(name=='phase_wall'and calls==1 and inc==mx==pw and exc==0,'bad phase wall marker');continue
            sections.append(dict(slot=slot,variant=v,phase=phase,section=name,kind=kind,calls=calls,inclusive_wall_ms=inc/1e6,exclusive_wall_ms=exc/1e6,max_inclusive_wall_ms=mx/1e6,inclusive_wall_us_per_call=inc/calls/1000,exclusive_wall_us_per_call=exc/calls/1000,inclusive_wall_ms_per_present=div(inc/1e6,n),exclusive_wall_ms_per_present=div(exc/1e6,n),exclusive_wall_ms_per_op=div(exc/1e6,ops),calls_per_present=div(calls,n)))
    probe=[x for x in spans if x['phase']=='empty_probe'];require(len(probe)==2,'empty probe shape');empty=next(x for x in probe if x['section']=='empty_probe');require(int(empty['calls'])==10_000,'empty probe count')
    return phases,sections,dict(slot=slot,variant=v,calls=10000,phase_wall_ns=int(empty['phase_wall_ns']),inclusive_wall_ns=int(empty['inclusive_wall_ns']))
def main(root):
    env=json.loads((root/'environment.json').read_text(encoding='utf-8-sig'));require(env['capture']=='OFF'and env['physical']=='NOT_RUN','profile scope')
    allp=[];alls=[];probes=[]
    for slot in SLOTS:
        for v in VARIANTS:
            p,s,probe=reduce_arm(root/f'{slot}-{v}',slot,v);allp+=p;alls+=s;probes.append(probe)
    dump(root/'profile-phase-arms.csv',allp);dump(root/'profile-section-arms.csv',alls);dump(root/'profile-overhead-probes.csv',probes)
    pp=[];ss=[]
    def lookup(xs,slot,v,phase,section=None):return next((r for r in xs if r['slot']==slot and r['variant']==v and r['phase']==phase and (section is None or r['section']==section)),None)
    def diff(a,b,key):return b[key]-a[key] if a is not None and b is not None and a[key] is not None and b[key] is not None else None
    for phase in OPS:
        for slot in SLOTS:
            a,b=(lookup(allp,slot,v,phase)for v in VARIANTS);pp.append(dict(slot=slot,phase=phase,cpu_delta_ms=diff(a,b,'process_cpu_ms'),cpu_delta_ms_per_op=diff(a,b,'process_cpu_ms_per_op'),cpu_delta_ms_per_present=diff(a,b,'process_cpu_ms_per_present'),present_delta=diff(a,b,'presents'),p95_gap_delta_ms=diff(a,b,'p95_gap_ms')))
        names=sorted({r['section']for r in alls if r['phase']==phase})
        for section in names:
            for slot in SLOTS:
                a,b=(lookup(alls,slot,v,phase,section)for v in VARIANTS);ss.append(dict(slot=slot,phase=phase,section=section,v316_calls=(a or {}).get('calls',0),f_calls=(b or {}).get('calls',0),v316_exclusive_wall_ms=(a or {}).get('exclusive_wall_ms',0),f_exclusive_wall_ms=(b or {}).get('exclusive_wall_ms',0),exclusive_wall_delta_ms=(b or {}).get('exclusive_wall_ms',0)-(a or {}).get('exclusive_wall_ms',0),exclusive_wall_delta_ms_per_present=diff(a,b,'exclusive_wall_ms_per_present'),inclusive_wall_delta_ms_per_present=diff(a,b,'inclusive_wall_ms_per_present')))
    dump(root/'profile-paired-phase.csv',pp);dump(root/'profile-paired-sections.csv',ss)
    print(json.dumps({'arms':4,'phases':len(OPS),'spans':len(alls),'warning':'Instrumented inclusive/exclusive WALL is not CPU. CPU process counters are separate and instrumented; not final timing gate; natural present counts may differ; empty-probe overhead not globally subtracted.'},ensure_ascii=False))
if __name__=='__main__':main(Path(sys.argv[1]))
