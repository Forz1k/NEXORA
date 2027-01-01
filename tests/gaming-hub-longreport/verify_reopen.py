"""Compare persisted/reopened Studio output with actual separately captured & reconciled PresentMon source."""
import csv,json,math,sys
from pathlib import Path
def ok(x,why):
    if not x:raise ValueError(why)
def check(path):
    def load(f):
        p=path/f;ok(p.is_file() and 0<p.stat().st_size<=100000,'bounded fixture missing');return json.loads(p.read_text(encoding='utf-8-sig'))
    q=load('GamingHub-e10-cycle-1.json')
    ok(q['passed'] and q['quiet'] and q['source'].startswith('foreground-ended'),'no actual focus-loss trace')
    t=q['totals'];doc=load('GamingHub-E11-long-report.json');note=load('GamingHub-E11-long-reopen.json')
    direct=load('GamingHub-e10-direct-1.json');ok(direct['sampled_bins']>=3 and direct['direct_calls']>=100,'no directly observed render')
    ok(doc['schema']==3 and len(doc['profile_frames'])==len(doc['sessions'])==1 and doc['measured_windows']==[], 'wrong independent record scope')
    s=doc['profile_frames'][0];ok(s['session']==doc['sessions'][0]['Id'] and s['stop']=='ForegroundLost','wrong scope of receipt')
    fields=[('frames','Frames'),('excluded','Excluded'),('covered_seconds','CoveredSeconds'),('mean_present_fps','AveragePresentFps'),
       ('low_1_present_fps','Low1PresentFps'),('low_01_present_fps','Low01PresentFps'),('peak_meter_fps','MaxWindowPresentFps'),('meter_windows','CompletedWindows')]
    for x,y in fields:ok(s[x]==t[y] or (s[x]!=None and t[y]!=None and math.isclose(s[x],t[y],rel_tol=1e-10)),x)
    ok(s['mean_present_fps']>0 and s['frames']/s['covered_seconds']==s['mean_present_fps'],'derived ratio')
    ok(note['fresh_store_equal'] and note['cleared'] and note['ui_user_capture_disabled'] and note['real_session_ended'],'lifecycle')
    with (path/'GamingHub-E11-long-report.csv').open(newline='',encoding='utf-8-sig') as f: rows=list(csv.DictReader(f));ok(len(rows)==1 and rows[0]['profile_stop']==s['stop'] and rows[0]['measured_present_fps']=='','legacy placeholder or file error')
    row=rows[0];ok(int(row['profile_frames'])==s['frames'] and abs(float(row['profile_mean_present_fps'])-s['mean_present_fps'])<=.000001,'CSV mismatch')
    for k,i in [('profile_low_1','low_1_present_fps'),('profile_low_01','low_01_present_fps')]:
        ok(row[k]=='' if s[i]==None else abs(float(row[k])-s[i])<=.000001,'missing low must stay missing')
    print(f'E11 real target: {s["frames"]} intervals, {s["covered_seconds"]:.3f}s measured, correct reopen/export, stale IDs not retained')
if __name__=='__main__':check(Path(sys.argv[1]))
