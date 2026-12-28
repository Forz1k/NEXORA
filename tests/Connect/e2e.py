"""Loopback qualification of the actual shipped worker and UI. No external page or device."""
import argparse, http.client, json, os, queue, re, subprocess, threading, time
from pathlib import Path
from urllib.parse import urlsplit
from playwright.sync_api import sync_playwright, Error
from tls_fixture import args, context, fixtures


def main():
    ap=argparse.ArgumentParser();ap.add_argument("--dotnet",default="dotnet");ap.add_argument("--dll",required=True)
    ap.add_argument("--chromium");ap.add_argument("--transfer",action="store_true");ap.add_argument("--evidence",type=Path,required=True);a=ap.parse_args();a.evidence.mkdir(exist_ok=True,parents=True)
    with fixtures(a.dotnet) as f: run(a, f)

def run(a,f):
    proc=subprocess.Popen(args(a.dotnet,a.dll,f)+(["--synthetic-transfer-lab"] if a.transfer else []),stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,text=True,bufsize=1)
    output=queue.Queue();threading.Thread(target=lambda: [output.put(x.rstrip()) for x in proc.stdout],daemon=True).start()
    def read(prefix):
        deadline=time.monotonic()+10
        while time.monotonic()<deadline:
            try: line=output.get(timeout=.25)
            except queue.Empty: continue
            if line.startswith(prefix): return line
        raise AssertionError("Owner prompt absent: "+prefix)
    def write(cmd):proc.stdin.write(cmd+"\n");proc.stdin.flush()
    results=[]
    def record(name,value):assert value,name;results.append(name);print("PASS",name)
    try:
        write(f["password"]);addr=read("CONNECT https://").split()[1];host=urlsplit(addr).netloc;record("ipv4-loopback random port",host.startswith("127.0.0.1:"))
        def request(path,body,origin=addr,authority=host,proof=None):
            h={"Content-Type":"application/json","Host":authority}
            if origin is not None:h["Origin"]=origin
            if proof:h["X-Nexora-Proof"]=proof
            c=http.client.HTTPSConnection(host,context=context(f),timeout=4)
            try:c.request("POST",path,body=json.dumps(body),headers=h);r=c.getresponse();return r.status,r.read()
            finally:c.close()
        record("different authority rejected",request("/v1/pair",{},authority="localhost")[0]==403)
        record("different origin rejected",request("/v1/pair",{},origin="https://unused.invalid")[0]==403)
        record("no origin rejected",request("/v1/pair",{},origin=None)[0]==403)
        record("status requires separate proof",request("/v1/status",{},proof="A"*64)[0]==403)
        record("unsupported actions absent",request("/v1/control",{})[0]==404)
        record("out-of-contract object rejected",request("/v1/pair",{"code":"00000000","label":"A","extra":"slot"})[0]==400)
        # Linux Chromium consumes the user's NSS trust database. Use an entirely fresh
        # test-owned HOME and browser profile; never modify the real HOME or system roots.
        if os.name!="posix": raise RuntimeError("NSS trust fixture supports Linux only; use TLS protocol smoke on Windows.")
        home=f["base"]/"browser-home";nss=home/".pki/nssdb";nss.mkdir(mode=0o700,parents=True)
        config=home/"config";cache=home/"cache";config.mkdir();cache.mkdir()
        env=dict(os.environ,HOME=str(home),XDG_CONFIG_HOME=str(config),XDG_CACHE_HOME=str(cache))
        # Chromium v146+ looks in ~/.local/share/pki/nssdb, unless legacy db exists.
        env["XDG_DATA_HOME"]=str(home/".local/share")
        options={"executable_path":a.chromium,"headless":True,"env":env,
                 "viewport":{"width":402,"height":874},"device_scale_factor":3,"is_mobile":True,"has_touch":True,
                 "args":["--disable-background-networking","--no-default-browser-check"]}
        subprocess.run(["certutil","-N","-d","sql:"+str(nss),"--empty-password"],check=True,capture_output=True,timeout=10)
        with sync_playwright() as pw:
            untrusted=pw.chromium.launch_persistent_context(str(home/"profile-untrusted"),**options)
            try:
                negative=untrusted.pages[0]
                try: negative.goto(addr,timeout=10000);rejected=False
                except Error as err: rejected="ERR_CERT_AUTHORITY_INVALID" in str(err)
                record("browser refused untrusted CA",rejected)
            finally:untrusted.close()
            # Exact public test CA only. Private root/leaf keys never enter this profile.
            subprocess.run(["certutil","-A","-d","sql:"+str(nss),"-n","NEXORA synthetic root","-t","C,,","-i",str(f["ca"])],check=True,capture_output=True,timeout=10)
            ctx=pw.chromium.launch_persistent_context(str(home/"profile-trusted"),**options)
            page=ctx.pages[0];errors=[];external=[];monitor_requests=[];page.on("pageerror",lambda e: errors.append(str(e)))
            page.on("request",lambda r: external.append(r.url) if not r.url.startswith(addr+"/") else None)
            page.on("request",lambda r: monitor_requests.append(True) if r.url==addr+"/v1/monitor" else None)
            resp=page.goto(addr,wait_until="networkidle");record("browser trusted public test CA with verification enabled",resp.ok and page.evaluate("window.isSecureContext") and page.url.startswith("https://"));record("CSP/no-store same origin UI",resp.ok and "frame-ancestors 'none'" in resp.header_value("content-security-policy") and resp.header_value("cache-control")=="no-store")
            record("portrait fits width",page.evaluate("document.documentElement.scrollWidth <= innerWidth"))
            page.screenshot(path=str(a.evidence/"portrait-join.png"));record("synthetic 402x874@3 image",True)
            write("invite");code=read("INVITE ").split()[1]
            page.get_by_label("Имя устройства").fill("Тестовый пульт");page.get_by_label("Одноразовый код").fill(code)
            page.get_by_role("button",name="Запросить подключение").click()
            page.locator("#pairid").wait_for();display=page.locator("#pairid").inner_text();shown=read("REQUEST ").split()[1]
            record("client and owner show same request",display==shown and len(display)==8)
            record("cannot use before approval",page.locator("#active").is_hidden())
            page.screenshot(path=str(a.evidence/"waiting-owner.png"))
            write("approve "+shown);read("APPROVED");page.locator("#active").wait_for(timeout=7000)
            record("owner approval activates actual device",page.locator("#devname").inner_text()=="Тестовый пульт")
            record("status reads live process uptime",re.fullmatch(r"\d+ с",page.locator("#uptime").inner_text()) is not None)
            record("transfer entry only enabled in explicit lab",page.locator("#nav-files").is_enabled()==a.transfer)
            record("home does not start or expose transfer",page.locator("#transferlab").is_hidden())
            record("unanchored monitor remains hidden and empty",page.locator("#monitorlab").is_hidden() and page.locator("#monitorcpu").inner_text()=="—" and page.locator("#monitorram").inner_text()=="—")
            if a.transfer:
                page.locator("#nav-files").click()
                record("explicit Files reveals permitted transfer",page.locator("#transferlab").is_visible() and page.locator("#transferdetails").is_hidden())
                page.locator("#transferstart").click();page.locator("#transferid").wait_for()
                tid=read("TRANSFER_REQUEST ").split()[1]
                page.get_by_text("Сверь ID в консоли ПК.",exact=False).wait_for()
                record("owner ID matches transfer UI",page.locator("#transferid").inner_text()==tid)
                record("lab is pending, no bytes before owner consent",page.locator("#transferprogress").evaluate("(e)=>e.value")==0)
                page.screenshot(path=str(a.evidence/"transfer-awaiting-approval.png"),full_page=True)
                write("transfer-approve "+tid);read("TRANSFER_APPROVED")
                page.get_by_text("SHA-256 совпал. Файл не сохранён.",exact=True).wait_for(timeout=10000)
                record("real browser uploaded authored fixture; memory receipt only",page.locator("#transferprogress").evaluate("(e)=>e.value===e.max"))
                page.screenshot(path=str(a.evidence/"transfer-verified.png"),full_page=True)
                page.get_by_role("button",name="Закрыть отчёт").click();page.locator("#transferdetails").wait_for(state="hidden")
                page.locator("#transferstart").click();page.get_by_text("Сверь ID в консоли ПК.",exact=False).wait_for();tid=read("TRANSFER_REQUEST ").split()[1]
                page.get_by_role("button",name="Отменить передачу").click();page.locator("#transferdetails").wait_for(state="hidden")
                # Cancellation is asynchronous; use a read-only owner list as an ordering barrier.
                end=time.monotonic()+5
                while True:
                    write("transfer-list");entries=[]
                    while True:
                        line=output.get(timeout=5)
                        if line=="TRANSFER_LIST_END":break
                        if line.startswith("TRANSFER "):entries.append(line)
                    if not entries:break
                    assert time.monotonic()<end;time.sleep(.15)
                write("transfer-approve "+tid);read("TRANSFER_DENIED");record("cancelled browser transfer can't be approved",True)

            page.locator("#nav-home").click()
            page.get_by_role("button",name="Проверить связь").click()
            record("no secret stored in browser persistence",page.evaluate("localStorage.length===0 && sessionStorage.length===0 && document.cookie===''"))
            page.screenshot(path=str(a.evidence/"portrait-connected.png"))
            page.set_viewport_size({"width":874,"height":402});record("landscape fits width",page.evaluate("document.documentElement.scrollWidth<=innerWidth"))
            record("landscape controls fit without scrolling",page.locator("#leave").evaluate("(e)=>e.getBoundingClientRect().bottom<=innerHeight"))
            page.screenshot(path=str(a.evidence/"landscape-connected.png"))
            write("list");entry=read("DEVICE ");read("LIST_END");record("matched owner device list",entry.split()[1]==shown)
            write("revoke "+shown);read("REVOKED");page.get_by_role("button",name="Проверить связь").click();page.locator("#join").wait_for()
            record("revoked client cannot use session","Нет доступа" in page.locator("#info").inner_text())
            write("invite");code=read("INVITE ").split()[1];page.locator("#code").fill(code);page.locator("form button").click();page.locator("#wait").wait_for();rid=read("REQUEST ").split()[1]
            page.get_by_role("button",name="Отменить запрос").click();page.get_by_text("Заявка отменена.",exact=True).wait_for();write("approve "+rid);read("DENIED");record("withdrawn request cannot be approved",True)
            write("invite");code=read("INVITE ").split()[1];page.locator("#code").fill(code);page.locator("form button").click();page.locator("#wait").wait_for();rid=read("REQUEST ").split()[1];write("approve "+rid);read("APPROVED");page.locator("#active").wait_for()
            page.locator("#leave").click();page.get_by_text("Сессия завершена.",exact=True).wait_for();write("list");record("self-disconnect removes grant",output.get(timeout=5)=="LIST_END")
            record("no unexpected remote requests",not external);record("no unanchored monitor polling or route requests",not monitor_requests);record("no uncaught UI errors",not errors)
            ctx.close()
        write("quit");record("worker exits cleanly",proc.wait(timeout=5)==0)
        (a.evidence/"e2e.json").write_text(json.dumps({"checks":results,"count":len(results),"engine":"Chromium; HTTPS isolated Linux NSS test CA; certificate verification enabled","portrait":{"css":[402,874],"dpr":3},"landscape":{"css":[874,402],"dpr":3},"physical":"NOT_RUN","lan":"BLOCKED","syntheticTransferLab":a.transfer},indent=2),encoding="utf-8")
    finally:
        if proc.poll() is None:proc.stdin.close()
        try:proc.wait(timeout=5)
        except subprocess.TimeoutExpired:proc.terminate();proc.wait(timeout=5)
if __name__=="__main__":main()
