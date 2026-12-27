"""Python stdlib, real TLS handshake and owner console; synthetic localhost traffic only."""
import argparse, hashlib, http.client, json, os, queue, socket, ssl, subprocess, threading, time
from pathlib import Path
from urllib.parse import urlsplit
from tls_fixture import args, context, fixtures, FIXTURE_DLL
p=argparse.ArgumentParser();p.add_argument("--dotnet", default="dotnet");p.add_argument("--dll",required=True);a=p.parse_args()
checks=[]
def check(name, passed):
 assert passed,name;checks.append(name);print("PASS",name)
def start_fail(f, arguments, password=None):
 result=subprocess.run(arguments,input=(password or f["password"])+"\n",text=True,capture_output=True,timeout=8)
 return result.returncode==3 and "CONNECT " not in result.stdout and "CERTIFICATE_REJECTED" in result.stdout and f["password"] not in result.stdout+result.stderr

def windows_key_files():
 # Only filename/identity metadata in the current disposable hosted-runner user key dirs.
 # Do not log paths/identifiers, open key files, or delete anything.
 if os.name!="nt":return set()
 assert os.environ.get("GITHUB_ACTIONS")=="true" and os.environ.get("RUNNER_ENVIRONMENT")=="github-hosted"
 root=Path(os.environ["APPDATA"])/"Microsoft"/"Crypto"
 return {str(p.relative_to(root)) for d in (root/"Keys",root/"RSA") if d.exists() for p in d.rglob("*") if p.is_file()}

def windows_cert_absent(f):
 if os.name!="nt":return True
 c=subprocess.run([a.dotnet,str(FIXTURE_DLL),"--assert-absent",f["leafPin"],f["caPin"]],
                  text=True,capture_output=True,timeout=10)
 return c.returncode==0 and c.stdout.strip()=="EXACT_FIXTURE_CERTIFICATES_ABSENT"

def main(f):
 before=windows_key_files()
 if os.name=="nt":check("exact fixture CA and leaf absent in both user/machine stores before start",windows_cert_absent(f))
 marker=subprocess.run(args(a.dotnet,a.dll,f)+["--synthetic-monitor-lab"],input=f["password"]+"\n",text=True,capture_output=True,timeout=8,env=dict(os.environ,NEXORA_CONNECT_MONITOR_HOSTED="1"))
 check("unanchored monitor marker rejected before binding",marker.returncode==3 and "MONITOR_LAB_REJECTED" in marker.stdout and "CONNECT " not in marker.stdout)
 preview_marker=subprocess.run(args(a.dotnet,a.dll,f)+["--synthetic-preview-lab"],input=f["password"]+"\n",text=True,capture_output=True,timeout=8,env=dict(os.environ,NEXORA_CONNECT_PREVIEW_HOSTED="1"))
 check("ordinary package preview marker rejected before binding",preview_marker.returncode==3 and "PREVIEW_LAB_REJECTED" in preview_marker.stdout and "CONNECT " not in preview_marker.stdout)
 check("default no listener",subprocess.run([a.dotnet,a.dll],capture_output=True,timeout=8).returncode==0)
 check("legacy HTTP refused",subprocess.run([a.dotnet,a.dll,"--loopback"],capture_output=True,timeout=8).returncode==2)
 check("LAN option refused",subprocess.run([a.dotnet,a.dll,"--lan"],capture_output=True,timeout=8).returncode==2)
 # Never attempt a live non-loopback test. Redirected test harness must reject before interface read/bind.
 lan=[a.dotnet,a.dll,"--tls-private-lan","192.168.77.42",str(f["ca"]),f["leafPin"],f["caPin"]]
 denied=subprocess.run(lan,stdin=subprocess.DEVNULL,capture_output=True,timeout=8)
 check("LAN explicit mode rejects hosted/redirected/non-Windows test without binding",denied.returncode==3 and b"CONNECT " not in denied.stdout)
 mixed=subprocess.run(lan+["--synthetic-store-fixture"],stdin=subprocess.DEVNULL,capture_output=True,timeout=8)
 check("LAN cannot enable synthetic test marker",mixed.returncode==2 and b"CONNECT " not in mixed.stdout)
 check("owner password via redirection refused",start_fail(f,args(a.dotnet,a.dll,f,stdin=False)))
 bad=dict(f,leafPin="0"*64);check("unmatched leaf pin",start_fail(f,args(a.dotnet,a.dll,bad)))
 bad=dict(f,caPin="0"*64);check("unmatched CA pin",start_fail(f,args(a.dotnet,a.dll,bad)))
 check("wrong password rejected, no plaintext fallback",start_fail(f,args(a.dotnet,a.dll,f),"incorrect"))
 for kind in ["wrong-san","missing-eku","expired","ordinary"]:
  with fixtures(a.dotnet,kind) as other:
   check("refused "+kind,start_fail(other,args(a.dotnet,a.dll,other)))
 with fixtures(a.dotnet) as other:
  bad=dict(f,ca=other["ca"],caPin=other["caPin"]);check("untrusted chain despite correct pins",start_fail(bad,args(a.dotnet,a.dll,bad)))
 # Configuration override cannot create an external or plaintext listener.
 env=dict(os.environ,ASPNETCORE_URLS="http://127.0.0.1:53187",Kestrel__Endpoints__Other__Url="http://127.0.0.1:53188")
 s=subprocess.Popen(args(a.dotnet,a.dll,f),env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,bufsize=1,text=True)
 lines=queue.Queue();threading.Thread(target=lambda:[lines.put(l.rstrip()) for l in s.stdout],daemon=True).start()
 def line(expect):
  for _ in range(10):
   value=lines.get(timeout=8)
   if value.startswith(expect):return value
   assert f["password"] not in value
  raise AssertionError("Owner prompt absent: "+expect)
 def command(text):s.stdin.write(text+"\n");s.stdin.flush()
 try:
  command(f["password"]);url=line("CONNECT https://127.0.0.1:").split()[1];host=urlsplit(url).netloc;port=urlsplit(url).port
  line("Owner console:");check("only explicit HTTPS loopback endpoint",port not in (53187,53188))
  command("panel");check("redirected PFX fixture cannot open owner panel",line("PANEL_UNAVAILABLE")=="PANEL_UNAVAILABLE")
  command("qr");check("redirected fixture QR only exact manual URL",line("QR_URL_ONLY ")=="QR_URL_ONLY "+url)
  check("redirected fixture never renders QR art in log",line("QR_UNAVAILABLE;").startswith("QR_UNAVAILABLE; terminal"))
  if os.name=="nt":
   check("observed temporary hosted user-key-container metadata",bool(windows_key_files()-before))
   check("exact fixture CA and leaf absent while listening",windows_cert_absent(f))
  cx=context(f)
  for force12 in [False,True]:
   c=context(f)
   if force12:c.minimum_version=c.maximum_version=ssl.TLSVersion.TLSv1_2
   with socket.create_connection(("127.0.0.1",port),timeout=4) as raw:
    with c.wrap_socket(raw,server_hostname="127.0.0.1") as peer:
     version=peer.version();pin=hashlib.sha256(peer.getpeercert(binary_form=True)).hexdigest().upper()
     check("authenticated pinned leaf "+("TLS1.2" if force12 else "default negotiated "+version),pin==f["leafPin"] and version in ("TLSv1.2","TLSv1.3"))
  if os.name=="nt":check("exact fixture CA and leaf absent after actual handshakes",windows_cert_absent(f))
  try:
   with socket.create_connection(("127.0.0.1",port),timeout=4) as raw:
    with ssl.create_default_context().wrap_socket(raw,server_hostname="127.0.0.1"):pass
   denied=False
  except ssl.SSLCertVerificationError:denied=True
  check("untrusted CA handshake refused",denied)
  try:
   with socket.create_connection(("127.0.0.1",port),timeout=4) as raw:
    with cx.wrap_socket(raw,server_hostname="127.0.0.2"):pass
   denied=False
  except ssl.SSLCertVerificationError:denied=True
  check("incorrect certificate IP rejected by client",denied)
  conn=http.client.HTTPConnection(host,timeout=4)
  try:
   conn.request("GET","/");r=conn.getresponse();denied=r.status>=400 and b"Connect" not in r.read()
  except (OSError,http.client.HTTPException):denied=True
  finally:conn.close()
  check("no plaintext downgrade/redirect",denied)
  def post(path,body,ticket=None,origin=True):
   h={"Content-Type":"application/json"}
   if origin:h["Origin"]=url
   if ticket:h["X-Nexora-Proof"]=ticket
   c=http.client.HTTPSConnection(host,context=cx,timeout=4)
   try:
    c.request("POST","/v1/"+path,json.dumps(body),h);r=c.getresponse();b=r.read();return r.status,json.loads(b) if b else {}
   finally:c.close()
  def preflight(body,field=None,chunked=False):
   h={"Content-Type":"application/json","Origin":url}
   if field:h.update(field)
   c=http.client.HTTPSConnection(host,context=cx,timeout=4)
   try:
    c.request("POST","/v1/pair",body=[body] if chunked else body,headers=h,encode_chunked=chunked)
    r=c.getresponse();r.read();return r.status
   finally:c.close()
  check("host spoof",preflight(b'{}',{"Host":"unused.invalid"})==403)
  check("foreign origin",preflight(b'{}',{"Origin":"https://unused.invalid"})==403)
  check("HTTP scheme origin rejected",preflight(b'{}',{"Origin":"http://"+host})==403)
  check("cross-site request",preflight(b'{}',{"Sec-Fetch-Site":"cross-site"})==403)
  check("chunked denied",preflight(b'{}',chunked=True)==400)
  check("duplicate key rejected",preflight(b'{"code":"00000000","code":"00000000","label":"A"}')==400)
  check("oversize rejected",preflight(b'{}'+b' '*1023) in (400,413))
  check("malformed JSON",preflight(b'{broken')==400)
  check("content type rejected",preflight(b'{}',{"Content-Type":"text/plain"})==403)
  command("invite");code=line("INVITE ").split()[1]
  rc,d=post("pair",{"code":code,"label":"Lab"});assert rc==200;ticket=d["ticket"];id=d["id"];check("pair request announced",line("REQUEST ").split()[1]==id)
  check("pending not granted",post("claim",{},ticket)[1]=={"status":"waiting","session":None})
  check("one-use invitation",post("pair",{"code":code,"label":"Other"})[0]==403)
  command("approve "+id);line("APPROVED");rc,d=post("claim",{},ticket);assert rc==200 and d["status"]=="connected";session=d["session"]
  check("ticket not session",post("status",{},ticket)[0]==403)
  rc,d=post("status",{},session);check("own session actual status over TLS",rc==200 and d["transport"]=="tls-loopback" and d["capabilities"]==["connect.status","connect.disconnect"])
  check("normal mode has no transfer route",post("transfer/request",{},session)[0]==404)
  check("normal mode has no monitor route",post("monitor",{},session)[0]==404)
  check("normal mode has no preview route",post("preview/request",{"kind":"night"},session)[0]==404)
  command("allow-monitor "+id);check("normal mode has no monitor grant",line("UNKNOWN_COMMAND")=="UNKNOWN_COMMAND")
  check("missing origin denied",post("status",{},session,origin=False)[0]==403)
  command("list");check("owner device list",line("DEVICE ").split()[1]==id);line("LIST_END")
  command("revoke "+id);line("REVOKED");check("revocation immediate",post("status",{},session)[0]==403)
  statuses=[post("status",{},ticket)[0] for _ in range(84)];check("rate limit enforced",429 in statuses and statuses[-1]==429)
  command("quit");check("worker exit",s.wait(timeout=5)==0)
  check("no password in errors",f["password"] not in s.stderr.read())
  if os.name=="nt":
   deadline=time.monotonic()+3
   while windows_key_files()-before and time.monotonic()<deadline:time.sleep(.1)
   check("no residual new user-key files after normal exit",not(windows_key_files()-before))
   check("exact fixture CA and leaf absent after normal exit",windows_cert_absent(f))
 finally:
  if s.poll() is None:s.stdin.close()
  try:s.wait(timeout=5)
  except subprocess.TimeoutExpired:s.terminate();s.wait(timeout=5)
with fixtures(a.dotnet) as f: main(f)
print("TOTAL",len(checks))
