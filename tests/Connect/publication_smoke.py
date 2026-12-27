"""Explicit synthetic-only actual NTFS receipt via genuine TLS loopback.
No arbitrary payload, owner data, real LAN, root trust, or file destination outside
this disposable runner-temp fixture. No passwords, proofs or invite codes in logs.
"""
import argparse
from contextlib import contextmanager
import hashlib
import http.client
import json
import os
from pathlib import Path
import queue
import re
import subprocess
import tempfile
import threading
import time
from urllib.parse import urlsplit
from tls_fixture import args,context,fixtures,FIXTURE_DLL

NAME="nexora-connect-fixture.txt"
DATA=b"NEXORA CONNECT SYNTHETIC TRANSFER FIXTURE v1.\n"*96
HASH=hashlib.sha256(DATA).hexdigest().upper()
OFFER={"name":NAME,"size":str(len(DATA)),"sha256":HASH,"contentType":"text/plain"}

def main():
    p=argparse.ArgumentParser();p.add_argument("--dotnet",default="dotnet");p.add_argument("--dll",required=True);a=p.parse_args()
    if os.name!="nt":
        print("NEXORA_PUBLICATION_HOSTED_NOT_RUN=requires_windows_ntfs");return
    assert os.environ.get("GITHUB_ACTIONS")=="true" and os.environ.get("RUNNER_ENVIRONMENT")=="github-hosted" and os.environ.get("NEXORA_CONNECT_PUBLISH_HOSTED")=="1"
    dll=str(Path(a.dll).resolve())
    runner=Path(os.environ["RUNNER_TEMP"]).resolve()
    checks=[]
    def check(name,value):
        assert value,name;checks.append(name);print("PASS",name,flush=True)
    def key_files():
        root=Path(os.environ["APPDATA"])/"Microsoft"/"Crypto"
        return {str(p.relative_to(root)) for d in (root/"Keys",root/"RSA") if d.exists() for p in d.rglob("*") if p.is_file()}
    before=key_files()
    @contextmanager
    def owned_dir():
        with tempfile.TemporaryDirectory(prefix="nexora-connect-receipt-",dir=runner) as tmp:
            root=Path(tmp);dest=root/"receipt";dest.mkdir()
            yield root,dest
    with fixtures(a.dotnet) as f:
        def cert_absent():
            r=subprocess.run([a.dotnet,str(FIXTURE_DLL),"--assert-absent",f["leafPin"],f["caPin"]],text=True,capture_output=True,timeout=10)
            return r.returncode==0
        check("synthetic certificates absent initially",cert_absent())
        def argv(dest):
            return args(a.dotnet,dll,f)+["--synthetic-transfer-lab","--synthetic-publish-lab",str(dest)]
        def denied(dest):
            r=subprocess.run(argv(dest),input=f["password"]+"\n",text=True,capture_output=True,timeout=12)
            rejected=r.returncode==3 and "PUBLICATION_DESTINATION_REJECTED" in r.stdout and "CONNECT " not in r.stdout
            if not rejected:
                # Only a coarse marker, never raw subprocess output (which may
                # include a location, invitation or credential).
                state=("unexpected_listener" if "CONNECT " in r.stdout else
                       "certificate_rejected" if "CERTIFICATE_REJECTED" in r.stdout else
                       "lab_rejected" if "PUBLICATION_LAB_REJECTED" in r.stdout else
                       "destination_marker_wrong_exit" if "PUBLICATION_DESTINATION_REJECTED" in r.stdout else
                       "unexpected_exit")
                print("NEXORA_PUBLICATION_DENIAL_DIAGNOSTIC="+state,flush=True)
            return rejected
        class Worker:
            def __init__(self,dest):
                self.proc=subprocess.Popen(argv(dest),stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,bufsize=1,text=True)
                self.q=queue.Queue()
                threading.Thread(target=lambda:[self.q.put(x.rstrip()) for x in self.proc.stdout],daemon=True).start()
                try:
                    self.command(f["password"])
                    self.url=self.read("CONNECT https://127.0.0.1:").split()[1]
                    self.host=urlsplit(self.url).netloc
                    self.read("Synthetic publication lab only.")
                except BaseException:
                    self.close();raise
            def command(self,value):
                self.proc.stdin.write(value+"\n");self.proc.stdin.flush()
            def read(self,prefix):
                end=time.monotonic()+12
                while time.monotonic()<end:
                    try:x=self.q.get(timeout=.25)
                    except queue.Empty:continue
                    if x.startswith(prefix):return x
                    if x.startswith("PUBLICATION_DESTINATION_REJECTED"):
                        print("NEXORA_PUBLICATION_HOSTED_NOT_RUN=destination_qualification_failed",flush=True)
                        raise AssertionError("Owned destination qualification failed")
                raise AssertionError("Missing worker marker "+prefix)
            def post(self,path,body,proof,headers=None):
                h={"Content-Type":"application/json","Origin":self.url}
                if proof:h["X-Nexora-Proof"]=proof
                if headers:h.update(headers)
                packet=body if isinstance(body,bytes) else json.dumps(body).encode()
                c=http.client.HTTPSConnection(self.host,context=context(f),timeout=7)
                try:c.request("POST","/v1/"+path,packet,h);r=c.getresponse();data=r.read();return r.status,json.loads(data) if data else {}
                finally:c.close()
            def pair(self):
                self.command("invite");code=self.read("INVITE ").split()[1]
                rc,d=self.post("pair",{"code":code,"label":"Publication QA"},None);assert rc==200
                self.read("REQUEST ");self.command("approve "+d["id"]);self.read("APPROVED")
                rc,x=self.post("claim",{},d["ticket"]);assert rc==200
                return d["id"],x["session"]
            def request(self,session,manifest=OFFER):
                rc,x=self.post("transfer/request",manifest,session)
                if rc==200:self.read("TRANSFER_REQUEST ")
                return rc,x
            def chunk(self,session,id,offset,data):
                return self.post("transfer/chunk",data,session,{"Content-Type":"application/octet-stream","X-Nexora-Transfer":id,"X-Nexora-Offset":str(offset)})
            def permit(self,id):
                self.command("transfer-approve "+id);self.read("TRANSFER_APPROVED")
            def publish(self,id):
                self.command("transfer-publish "+id)
                diagnostic=self.read("TRANSFER_PUBLICATION_DIAGNOSTIC ")
                # Print only a fixed enum and bounded native numeric codes.
                assert re.fullmatch(r"TRANSFER_PUBLICATION_DIAGNOSTIC phase=(?:NotReached|Authorization|Pin|Empty|Create|InitialIdentity|Write|StageVerify|PinRecheck|Namespace|FinalAuthorization|Rename|PostRename|Complete) ntstatus=(?:-|[0-9A-F]{8}) iostatus=(?:-|[0-9A-F]{8}) win32=(?:-|[0-9]{1,10}) cleanup=(?:-|[0-9]{1,10})",diagnostic)
                result=self.read("TRANSFER_PUBLICATION ").split()[-1]
                assert result in {"DENIED","PUBLISHED","FAILED","CLEANUPUNCONFIRMED","PUBLICATIONUNCONFIRMED"}
                print(diagnostic+" result="+result,flush=True)
                return result
            def verified(self,session):
                rc,x=self.request(session);assert rc==200;id=x["id"];self.permit(id)
                for off in range(0,len(DATA),512):
                    rc,x=self.chunk(session,id,off,DATA[off:off+512]);assert rc==200
                assert x["phase"]=="verified" and not x["published"] and x["verifiedSha256"]==HASH
                return id
            def close(self):
                if self.proc.poll() is None:
                    try:self.command("quit");self.proc.wait(timeout=8)
                    except (OSError,subprocess.TimeoutExpired):
                        self.proc.stdin.close()
                        try:self.proc.wait(timeout=5)
                        except subprocess.TimeoutExpired:self.proc.terminate();self.proc.wait(timeout=5)
                assert self.proc.returncode==0,"owned worker did not exit normally"
        @contextmanager
        def worker(dest):
            w=Worker(dest)
            try:yield w
            finally:w.close()

        # Startup must reject coordinates outside the dedicated directory,
        # existing files, and reparse roots before starting the listener.
        with owned_dir() as (root,dest):
            check("outside fixture destination rejected",denied(root))
            check("noncanonical fixture path rejected",denied(str(dest)+"\\..\\receipt") and not list(dest.iterdir()))
            sentinel=dest/NAME;sentinel.write_bytes(b"existing fixture trap")
            check("nonempty directory rejected without touching existing file",denied(dest) and sentinel.read_bytes()==b"existing fixture trap")
        with owned_dir() as (root,dest):
            dest.rmdir();outside=root/"outside";outside.mkdir()
            target=outside/NAME;target.write_bytes(b"symlink sentinel")
            try:
                # A directory junction is created ONLY inside this owned temp
                # fixture on the disposable hosted VM; no elevated policy change.
                try:dest.symlink_to(outside,target_is_directory=True)
                except OSError:
                    r=subprocess.run(["cmd.exe","/d","/c","mklink","/J",str(dest),str(outside)],capture_output=True,timeout=10)
                    assert r.returncode==0 and dest.is_dir(),"owned junction fixture unavailable"
                check("actual reparse destination rejected",denied(dest) and target.read_bytes()==b"symlink sentinel")
            finally:
                if dest.exists():
                    if dest.is_symlink():dest.unlink()
                    else:dest.rmdir() # removes only the owned directory junction
        with owned_dir() as (root,dest),worker(dest) as w:
            device,session=w.pair()
            rc,status=w.post("status",{},session)
            check("explicit synthetic publication separate capability",rc==200 and status["capabilities"]==[
                "connect.status","connect.disconnect","connect.synthetic-transfer","connect.synthetic-publication"])
            check("remote path rejected",w.request(session,dict(OFFER,name="../"+NAME))[0]==403)
            rc,x=w.request(session);assert rc==200;id=x["id"]
            check("pending upload and final publication denied",w.chunk(session,id,0,DATA[:512])[0]==403 and w.publish(id)=="DENIED" and not list(dest.iterdir()))
            w.permit(id)
            check("approved upload alone does not publish",w.publish(id)=="DENIED" and not list(dest.iterdir()))
            for off in range(0,len(DATA),512):
                rc,x=w.chunk(session,id,off,DATA[off:off+512]);assert rc==200
            check("verified actual streamed data still no disk output",x["phase"]=="verified" and not x["published"] and x["verifiedSha256"]==HASH and not list(dest.iterdir()))
            check("separate local final consent published actual file",w.publish(id)=="PUBLISHED")
            final=dest/NAME;assert final.is_file()
            rc,x=w.post("transfer/status",{"id":id},session)
            check("published receipt and exact bytes sha256",rc==200 and x["phase"]=="published" and x["published"] and x["storage"]=="owner-file" and x["verifiedSha256"]==HASH and final.read_bytes()==DATA and hashlib.sha256(final.read_bytes()).hexdigest().upper()==HASH)
            check("atomic publication leaves only final file",list(dest.iterdir())==[final] and final.stat().st_nlink==1)
            check("no replay or new job after one publication",w.publish(id)=="DENIED" and w.request(session)[0]==403 and final.read_bytes()==DATA)
            check("closing receipt never deletes published file",w.post("transfer/cancel",{"id":id},session)[0]==204 and final.read_bytes()==DATA)
            w.command("revoke "+device);w.read("REVOKED")
            check("revocation never removes published file",w.post("status",{},session)[0]==403 and final.read_bytes()==DATA)
        with owned_dir() as (root,dest),worker(dest) as w:
            device,session=w.pair()
            id=w.verified(session)
            w.post("transfer/cancel",{"id":id},session)
            check("cancel verified job before final consent leaves no file",w.publish(id)=="DENIED" and not list(dest.iterdir()))
            id=w.verified(session)
            w.command("revoke "+device);w.read("REVOKED")
            check("revoke verified job before final consent leaves no file",w.publish(id)=="DENIED" and not list(dest.iterdir()))
            device,session=w.pair()
            rc,x=w.request(session);assert rc==200;id=x["id"];w.permit(id)
            check("bad bytes invalidate actual transfer before file write",w.chunk(session,id,0,b"X"+DATA[1:512])[0]==409 and w.publish(id)=="DENIED" and not list(dest.iterdir()))
            id=w.verified(session)
            sentinel=root/"unrelated.txt";sentinel.write_bytes(b"owned unrelated hardlink sentinel")
            final=dest/NAME;os.link(sentinel,final)
            check("actual hardlink collision never overwritten or removed",w.publish(id)=="FAILED" and os.path.samefile(sentinel,final) and sentinel.read_bytes()==b"owned unrelated hardlink sentinel" and list(dest.iterdir())==[final])
        with owned_dir() as (root,dest),worker(dest) as w:
            _,session=w.pair();id=w.verified(session)
            # Original enrolled object removed from the pathname and replaced
            # with a different empty directory. Both are test-owned.
            original=root/"original";dest.rename(original);dest.mkdir()
            check("replaced directory identity denied",w.publish(id)=="DENIED" and not list(original.iterdir()) and not list(dest.iterdir()))
        end=time.monotonic()+4
        while key_files()-before and time.monotonic()<end:time.sleep(.1)
        check("synthetic cert and observed key cleanup",cert_absent() and not(key_files()-before))
    print("TOTAL",len(checks))
    print("NEXORA_PUBLICATION_HOSTED_V44=PASS;actual_https=loopback;actual_ntfs=owned_fixture;bytes=exact_synthetic;atomic_create_new=true;personal_transfer=NOT_RUN;physical=NOT_RUN",flush=True)
if __name__=="__main__":
    main()
