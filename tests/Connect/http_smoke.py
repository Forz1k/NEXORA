"""Python stdlib only. Run exact process; all inputs synthetic, all traffic to 127.0.0.1."""
import argparse, http.client, json, os, queue, subprocess, threading, time
from urllib.parse import urlsplit
p=argparse.ArgumentParser();p.add_argument("--dotnet", default="dotnet");p.add_argument("--dll",required=True);a=p.parse_args()
assert subprocess.run([a.dotnet,a.dll],capture_output=True,timeout=8).returncode==0
assert subprocess.run([a.dotnet,a.dll,"--lan"],capture_output=True,timeout=8).returncode==2
# A configuration override must not enable an external or wildcard listener. Isolated synthetic environment.
env=dict(os.environ,ASPNETCORE_URLS="http://127.0.0.1:53187",Kestrel__Endpoints__Other__Url="http://127.0.0.1:53188")
s=subprocess.Popen([a.dotnet,a.dll,"--loopback"],env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,bufsize=1,text=True)
lines=queue.Queue();threading.Thread(target=lambda:[lines.put(l.rstrip()) for l in s.stdout],daemon=True).start()
def line(expect):
 value=lines.get(timeout=8);assert value.startswith(expect),expect;return value
def command(text):s.stdin.write(text+"\n");s.stdin.flush()
def post(path,body,ticket=None,origin=True):
 h={"Content-Type":"application/json"}
 if origin:h["Origin"]=url
 if ticket:h["X-Nexora-Proof"]=ticket
 c=http.client.HTTPConnection(host,timeout=4)
 try:
  c.request("POST","/v1/"+path,json.dumps(body),h);r=c.getresponse();b=r.read();return r.status,json.loads(b) if b else {}
 finally:c.close()
try:
 url=line('CONNECT http://127.0.0.1:').split()[1];host=urlsplit(url).netloc;assert urlsplit(url).port not in (53187,53188)
 def preflight(body, field=None, chunked=False):
  c=http.client.HTTPConnection(host,timeout=4)
  h={"Content-Type":"application/json","Origin":url}
  if field:h.update(field)
  try:
   c.request("POST","/v1/pair",body=[body] if chunked else body,headers=h,encode_chunked=chunked)
   resp=c.getresponse();resp.read();return resp.status
  finally:c.close()
 assert preflight(b'{}',{"Host":"unused.invalid"})==403
 assert preflight(b'{}',{"Origin":"https://unused.invalid"})==403
 assert preflight(b'{}',{"Sec-Fetch-Site":"cross-site"})==403
 assert preflight(b'{}',chunked=True)==400
 assert preflight(b'{"code":"00000000","code":"00000000","label":"A"}')==400
 assert preflight(b'{}' + b' '*1023) in (400,413)
 assert preflight(b'{broken')==400
 assert preflight(b'{}',{"Content-Type":"text/plain"})==403
 line("Owner console:");command("invite");code=line("INVITE ").split()[1]
 rc,d=post("pair",{"code":code,"label":"Lab"});assert rc==200;ticket=d["ticket"];id=d["id"];assert line("REQUEST ").split()[1]==id
 assert post("claim",{},ticket)[1]=={"status":"waiting","session":None}
 assert post("pair",{"code":code,"label":"Other"})[0]==403
 command("approve "+id);line("APPROVED");rc,d=post("claim",{},ticket);assert rc==200 and d["status"]=="connected";session=d["session"]
 assert post("status",{},ticket)[0]==403
 assert post("status",{},session)[1]["capabilities"]==["connect.status","connect.disconnect"]
 assert post("status",{},session,origin=False)[0]==403
 command("list");assert line("DEVICE ").split()[1]==id;line("LIST_END")
 command("revoke "+id);line("REVOKED");assert post("status",{},session)[0]==403
 statuses=[post("status",{},ticket)[0] for _ in range(84)]
 assert 429 in statuses and statuses[-1]==429
 command("quit");assert s.wait(timeout=5)==0
 print("PASS real loopback lifecycle: opt-in, fixed endpoint config, one use, explicit owner consent, proof separation, own status, revoke, exit. No phone/LAN/OS controls.")
finally:
 if s.poll() is None:s.stdin.close()
 try:s.wait(timeout=5)
 except subprocess.TimeoutExpired:s.terminate();s.wait(timeout=5)
