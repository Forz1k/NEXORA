"""Actual HTTPS loopback transfer of the one authored TXT fixture; no destination/file publication."""
import argparse, hashlib, http.client, json, os, queue, socket, subprocess, threading, time
from pathlib import Path
from urllib.parse import urlsplit
from tls_fixture import args, context, fixtures, FIXTURE_DLL
NAME="nexora-connect-fixture.txt"
DATA=b"NEXORA CONNECT SYNTHETIC TRANSFER FIXTURE v1.\n"*96
HASH=hashlib.sha256(DATA).hexdigest().upper()
OFFER={"name":NAME,"size":str(len(DATA)),"sha256":HASH,"contentType":"text/plain"}
p=argparse.ArgumentParser();p.add_argument("--dotnet",default="dotnet");p.add_argument("--dll",required=True);a=p.parse_args()
a.dll=str(Path(a.dll).resolve())
checks=[];skips=[]
def windows_key_files():
 if os.name!="nt":return set()
 assert os.environ.get("GITHUB_ACTIONS")=="true" and os.environ.get("RUNNER_ENVIRONMENT")=="github-hosted"
 root=Path(os.environ["APPDATA"])/"Microsoft"/"Crypto"
 return {str(p.relative_to(root)) for d in (root/"Keys",root/"RSA") if d.exists() for p in d.rglob("*") if p.is_file()}
def windows_cert_absent(f):
 if os.name!="nt":return True
 c=subprocess.run([a.dotnet,str(FIXTURE_DLL),"--assert-absent",f["leafPin"],f["caPin"]],text=True,capture_output=True,timeout=10)
 return c.returncode==0 and c.stdout.strip()=="EXACT_FIXTURE_CERTIFICATES_ABSENT"
def check(name,condition):
 assert condition,name;checks.append(name);print("PASS",name)
with fixtures(a.dotnet) as f:
 before=windows_key_files()
 if os.name=="nt":check("exact synthetic certificates absent before start",windows_cert_absent(f))
 cwd=f["base"]/"file-trap";cwd.mkdir()
 sentinel=cwd/"sentinel.txt";sentinel.write_bytes(b"synthetic unrelated sentinel")
 target=cwd/NAME;link_mode=None
 try:target.symlink_to(sentinel);link_mode="symlink"
 except OSError:
  skips.append("symlink fixture unavailable on platform");print("SKIP",skips[-1])
  os.link(sentinel,target);link_mode="hardlink"
 proc=subprocess.Popen(args(a.dotnet,a.dll,f)+["--synthetic-transfer-lab"],cwd=cwd,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,bufsize=1,text=True)
 output=queue.Queue();threading.Thread(target=lambda:[output.put(l.rstrip()) for l in proc.stdout],daemon=True).start()
 def read(prefix):
  end=time.monotonic()+10
  while time.monotonic()<end:
   try:line=output.get(timeout=.25)
   except queue.Empty:continue
   if line.startswith(prefix):return line
  raise AssertionError("Owner prompt absent: "+prefix)
 def command(cmd):proc.stdin.write(cmd+"\n");proc.stdin.flush()
 command(f["password"])
 try:
  addr=read("CONNECT https://").split()[1];host=urlsplit(addr).netloc;port=urlsplit(addr).port;read("Synthetic transfer lab.")
  ctx=context(f)
  if os.name=="nt":check("temporary hosted key observed, no fixture cert in stores",bool(windows_key_files()-before) and windows_cert_absent(f))
  def post(path,body,proof=None,headers=None):
   h={"Content-Type":"application/json","Origin":addr}
   if proof:h["X-Nexora-Proof"]=proof
   if headers:h.update(headers)
   packet=body if isinstance(body,bytes) else json.dumps(body).encode()
   c=http.client.HTTPSConnection(host,context=ctx,timeout=6)
   try:c.request("POST","/v1/"+path,packet,h);r=c.getresponse();b=r.read();return r.status,json.loads(b) if b else {}
   finally:c.close()
  def pair(label):
   command("invite");code=read("INVITE ").split()[1]
   rc,x=post("pair",{"code":code,"label":label});assert rc==200;id=x["id"];ticket=x["ticket"];read("REQUEST ")
   command("approve "+id);read("APPROVED");rc,x=post("claim",{},ticket);assert rc==200
   return id,x["session"]
  d1,s1=pair("Transfer lab A");d2,s2=pair("Transfer lab B")
  st=post("status",{},s1);check("explicit synthetic capability only",st[0]==200 and "connect.synthetic-transfer" in st[1]["capabilities"] and "connect.synthetic-publication" not in st[1]["capabilities"])
  command("transfer-publish "+"A"*32);check("ordinary transfer lab cannot invoke publication",read("UNKNOWN_COMMAND")=="UNKNOWN_COMMAND")
  def offer(s,manifest=OFFER):
   rc,x=post("transfer/request",manifest,s);id=x.get("id","")
   if rc==200:assert read("TRANSFER_REQUEST ").split()[1]==id
   return rc,x
  def chunk(s,id,offset,data,override=None):
   h={"Content-Type":"application/octet-stream","X-Nexora-Transfer":id,"X-Nexora-Offset":str(offset)}
   if override:h.update(override)
   return post("transfer/chunk",data,s,h)
  check("unauthenticated manifest denied",offer("F"*64)[0]==403)
  for bad in ["../"+NAME,NAME+":ads","C:\\"+NAME,"\\\\server\\share\\a.txt","./"+NAME,NAME+" ","NUL.txt"]:
   check("path/NTFS lexical alias denied",offer(s1,dict(OFFER,name=bad))[0]==403)
  for key,val in [("size","99999999"),("sha256","A"*64),("contentType","text/html")]:
   check("fixture identity policy denies "+key,offer(s1,dict(OFFER,**{key:val}))[0]==403)
  rc,x=offer(s1);id=x["id"];check("request pending no publication",x["phase"]=="pending" and x["published"] is False)
  check("preapproval upload refused",chunk(s1,id,0,DATA[:512])[0]==403)
  check("second device cannot inspect or cancel",post("transfer/status",{"id":id},s2)[0]==403 and post("transfer/cancel",{"id":id},s2)[0]==403)
  command("transfer-approve "+id);read("TRANSFER_APPROVED")
  check("cross-session upload refused",chunk(s2,id,0,DATA[:512])[0]==403)
  check("foreign Origin refused",chunk(s1,id,0,DATA[:512],{"Origin":"https://invalid.invalid"})[0]==403)
  for i in range(0,len(DATA),512):
   rc,x=chunk(s1,id,i,DATA[i:i+512]);assert rc==200 and x["received"]==min(i+512,len(DATA))
  check("real streamed SHA-256 verified, no saved file",x["phase"]=="verified" and x["received"]==len(DATA) and x["verifiedSha256"]==HASH and x["storage"]=="memory-only" and x["published"] is False)
  check("existing "+link_mode+" never followed or modified",sentinel.read_bytes()==b"synthetic unrelated sentinel" and os.path.samefile(sentinel,target) and (link_mode!="symlink" or target.is_symlink()))
  check("replay after completion denied",chunk(s1,id,0,DATA[:512])[0]==403)
  check("cancel verified receipt",post("transfer/cancel",{"id":id},s1)[0]==204)
  if link_mode=="symlink":
   target.unlink();os.link(sentinel,target)
   inode_before=target.stat().st_ino
   rc,x=offer(s1);assert rc==200;id=x["id"];command("transfer-approve "+id);read("TRANSFER_APPROVED")
   for i in range(0,len(DATA),512):rc,x=chunk(s1,id,i,DATA[i:i+512]);assert rc==200
   check("hard link sentinel untouched after full upload",x["phase"]=="verified" and target.stat().st_ino==inode_before and sentinel.read_bytes()==b"synthetic unrelated sentinel" and os.path.samefile(sentinel,target))
   post("transfer/cancel",{"id":id},s1)
  rc,x=offer(s1);id=x["id"];command("transfer-approve "+id);read("TRANSFER_APPROVED")
  check("altered bytes fail closed",chunk(s1,id,0,b"X"+DATA[1:512])[0]==409 and post("transfer/status",{"id":id},s1)[0]==403)
  rc,x=offer(s1);id=x["id"];command("transfer-approve "+id);read("TRANSFER_APPROVED")
  check("partial actual transport first chunk",chunk(s1,id,0,DATA[:512])[0]==200)
  def partial_socket(token,transfer,offset):
   raw=socket.create_connection(("127.0.0.1",port),timeout=7);s=ctx.wrap_socket(raw,server_hostname="127.0.0.1")
   header=(f"POST /v1/transfer/chunk HTTP/1.1\r\nHost: {host}\r\nOrigin: {addr}\r\nContent-Type: application/octet-stream\r\nContent-Length: 512\r\nX-Nexora-Proof: {token}\r\nX-Nexora-Transfer: {transfer}\r\nX-Nexora-Offset: {offset}\r\nConnection: close\r\n\r\n").encode()
   s.sendall(header+DATA[offset:offset+32]);return s
  with partial_socket(s1,id,512) as sock:
   # Wait for the worker's request-entry marker: prove request entered and is reading body.
   read(f"TRANSFER_CHUNK_START {id} 512")
   sock.close()
  end=time.monotonic()+5
  while time.monotonic()<end and post("transfer/status",{"id":id},s1)[0]!=403:time.sleep(.12)
  check("truncated upload invalidates partial job",post("transfer/status",{"id":id},s1)[0]==403)
  rc,x=offer(s1);id=x["id"];command("transfer-approve "+id);read("TRANSFER_APPROVED")
  with partial_socket(s1,id,0) as sock:
   read(f"TRANSFER_CHUNK_START {id} 0");command("revoke "+d1);read("REVOKED");sock.sendall(DATA[32:512])
   try:response=sock.recv(1024)
   except OSError:response=b""
  check("revoke during actual chunk stream fails commit",b"200 OK" not in response and post("transfer/status",{"id":id},s1)[0]==403)
  command("transfer-list");remaining=[]
  while True:
   entry=output.get(timeout=5)
   if entry=="TRANSFER_LIST_END":break
   if entry.startswith("TRANSFER "):remaining.append(entry)
  check("no residual transfers",not remaining)
  check("no file created or overwritten",sorted(x.name for x in cwd.iterdir())==sorted(["sentinel.txt",NAME]) and sentinel.read_bytes()==b"synthetic unrelated sentinel")
  command("quit");check("normal worker exit",proc.wait(timeout=5)==0)
  if os.name=="nt":
   deadline=time.monotonic()+3
   while windows_key_files()-before and time.monotonic()<deadline:time.sleep(.1)
   check("no residual new hosted key metadata",not(windows_key_files()-before))
   check("exact synthetic certificates absent after transfer and exit",windows_cert_absent(f))
 finally:
  if proc.poll() is None:proc.stdin.close()
  try:proc.wait(timeout=5)
  except subprocess.TimeoutExpired:proc.terminate();proc.wait(timeout=5)
print("TOTAL",len(checks),"SKIPPED",len(skips))
