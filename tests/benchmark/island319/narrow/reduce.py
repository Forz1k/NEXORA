"""Recompute the prespecified 20-cycle four-route diagnostic. Never a release gate."""
import csv,hashlib,importlib.util,json,re,statistics,sys
from pathlib import Path
sys.dont_write_bytecode=True
loader=importlib.util.spec_from_file_location('v318',Path(__file__).resolve().parents[2]/'island318/analyze.py')
hist=importlib.util.module_from_spec(loader);loader.loader.exec_module(hist)
pairs=('ab1','ba1','ba2','ab2')
routes=('route_pc_ready','route_pc_unavailable','route_widgets','route_aurora')
phases=('startup',*routes,'teardown');res_fields=hist.RES
def arm(root,slot,v):
 name=f'{slot}-{v}';d=root/name;pr=hist.js(root/f'{name}-process.json')
 env=hist.js(root/'environment.json');bin=hist.js(root/'binaries.json')[v];candidate=env['candidate']
 expected_head=env['k'] if v=='k' else candidate
 expected_tree=env['k_tree'] if v=='k' else env['candidate_tree']
 hist.req(bin['commit']==expected_head and bin['tree']==expected_tree and re.fullmatch('[0-9a-f]{64}',bin['sha256']) and bin['bytes']>0,'wrong binary identity')
 hist.req(f'NX319_NARROW_SOURCE slot={slot} arm={v} head={expected_head} tree={expected_tree} run={candidate}' in pr['stdout'],'wrong owned source')
 hist.req(hashlib.sha256((root/f'overlay-{v}.patch').read_bytes()).hexdigest()==bin['overlay_sha256'],'overlay digest')
 hist.req(pr['arm']==v and pr['slot']==slot and pr['exit_code']==0 and not pr['timed_out'] and 'NX319_NARROW_COMPLETE routes=4 cycles_each=20' in pr['stdout'] and 'desktop=NOT_CAPTURED providers=OFF capture=OFF' in pr['stdout'] and 'test result: ok. 1 passed; 0 failed' in pr['stdout'],'process receipt')
 hist.req({p.name for p in d.iterdir()}=={'presents.csv','resources.csv'},'unexpected instrumented/raw input')
 r=hist.read(d/'resources.csv',102400,512);p=hist.read(d/'presents.csv',2*1024**2,12000)
 hist.req(tuple(dict.fromkeys(x['phase'] for x in r))==phases,'phase identity / order')
 hist.req(all(int(b[k])>=int(a[k]) for a,b in zip(r,r[1:]) for k in ('at_us','user_100ns','kernel_100ns')),'monotonic resource clock')
 hist.req(all(int(b['at_us'])>=int(a['at_us']) for a,b in zip(p,p[1:])) and all(x['phase'] in phases and x['cache'] in ('0','1') and (x['progress']==''or 0<=float(x['progress'])<=1)for x in p),'present data')
 declared=re.findall(r'NX319_NARROW_COMPLETE routes=4 cycles_each=20 presents=(\d+) desktop=NOT_CAPTURED providers=OFF capture=OFF',pr['stdout'])
 hist.req(len(declared)==1 and int(declared[0])==len(p),'lost successful presentations')
 out=[]
 for phase in phases:
  rr=[x for x in r if x['phase']==phase];ff=[x for x in p if x['phase']==phase];at=[int(x['at_us'])for x in ff]
  hist.req(len(rr)>=2 and rr[0]['sample']=='begin' and rr[-1]['sample']=='end' and all(t['sample']=='periodic' for t in rr[1:-1]),'phase markers')
  a,b=rr[0],rr[-1];begin,end=int(a['at_us']),int(b['at_us']);hist.req(end>=begin and all(begin<=x<=end for x in at),'present interval')
  n=len(at);moving=sum(x['progress']!='' and 0<float(x['progress'])<1 for x in ff)
  if phase in routes: hist.req(n>=40 and moving>=20,'insufficient route presents')
  wall=(end-begin)/1000;k=(int(b['kernel_100ns'])-int(a['kernel_100ns']))/10000;u=(int(b['user_100ns'])-int(a['user_100ns']))/10000;cpu=k+u
  gaps=[(t-s)/1000 for s,t in zip(at,at[1:])]
  row=dict(slot=slot,arm=v,phase=phase,ops=20 if phase in routes else None,cpu_ms=cpu,user_ms=u,kernel_ms=k,
           cpu_ms_per_op=cpu/20 if phase in routes else None,cpu_ms_per_present=hist.div(cpu,n),wall_ms=wall,presents=n,moving_presents=moving,
           cached_presents=sum(int(x['cache']) for x in ff),rate=hist.div(n*1000,wall),samples=len(rr))
  for key,q in [('p50_gap_ms',.5),('p95_gap_ms',.95),('p99_gap_ms',.99),('max_gap_ms',1)]:row[key]=hist.rank(gaps,q)
  for key in res_fields:
   vals=[int(x[key])for x in rr];hist.req(all(x>=0 for x in vals),'resource range')
   for suffix,val in [('first',vals[0]),('last',vals[-1]),('max',max(vals)),('drift',vals[-1]-vals[0])]:row[f'{key}_{suffix}']=val
  out.append(row)
 return out
def main(root):
 env=hist.js(root/'environment.json');hist.req(env['cycle_count']==20 and env['capture']==env['instrumentation']==env['providers']=='OFF' and env['physical']=='NOT_RUN','bad scope')
 hist.req(env['k']=='e474b119d70181064c284e8b1d03305121464fd9' and env['k_tree']=='d2736f1043e41fd55a99d9a20d39f8bcd49598c8','wrong K')
 view={tuple(re.findall(r'NX315_PERF_GEOMETRY dpi=96 compact=(\d+x\d+) expanded=(\d+x\d+)',hist.js(root/f'{s}-{v}-process.json')['stdout'])) for s in pairs for v in ('k','cand')}
 hist.req(len(view)==1 and len(next(iter(view)))==1,'different compiled HWND viewport')
 hist.req({p.name for p in root.iterdir()if p.is_dir()}=={f'{s}-{v}' for s in pairs for v in ('k','cand')},'exact arm inventory')
 aa=[];pp=[];ss=[]
 for slot in pairs:
  a,b=(arm(root,slot,v) for v in ('k','cand'));aa+=a+b
  for x,y in zip(a,b,strict=True):
   hist.req(x['phase']==y['phase'],'wrong phase pairing')
   rec=dict(slot=slot,phase=x['phase'],k_cpu_ms=x['cpu_ms'],cand_cpu_ms=y['cpu_ms'],cpu_delta_pct=hist.pct(x['cpu_ms'],y['cpu_ms']),present_delta_pct=hist.pct(x['presents'],y['presents']))
   for metric in ('cpu_ms','cpu_ms_per_op','cpu_ms_per_present','wall_ms','presents','moving_presents','rate','p50_gap_ms','p95_gap_ms','p99_gap_ms','max_gap_ms'):rec[metric+'_delta']=hist.delta(x[metric],y[metric])
   pp.append(rec)
 for phase in phases:
  p=[x for x in pp if x['phase']==phase];hist.req(len(p)==4,'all pairs required')
  row=dict(phase=phase,pairs=4)
  for key in p[0]:
   if key in ('slot','phase','k_cpu_ms','cand_cpu_ms'):continue
   vals=[x[key]for x in p if x[key] is not None];row[key+'_median']=statistics.median(vals) if vals else None
   row[key+'_positive']=sum(v>0 for v in vals);row[key+'_negative']=sum(v<0 for v in vals);row[key+'_defined']=len(vals)
  row['review']='NARROW DIAGNOSTIC ONLY';ss.append(row)
 for fname,rows in [('arms.csv',aa),('pairs.csv',pp),('summary.csv',ss)]:hist.csv_out(root/fname,rows)
 print('Narrow diagnostic reconciled 8/8 arms, 48 phases, 24 paired rows; no final gate or on-PC result.')
if __name__=='__main__':main(Path(sys.argv[1]))
