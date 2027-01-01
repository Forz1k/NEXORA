"""Independent numerical verifier / reducer. Never opens unrelated paths or processes."""
import csv,math,json,sys
from pathlib import Path
D=Path(sys.argv[1]);mode=sys.argv[2];out=Path(sys.argv[3]);success=mode=='numeric';assert mode in ('numeric','counters')
assert set(p.name for p in D.iterdir())=={'resources.csv','presents.csv','scopes.csv','summary.csv','COMPLETE.txt'}
assert sum(p.stat().st_size for p in D.iterdir())<1<<20
assert 'owned_hwnd_destroyed=1' in (D/'COMPLETE.txt').read_text();rows=lambda n:list(csv.DictReader((D/(n+'.csv')).open()))
scopes=rows('scopes');resources=rows('resources');frames=rows('presents');summary=rows('summary');names=['pc_ready','pc_unavailable','widgets','aurora'];assert [r['phase'] for r in summary]==names and len(frames)<=8192
for row in scopes:assert int(row['calls'])>0 and int(row['inclusive_wall_ns'])>=int(row['exclusive_wall_ns'])>=0
if success:
 for n,ss in {'aurora':{'image_draw','ambient_fill','material','mask','gdi_flush','present','native_wait'},'widgets':{'text_draw','text_measure','route_geometry','widget_miniature','graphics_create'},'pc_ready':{'scene','text_draw'},'pc_unavailable':{'scene','text_draw'}}.items():
  assert (ss<={r['section'] for r in scopes if r['phase']==n}), (n,ss-{r['section'] for r in scopes if r['phase']==n})
else:assert not scopes
result={}
for name in ['startup',*names,'teardown']:
 rr=[r for r in resources if r['phase']==name]; assert [r['marker'] for r in rr].count('begin')==1 and [r['marker'] for r in rr].count('end')==1 and rr[0]['marker']=='begin' and rr[-1]['marker']=='end';dt=lambda k:int(rr[-1][k])-int(rr[0][k]); cpu=dt('user_100ns')+dt('kernel_100ns');assert dt('user_100ns')>=0 and dt('kernel_100ns')>=0 and dt('wall_us')>=0
 d={'user_cpu_ms':dt('user_100ns')/1e4,'kernel_cpu_ms':dt('kernel_100ns')/1e4,'wall_ms':dt('wall_us')/1e3};d['observed_ranges']={k:[min(int(r[k]) for r in rr),max(int(r[k]) for r in rr)] for k in ['ws_bytes','private_bytes','handles','gdi','user']};result[name]=d
 if name not in names:continue
 s=next(r for r in summary if r['phase']==name);assert int(s['pc_unexpected_draws'])==0;assert name!='pc_ready' or int(s['pc_ready_draws'])>0;assert name!='pc_unavailable' or (int(s['pc_missing_draws'])>0 and int(s['pc_ready_draws'])==0); seq=[r for r in frames if r['phase']==name];f=[int(r['completion_us']) for r in seq if r['success']=='1'];g=sorted(b-a for a,b in zip(f,f[1:]));assert min(g)>=0 and len(g)==int(s['gaps']) and int(s['cycles'])==3 and len(f)==int(s['successes']) and len(seq)==int(s['attempts']);assert len(seq)==len(f), (name,'present failure',len(seq),len(f));assert [g[math.ceil(q*len(g)/100)-1] for q in (50,95,99,100)]==[int(s[k]) for k in ('p50_us','p95_us','p99_us','max_us')];d.update({k:int(v) for k,v in s.items() if k!='phase'});d['cpu_ms_per_cycle']=cpu/3e4;d['cpu_ms_per_present']=cpu/(1e4*len(f));d['wall_ms_per_cycle']=d['wall_ms']/3;d['wall_ms_per_present']=d['wall_ms']/len(f)
out.write_text(json.dumps(result,indent=2));print('NUMERIC_CHECK',mode,'phases=6',f'frames={len(frames)}',f'scopes={len(scopes)}')
