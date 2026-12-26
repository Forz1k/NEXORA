"""Hosted Linux real terminal test; all profiles and injected changes are owned synthetic fixtures."""
import json, os, pty, select, signal, subprocess, sys, tempfile, time
from pathlib import Path

if len(sys.argv)!=2: raise SystemExit('entrypoint.py path/to/Nexora.AppearanceSequenceLab')
exe=str(Path(sys.argv[1]).resolve(strict=True))
initial={'schema':1,'theme':'Light','accent':'#223344','reduceMotion':True}
final={'schema':1,'theme':'Dark','accent':'#112233','reduceMotion':False}
newer={'schema':1,'theme':'System','accent':'#ABCDEF','reduceMotion':False}
plan={'schema':1,'name':'Evening','steps':[{'kind':'preset','value':'games'},{'kind':'accent','value':'#112233'},{'kind':'motion','value':'normal'}]}
payload=json.dumps(plan,separators=(',',':'))
count=0

with tempfile.TemporaryDirectory(prefix='nexora-appearance-e2e-') as tmp:
    lab_root=Path(tmp)
    env=dict(os.environ,TMPDIR=tmp,TEMP=tmp,TMP=tmp,HOME=tmp,USERPROFILE=tmp,LOCALAPPDATA=tmp,APPDATA=tmp)
    def run(*args):
        p=subprocess.run([exe,*args],input=b'y\n',capture_output=True,env=env,cwd=tmp,timeout=5)
        return p.returncode,(p.stdout+p.stderr).decode('utf-8')
    def check(label,condition):
        global count
        if not condition: raise AssertionError(label)
        count+=1;print('PASS: '+label,flush=True)
    def profiles(): return set(lab_root.glob('nexora-appearance-lab-*'))
    def read_settings(root): return json.loads((root/'settings.json').read_text())
    def history(root): return [r['Outcome'] for r in json.loads((root/'history.json').read_text())]

    class Terminal:
        def __init__(self,flag):
            self.prior=profiles(); self.master,slave=pty.openpty()
            self.child=subprocess.Popen([exe,flag],stdin=slave,stdout=slave,stderr=slave,env=env,cwd=tmp,close_fds=True)
            os.close(slave);self.output=b'';self.cursor=0
        def __enter__(self): return self
        def __exit__(self,*_):
            if self.child.poll() is None: self.child.kill();self.child.wait() # owned child only
            os.close(self.master)
        def poll(self,wait=.1):
            if not select.select([self.master],[],[],wait)[0]:return False
            try:data=os.read(self.master,4096)
            except OSError as e:
                if e.errno==5:return True
                raise
            self.output+=data
            if len(self.output)>25_000:raise AssertionError('unbounded CLI output')
            return not data
        def until(self,marker):
            needle=marker.encode('utf-8');deadline=time.monotonic()+10
            while time.monotonic()<deadline:
                found=self.output.find(needle,self.cursor)
                if found>=0:self.cursor=found+len(needle);return
                if self.poll() and self.child.poll() is not None:break
            raise AssertionError(f'missing marker {marker!r}: {self.output.decode(errors="replace")}')
        def line(self,text): os.write(self.master,text.encode('utf-8')+b'\n')
        def finish(self,wait=10):
            deadline=time.monotonic()+wait
            while time.monotonic()<deadline:
                if self.poll() and self.child.poll() is not None:break
            rc=self.child.wait(timeout=2)
            # Terminal text intentionally contains no real profile or personal values.
            return rc,self.output.decode('utf-8')
        def fixture(self):
            roots=profiles()-self.prior
            assert len(roots)==1,roots
            path=roots.pop().resolve();assert path.parent==lab_root.resolve() and path.is_dir()
            return path
        def import_plan(self,text=payload):self.until('Paste one-line');self.line(text)
        def approve_prompt(self):self.until('Approval expires after 60s. [Y/N]');return self.fixture()
        def undo_prompt(self):self.until('Restore the exact prior fixture appearance now? [Y/N]')

    rc,out=run('--capabilities');check('Capabilities does not create profile',rc==0 and not profiles())
    rc,out=run('--profile','/not/allowed');check('No arbitrary path or action',rc==2 and 'UNKNOWN_ACTION' in out and not profiles())
    for flag in ('--create','--import'):
        rc,out=run(flag);check(flag+' refuses redirected consent',rc==2 and 'NOT_AUTHORIZED' in out and not profiles())
    with Terminal('--create') as t:
        t.until('Sequence name');t.line('Evening')
        for n,step in [(1,'preset games'),(2,'accent #112233'),(3,'theme System'),(4,'remove-last'),(3,'motion normal'),(4,'list'),(4,'done')]:
            t.until(f'Step {n}:');t.line(step)
        root=t.approve_prompt();check('Actual editor previews order; initial profile unchanged',read_settings(root)==initial and not (root/'settings.json.bak').exists() and b'Final: Dark #112233 motion=normal' in t.output)
        t.line('y');t.undo_prompt();check('Actual consent commits final appearance only',read_settings(root)==final and json.loads((root/'settings.json.bak').read_text())==initial)
        t.line('n');rc,out=t.finish();check('User can keep applied appearance; status history persists',rc==0 and 'COMMIT=Saved' in out and 'UNDO=Cancelled' in out and history(root)==['Previewed','Saved','Cancelled'] and read_settings(root)==final and json.loads((root/'sequence.json').read_text())==plan)
        exported=(root/'sequence.json').read_text()
    with Terminal('--import') as t:
        t.import_plan(exported);root=t.approve_prompt();t.line('y');t.undo_prompt();t.line('y');rc,out=t.finish()
        check('Import exact exported plan and restore prior nonempty appearance',rc==0 and 'UNDO=Restored' in out and read_settings(root)==initial and history(root)==['Previewed','Saved','Restored'])
    with Terminal('--import') as t:
        t.import_plan();root=t.approve_prompt();t.line('n');rc,out=t.finish()
        check('Declined apply never changes fixture',rc==3 and read_settings(root)==initial and not (root/'settings.json.bak').exists() and history(root)==['Previewed','Cancelled'])
    with Terminal('--import') as t:
        hostile=json.dumps(dict(plan,approved=True),separators=(',',':'));t.import_plan(hostile);rc,out=t.finish()
        check('Document cannot authorize execution',rc==2 and 'INVALID_SEQUENCE' in out and profiles()==t.prior)
    with Terminal('--import') as t:
        t.import_plan();root=t.approve_prompt();updated=json.dumps(newer,separators=(',',':'));(root/'settings.json').write_text(updated);t.line('y');rc,out=t.finish()
        check('Actual preview drift preserves new bytes',rc==4 and 'COMMIT=Conflict' in out and (root/'settings.json').read_text()==updated and history(root)==['Previewed','Conflict'])
    with Terminal('--import') as t:
        t.import_plan();root=t.approve_prompt();t.line('y');t.undo_prompt();updated=json.dumps(newer,separators=(',',':'));(root/'settings.json').write_text(updated);t.line('y');rc,out=t.finish()
        check('Actual rollback conflict preserves newer bytes',rc==4 and 'UNDO=Conflict' in out and (root/'settings.json').read_text()==updated and history(root)==['Previewed','Saved','Conflict'])
    with Terminal('--import') as t:
        t.import_plan();root=t.approve_prompt();t.child.send_signal(signal.SIGINT);rc,out=t.finish()
        check('Ctrl+C cancels actual approval',rc==3 and read_settings(root)==initial and 'CANCELLED' in out and history(root)==['Previewed','Cancelled'])
    with Terminal('--create') as t:
        t.until('Sequence name');t.line('Abort');t.until('Step 1:');t.line('shell start');t.until('INVALID_STEP');t.until('Step 1:');t.line('cancel');rc,out=t.finish()
        check('Hostile editor step rejected; early cancel creates no fixture',rc==3 and profiles()==t.prior)
    with Terminal('--import') as t:
        t.import_plan();root=t.approve_prompt();(root/'history.json').write_text('owned-test-conflict');t.line('n');rc,out=t.finish()
        check('History conflict is explicit and never overwrites',rc==4 and 'HISTORY_UNAVAILABLE' in out and (root/'history.json').read_text()=='owned-test-conflict' and read_settings(root)==initial)
    with Terminal('--import') as t:
        t.import_plan();root=t.approve_prompt();start=time.monotonic();rc,out=t.finish(wait=70);elapsed=time.monotonic()-start
        check('Actual 60-second consent expires without applying',rc==3 and 'COMMIT=Expired' in out and 59<elapsed<70 and read_settings(root)==initial and history(root)==['Previewed','Expired'])
    check('All session effects confined to lab-owned temp profiles',all(p.is_dir() and p.name.startswith('nexora-appearance-lab-') for p in lab_root.iterdir()))
print(f'PASS {count}/{count}',flush=True)
