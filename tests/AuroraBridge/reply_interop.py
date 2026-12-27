"""Owned Linux fixture. Run with an authorized, already prepared Aurora source checkout.
Copies exact platform-neutral SDK and consent modules including original tests.
No provider/account, audio, production process, user files, or network except owned loopback.
"""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import tomllib

def run(*cmd, **kw):
    return subprocess.run(cmd, check=True, **kw)

def main():
    if len(sys.argv) != 2 or not sys.platform.startswith("linux"):
        raise ValueError("Linux only. Supply matching approved Aurora checkout.")
    aurora = Path(sys.argv[1]).resolve()
    nexora = Path(__file__).resolve().parents[2]
    fixture = nexora / "tests/AuroraBridge"
    run("dotnet","build","-c","Release",str(fixture))
    dll = fixture / "bin/Release/net10.0/AuroraBridge.Tests.dll"
    assert dll.is_file()
    sdk = aurora / "crates/aurora-core/src/sdk/loopback"
    valid_source = aurora / "crates/aurora-core/src/conversation_v2.rs"
    print("AURORA_HEAD="+run("git","-C",str(aurora),"rev-parse","HEAD",capture_output=True,text=True).stdout.strip(),flush=True)
    print("NEXORA_HEAD="+run("git","-C",str(nexora),"rev-parse","HEAD",capture_output=True,text=True).stdout.strip(),flush=True)
    with tempfile.TemporaryDirectory(prefix="aurora-reply-owned-") as work:
        tmp=Path(work)
        target=tmp/"src/loopback"
        target.parent.mkdir()
        shutil.copytree(sdk,target)
        for p in sorted(target.rglob("*.rs")):
            print("source",p.relative_to(target),hashlib.sha256(p.read_bytes()).hexdigest(),flush=True)
        shutil.copyfile(valid_source,tmp/"src/conversation_v2.rs")
        shutil.copytree(valid_source.with_suffix(""),tmp/"src/conversation_v2")
        (tmp/"src/lib.rs").write_text("pub mod loopback;\nmod conversation_v2;\n")
        print("consent-source",hashlib.sha256(valid_source.read_bytes()).hexdigest(),flush=True)
        versions = tomllib.loads((aurora/"Cargo.lock").read_text())["package"]
        def pinned(name):
            matches=[p["version"] for p in versions if p["name"]==name]
            assert len(matches)==1
            return matches[0]
        (tmp/"Cargo.toml").write_text("""[package]
name = "nexora-owned-reply-fixture"
version = "0.1.0"
edition = "2021"
publish = false
[dependencies]
ring = "=%s"
zeroize = "=%s"
tokio-util = "=%s"
tokio = { version = "=%s", features=["rt","net","macros","time","sync","io-util"] }
"""%(pinned("ring"),pinned("zeroize"),pinned("tokio-util"),pinned("tokio")))
        shutil.copyfile(aurora/"Cargo.lock",tmp/"Cargo.lock")
        run("cargo","check","--offline",cwd=tmp)
        known={(p["name"],p["version"],p.get("source"),p.get("checksum")) for p in versions}
        for p in tomllib.loads((tmp/"Cargo.lock").read_text())["package"]:
            if p.get("source"):
                assert (p["name"],p["version"],p.get("source"),p.get("checksum")) in known, "fixture dependency diverges"
        print("EXACT_LOCKED_DEPENDENCIES=PASS",flush=True)
        env=dict(os.environ,NEXORA_PROPOSAL_QA_DOTNET=shutil.which("dotnet"),NEXORA_PROPOSAL_QA_DLL=str(dll))
        run("cargo","test","--locked","--offline",cwd=tmp,env=env)
        run("cargo","test","--locked","--offline","reply_cross_language_owned_client","--","--ignored","--nocapture",cwd=tmp,env=env)
        run("cargo","test","--locked","--offline","appearance_cross_language_owned_client","--","--ignored","--nocapture",cwd=tmp,env=env)
        run("cargo","test","--locked","--offline","workflow_cross_language_owned_client","--","--ignored","--nocapture",cwd=tmp,env=env)

if __name__=="__main__":
    main()
