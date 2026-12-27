"""Exact production egui panel + local protocol source in a Linux test crate.
The real Desktop app is Windows-specific. This independently drives its shared
owner UI controls with egui RawInput and a real C# client, not native window pixels.
No runtime/account/mic/provider/user profile. Dependencies must match Aurora.lock.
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
        raise ValueError("Linux owned synthetic fixture, matching authorized Aurora source required")
    aurora=Path(sys.argv[1]).resolve(); nexora=Path(__file__).resolve().parents[2]
    fixture=nexora/"tests/AuroraBridge"
    run("dotnet","build","-c","Release",str(fixture))
    dll=fixture/"bin/Release/net10.0/AuroraBridge.Tests.dll"
    versions=tomllib.loads((aurora/"Cargo.lock").read_text())["package"]
    def pinned(name):
        matches=[p["version"] for p in versions if p["name"]==name]
        assert len(matches)==1
        return matches[0]
    print("AURORA_HEAD="+run("git","-C",str(aurora),"rev-parse","HEAD",capture_output=True,text=True).stdout.strip(),flush=True)
    print("NEXORA_HEAD="+run("git","-C",str(nexora),"rev-parse","HEAD",capture_output=True,text=True).stdout.strip(),flush=True)
    with tempfile.TemporaryDirectory(prefix="aurora-appearance-egui-owned-") as work:
        root=Path(work); src=root/"src"; src.mkdir()
        core=aurora/"crates/aurora-core/src"
        shutil.copytree(core/"sdk/loopback",src/"loopback")
        shutil.copyfile(core/"conversation_v2.rs",src/"conversation_v2.rs")
        shutil.copytree(core/"conversation_v2",src/"conversation_v2")
        # Same egui re-export that eframe uses. No rewrite of the shared UI source.
        panel=aurora/"apps/aurora/src/bin/desktop"
        shutil.copyfile(panel/"proposal.rs",src/"panel.rs")
        shutil.copytree(panel/"proposal",src/"proposal")
        for p in sorted(src.rglob("*.rs")): print("source",p.relative_to(src),hashlib.sha256(p.read_bytes()).hexdigest(),flush=True)
        (src/"lib.rs").write_text("extern crate self as aurora_core; extern crate self as eframe; pub use egui; pub mod loopback; pub mod sdk { pub use crate::loopback; } mod conversation_v2; mod panel;\n")
        (root/"Cargo.toml").write_text("""[package]
name="nexora-owned-appearance-egui-fixture"
version="0.1.0"
edition="2021"
publish=false
[dependencies]
ring="=%s"
zeroize="=%s"
egui="=%s"
tokio-util="=%s"
tokio={version="=%s", features=["rt","net","macros","time","sync","io-util"]}
"""%(pinned("ring"),pinned("zeroize"),pinned("egui"),pinned("tokio-util"),pinned("tokio")))
        shutil.copyfile(aurora/"Cargo.lock",root/"Cargo.lock")
        # Resolve against the supplied workspace lock, then verify every actual
        # resolved package identity/checksum before running any code. Official
        # source cache may be prepared separately; no provider credentials.
        run("cargo","metadata","--offline","--format-version","1",cwd=root,stdout=subprocess.DEVNULL)
        known={(p["name"],p["version"],p.get("source"),p.get("checksum")) for p in versions}
        for p in tomllib.loads((root/"Cargo.lock").read_text())["package"]:
            if p.get("source"): assert (p["name"],p["version"],p.get("source"),p.get("checksum")) in known,"fixture dependency differs from Aurora"
        print("EXACT_LOCKED_EGUI_DEPENDENCIES=PASS",flush=True)
        env=dict(os.environ,NEXORA_PROPOSAL_QA_DOTNET=shutil.which("dotnet"),NEXORA_PROPOSAL_QA_DLL=str(dll))
        run("cargo","test","--locked","--offline","appearance_ui_explicit_copy_start_and_cancel","--","--nocapture",cwd=root,env=env)
        run("cargo","test","--locked","--offline","appearance_ui_cross_language_owner_allow","--","--ignored","--nocapture",cwd=root,env=env)
        run("cargo","test","--locked","--offline","workflow_ui_typed_start_cancel_and_scope","--","--nocapture",cwd=root,env=env)
        run("cargo","test","--locked","--offline","workflow_ui_cross_language_owner_allow","--","--ignored","--nocapture",cwd=root,env=env)

if __name__=="__main__": main()
