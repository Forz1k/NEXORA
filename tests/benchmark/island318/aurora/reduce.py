#!/usr/bin/env python3
"""Independent exploratory Aurora G/clip reduction; real present gaps, not FPS."""
import csv, json, math, re, statistics, sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from analyze import req, read, js, csv_out, rank, pct
PAIRS=("ab1","ba1","ba2","ab2")
RES=("private_bytes","working_set_bytes","handles","user_objects","gdi_objects")
G="d7c7b4d074635a962f19dc2be9710a4f44f0ee8d"
GT="07407dab4ea7e2c2f0ad1101dc2801248b37f2f5"
CYCLES=20

def arm(root,pair,variant,env,bins):
    slot='aurora-'+pair
    key=slot+'-'+variant
    p=root/key
    rec=js(root/(key+'-process.json'))
    out=rec['stdout']; binary=bins[variant]
    req(rec['slot']==slot and rec['arm']==variant and rec['exit_code']==0 and not rec['timed_out'],'exact owned receipt')
    req(f"NX318_AURORA_SOURCE slot={slot} arm={variant} head={binary['commit']} tree={binary['tree']} candidate={env['candidate']}" in out,'source provenance')
    m=re.search(r'NX318_AURORA_EXPERIMENT_PASS cycles=20 presents=(\d+) moving=(\d+) own_window_closed=YES desktop=NOT_CAPTURED providers=OFF capture=OFF',out)
    req(m is not None and 'test result: ok. 1 passed; 0 failed' in out,'bounded successful receipt')
    geom=re.findall(r'NX318_AURORA_GEOMETRY dpi=(\d+) compact=(\d+x\d+) expanded=(\d+x\d+)',out)
    req(len(geom)==1,'geometry marker')
    req({x.name for x in p.iterdir()}=={'resources.csv','presents.csv','cycles.csv'},'unexpected raw inventory')
    rr=read(p/'resources.csv',102400,512)
    fr=read(p/'presents.csv',2*1024**2,12000)
    cy=read(p/'cycles.csv',32768,20)
    req(len(cy)==CYCLES and int(m[1])==len(fr),'cycle/present count')
    req(all(r['phase']=='route_aurora'for r in rr+fr),'unexpected phase')
    req(rr[0]['sample']=='begin' and rr[-1]['sample']=='end'and all(r['sample']=='periodic'for r in rr[1:-1]),'exact bounded resource interval')
    req(all(int(b[k])>=int(a[k])for a,b in zip(rr,rr[1:]) for k in ('at_us','kernel_100ns','user_100ns')),'monotonic process counters')
    a,b=rr[0],rr[-1]
    begin,end=int(a['at_us']),int(b['at_us'])
    ts=[int(r['at_us'])for r in fr]
    req(0<end-begin<60_000_000 and len(ts)>40 and all(begin<=x<=end for x in ts)and ts==sorted(ts),'successful own present timestamps')
    req(all(r['cache'] in ('0','1') and (r['progress']==''or math.isfinite(float(r['progress']))and 0<=float(r['progress'])<=1)for r in fr),'present metadata')
    moving=[int(r['at_us'])for r in fr if r['progress'] and 0<float(r['progress'])<1]
    previous=begin
    count=0
    for i,c in enumerate(cy,1):
        start,opened,closed=(int(c[k])for k in ('begin_us','opened_us','closed_us'))
        opc,clc=(int(c[k])for k in ('opening_moving_presents','closing_moving_presents'))
        req(int(c['cycle'])==i and previous<=start<opened<closed<=end and opc>0 and clc>0,'cycle bounds/order')
        req(opc==sum(start<=t<=opened for t in moving) and clc==sum(opened<t<=closed for t in moving),'independent per-cycle frame count')
        count+=opc+clc;previous=closed
    req(count==len(moving)==int(m[2]),'all moving presentations reconciled')
    kernel=(int(b['kernel_100ns'])-int(a['kernel_100ns']))/10_000
    user=(int(b['user_100ns'])-int(a['user_100ns']))/10_000
    cpu=kernel+user
    req(cpu>0,'zero process CPU not comparable')
    wall=(end-begin)/1000
    gaps=[(t-s)/1000 for s,t in zip(ts,ts[1:])]
    row=dict(pair=pair,arm=variant,cycles=CYCLES,dpi=geom[0][0],compact=geom[0][1],expanded=geom[0][2],wall_ms=wall,kernel_ms=kernel,user_ms=user,cpu_ms=cpu,cpu_per_cycle_ms=cpu/CYCLES,cpu_per_present_ms=cpu/len(ts),presents=len(ts),moving_presents=len(moving),present_rate_hz=len(ts)*1000/wall,p50_gap_ms=rank(gaps,.5),p95_gap_ms=rank(gaps,.95),p99_gap_ms=rank(gaps,.99),max_gap_ms=max(gaps))
    for k in RES:
        nums=[int(r[k])for r in rr];req(min(nums)>=0,'invalid resource counter');row.update({k+'_first':nums[0],k+'_last':nums[-1],k+'_max':max(nums)})
    return row

def main(root):
    env=js(root/'environment.json');bins=js(root/'binaries.json')
    req(env['g']==G and env['g_tree']==GT and env['cycles']==CYCLES and env['warmup_cycles']==1 and env['capture']==env['providers']==env['profile_instrumentation']=='OFF'and env['physical']=='NOT_RUN','benchmark scope')
    req(set(bins)=={'g','clip'}and bins['g']['commit']==G and bins['g']['tree']==GT and bins['clip']['commit']==env['candidate'] and bins['clip']['tree']==env['tree'],'binary identities')
    expected={f'aurora-{pair}-{v}'for pair in PAIRS for v in ('g','clip')}
    req({p.name for p in root.iterdir()if p.is_dir()}==expected,'arm inventory')
    arms=[];pairs=[]
    for pair in PAIRS:
        a,b=(arm(root,pair,v,env,bins)for v in ('g','clip'))
        arms.extend([a,b])
        req(all(a[k]==b[k]for k in ('dpi','compact','expanded','cycles')),'viewport/workload mismatch')
        pairs.append(dict(pair=pair,cpu_g_ms=a['cpu_ms'],cpu_clip_ms=b['cpu_ms'],cpu_delta_pct=pct(a['cpu_ms'],b['cpu_ms']),cpu_per_cycle_delta_ms=b['cpu_per_cycle_ms']-a['cpu_per_cycle_ms'],cpu_per_present_delta_ms=b['cpu_per_present_ms']-a['cpu_per_present_ms'],presents_g=a['presents'],presents_clip=b['presents'],present_delta_pct=pct(a['presents'],b['presents']),moving_delta_pct=pct(a['moving_presents'],b['moving_presents']),present_rate_delta_pct=pct(a['present_rate_hz'],b['present_rate_hz']),p95_delta_ms=b['p95_gap_ms']-a['p95_gap_ms'],p99_delta_ms=b['p99_gap_ms']-a['p99_gap_ms'],max_delta_ms=b['max_gap_ms']-a['max_gap_ms']))
    req(len({(r['dpi'],r['compact'],r['expanded'])for r in arms})==1,'geometry mismatch across arms')
    csv_out(root/'arms.csv',arms);csv_out(root/'pairs.csv',pairs)
    metrics=[k for k in pairs[0]if k not in ('pair','cpu_g_ms','cpu_clip_ms','presents_g','presents_clip')]
    summary={k:{'median':statistics.median(r[k]for r in pairs),'min':min(r[k]for r in pairs),'max':max(r[k]for r in pairs),'positive_pairs':sum(r[k]>0 for r in pairs)}for k in metrics}
    flags=[]
    for k in ('present_delta_pct','moving_delta_pct','present_rate_delta_pct'):
        if any(abs(r[k])>5 for r in pairs):flags.append(k.upper()+'_DRIFT')
    for k,limit in [('p95_delta_ms',1),('p99_delta_ms',1),('max_delta_ms',5)]:
        if summary[k]['median']>limit: flags.append(k.upper()+'_REVIEW')
    if not(summary['cpu_delta_pct']['median']<0 and summary['cpu_per_present_delta_ms']['median']<0 and sum(r['cpu_delta_pct']<0 and r['cpu_per_present_delta_ms']<0 for r in pairs)>=3):
        flags.append('NO_REPRODUCIBLE_CPU_REDUCTION')
    status='REVIEW_EXPERIMENT_ONLY'if not flags else 'DISCARD_OR_REVIEW_EXPERIMENT'
    (root/'exploratory_summary.json').write_text(json.dumps({'status':status,'flags':flags,'metrics':summary,'pairs':4,'excluded_arms':0,'physical':'NOT_RUN','note':'No final speed claim. Count/rate tolerance is exploratory 5% per pair; only complete unchanged workload qualifies. Independent byte parity and full timing still required.'},indent=2)+'\n',encoding='utf-8')
    print(f'V318 Aurora narrow experiment: {status}; {len(flags)} flags, 8/8 complete arms, no excluded arms.')

if __name__=='__main__':main(Path(sys.argv[1]))
