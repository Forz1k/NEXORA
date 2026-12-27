"""Hosted synthetic CurrentUser/My provisioning test. Owner-store worker itself is read-only."""
import argparse, hashlib, http.client, json, os, queue, socket, ssl, subprocess, tempfile, threading, time
from pathlib import Path
from urllib.parse import urlsplit
from tls_fixture import FIXTURE_DLL, fixtures
p=argparse.ArgumentParser();p.add_argument("--dotnet",default="dotnet");p.add_argument("--dll",required=True);p.add_argument("--owner-panel",action="store_true");p.add_argument("--panel-evidence",type=Path);a=p.parse_args()
if os.name!="nt":
 print("NOT_RUN: Windows CurrentUser/My fixture only");raise SystemExit(0)
assert os.environ.get("GITHUB_ACTIONS")=="true" and os.environ.get("RUNNER_ENVIRONMENT")=="github-hosted"
a.dll=str(Path(a.dll).resolve())
checks=[]
def check(name,passed):
 assert passed,name;checks.append(name);print("PASS",name)
def key_files():
 # Filename metadata only, never inspect contents or log identifiers.
 root=Path(os.environ["APPDATA"])/"Microsoft"/"Crypto"
 return {str(p.relative_to(root)) for d in (root/"Keys",root/"RSA") if d.exists() for p in d.rglob("*") if p.is_file()}
def command(proc,text):proc.stdin.write(text+"\n");proc.stdin.flush()
def attach_stream(proc):
 q=queue.Queue();threading.Thread(target=lambda:[q.put(l.rstrip()) for l in proc.stdout],daemon=True).start();return q
def read(q,prefix):
 until=time.monotonic()+15
 while time.monotonic()<until:
  try:x=q.get(timeout=.25)
  except queue.Empty:continue
  if x.startswith(prefix):return x
 raise AssertionError("Expected fixture/worker marker absent: "+prefix)
def probe(mode,leaf,ca):
 c=subprocess.run([a.dotnet,str(FIXTURE_DLL),mode,leaf,ca],capture_output=True,timeout=10)
 return c.returncode==0
before=key_files()
with tempfile.TemporaryDirectory(prefix="nexora-connect-owned-store-") as tmp:
 provision=subprocess.Popen([a.dotnet,str(FIXTURE_DLL),"--provision-owned-store",tmp],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,bufsize=1,text=True)
 fixtureOut=attach_stream(provision);worker=None;leaf=ca=None
 try:
  pins=json.loads(read(fixtureOut,"PROVISIONED ").split(" ",1)[1]);leaf=pins["leafPin"];ca=pins["caPin"];root=Path(tmp)/"root.pem"
  check("exact new leaf provisioned in CurrentUser My only, CA absent in all checked stores",probe("--assert-provisioned",leaf,ca))
  provisionedKeys=key_files();check("fixture owns observable new key",bool(provisionedKeys-before))
  def argv(leafPin=leaf,caPin=ca,rootPath=root,marker=True):
   return [a.dotnet,a.dll,"--tls-current-user-cert",str(rootPath),leafPin,caPin]+(["--synthetic-store-fixture"] if marker else [])
  def denied(arguments):
   c=subprocess.run(arguments,stdin=subprocess.DEVNULL,capture_output=True,timeout=8)
   return c.returncode==3 and b"CONNECT " not in c.stdout and b"CERTIFICATE_REJECTED" in c.stdout
  check("ordinary redirected console refused",denied(argv(marker=False)))
  mixed=subprocess.run(argv()+["--synthetic-transfer-lab"],stdin=subprocess.DEVNULL,capture_output=True,timeout=8)
  check("store path cannot opt into transfer lab",mixed.returncode==2 and b"CONNECT " not in mixed.stdout)
  lan=subprocess.run([a.dotnet,a.dll,"--tls-private-lan","192.168.77.42",str(root),leaf,ca],stdin=subprocess.DEVNULL,capture_output=True,timeout=8)
  check("existing owner leaf does not enable non-loopback in hosted/redirected harness",lan.returncode==3 and b"CONNECT " not in lan.stdout)
  check("unknown exact leaf pin refused",denied(argv(leafPin="0"*64)))
  check("wrong CA pin refused",denied(argv(caPin="0"*64)))
  with fixtures(a.dotnet) as other:
   check("wrong CA chain refused with correct alternate pin",denied(argv(caPin=other["caPin"],rootPath=other["ca"])))
  worker=subprocess.Popen(argv(),stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,bufsize=1,text=True)
  out=attach_stream(worker);url=read(out,"CONNECT https://127.0.0.1:").split()[1];host=urlsplit(url).netloc;port=urlsplit(url).port;read(out,"Owner console:")
  def cx():
   c=ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT);c.load_verify_locations(cafile=str(root));return c
  for forced in (False,True):
   c=cx()
   if forced:c.minimum_version=c.maximum_version=ssl.TLSVersion.TLSv1_2
   with socket.create_connection(("127.0.0.1",port),timeout=5) as raw:
    with c.wrap_socket(raw,server_hostname="127.0.0.1") as peer:
     check("trusted pre-provisioned leaf handshake "+("TLS1.2" if forced else peer.version()),hashlib.sha256(peer.getpeercert(binary_form=True)).hexdigest().upper()==leaf)
  try:
   with socket.create_connection(("127.0.0.1",port),timeout=5) as raw:
    with ssl.create_default_context().wrap_socket(raw,server_hostname="127.0.0.1"):pass
   refused=False
  except ssl.SSLCertVerificationError:refused=True
  check("untrusted CA still rejected",refused)
  check("worker creates no certificate-store entry",probe("--assert-provisioned",leaf,ca))
  check("worker creates no extra observed user-key metadata",key_files()==provisionedKeys)
  def post(path,body,proof=None):
   h={"Content-Type":"application/json","Origin":url}
   if proof:h["X-Nexora-Proof"]=proof
   c=http.client.HTTPSConnection(host,context=cx(),timeout=5)
   try:c.request("POST","/v1/"+path,json.dumps(body),h);r=c.getresponse();b=r.read();return r.status,json.loads(b) if b else {}
   finally:c.close()
  command(worker,"invite");code=read(out,"INVITE ").split()[1]
  rc,d=post("pair",{"code":code,"label":"Store QA"});assert rc==200;requestId=d["id"];ticket=d["ticket"];read(out,"REQUEST ")
  command(worker,"approve "+requestId);read(out,"APPROVED");rc,d=post("claim",{},ticket);assert rc==200;session=d["session"]
  rc,status=post("status",{},session)
  check("pre-provisioned leaf serves actual owner-approved session",rc==200 and status["capabilities"]==["connect.status","connect.disconnect"])
  check("pre-provisioned path never exposes transfer route",post("transfer/request",{},session)[0]==404)
  # Hold an established HTTP/TLS connection while the fixture owner removes the exact cert.
  persistent=http.client.HTTPSConnection(host,context=cx(),timeout=5)
  try:
   persistent.request("GET","/");r=persistent.getresponse();r.read();assert r.status==200
   same=persistent.sock;assert same is not None
   command(provision,"remove");read(fixtureOut,"REMOVED_LEAF")
   check("owner removed exact leaf, no fixture cert in any checked store",probe("--assert-absent",leaf,ca))
   persistent.request("GET","/");r=persistent.getresponse();r.read()
   check("existing authenticated connection denied after store removal",r.status==403 and persistent.sock is same)
  finally:persistent.close()
  try:
   with socket.create_connection(("127.0.0.1",port),timeout=5) as raw:
    with cx().wrap_socket(raw,server_hostname="127.0.0.1"):pass
   refused=False
  except (ssl.SSLError,OSError):refused=True
  check("new TLS handshake denied after owner removal",refused)
  command(provision,"restore");read(fixtureOut,"RESTORED_OWNED_LEAF")
  check("same exact leaf restored by fixture owner only",probe("--assert-provisioned",leaf,ca))
  try:
   with socket.create_connection(("127.0.0.1",port),timeout=5) as raw:
    with cx().wrap_socket(raw,server_hostname="127.0.0.1"):pass
   refused=False
  except (ssl.SSLError,OSError):refused=True
  check("observed revoke stays sticky after same certificate restored",refused)
  command(worker,"quit");check("revoked store worker exits normally",worker.wait(timeout=5)==0)
  # A fresh explicit worker sees the restored cert, but old session proofs never carry over.
  worker=subprocess.Popen(argv(),stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,bufsize=1,text=True)
  out=attach_stream(worker);url=read(out,"CONNECT https://127.0.0.1:").split()[1];host=urlsplit(url).netloc;read(out,"Owner console:")
  check("old revoked session cannot resurrect after fresh explicit launch",post("status",{},session)[0]==403)
  command(worker,"invite");code=read(out,"INVITE ").split()[1]
  rc,d=post("pair",{"code":code,"label":"New Store QA"});assert rc==200;requestId=d["id"];ticket=d["ticket"];read(out,"REQUEST ")
  command(worker,"approve "+requestId);read(out,"APPROVED");rc,d=post("claim",{},ticket);assert rc==200
  check("fresh launch and explicit approval allow only a new session",d["session"]!=session and post("status",{},d["session"])[0]==200)
  if a.owner_panel:
   from owner_panel_checks import exercise
   qr_dll=FIXTURE_DLL.parents[4]/"ProtocolChecks"/"bin"/"Release"/"net10.0"/"Nexora.Connect.ProtocolChecks.dll"
   assert qr_dll.is_file()
   exercise(worker,command,read,out,post,d["session"],url,check,a.dotnet,qr_dll,a.panel_evidence)
  else:
   command(worker,"quit");check("fresh store worker exits normally",worker.wait(timeout=5)==0)
 finally:
  if worker is not None and worker.poll() is None:
   worker.stdin.close()
   try:worker.wait(timeout=5)
   except subprocess.TimeoutExpired:worker.terminate();worker.wait(timeout=5)
  if provision.poll() is None:
   command(provision,"cleanup")
   try:provision.wait(timeout=10)
   except subprocess.TimeoutExpired:provision.stdin.close();provision.wait(timeout=10)
  check("exact owner provision fixture cleanup",provision.returncode==0 and read(fixtureOut,"OWNED_STORE_AND_KEY_CLEANED")=="OWNED_STORE_AND_KEY_CLEANED")
  if leaf and ca:check("exact fixture CA and leaf absent at end",probe("--assert-absent",leaf,ca))
  end=time.monotonic()+3
  while key_files()-before and time.monotonic()<end:time.sleep(.1)
  check("no residual new user-key files after explicit fixture cleanup",not(key_files()-before))
print("TOTAL",len(checks))
