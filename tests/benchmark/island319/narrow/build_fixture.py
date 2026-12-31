"""Generate one auditable long-route-only fixture from K's accepted timing workload.
Different only in phase selection, count and precise scope. No instrumentation."""
import argparse,subprocess
from pathlib import Path
K='e474b119d70181064c284e8b1d03305121464fd9'
ARM='native/crates/nexora-host/src/tray/island/perf_qa.rs'
def at(root):
 old=subprocess.check_output(['git','-C',str(root),'show',f'{K}:{ARM}']).decode('utf-8')
 replace=lambda before,after,s:s.replace(before,after,1) if s.count(before)==1 else (_ for _ in ()).throw(ValueError(before))
 s=replace('    let out = verified_output();','    let out = scope319_narrow::output();',old)
 s=replace('fn hosted_owned_performance() {','fn hosted_owned_performance() {',s)
 s=replace('#[path = "perf_316_scope.rs"]','#[path = "perf_319_narrow.rs"]\nmod scope319_narrow;\n#[path = "perf_316_scope.rs"]',s)
 s=replace('bounded_intervals: scope317::active()||scope318::active(),','bounded_intervals: true,',s)
 start=s.index('    meter.begin("open_close_off");');end=s.index('        for (phase,page) in [("route_pc_ready"',start)
 s=s[:start]+'    {\n'+s[end:]
 start=s.index('        d.page.set(Page::Home);d.pinned.set(true);d.target();wait_endpoint(&mut meter,true);')
 end=s.index('    let trace = TRACE',start)
 s=s[:start]+'    }\n    safe();\n    assert_eq!(super::pc::acquisition_count(),pc_starts);\n    assert!(!d.has_clipboard_toast_payload());\n'+s[end:]
 s=replace('("route_tools",Page::Tools),("route_widgets",Page::Widgets)', '("route_widgets",Page::Widgets)',s)
 s=replace('for _ in 0..5{','for _ in 0..20{',s)
 a=s.index('    assert!(\n        trace\n');b=s.index('    let writer =',a)
 s=s[:a]+s[b:]
 return replace('NX315_PERF_PASS cycles=100 tabs=50 reversals=12 presents={}', 'NX319_NARROW_COMPLETE routes=4 cycles_each=20 presents={}',s)
if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--check',action='store_true');q=p.parse_args()
 d=Path(__file__).resolve().parent
 x=at(d).encode('utf-8')
 if q.check:
  # Windows checkout may use CRLF. The driver installs exact committed
  # blob bytes into both detached worktrees; verify that same object.
  expected=subprocess.check_output(['git','-C',str(d),'cat-file','blob','HEAD:tests/benchmark/island319/narrow/perf_qa.rs'])
  if expected!=x:raise ValueError('Committed fixture blob differs from K-derived recipe')
 else:(d/'perf_qa.rs').write_bytes(x)
