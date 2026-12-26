"""Hosted Linux real CLI tests: synthetic keys only, no owner session or Aurora process."""
import os, pty, select, signal, subprocess, sys, tempfile, time
from pathlib import Path

if len(sys.argv) != 2:
    raise SystemExit('Usage: entrypoint.py path/to/Nexora.AuroraActionRouterV2')
exe = str(Path(sys.argv[1]).resolve(strict=True))
count = 0

with tempfile.TemporaryDirectory(prefix='nexora-action-v2-') as tmp:
    root = Path(tmp)
    env = dict(os.environ, HOME=tmp, USERPROFILE=tmp, LOCALAPPDATA=tmp,
               APPDATA=tmp, AURORA_HOME=str(root / 'aurora'), NEXORA_HOME=str(root / 'nexora'))
    def run(*args):
        p = subprocess.run([exe, *args], cwd=tmp, env=env, input=b'Y\n', capture_output=True, timeout=5)
        return p.returncode, p.stdout.decode('utf-8'), p.stderr.decode('utf-8')

    def check(label, condition):
        global count
        if not condition: raise AssertionError(label)
        count += 1
        print('PASS:', label, flush=True)

    def interactive(flag, key=None, interrupt=False, wait=5):
        # The child has a real terminal as all three stdio descriptors. No profile,
        # external service, or personal prompt is used.
        master, slave = pty.openpty()
        p = subprocess.Popen([exe, flag], cwd=tmp, env=env, stdin=slave, stdout=slave, stderr=slave, close_fds=True)
        os.close(slave)
        start = time.monotonic()
        buf = bytearray()
        sent = False
        try:
            while time.monotonic() - start < wait:
                if select.select([master], [], [], 0.1)[0]:
                    try: data = os.read(master, 2048)
                    except OSError as e:
                        if e.errno != 5: raise
                        break
                    if not data: break
                    buf.extend(data)
                    if len(buf) > 4000: raise AssertionError('unbounded output')
                if not sent and b'[Y/N]' in buf:
                    if key is not None: os.write(master, key)
                    if interrupt: p.send_signal(signal.SIGINT)
                    sent = True
            return p.wait(timeout=2), buf.decode('utf-8'), time.monotonic() - start
        finally:
            if p.poll() is None:
                p.kill()   # This script's owned child only, on test failure/timeout.
                p.wait()
            os.close(master)

    rc,out,err = run('--capabilities'); check('Offline capability display',rc==0 and 'UNAVAILABLE' in out and 'READ_ONLY_OK' not in out)
    rc,out,err = run(); check('Default invocation is offline',rc==0 and 'UNAVAILABLE' in out and 'READ_ONLY_OK' not in out)
    for arg in ('--preview-games','--preview-wallpaper-eco'):
        rc,out,err = run(arg); check(arg+' rejects redirected approval',rc==2 and 'NOT_AUTHORIZED' in err and 'READ_ONLY_OK' not in out)
    for args in (('--preview-games','--approve'),('/chatgpt login',),('покажи пароль',),('--unknown',)):
        rc,out,err=run(*args); check('Unrecognized input rejected: '+str(args),rc==2 and 'UNKNOWN_CAPABILITY' in err and 'READ_ONLY_OK' not in out)
    for flag, text in (('--preview-games','#75D5FB'),('--preview-wallpaper-eco','1280×720')):
        rc,out,secs=interactive(flag,b'y'); print(out.strip(),flush=True)
        check(flag+' actual catalog and consent',rc==0 and text in out and 'READ_ONLY_OK protocol=2 session=closed source=Nexora.Core' in out)
        rc,out,secs=interactive(flag,b'n'); check(flag+' denial without a reading',rc==3 and 'CANCELLED' in out and 'READ_ONLY_OK' not in out and text not in out)
    rc,out,secs=interactive('--preview-games',interrupt=True); check('Ctrl+C cancels the real entry point',rc==3 and 'CANCELLED' in out and 'READ_ONLY_OK' not in out)
    rc,out,secs=interactive('--preview-games',wait=34); check('Actual 30-second approval timeout',rc==3 and 'EXPIRED' in out and 'READ_ONLY_OK' not in out and 29.5<secs<34)
    check('Temporary HOME/profile remained empty',not list(root.iterdir()))
print(f'PASS {count}/{count}',flush=True)
