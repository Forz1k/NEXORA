"""Fifteen-minute bounded hosted run is NOT a leak-free conclusion. Compare like-for-like compact idle states."""
import csv,json,sys,statistics as st
from pathlib import Path
p=Path(sys.argv[1])
with (p/'samples.csv').open(encoding='utf-8-sig',newline='') as f:
    rows=list(csv.DictReader(f))
if rows[0]['sample']!='before_window' or rows[-2]['sample']!='before_teardown' or rows[-1]['sample']!='after_teardown':
    raise ValueError('no complete window lifetime')
t=[int(r['at_ms']) for r in rows]
if t!=sorted(t) or t[-2]<900000 or len(rows)<800 or max(b-a for a,b in zip(t,t[1:]))>4000:
    raise ValueError('discontinuous soak')
# Match the third second of compact idle across post-warmup cycles; no comparisons across unlike pages.
points=[]
for cycle in range(2,30):
    candidates=[r for r in rows if r['sample']=='active' and int(r['step'])==5 and int(r['cycle'])==cycle]
    if not candidates:raise ValueError('missing comparable idle interval')
    points.append(min(candidates,key=lambda r:abs(int(r['at_ms'])-(cycle*30000+27000))))
fields=('working_set_bytes','private_bytes','handles','user_objects','gdi_objects')
summary={'duration_ms':t[-2],'sample_count':len(rows),'max_observed_gap_ms':max(b-a for a,b in zip(t,t[1:])),
         'warmup_cycles_omitted_from_trend':2,'matched_compact_samples':len(points),'counters':{}}
for k in fields:
    x=[int(r[k]) for r in points]
    slopes=[(x[j]-x[i])*60000/(int(points[j]['at_ms'])-int(points[i]['at_ms'])) for i in range(len(x)) for j in range(i+1,len(x))]
    summary['counters'][k]={'first_5_median':st.median(x[:5]),'last_5_median':st.median(x[-5:]),
                            'median_pair_slope_per_minute':st.median(slopes),'sampled_max':max(int(r[k])for r in rows),
                            'before_create':int(rows[0][k]),'after_drop':int(rows[-1][k])}
(p/'trends.json').write_text(json.dumps(summary,indent=2)+'\n',encoding='utf-8')
