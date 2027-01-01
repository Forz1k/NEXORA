"""Independently segment actual raw external Present intervals by real observed WARP window focus.
Records are numeric QPC offsets scoped to this disposable workload, never a game identifier.
"""
import bisect,json,math,sys
from pathlib import Path
def audit(receipt,source):
    with open(receipt,encoding='utf-8-sig') as f:r=json.load(f)
    with open(source,encoding='utf-8-sig') as f:s=json.load(f)
    assert r['full'] and r['passed'] and r['Status']=='measured-lease' and r['terminal_clear_count']==1
    assert 598<=r['wall_s']<615 and r['source_fresh'] and r['stale_generation_refused'] and r['concurrent_short_refused']
    hz=s['frequency'];assert type(hz)==int and 0<hz<=10**10
    F=s['focus'];rows=s['frames'];assert 1000<=len(F)<=10000 and 10000<=len(rows)<=100000
    ticks=[f['q'] for f in F];starts=[p['q'] for p in rows];assert all(x<y for x,y in zip(ticks,ticks[1:]))
    assert all(x<y for x,y in zip(starts,starts[1:]));assert all(type(f['foreground']) is bool for f in F)
    assert all(r['focus_at_read'] is None or r['q']>=r['focus_at_read']-10*hz for r in rows),'abnormally late source; do not certify short retention from a later full trace'
    # Maximal foreground spans are built independently before consuming any intervals. Missing brackets end a span.
    spans=[];start=None;off=[];prev_off=None
    for a,b in zip(F,F[1:]):
        if not a['foreground'] and not b['foreground'] and b['q']-a['q']<=hz/4:
            if prev_off is None:prev_off=a['q']
        elif prev_off is not None:off.append((prev_off,a['q']));prev_off=None
        valid=a['foreground'] and b['foreground'] and b['q']-a['q']<=hz/4
        if valid and start is None:start=a['q']
        if not valid and start is not None:spans.append((start,a['q']));start=None
    if start is not None:spans.append((start,ticks[-1]))
    span_starts=[a for a,_ in spans];ms=[];bins={};block=[];continuous=False;longest=0;running=0.
    for i in range(1,len(rows)):
        first,last=starts[i-1:i+1];dt=rows[i]['ms'];assert math.isfinite(dt) and dt>0
        j=bisect.bisect_right(span_starts,first)-1
        if j<0 or last>spans[j][1] or abs((last-first)*1000/hz-dt)>0.25000001:
            block.clear();running=0.;continuous=False;continue
        ms.append(dt);longest=max(longest,dt)
        if not continuous or not block:source_start=first
        continuous=True;block.append(dt);running+=dt
        if running>=1000:
            total=math.fsum(block)
            wall=(last-source_start)/hz
            if running<=1250 and .95<=wall<=1.25:bins[last]=(source_start,len(block),1000*len(block)/total,total/len(block))
            block.clear();running=0.
    def close(a,b):assert math.isclose(a,b,abs_tol=1.e-6,rel_tol=1.e-8),(a,b)
    t=r['totals'];assert t['Frames']==len(ms) and t['Excluded']==len(rows)-1-len(ms) and t['CompletedWindows']==len(bins),(t['Frames'],len(ms),t['CompletedWindows'],len(bins))
    close(t['AveragePresentFps'],1000*len(ms)/math.fsum(ms));close(t['CoveredSeconds'],math.fsum(ms)/1000)
    ordered=sorted(ms,reverse=True)
    for k,d in [('Low1PresentFps',100),('Low01PresentFps',1000)]:
        n=math.ceil(len(ms)/d);close(t[k],1000*n/math.fsum(ordered[:n]))
    close(t['MaxWindowPresentFps'],max(b[2] for b in bins.values()))
    observed=r['observed_windows'];assert len(observed)==r['windows'] and all(a['end']<b['end'] for a,b in zip(observed,observed[1:]))
    for p in observed:
        assert p['end'] in bins
        begin,n,fps,frame=bins[p['end']];assert p['start']==begin and n==p['Frames'] and p['callback_age_s']<2.1
        close(fps,p['PresentFps']);close(frame,p['MeanMs'])
    assert longest>=2000 and max((b-a for a,b in off),default=0)/hz>=8
    bg=next((x for x in off if (x[1]-x[0])/hz>=8),None);assert bg and any(p['end']<bg[0] for p in observed) and any(p['start']>bg[1] for p in observed)
    assert all(not (p['start']<bg[1] and p['end']>bg[0]) for p in observed)
    return dict(raw_intervals=len(rows)-1,accepted=len(ms),excluded=t['Excluded'],focus_samples=len(F),coverage=t['CoveredSeconds'],average=t['AveragePresentFps'],low1=t['Low1PresentFps'],low01=t['Low01PresentFps'],longest_raw_foreground_ms=longest,gap_foreground_absent_s=(bg[1]-bg[0])/hz,validated_bins=len(bins),actual_live_callbacks=len(observed),physical_game=False)
if __name__=='__main__':
    data=audit(sys.argv[1],sys.argv[2]);print(json.dumps(data));Path(sys.argv[3]).write_text(json.dumps(data,indent=2))
