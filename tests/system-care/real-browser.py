"""Loopback-only Chromium HTTP cache acceptance, a throwaway profile, never a user's browser.
Run on a disposable Windows VM after building Nexora.Foundation.Tests in Release. For a live PC use only a
separate test account/VM with explicit approval. Unsupported backend is BLOCKED, never PASS.
"""
import argparse, contextlib, http.server, json, os, pathlib, re, secrets, shutil, socket, subprocess, sys
import tempfile, threading, time, urllib.parse, uuid
from http import HTTPStatus
from browser_cache_evidence import inspect_closed_cache, move_owned_blockfile_cache

ap=argparse.ArgumentParser()
ap.add_argument('--browser',choices=['Chrome','Edge'],default='Chrome')
ap.add_argument('--dotnet',default='dotnet')
ap.add_argument('--out',required=True)
ap.add_argument('--owned-blockfile-fixture',action='store_true')
args=ap.parse_args()
out=pathlib.Path(args.out)
result={'schema':1,'scenario':'actual-browser-http-cache','browser':args.browser,'scope':'disposable localhost profile; never production','status':'BLOCKED'}
def finish(status,reason):
    result.update(status=status,reason=reason)
    out.parent.mkdir(parents=True,exist_ok=True)
    out.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
    print(status, reason)
    raise SystemExit(1 if status=='FAILED' else 2 if status=='BLOCKED' else 0)

if sys.platform!='win32':finish('BLOCKED','requires isolated Windows host')
if os.environ.get('NEXORA_DISPOSABLE_BROWSER_QA')!='1':finish('BLOCKED','disposable account/VM not confirmed')
if args.owned_blockfile_fixture:
    result['scenario']='actual-disposable-blockfile-unit-isolation'
    result['productCleanerChanged']=False
    if os.environ.get('GITHUB_ACTIONS') != 'true' or os.environ.get('RUNNER_ENVIRONMENT') != 'github-hosted':
        finish('BLOCKED','Blockfile experiment is exclusive to a disposable hosted runner')

repo=pathlib.Path(__file__).resolve().parents[2]
testdll=repo/'tests/Nexora.Foundation.Tests/bin/Release/net10.0/Nexora.Foundation.Tests.dll'
if not testdll.is_file():finish('BLOCKED','Release test assembly not built')
mapping={'Chrome':('Google/Chrome/Application/chrome.exe','Google/Chrome/User Data'), 'Edge':('Microsoft/Edge/Application/msedge.exe','Microsoft/Edge/User Data')}
binary,default_profile=mapping[args.browser]
paths=[pathlib.Path(os.environ[key])/binary for key in ('ProgramFiles','ProgramFiles(x86)') if os.environ.get(key)]
exe=next((x for x in paths if x.is_file()),None)
if not exe:finish('BLOCKED','browser not installed at known machine location')
nonce=secrets.token_hex(12);http_count=0;phase='first';gate=threading.Event();report={}
js=r"""
(async()=>{
 try {
 let first=location.search==='?first', id='DETAIL_ID';
 if(first){localStorage.setItem('test',id);document.cookie='fixture='+id+'; path=/; max-age=3600';}
 let db=await new Promise((ok,no)=>{const a=indexedDB.open('qa',1);a.onupgradeneeded=()=>a.result.createObjectStore('v');a.onsuccess=()=>ok(a.result);a.onerror=no;});
 if(first) await new Promise((ok,no)=>{const t=db.transaction('v','readwrite');t.objectStore('v').put(id,'k');t.oncomplete=ok;t.onerror=no;});
 let val=await new Promise((ok,no)=>{const q=db.transaction('v').objectStore('v').get('k');q.onsuccess=()=>ok(q.result);q.onerror=no;});
 let cache=await caches.open('fixture');
 if(first){await cache.put('/offline',new Response(id));await navigator.serviceWorker.register('/sw.js');await navigator.serviceWorker.ready;}
 let offline=await cache.match('/offline'), reg=await navigator.serviceWorker.getRegistration();
 let artifact=await (await fetch('/asset-'+id+'.txt')).text();
 let known={local:localStorage.getItem('test')===id,cookie:document.cookie.split('; ').includes('fixture='+id),indexedDB:val===id,
  serviceWorker:!!reg,cacheStorage:offline&&await offline.text()===id,asset:artifact.startsWith(id)};
 await fetch('/evidence',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(known)});
 }catch(e){await fetch('/evidence',{method:'POST',body:'{"javascript":false}'});}
})();
""".replace('DETAIL_ID',nonce)
class Handler(http.server.BaseHTTPRequestHandler):
    def log_message(self,*a):pass
    def reply(self,code,body,typ='text/plain',policy='no-store'):
        self.send_response(code);self.send_header('Content-Type',typ);self.send_header('Content-Length',str(len(body)));self.send_header('Cache-Control',policy);self.end_headers()
        with contextlib.suppress(ConnectionError):self.wfile.write(body)
    def do_GET(self):
        global http_count
        url=urllib.parse.urlsplit(self.path)
        if url.path=='/':
            self.reply(200,('<!doctype html><meta charset="utf-8"><title>NEXORA disposable QA</title><img src="/hold"><script>'+js+'</script>').encode(),'text/html')
        elif url.path=='/hold':
            gate.wait(15);self.reply(204,b'')
        elif url.path=='/sw.js':
            self.reply(200,b"self.addEventListener('install',()=>self.skipWaiting());",'text/javascript')
        elif url.path=='/asset-'+nonce+'.txt':
            http_count+=1;self.reply(200,(nonce+'-cache-line\n').encode()*2048,policy='public, max-age=31536000, immutable')
        else:self.reply(404,b'')
    def do_POST(self):
        global report
        if self.path!='/evidence':self.reply(404,b'');return
        n=int(self.headers.get('Content-Length',0))
        if not (0<n<=512):self.reply(400,b'');return
        obj=json.loads(self.rfile.read(n))
        report={k:obj.get(k) is True for k in ('local','cookie','indexedDB','serviceWorker','cacheStorage','asset')}
        self.reply(200,b'ok');gate.set()

folder=pathlib.Path(tempfile.gettempdir())/('NexoraV9Browser-'+uuid.uuid4().hex)
folder.mkdir(mode=0o700,exist_ok=False)
# Remove ONLY our unique synthetic folder; if Windows holds a file, retain for inspection.
# Refuse to recurse through replacement directories after untrusted modifications.
try:
    (folder/'fixture.txt').write_text(nonce,encoding='ascii')
    local=folder/'local';profile=local/default_profile
    profile.mkdir(parents=True)
    with http.server.ThreadingHTTPServer(('127.0.0.1',0),Handler) as server:
        server.daemon_threads=True
        threading.Thread(target=server.serve_forever,daemon=True).start()
        port=server.server_port
        def visit(stage):
            global report
            report={};gate.clear()
            argv=[str(exe),'--user-data-dir='+str(profile),'--headless=new','--disable-background-networking','--disable-component-update',
                  '--disable-sync','--no-default-browser-check','--no-first-run','--disable-extensions','--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1',
                  '--dump-dom',f'http://127.0.0.1:{port}/?'+stage]
            try:p=subprocess.run(argv,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=45)
            except subprocess.TimeoutExpired:finish('BLOCKED','browser did not exit after bounded disposable visit')
            result.setdefault('visits',[]).append({'stage':stage,'ownedSentinels':dict(report),'httpFetches':http_count})
            if p.returncode!=0 or not gate.is_set() or not report or not all(report.values()):
                finish('FAILED' if stage in ('after','rebuilt-warm') else 'BLOCKED','cache setup / owned browser state did not verify: '+stage)
        visit('first');before=http_count;visit('warm')
        if http_count!=before or before!=1:finish('BLOCKED','browser did not serve the second visit from its HTTP cache')
        root=profile/'Default'/'Cache'/'Cache_Data'
        result['backendEvidence']=inspect_closed_cache(root)
        layout=result['backendEvidence']['layout']
        if args.owned_blockfile_fixture:
            if layout != 'chromium-blockfile-signature':
                finish('BLOCKED','single Blockfile family not positively identified')
            result['cacheMove']={'method':'fixture-only whole HTTP cache rename; no internal block editing',
                                 'ordinaryFiles':move_owned_blockfile_cache(folder,root,nonce)}
            visit('after')
            if http_count!=before+1:finish('FAILED','asset was not fetched again exactly once')
            if not root.is_dir():finish('FAILED','browser did not rebuild the owned cache directory')
            visit('rebuilt-warm')
            if http_count!=before+1:finish('FAILED','rebuilt browser cache did not serve a warm visit')
            result['notVerified']=['real sign-in','extensions','browser UI preferences/history/bookmarks','production deletion']
            server.shutdown()
            finish('WINDOWS_VM_BLOCKFILE_FIXTURE_PASSED','HTTP refetch and rebuilt warm cache verified; synthetic state persisted')
        if layout in ('chromium-blockfile-signature','mixed-signals'):
            finish('BLOCKED','observed blockfile header signatures; standalone-entry cleanup has not been approved for this backend')
        if not root.is_dir():finish('BLOCKED','expected Simple cache directory absent')
        eligible=0
        # Only age exact standalone entries containing our own bounded origin/key tag, rather than broadening the production age rule.
        for f in root.iterdir():
            if f.is_symlink() or not re.fullmatch(r'[0-9a-f]{16}_0',f.name) or not f.is_file():continue
            with f.open('rb') as stream:header=stream.read(4200)
            if (f'http://127.0.0.1:{port}/asset-'+nonce+'.txt').encode() not in header:continue
            when=time.time()-41*86400;os.utime(f,(when,when));eligible+=1
        if not eligible:finish('BLOCKED','default browser did not emit an identifiable standalone cache record')
        call=subprocess.run([args.dotnet,str(testdll),'--care-v9-browser-fixture',str(folder),nonce],capture_output=True,timeout=45,text=True)
        if call.returncode==2:finish('BLOCKED','native allowlist found no eligible closed record (or app is active)')
        if call.returncode!=0:finish('FAILED','native test plan was refused or failed')
        result['nativeApply']=json.loads(call.stdout.splitlines()[-1])
        visit('after')
        if http_count!=before+1:finish('FAILED','asset was not fetched again exactly once')
        server.shutdown()
        finish('WINDOWS_VM_QA_PASSED','first/warm/apply/reopen; HTTP refetch and five independent browser state checks observed')
except (OSError,ValueError,subprocess.TimeoutExpired) as e:
    finish('FAILED' if 'cacheMove' in result else 'BLOCKED','fixture environment unavailable: '+type(e).__name__)
finally:
    if folder.exists() and folder.parent.resolve()==pathlib.Path(tempfile.gettempdir()).resolve() and not folder.is_symlink() and (folder/'fixture.txt').is_file():
        try:
            if (folder/'fixture.txt').read_text(encoding='ascii')==nonce:shutil.rmtree(folder)
        except OSError:pass
