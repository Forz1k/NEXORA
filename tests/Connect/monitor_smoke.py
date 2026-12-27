"""Actual hosted Windows owned Host + anchored Connect TLS. Never logs actual metrics or credentials."""
from concurrent.futures import ThreadPoolExecutor
import argparse, hashlib, http.client, json, os, queue, shutil, subprocess, tempfile, threading, time, uuid
from pathlib import Path
from urllib.parse import urlsplit
from tls_fixture import args, context, fixtures, FIXTURE_DLL

p=argparse.ArgumentParser()
p.add_argument("--dotnet",default="dotnet")
mode=p.add_mutually_exclusive_group(required=True)
mode.add_argument("--dll",type=Path)
mode.add_argument("--shared-exe",type=Path)
p.add_argument("--host-sha",required=True)
a=p.parse_args()
assert os.name=="nt" and os.environ.get("GITHUB_ACTIONS")=="true" and os.environ.get("RUNNER_ENVIRONMENT")=="github-hosted"
shared=a.shared_exe is not None
assert os.environ.get("NEXORA_CONNECT_SHARED_MONITOR_HOSTED" if shared else "NEXORA_CONNECT_MONITOR_HOSTED")=="1"
target=(a.shared_exe or a.dll).resolve()
if shared:
    runner=Path(os.environ["RUNNER_TEMP"]).resolve()
    assert target.name=="Nexora.Connect.exe" and target.parent.name=="connect" and target.parent.parent.name=="payload"
    assert target.parent.parent.parent.parent==runner and target.parent.parent.parent.name.startswith("nexora-connect-monitor-proof-")
    host=target.parent.parent/"native-runtime/nexora-host.exe"
else:
    host=target.parent/"native-runtime/nexora-host.exe"
lab_flag="--synthetic-shared-monitor-lab" if shared else "--synthetic-monitor-lab"
lab_rejected="SHARED_MONITOR_LAB_REJECTED" if shared else "MONITOR_LAB_REJECTED"
capability="connect.synthetic-shared-coarse-monitor" if shared else "connect.synthetic-coarse-monitor"
assert hashlib.sha256(host.read_bytes()).hexdigest().upper()==a.host_sha.upper()
selector=a.host_sha[:32].lower() # only fixed existing Studio selector derivation, exact owned lab package
checks=[]
def check(name,condition):
    assert condition,name
    checks.append(name);print("PASS",name)
def argv(f,entry=target):
    tail=args(a.dotnet,str(entry),f)
    return ([str(entry)]+tail[2:] if shared else tail)+[lab_flag]
def stop_owned(child):
    if child is None:return
    if child.poll() is None:child.kill()
    child.wait(timeout=5)
def start_owned():
    return subprocess.Popen([str(host),"--local-runtime-v13",selector],cwd=host.parent,
        stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,
        creationflags=subprocess.CREATE_NO_WINDOW)
def absent(f):
    r=subprocess.run([a.dotnet,str(FIXTURE_DLL),"--assert-absent",f["leafPin"],f["caPin"]],text=True,capture_output=True,timeout=10)
    return r.returncode==0 and r.stdout.strip()=="EXACT_FIXTURE_CERTIFICATES_ABSENT"

with fixtures(a.dotnet) as f:
    check("fixture certificates absent before monitor",absent(f))
    # Only mutate unique copies of the disposable test package, before listener.
    if shared:
        for missing in [True,False]:
            negative=runner/("nexora-connect-monitor-proof-"+uuid.uuid4().hex)
            assert not negative.exists();negative.mkdir()
            try:
                dest=negative/"payload"
                shutil.copytree(target.parent.parent,dest)
                copy=dest/"native-runtime/nexora-host.exe"
                if missing:copy.unlink()
                else:
                    with copy.open("ab") as stream:stream.write(b"X")
                rejected=subprocess.run(argv(f,dest/"connect/Nexora.Connect.exe"),input=f["password"]+"\n",text=True,capture_output=True,timeout=10)
                check("missing sibling anchor rejected" if missing else "corrupt sibling anchor rejected",
                    rejected.returncode==3 and lab_rejected in rejected.stdout and "CONNECT " not in rejected.stdout and f["password"] not in rejected.stdout+rejected.stderr)
            finally:shutil.rmtree(negative)
        # Exact marked fixture cannot enter ordinary owner setup or legacy lab.
        for marker in ["--owner-setup","--owner-setup-windowed","--qa-normal-shared-monitor-anchor","--qa-normal-shared-parent-fence"]:
            refused=subprocess.run([str(target),marker],stdin=subprocess.DEVNULL,capture_output=True,text=True,timeout=8)
            check("synthetic sibling executable refuses "+marker,refused.returncode==3 and "CONNECT " not in refused.stdout)
    else:
        with tempfile.TemporaryDirectory(prefix="nx-monitor-neg-") as tmp:
            for missing in [True,False]:
                dest=Path(tmp)/("missing" if missing else "corrupt")
                shutil.copytree(target.parent,dest)
                copy=dest/"native-runtime/nexora-host.exe"
                if missing:copy.unlink()
                else:
                    with copy.open("ab") as stream:stream.write(b"X")
                rejected=subprocess.run(argv(f,dest/target.name),input=f["password"]+"\n",text=True,capture_output=True,timeout=10)
                check("missing anchor rejected" if missing else "corrupt anchor rejected",
                    rejected.returncode==3 and lab_rejected in rejected.stdout and "CONNECT " not in rejected.stdout and f["password"] not in rejected.stdout+rejected.stderr)
    server=subprocess.Popen(argv(f),stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,bufsize=1,text=True)
    out=queue.Queue()
    threading.Thread(target=lambda:[out.put(line.rstrip()) for line in server.stdout],daemon=True).start()
    child=None
    def line(expect):
        for _ in range(12):
            text=out.get(timeout=12)
            assert f["password"] not in text
            if text.startswith(expect):return text
        raise AssertionError("Owner prompt absent: "+expect)
    def command(cmd,expected):
        server.stdin.write(cmd+"\n");server.stdin.flush()
        return line(expected)
    def post(path,body,proof,origin=True):
        headers={"Content-Type":"application/json","X-Nexora-Proof":proof}
        if origin:headers["Origin"]=url
        conn=http.client.HTTPSConnection(urlsplit(url).netloc,context=context(f),timeout=10)
        try:
            conn.request("POST","/v1/"+path,json.dumps(body),headers)
            res=conn.getresponse();data=res.read();return res.status,json.loads(data) if data else {}
        finally:conn.close()
    def pair(label):
        code=command("invite","INVITE ").split()[1]
        rc,d=post("pair",{"code":code,"label":label},"")
        assert rc==200;ticket=d["ticket"];id=d["id"]
        assert line("REQUEST ").split()[1]==id
        command("approve "+id,"APPROVED")
        rc,d=post("claim",{},ticket);assert rc==200
        return id,ticket,d["session"]
    def cap(session):
        rc,d=post("status",{},session)
        return rc==200 and capability in d["capabilities"] and "connect.coarse-monitor" not in d["capabilities"]
    def valid(value):
        return value is None or type(value)==int and 0<=value<=100 and value%5==0
    def valid_read(rc,d):
        return rc==200 and set(d)=={"status","cpuPercent","ramUsedPercent"} and d["status"] in ("available","unavailable") and valid(d["cpuPercent"]) and valid(d["ramUsedPercent"])
    def qualify(id):
        # Startup snapshot may legitimately be unavailable. Never weaken the
        # exact generation or anchor gate; only bounded reattempts by owner.
        for _ in range(4):
            answer=command("allow-monitor "+id,"MONITOR_")
            if answer=="MONITOR_ALLOWED":return True
            time.sleep(1.7)
        return False
    try:
        server.stdin.write(f["password"]+"\n");server.stdin.flush()
        url=line("CONNECT https://127.0.0.1:").split()[1]
        line("Synthetic hosted sibling monitor laboratory." if shared else "Synthetic hosted monitor laboratory.")
        id,ticket,session=pair("A");bid,bticket,bsession=pair("B")
        check("pairing alone denies monitor and capability",post("monitor",{},session)[0]==403 and not cap(session))
        check("absent Host blocks owner grant without launch",command("allow-monitor "+id,"MONITOR_")=="MONITOR_DENIED" and not cap(session))
        child=start_owned();time.sleep(1.8)
        check("owner grant on exact live owned Host",qualify(id) and cap(session) and child.poll() is None)
        check("foreign device and claim proof denied",post("monitor",{},bsession)[0]==403 and post("monitor",{},ticket)[0]==403 and not cap(bsession))
        check("strict origin and empty JSON gate",post("monitor",{},session,False)[0]==403 and post("monitor",{"x":"1"},session)[0]==400)
        time.sleep(1.6)
        rc,d=post("monitor",{},session)
        check("actual first observation RAM and unknown CPU",valid_read(rc,d) and d["status"]=="available" and d["cpuPercent"] is None and d["ramUsedPercent"] is not None)
        rc,d=post("monitor",{},session)
        check("immediate repeat rate-limited without stale output",valid_read(rc,d) and d["status"]=="unavailable" and d["cpuPercent"] is None and d["ramUsedPercent"] is None)
        time.sleep(2.1);rc,d=post("monitor",{},session)
        check("actual paired CPU and RAM projected only",valid_read(rc,d) and d["status"]=="available" and d["cpuPercent"] is not None and d["ramUsedPercent"] is not None)
        check("owned Host remains live after typed pulls",child.poll() is None)
        if shared:
            from monitor_owner_panel import exercise_monitor_panel
            time.sleep(1.6)
            exercise_monitor_panel(server,lambda:line("PANEL_CLOSED"),cap,session,bid,bsession,check)
        time.sleep(1.6);check("second device needs its own separate grant",qualify(bid) and cap(bsession))
        time.sleep(1.6)
        with ThreadPoolExecutor(max_workers=2) as pool:
            responses=list(pool.map(lambda key:post("monitor",{},key),[session,bsession]))
        check("simultaneous authorized users share one acquisition",
            all(valid_read(rc,body) for rc,body in responses) and
            sum(body["status"]=="available" for rc,body in responses)==1)
        command("revoke-monitor "+bid,"MONITOR_REVOKED")
        check("second device revoke independent",not cap(bsession) and cap(session))
        command("revoke-monitor "+id,"MONITOR_REVOKED")
        check("monitor-only revoke retains status",post("monitor",{},session)[0]==403 and not cap(session) and post("status",{},session)[0]==200)
        time.sleep(1.6);check("explicit reapproval same source",qualify(id) and cap(session))
        stop_owned(child);child=start_owned();time.sleep(1.8)
        check("stale generation cannot read replacement",post("monitor",{},session)[0]==403 and not cap(session) and child.poll() is None)
        time.sleep(1.6);check("replacement needs fresh local requalification",qualify(id) and cap(session) and not cap(bsession))
        if shared:
            # One actual lease expiry, no sample/automatic renewal during the wait.
            time.sleep(121)
            check("actual 120-second separate grant expires without disconnect or replay",
                not cap(session) and post("monitor",{},session)[0]==403 and post("status",{},session)[0]==200)
            # This exact compatibility Host has its own independent 120s
            # no-client idle deadline (lease.rs/named.rs). Never keep it
            # alive just to pass the device lease test, or call a new Host
            # the same generation. Wait only on the owned Popen handle.
            previous_host=child
            same_live=False
            try:
                exited=previous_host.wait(timeout=5)
            except subprocess.TimeoutExpired:
                fresh=qualify(id)
                if fresh and cap(session) and previous_host.poll() is None:
                    same_live=True
                    check("expired grant requires fresh explicit owner qualification on same live generation",True)
                else:
                    # If the owned source retired during the explicit attempt,
                    # require its real exit; do not retry an uncertain live Host.
                    exited=previous_host.wait(timeout=3)
            if not same_live:
                check("exact owned idle Host signaled normal exit zero",exited==0 and previous_host.poll()==0)
                time.sleep(1.6)
                check("expired grant denies requalification without existing Host",
                    command("allow-monitor "+id,"MONITOR_")=="MONITOR_DENIED" and not cap(session) and previous_host.poll()==0)
                # Explicit test-owned start, never a Connect action, and only
                # after the old generation's signaled normal exit.
                child=start_owned();time.sleep(1.8)
                check("explicit fixture Host restart cannot revive expired grant",
                    child.poll() is None and previous_host.poll()==0 and not cap(session) and post("monitor",{},session)[0]==403)
                check("expired grant requires fresh explicit owner qualification on new generation",
                    qualify(id) and cap(session) and not cap(bsession) and child.poll() is None)
        command("revoke "+id,"REVOKED")
        check("full owner revoke invalidates monitor and status",post("monitor",{},session)[0]==403 and post("status",{},session)[0]==403)
        check("ordinary disconnect ends other session",post("disconnect",{},bsession)[0]==204 and post("monitor",{},bsession)[0]==403)
        server.stdin.write("quit\n");server.stdin.flush()
        check("Connect normal exit",server.wait(timeout=5)==0)
        check("no secret leaked in stderr",f["password"] not in server.stderr.read())
        check("exact fixture certificates absent after normal exit",absent(f))
    finally:
        stop_owned(child)
        if server.poll() is None:
            server.stdin.close()
            try:server.wait(timeout=5)
            except subprocess.TimeoutExpired:server.kill();server.wait(timeout=5)
    check("owned Host cleanup",child is not None and child.poll() is not None)
print(("SHARED_MONITOR_HOSTED_QA_PASS;actual_owned_sibling_host;synthetic_tls_loopback;actual_owner_panel;normal_owner_NOT_RUN" if shared else "MONITOR_HOSTED_QA_PASS;actual_owned_host;synthetic_tls_loopback")+";no_metrics_logged;physical_NOT_RUN;lan_NOT_RUN;phone_NOT_RUN")
print("TOTAL",len(checks))
