"""Actual console entry with PTY (Linux). Only test-owned synthetic credentials; no log of terminal transcript."""
import argparse, http.client, os, pty, select, subprocess, termios, time
from urllib.parse import urlsplit
from tls_fixture import args, context, fixtures
p=argparse.ArgumentParser();p.add_argument("--dotnet",default="dotnet");p.add_argument("--dll",required=True);a=p.parse_args()
with fixtures(a.dotnet, "ordinary") as f:
 m, slave=pty.openpty()
 # Refuse even a real terminal stdin when paired with accidental output logging.
 for stream in ("stdout","stderr"):
  opts={"stdin":slave,"stdout":slave,"stderr":slave};opts[stream]=subprocess.PIPE
  blocked=subprocess.run(args(a.dotnet,a.dll,f,stdin=False),timeout=5,**opts)
  assert blocked.returncode==3
 print("PASS ordinary console refuses stdout/stderr redirection")
 proc=subprocess.Popen(args(a.dotnet,a.dll,f,stdin=False),stdin=slave,stdout=slave,stderr=slave)
 collected=bytearray()
 def until(marker):
  end=time.monotonic()+12
  while marker not in collected:
   assert time.monotonic()<end,"terminal prompt timeout"
   if select.select([m],[],[],.15)[0]:collected.extend(os.read(m,4096))
 try:
  until(b"Certificate password (not echoed): ")
  end=time.monotonic()+3
  while termios.tcgetattr(slave)[3] & termios.ECHO:
   assert time.monotonic()<end,"password echo remained enabled";time.sleep(.02)
  os.write(m,(f["password"]+"\n").encode())
  until(b"Owner console:")
  assert f["password"].encode() not in collected,"secret echoed"
  url=next(x for x in collected.decode(errors="replace").splitlines() if x.startswith("CONNECT https://")).split()[1]
  c=http.client.HTTPSConnection(urlsplit(url).netloc,context=context(f),timeout=4)
  try:
   c.request("GET","/");r=c.getresponse();assert r.status==200 and b"NEXORA" in r.read()
  finally:c.close()
  os.write(m,b"quit\n");assert proc.wait(timeout=5)==0
  print("PASS actual ordinary owner console PKI (PTY), no password echo, HTTPS client verified CA, normal exit")
 finally:
  os.close(m);os.close(slave)
  if proc.poll() is None:proc.terminate();proc.wait(timeout=5)
