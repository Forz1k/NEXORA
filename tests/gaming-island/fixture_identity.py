"""Both arms use identical committed fixture bytes; permit only the two E2 provenance bindings."""
from pathlib import Path
import subprocess
def source(name):
    return subprocess.check_output(['git','cat-file','blob','HEAD:'+name])
s=source('tests/benchmark/island319/narrow/handoff_318_qa.rs')
for a,b in [(b'refs/heads/design/island-3-1-9-measured-performance-recovery',b'refs/heads/feature/gaming-hub-v1-island-snapshot'),
            (b'HEAD:tests/benchmark/island319/narrow/handoff_318_qa.rs',b'HEAD:tests/gaming-island/fixed_qa.rs')]:
    if s.count(a)!=1: raise ValueError('baseline fixture identity')
    s=s.replace(a,b)
# Independently reconstruct only E5's addition of one exact hosted ref; never alter render logic.
old=b'const BRANCH:&str="refs/heads/feature/gaming-hub-v1-island-snapshot";'
binding=old+b'''
fn gaming_test_branch()->&'static str {
    if std::env::var("GITHUB_REF").as_deref()==Ok("refs/heads/feature/gaming-hub-v1-1-physical-visual"){"refs/heads/feature/gaming-hub-v1-1-physical-visual"}else if std::env::var("GITHUB_REF").as_deref()==Ok("refs/heads/feature/gaming-hub-v14-integration-qualification"){"refs/heads/feature/gaming-hub-v14-integration-qualification"}else if std::env::var("GITHUB_REF").as_deref()==Ok("refs/heads/feature/gaming-hub-v13-device-slots"){"refs/heads/feature/gaming-hub-v13-device-slots"}else if std::env::var("GITHUB_REF").as_deref()==Ok("refs/heads/feature/gaming-hub-v11-hardware-and-reports"){"refs/heads/feature/gaming-hub-v11-hardware-and-reports"}else if std::env::var("GITHUB_REF").as_deref()==Ok("refs/heads/feature/gaming-hub-v10-foreground-lease"){"refs/heads/feature/gaming-hub-v10-foreground-lease"}else if std::env::var("GITHUB_REF").as_deref()==Ok("refs/heads/feature/gaming-hub-v9-profile-insights"){"refs/heads/feature/gaming-hub-v9-profile-insights"}else if std::env::var("GITHUB_REF").as_deref()==Ok("refs/heads/feature/gaming-hub-v8-lifecycle"){"refs/heads/feature/gaming-hub-v8-lifecycle"}else if std::env::var("GITHUB_REF").as_deref()==Ok("refs/heads/feature/gaming-hub-v7-frame-chart"){"refs/heads/feature/gaming-hub-v7-frame-chart"}else if std::env::var("GITHUB_REF").as_deref()==Ok("refs/heads/feature/gaming-hub-v5-live-alerts"){"refs/heads/feature/gaming-hub-v5-live-alerts"}else{BRANCH}
}'''
if s.count(old)!=1 or s.count(b'("GITHUB_REF",BRANCH)')!=1: raise ValueError('branch binding')
s=s.replace(old,binding).replace(b'("GITHUB_REF",BRANCH)',b'("GITHUB_REF",gaming_test_branch())')
if s!=source('tests/gaming-island/fixed_qa.rs'): raise ValueError('unapproved fixture mutation')
print('fixed capture source matches historical recipe except E2 branch and commit-object checks')
