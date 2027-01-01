"""QA-only source differential; no displayed FPS or application/FG inference.
A qualifying record only demonstrates actual CSV rows for this owned WARP fixture."""
from pathlib import Path
import csv,json,math,sys
def main(root,out,mode):
 if mode not in ('v1-display','v2-no-frame-type'):raise ValueError('scope')
 f=root/'source.json'; c=root/'calls.csv'
 assert 0<f.stat().st_size<=3_000_000 and 0<c.stat().st_size<=3_000_000
 x=json.loads(f.read_text(encoding='utf-8-sig'))
 assert x['mode']==mode and 100<=len(x['rows'])<=8192
 with c.open(newline='',encoding='ascii') as fh:
  r=csv.reader(fh);k,hz=next(r);hz=int(hz);assert k=='qpc_frequency' and next(r)==['before','after','hr','foreground']
  calls=[tuple(map(int,v)) for v in r]
 assert hz==x['frequency'] and 100<=len(calls)<=65536 and 20<=len(x['focus'])<=600
 v1=mode=='v1-display'
 hdr='Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInSeconds,msInPresentAPI,msBetweenPresents,AllowsTearing,PresentMode,msUntilRenderComplete,msUntilDisplayed,msBetweenDisplayChange,msFlipDelay,QPCTime' if v1 else 'Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,CPUStartQPC,FrameTime,CPUBusy,CPUWait,DisplayLatency,DisplayedTime,AnimationError,AnimationTime,MsFlipDelay'
 assert x['header']==hdr
 rows=x['rows']; focus=x['focus']
 assert all(a['Qpc']<b['Qpc'] for a,b in zip(rows,rows[1:]))
 assert all(a['Tick']<b['Tick'] for a,b in zip(focus,focus[1:]))
 assert all(0<a<=b and hr in (0,-1) and fg in (0,1) for a,b,hr,fg in calls) # nonzero present remains rejected below
 assert all(a[1]<=b[0] for a,b in zip(calls,calls[1:]))
 runs=[]; begin=prev=None
 for q in focus:
  t=q['Tick']; ok=q['Foreground'];assert type(t)==int and t>0 and type(ok)==bool
  if begin is not None and (not ok or t-prev>.35*hz):runs.append((begin,prev));begin=None
  if ok and begin is None:begin=t
  prev=t
 if begin is not None:runs.append((begin,prev))
 assert runs
 low,high=max(runs,key=lambda ab:min(ab[1],rows[-1]['Qpc'],calls[-1][0])-max(ab[0],rows[0]['Qpc'],calls[0][0]))
 low=max(low,rows[0]['Qpc'],calls[0][0])+hz;high=min(high,rows[-1]['Qpc'],calls[-1][0])-hz
 assert high-low>=10*hz
 source=[row for row in rows if low<=row['Qpc']<high];own=[a for a in calls if low<=a[0]<high]
 assert len(source)>=100 and len(own)>=100 and all(a[2]==0 and a[3]==1 for a in own)
 for row in source:
  assert (row['PresentMs'] is not None and row['CpuFrameMs'] is None and type(row['Dropped'])==bool) if v1 else (row['PresentMs'] is None and row['CpuFrameMs'] is not None and row['Dropped'] is None)
  for n in ('PresentMs','CpuFrameMs','DisplayLatencyMs','DisplayIntervalMs'):
   a=row[n]; assert a is None or type(a) in (int,float) and math.isfinite(a) and 0<=a<=60000
 receipt={'scope':'hosted owned WARP, v1 display-tracking or v2 without optional frame-type instrumentation, no physical claims','mode':mode,'schema':hdr.split(','),'common_window_s':(high-low)/hz,'source_rows':len(source),'direct_successful_calls':len(own),'rows_positive_display_latency':sum(r['DisplayLatencyMs'] is not None and r['DisplayLatencyMs']>0 for r in source),'rows_positive_display_interval':sum(r['DisplayIntervalMs'] is not None and r['DisplayIntervalMs']>0 for r in source),'rows_na_display_interval':sum(r['DisplayIntervalMs'] is None for r in source),'rows_zero_display_interval':sum(r['DisplayIntervalMs']==0 for r in source),'displayed_fps':None,'frame_type':None,'physical':'NOT_RUN','note':'Counts differ by source semantics; not an equivalence or displayed FPS estimate.'}
 (out/'GamingHub-display-probe.json').write_text(json.dumps(receipt,indent=2))
if __name__=='__main__':main(Path(sys.argv[1]),Path(sys.argv[2]),sys.argv[3])
