"""Cross-check distinct real PM bins against independently recorded successful Present calls of our own target."""
import bisect,csv,json,math,sys
from pathlib import Path
def check(b,why):
    if not b:raise ValueError(why)
def main(directory,dest,i,artifact):
    pf=directory/'calls.csv';bf=dest/f'bins-{i}.json'
    for p,maxb in [(pf,6_000_000),(bf,180_000)]:check(p.is_file() and 0<p.stat().st_size<=maxb,'source size')
    b=json.loads(bf.read_text(encoding='utf-8-sig'));hz=b['hz'];bins=b['bins']
    with pf.open(newline='',encoding='ascii') as fp:
        rd=csv.reader(fp);name,f=next(rd);check(name=='qpc_frequency' and int(f)==hz and 1e4<=hz<=1e10,'clock')
        check(next(rd)==['before','after','hr','foreground'],'source columns'); rows=[tuple(map(int,r)) for r in rd]
    check(100<=len(rows)<=65536 and 3<=len(bins)<=610,'measurement coverage')
    check(all(0<a<=z and fg in (0,1) and (not n or rows[n-1][1]<=a) for n,(a,z,_,fg) in enumerate(rows)),'call clock/order')
    ticks=[x[0] for x in rows];details=[];origin=bins[0]['start'];stop=origin
    for p in bins:
        a,z=p['start'],p['end'];n=p['frames'];ms=p['mean_ms'];wall=(z-a)/hz
        check(a>=stop and .949<=wall<=1.251 and 0<n<=65536 and math.isfinite(ms) and ms>0,'bounded observed meter')
        obs=rows[bisect.bisect_right(ticks,a):bisect.bisect_right(ticks,z)]
        check(obs and sum(x[3]==0 for x in obs)<=1 and all(x[2]==0 for x in obs),'direct foreground source')
        check(abs(len(obs)-n)<=2 and abs(n*ms/1000-wall)<.002,'source call mismatch')
        details.append(dict(start_ms=(a-origin)*1000/hz,end_ms=(z-origin)*1000/hz,
           pm=n,own_calls=len(obs),mean_present_ms=ms));stop=z
    source=sum(x['pm'] for x in details);direct=sum(x['own_calls'] for x in details)
    check(abs(source-direct)<=max(4,.02*direct),'source-total mismatch')
    journal=json.loads((dest/f'cycle-{i}.json').read_text(encoding='utf-8-sig'))
    check(journal['passed'] and journal['quiet'] and journal['terminal_clear']==1,'dirty or incomplete product source')
    artifact.write_text(json.dumps({'scope':'own D3D11 WARP only, acquired external PresentMon / direct successful DXGI calls on observed, non-overlapping meter spans; no game or end-to-end render latency',
        'sampled_bins':len(bins),'source_intervals':source,'direct_calls':direct,
        'prefix_not_unobserved_all_session':True,'bins':details},allow_nan=False),encoding='utf-8')
    print(f'E10 direct: cycle={i} genuine non-overlapping source bins={len(bins)} present_intervals={source} fixture_calls={direct}')
def memory(path):
    rows=json.loads(path.read_text(encoding='utf-8-sig'));check(8<=len(rows)<=105,'memory receipts missing')
    keys=['private_bytes','working_set','handles','managed_alloc_total','managed_estimate','gc_heap_at_previous_gc','gc_committed_at_previous_gc','gc0','gc1','gc2']
    check(all(all(type(x[k]) is int and x[k]>=0 for k in keys) for x in rows),'memory receipt typing')
    result=[]
    for i in [1,2,3]:
        group=[x for x in rows if x['stage'].endswith('-'+str(i))]
        check(group[0]['stage']=='before-'+str(i) and group[-1]['stage']=='idle-'+str(i),'missing same-Studio idle comparison')
        result.append({'cycle':i,'samples':len(group),'start_to_post_idle_private_bytes':group[-1]['private_bytes']-group[0]['private_bytes'],
          'start_to_post_idle_managed_estimate':group[-1]['managed_estimate']-group[0]['managed_estimate'],'added_managed_alloc_total':group[-1]['managed_alloc_total']-group[0]['managed_alloc_total'],
          'handles_delta':group[-1]['handles']-group[0]['handles'],'peak_observed_private_bytes':max(x['private_bytes'] for x in group)})
    summary={'scope':'hosted ordinary Studio, same process, synthetic generations: focus loss, revoke, max lease. No forced GC, no leak-free or long-term stability claim. Observer and chart running.','cycles':result}
    (path.parent/'GamingHub-e10-memory-summary.json').write_text(json.dumps(summary,indent=2),encoding='utf-8');print(json.dumps(summary))
if __name__=='__main__':
    if len(sys.argv)==3 and sys.argv[1]=='--memory':memory(Path(sys.argv[2]))
    else:main(Path(sys.argv[1]),Path(sys.argv[2]),int(sys.argv[3]),Path(sys.argv[4]))
