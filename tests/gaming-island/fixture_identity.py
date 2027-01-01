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
if s!=source('tests/gaming-island/fixed_qa.rs'): raise ValueError('unapproved fixture mutation')
print('fixed capture source matches historical recipe except E2 branch and commit-object checks')
