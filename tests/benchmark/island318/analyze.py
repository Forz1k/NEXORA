#!/usr/bin/env python3
"""Uninstrumented V318 timing: independent bounded raw reconciliation; no discarded arm."""
import csv,json,math,statistics,sys
from pathlib import Path
PHASES=('startup','open_close_off','tabs_off','reversal_off','expanded_idle_off','expanded_static','expanded_rgb','compact_recovery_off','route_pc_ready','route_pc_unavailable','route_tools','route_widgets','route_aurora','expanded_rgb09','teardown')
COUNTS={'open_close_off':100,'tabs_off':50,'reversal_off':12,**{p:5 for p in PHASES if p.startswith('route_')}}
PAIRS=('ab1','ba1','ba2','ab2');GROUPS={'baseline':'v316','against-f':'f'}
RES=('private_bytes','working_set_bytes','handles','user_objects','gdi_objects');IDLE={'expanded_idle_off','expanded_static','compact_recovery_off'};RGB={'expanded_rgb','expanded_rgb09'}
KEY={'open_close_off','tabs_off','reversal_off','expanded_rgb','route_pc_ready','route_pc_unavailable','route_aurora'};F_KEEP={'reversal_off','route_widgets','route_tools'}
def req(c,msg):
 if not c:raise ValueError(msg)
def read(path,max_bytes,max_rows):
 req(path.is_file()and not path.is_symlink()and 0<path.stat().st_size<=max_bytes,f'invalid file {path}')
 with path.open(encoding='utf-8-sig',newline='')as f:r=list(csv.DictReader(f))
 req(0<len(r)<=max_rows,f'invalid row count {path}');return r
def js(path):return json.loads(path.read_text(encoding='utf-8-sig'))
def csv_out(path,rs):
 req(bool(rs),'empty output')
 with path.open('w',encoding='utf-8',newline='')as f:w=csv.DictWriter(f,fieldnames=list(rs[0]));w.writeheader();w.writerows(rs)
def rank(a,p):return sorted(a)[math.ceil(p*len(a))-1] if a else None
def div(n,d):return n/d if d else None
def delta(x,y):return y-x if x is not None and y is not None else None
def pct(x,y):return 100*(y-x)/x if x else None
def dist(a):return (statistics.median(a),min(a),max(a),sum(x>0 for x in a),len(a)) if a else (None,None,None,0,0)
def arm(root,group,pair,v):
 slot=f'{group}-{pair}';key=f'{slot}-{v}';p=root/key
 receipt=js(root/f'{key}-process.json');out=receipt['stdout']
 req(receipt['slot']==slot and receipt['arm']==v and receipt['exit_code']==0 and not receipt['timed_out'] and 'capture=OFF' in out and 'NX315_PERF_PASS cycles=100 tabs=50 reversals=12' in out and 'NX317_ADDITIONAL_WORK routes=5 cycles_each=5 rgb08_ms=5500 rgb09_ms=5500' in out and 'test result: ok. 1 passed; 0 failed' in out,'owned exact arm receipt')
 req(set(x.name for x in p.iterdir())=={'resources.csv','presents.csv'},'unexpected raw inventory (profile must be OFF)')
 r=read(p/'resources.csv',102400,512);f=read(p/'presents.csv',2*1024**2,12000)
 req(len(f)>200 and tuple(dict.fromkeys(x['phase']for x in r))==PHASES and all(x['phase']in PHASES for x in f),'phase sequence')
 req(all(int(b[k])>=int(a[k]) for a,b in zip(r,r[1:]) for k in ('at_us','kernel_100ns','user_100ns')),'process counters not monotonic')
 req(all(int(b['at_us'])>=int(a['at_us'])for a,b in zip(f,f[1:])),'presents not monotonic')
 req(all(x['cache'] in ('0','1') and (not x['progress']or 0<=float(x['progress'])<=1)for x in f),'invalid present metadata')
 summary=[]
 for phase in PHASES:
  rr=[x for x in r if x['phase']==phase];ff=[x for x in f if x['phase']==phase];n=len(ff)
  req(len(rr)>=2 and rr[0]['sample']=='begin' and rr[-1]['sample']=='end' and all(x['sample']=='periodic'for x in rr[1:-1]),f'{key}/{phase}: explicit markers')
  a,b=rr[0],rr[-1];begin,end=int(a['at_us']),int(b['at_us']);t=end-begin
  ts=[int(x['at_us'])for x in ff];req(all(begin<=x<=end for x in ts),f'{key}/{phase}: out-of-interval present')
  if phase in RGB:req(n>=30 and t>=5_500_000,f'{key}/{phase}: shortened RGB work')
  if phase.startswith('route_'):req(n>=10,f'{key}/{phase}: missing route motion')
  k=(int(b['kernel_100ns'])-int(a['kernel_100ns']))/10000;u=(int(b['user_100ns'])-int(a['user_100ns']))/10000;cpu=k+u
  gaps=[(y-x)/1000 for x,y in zip(ts,ts[1:])];row=dict(group=group,pair=pair,arm=v,phase=phase,operations=COUNTS.get(phase),wall_ms=t/1000,kernel_ms=k,user_ms=u,cpu_ms=cpu,cpu_per_operation_ms=div(cpu,COUNTS.get(phase)),cpu_per_present_ms=div(cpu,n),cpu_one_core_pct=div(cpu*100000,t),presents=n,present_rate_hz=div(n*1e6,t),moving_presents=sum(bool(x['progress']) and 0<float(x['progress'])<1 for x in ff),cached_presents=sum(int(x['cache'])for x in ff),samples=len(rr))
  row.update({name:rank(gaps,q)for name,q in [('p50_gap_ms',.5),('p95_gap_ms',.95),('p99_gap_ms',.99),('max_gap_ms',1)]})
  for field in RES:
   vls=[int(x[field])for x in rr];req(all(x>=0 for x in vls),'invalid resource counter');row.update({field+'_first':vls[0],field+'_last':vls[-1],field+'_max':max(vls),field+'_drift':vls[-1]-vls[0]})
  summary.append(row)
 return summary

def main(root):
 env=js(root/'environment.json');req(env['capture']=='OFF'and env['profile_instrumentation']=='OFF'and env['physical']=='NOT_RUN','wrong timing scope')
 req(env['phase_counts']=={'open_close':100,'tabs':50,'reversal':12,'additional_routes':5,'cycles_per_route':5,'expanded_rgb08_ms':5500,'expanded_rgb09_ms':5500},'workload changed')
 expected={f'{g}-{pair}-{v}'for g,a in GROUPS.items()for pair in PAIRS for v in (a,'cand')};req({p.name for p in root.iterdir()if p.is_dir()}==expected,'arm inventory')
 arms=[];paired=[];metrics=('cpu_delta_ms','cpu_delta_pct','cpu_op_delta_ms','cpu_present_delta_ms','present_delta','present_rate_delta_hz','present_delta_pct','p50_delta_ms','p95_delta_ms','p99_delta_ms','max_delta_ms')
 for group,base in GROUPS.items():
  for pair in PAIRS:
   aa,bb=(arm(root,group,pair,v)for v in (base,'cand'));arms+=aa+bb
   for a,b in zip(aa,bb,strict=True):
    p=a['phase'];req(p==b['phase'],'pair phase');d=lambda key:delta(a[key],b[key])
    paired.append(dict(group=group,pair=pair,phase=p,arm_a=base,arm_b='cand',cpu_a_ms=a['cpu_ms'],cpu_b_ms=b['cpu_ms'],cpu_delta_ms=d('cpu_ms'),cpu_delta_pct=pct(a['cpu_ms'],b['cpu_ms']),cpu_op_delta_ms=d('cpu_per_operation_ms'),cpu_present_delta_ms=d('cpu_per_present_ms'),present_delta=d('presents'),present_rate_delta_hz=d('present_rate_hz'),present_delta_pct=pct(a['presents'],b['presents']),p50_delta_ms=d('p50_gap_ms'),p95_delta_ms=d('p95_gap_ms'),p99_delta_ms=d('p99_gap_ms'),max_delta_ms=d('max_gap_ms'),idle_candidate_presents=b['presents'] if p in IDLE else None))
 csv_out(root/'arms.csv',arms);csv_out(root/'pairs.csv',paired)
 rows=[];flags=[]
 for group in GROUPS:
  for p in PHASES:
   rr=[x for x in paired if x['group']==group and x['phase']==p];req(len(rr)==4,'pair count');z=dict(group=group,phase=p,pairs=4,order='AB/BA/BA/AB')
   for metric in metrics:
    values=[x[metric]for x in rr if x[metric]is not None];z.update({f'{metric}_{name}':v for name,v in zip(('median','min','max','positive','defined'),dist(values),strict=True)})
   notes=[]
   if group=='baseline'and p in KEY or group=='against-f'and p in F_KEEP:
    if z['cpu_delta_pct_defined']!=4 or z['cpu_delta_pct_median']>5:notes.append('CPU_BUDGET_PARTIAL')
   if group=='against-f' and p in KEY and p not in F_KEEP and z['cpu_delta_pct_defined']==4 and z['cpu_delta_pct_median']>=0:notes.append('NO_MEASURED_F_RECOVERY_REVIEW')
   if p in IDLE and any(x['idle_candidate_presents'] for x in rr):notes.append('IDLE_EXTRA_PRESENTS')
   for key,limit in [('p95_delta_ms',1),('p99_delta_ms',1),('max_delta_ms',5)]:
    if z[f'{key}_defined']==4 and z[f'{key}_median']>limit and z[f'{key}_positive']>=3:notes.append(key.upper()+'_REGRESSION_REVIEW')
   if p in KEY|F_KEEP and z['present_delta_pct_defined']==4 and z['present_delta_pct_median']<-5:notes.append('PRESENT_COUNT_REVIEW')
   if p=='startup':notes.append('STARTUP_ABSOLUTE_REVIEW')
   z['review']=';'.join(notes)or 'NO_FLAG';rows.append(z)
   flags.extend(dict(group=group,phase=p,flag=x)for x in notes)
 csv_out(root/'summary.csv',rows)
 blocking=[f for f in flags if f['flag'] not in ('STARTUP_ABSOLUTE_REVIEW',)]
 (root/'investigation.json').write_text(json.dumps({'arms':16,'groups':2,'pairs_per_group':4,'excluded_arms':0,'profile_instrumentation':'OFF','numeric_gate':'PARTIAL_REVIEW_REQUIRED'if blocking else 'NO_NUMERIC_FLAG_PENDING_INDEPENDENT_ACCEPTANCE','flags':flags,'thresholds':env['acceptance'],'latency':'successful-own-UpdateLayeredWindow gaps, not display FPS','physical':'NOT_RUN'},indent=2)+'\n',encoding='utf-8')
 print(f'V318 complete groups=2 pairs=8 arms=16; numeric review flags={len(blocking)} (no excluded arm); physical NOT_RUN')
if __name__=='__main__':main(Path(sys.argv[1]))
