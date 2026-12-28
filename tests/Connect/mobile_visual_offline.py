"""Render only six synthetic NEXORA client states using hosted, installed Edge headless."""
from pathlib import Path
import hashlib, json, os, re, shutil, struct, subprocess
from tempfile import TemporaryDirectory

CASES={"098-home":"home","100-files":"files","101-session":"connection","102-pair":"join","103-appearance":"appearance","104-wait":"waiting"}


def run(argv, timeout=55):
    return subprocess.run(argv,capture_output=True,check=True,timeout=timeout).stdout


def failed_receipt(dom, name):
    info=re.search(r'data-qa-failure="([a-z0-9-]{1,140})"',dom)
    return f"Unreachable or clipped local control: {name}; gate={info.group(1) if info else 'no-receipt'}"


def main():
    env=os.environ
    if not (os.name=="nt" and env.get("GITHUB_ACTIONS")=="true" and env.get("RUNNER_OS")=="Windows"
            and env.get("RUNNER_ENVIRONMENT")=="github-hosted" and env.get("GITHUB_REPOSITORY")=="Forz1k/NEXORA"
            and env.get("GITHUB_EVENT_NAME")=="push" and env.get("GITHUB_REF")=="refs/heads/design/liquid-reference-rc"
            and re.fullmatch(r"[a-f0-9]{40}",env.get("GITHUB_SHA",""))):
        raise SystemExit("Exact hosted design push required")
    commit=env["GITHUB_SHA"]
    event=json.loads(Path(env["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    if (event["repository"]["full_name"]!=env["GITHUB_REPOSITORY"] or event["after"]!=commit or event["deleted"]
        or event["ref"]!=env["GITHUB_REF"] or run(["git","rev-parse","HEAD"]).decode().strip()!=commit
        or run(["git","status","--porcelain","--untracked-files=no"]).strip()):
        raise SystemExit("Not the exact clean checked-out push")
    tree=run(["git","rev-parse","HEAD^{tree}"]).decode().strip()
    base=Path(env["RUNNER_TEMP"]).resolve(strict=True)
    evidence=base/"connect-mobile-layout"
    evidence.mkdir(exist_ok=False)
    browser=next((x for x in (Path(env[key])/"Microsoft/Edge/Application/msedge.exe" for key in ("ProgramFiles(x86)","ProgramFiles")) if x.is_file()),None)
    if browser is None:raise SystemExit("Installed Microsoft Edge unavailable")
    web=Path("src/Nexora.Connect/Web")
    template=run(["dotnet","tests/Connect/ProtocolChecks/bin/Release/net10.0/Nexora.Connect.ProtocolChecks.dll","--print-connect-local-html"]).decode("utf-8-sig")
    if "{{CONNECT_" in template or "HTTPS / Loopback" not in template:raise ValueError("Incorrect built-in page")
    for needle in ('href="/ui.css"','src="/ui.js"','<head>','</body>','<html lang="ru">'):
        if template.count(needle)!=1:raise ValueError("Unexpected client page")
    # Keep styles, markup, strings, form handlers and UI state code unmodified.
    # Only local relative asset references, CSP and the separate test driver differ.
    csp="default-src 'none'; script-src file:; style-src file:; connect-src 'none'; img-src 'none'; font-src 'none'; form-action 'none'; object-src 'none'; base-uri 'none'"
    template=template.replace('href="/ui.css"','href="ui.css"').replace('src="/ui.js"','src="ui.js"').replace("<head>",'<head><meta http-equiv="Content-Security-Policy" content="'+csp+'">').replace("</body>",'<script defer src="driver.js"></script></body>')
    rows=[]
    with TemporaryDirectory(prefix="connect-offline-owned-",dir=base) as tmp:
        root=Path(tmp);shutil.copyfile(web/"ui.css",root/"ui.css");shutil.copyfile(web/"ui.js",root/"ui.js")
        shutil.copyfile(Path(__file__).with_name("mobile_visual_fixture.js"),root/"driver.js")
        for stem,case in CASES.items():
            page=root/(stem+".html");page.write_text(template.replace('<html lang="ru">','<html lang="ru" data-qa-case="'+case+'">'),encoding="utf-8")
            # Headless Chromium CLI sizes the top-level *outer* window. Its minimum width
            # and chrome vary by Edge build. A real, unscaled fixed CSS viewport keeps the
            # client at exactly 402x874. The disposable stage contains nothing else.
            shell=root/("capture-"+stem+".html")
            shell_csp="default-src 'none'; script-src file:; frame-src file:; style-src file:; connect-src 'none'; img-src 'none'; form-action 'none'; base-uri 'none'"
            shell.write_text('<!doctype html><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="'+shell_csp+'">'
                +'<link rel="stylesheet" href="stage.css"><script src="stage.js"></script><iframe id="client" title="Isolated NEXORA client" data-case="'+case+'" src="'+page.name+'"></iframe>',encoding="utf-8")
            (root/"stage.css").write_text('html,body{margin:0;background:#ff9800;overflow:hidden}html.ready,html.ready body{background:#ff00ff}iframe{display:block;width:402px;height:874px;border:0}',encoding="utf-8")
            # Install the listener before any client navigation. Fuchsia is a receipt from
            # this very browser execution, including the independent screenshot command.
            (root/"stage.js").write_text('''window.addEventListener("message",e=>{const client=document.querySelector("iframe");if(!client||e.source!==client.contentWindow||typeof e.data!=="string")return;
                const key=client.dataset.case+":402x874",failure="layout-failure:"+key+":";
                if(e.data.startsWith(failure)&&/^[a-z0-9-]{1,140}$/.test(e.data.slice(failure.length))){document.documentElement.dataset.qaFailure=e.data.slice(failure.length);return;}
                if(e.data!=="layout:"+key)return;
                const r=client.getBoundingClientRect();if(r.x===0&&r.y===0&&r.width===402&&r.height===874&&devicePixelRatio===1){
                document.documentElement.dataset.qaResult="pass-"+client.dataset.case+"-402x874";document.documentElement.classList.add("ready");}else document.documentElement.dataset.qaFailure="outer-stage-geometry";});''',encoding="utf-8")
            output=evidence/(stem+".png");stage_raw=root/(stem+"-stage.png");profile=root/("profile-"+case)
            argv=[str(browser),"--headless","--disable-background-networking","--disable-component-update","--disable-extensions","--disable-sync","--disable-domain-reliability","--disable-quic","--disable-default-apps","--no-pings","--no-first-run","--no-default-browser-check",
                "--proxy-server=http://127.0.0.1:9","--proxy-bypass-list=<-loopback>","--host-resolver-rules=MAP * ~NOTFOUND","--force-device-scale-factor=1","--window-size=760,1080","--virtual-time-budget=1100","--user-data-dir="+str(profile)]
            dom=run(argv+["--dump-dom",shell.as_uri()]).decode("utf-8","replace")
            if 'data-qa-result="pass-'+case+'-402x874"' not in dom:raise ValueError(failed_receipt(dom,stem))
            run(argv+["--screenshot="+str(stage_raw),shell.as_uri()])
            # Crop pixels, never rescale. The fluorescent outside marker and opaque client
            # corners certify the crop boundary. No desktop or foreign browser windows.
            crop_env=dict(os.environ,NEXORA_CROP_FROM=str(stage_raw),NEXORA_CROP_TO=str(output))
            ps="""$ErrorActionPreference='Stop';Add-Type -AssemblyName System.Drawing;
$r=[Drawing.Bitmap]::new($env:NEXORA_CROP_FROM);try{
if($r.Width -le 403 -or $r.Height -le 875){throw 'stage clipped'}
$m=[Drawing.Color]::Fuchsia.ToArgb()
if($r.GetPixel(403,200).ToArgb() -ne $m -or $r.GetPixel(50,875).ToArgb() -ne $m -or $r.GetPixel(10,10).ToArgb() -eq $m -or $r.GetPixel(400,872).ToArgb() -eq $m){throw 'client boundary mismatch'}
$tile=$r.Clone([Drawing.Rectangle]::new(0,0,402,874),[Drawing.Imaging.PixelFormat]::Format32bppArgb);try{$tile.Save($env:NEXORA_CROP_TO,[Drawing.Imaging.ImageFormat]::Png)}finally{$tile.Dispose()}
}finally{$r.Dispose()}"""
            subprocess.run(["powershell","-NoProfile","-NonInteractive","-Command",ps],env=crop_env,check=True,capture_output=True,timeout=15)
            if output.is_symlink() or not 1000<output.stat().st_size<2500000:raise ValueError("Synthetic PNG size")
            raw=output.read_bytes()
            if raw[:8]!=b"\x89PNG\r\n\x1a\n" or struct.unpack(">II",raw[16:24])!=(402,874):raise ValueError("Unexpected PNG viewport")
            rows.append({"id":stem,"state":case,"width":402,"height":874,"source":"unscaled actual Edge child viewport, own offline page, pixel crop","sha256":hashlib.sha256(raw).hexdigest()})
        # Secondary real Chromium executions only verify compact and landscape layout.
        # Do not publish extra images or widen the artifact allowlist; each is a local file-only
        # fixture using the original scripts, fixed viewport and the same exact receipt.
        responsive = [(stem,case,320,640) for stem,case in CASES.items()]
        responsive += [("102-pair","join",844,390),("104-wait","waiting",844,390)]
        for stem,case,width,height in responsive:
            name=f"{stem}-{width}x{height}"
            page=root/(name+".html")
            page.write_text(template.replace('<html lang="ru">',f'<html lang="ru" data-qa-case="{case}" data-qa-width="{width}" data-qa-height="{height}">'),encoding="utf-8")
            shell=root/("respond-"+name+".html")
            shell.write_text('<!doctype html><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="'+shell_csp+'">'
                +'<link rel="stylesheet" href="stage.css"><script src="stage.js"></script><iframe id="client" title="Isolated NEXORA client" data-case="'+case+'" src="'+page.name+'"></iframe>',encoding="utf-8")
            (root/"stage.css").write_text(f'html,body{{margin:0;overflow:hidden}}iframe{{display:block;width:{width}px;height:{height}px;border:0}}',encoding="utf-8")
            (root/"stage.js").write_text(f'''window.addEventListener("message",e=>{{const c=document.querySelector("iframe");if(e.source!==c.contentWindow||typeof e.data!=="string")return;
            const failure="layout-failure:{case}:{width}x{height}:";
            if(e.data.startsWith(failure)&&/^[a-z0-9-]{{1,140}}$/.test(e.data.slice(failure.length))){{document.documentElement.dataset.qaFailure=e.data.slice(failure.length);return;}}
            if(e.data!=="layout:{case}:{width}x{height}")return;
            const r=c.getBoundingClientRect();if(r.x===0&&r.y===0&&r.width==={width}&&r.height==={height}&&devicePixelRatio===1)document.documentElement.dataset.qaResult="pass-{case}-{width}x{height}";else document.documentElement.dataset.qaFailure="outer-stage-geometry";}});''',encoding="utf-8")
            profile=root/("profile-"+name)
            # Keep all security/network switches from the actual capture command; only profile and outer stage size differ.
            args=[v for v in argv if not v.startswith(("--user-data-dir=","--window-size="))]
            args.extend(["--window-size=980,1080","--user-data-dir="+str(profile)])
            dom=run(args+["--dump-dom",shell.as_uri()]).decode("utf-8","replace")
            if f'data-qa-result="pass-{case}-{width}x{height}"' not in dom:raise ValueError(failed_receipt(dom,name))
            print("OFFLINE_CONNECT_RESPONSIVE=PASS;case="+case+";viewport="+str(width)+"x"+str(height))
    if len(set(r["sha256"] for r in rows))!=len(CASES):raise ValueError("Duplicate surfaces")
    (evidence/"manifest.json").write_text(json.dumps({"commit":commit,"tree":tree,"engine":"installed Edge headless, desktop CSS viewport","render":"actual local client template/CSS/JS with offline synthetic responses","physical":False,"listener":False,"phone":False,"remoteDebugging":False,"scopesReal":False,"pidOrHostReported":False,"frames":rows},indent=2),encoding="utf-8")
    print("OFFLINE_CONNECT_LAYOUT=PASS;own_client=6;CSS_viewport=402x874;listener=NOT_RUN;iPhone=NOT_RUN")


if __name__=="__main__":main()
