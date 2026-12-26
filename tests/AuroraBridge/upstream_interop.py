"""Linux cloud interoperability ONLY. Two test-owned PTYs; no personal PC, saved key or screen.
Requires Python pexpect, git, dotnet 10 and cargo; provide an authorized Aurora checkout.
Cargo needs the project's normal approved dependency cache or registry access.
No upstream source/weights are bundled. Do not run against a live/user-owned host.
"""
import contextlib, hashlib, subprocess, sys, tempfile
from pathlib import Path
import pexpect

PIN = "c5d24c55603fe59d527c8aa8f5f68632b69b95df"
SRC = "crates/aurora-core/src/sdk/loopback/"
NEXORA = Path(__file__).resolve().parents[2]


def run(*cmd, **kwargs):
    return subprocess.run(cmd, check=True, **kwargs)


def main():
    if not sys.platform.startswith("linux") or len(sys.argv) != 2:
        raise ValueError("Linux only. Pass the approved Aurora Git checkout directory.")
    aurora = Path(sys.argv[1]).resolve()
    app = NEXORA / "src/Nexora.AuroraBridge/Nexora.AuroraBridge.csproj"
    run("dotnet", "build", "-c", "Release", "--nologo", str(app))
    dll = app.parent / "bin/Release/net10.0/Nexora.AuroraBridge.dll"
    with tempfile.TemporaryDirectory(prefix="nexora-bridge-interop-") as tmp:
        tmp = Path(tmp)
        # Extract exact, unchanged upstream SDK module. Linux build excludes Windows-only optional snapshot.
        out = tmp / "src/loopback"
        out.mkdir(parents=True)
        for name in ["mod.rs", "wire.rs", "server.rs", "client.rs", "console.rs", "tests.rs"]:
            blob = run("git","-C", str(aurora), "show", f"{PIN}:{SRC}{name}", capture_output=True).stdout
            (out / name).write_bytes(blob)
            print("source", name, hashlib.sha256(blob).hexdigest(), flush=True)
        (tmp/"Cargo.lock").write_bytes(run("git","-C", str(aurora), "show", f"{PIN}:Cargo.lock", capture_output=True).stdout)
        (tmp/"Cargo.toml").write_text("""[package]
name = "nexora-qa-upstream-sdk"
version = "0.1.0"
edition = "2021"
publish = false
[dependencies]
ring = "=0.17.14"
zeroize = "=1.9.2"
tokio = { version = "=1.55.0", features = ["rt", "net", "macros", "time", "sync", "io-util"] }
""")
        (tmp/"src/main.rs").write_text('''#![allow(dead_code, unused_imports)]
mod loopback;
fn main() -> std::io::Result<()> { loopback::console::host(std::env::args().skip(1)) }
''')
        upstream_lock = run("git","-C",str(aurora),"show",f"{PIN}:Cargo.lock",capture_output=True).stdout
        run("cargo", "build", "--release", cwd=tmp)
        import tomllib
        def packages(data):
            return {(p["name"], p["version"], p.get("checksum")) for p in tomllib.loads(data.decode())["package"] if "source" in p}
        if not packages((tmp/"Cargo.lock").read_bytes()).issubset(packages(upstream_lock)):
            raise ValueError("Harness dependency drift vs pinned upstream lock.")
        host = tmp / "target/release/nexora-qa-upstream-sdk"
        # Both endpoints and all approvals are synthetic test fixtures, not a bypass of a real session.
        for mode in ("allow","revoke"):
            a = pexpect.spawn(str(host), encoding="utf-8", timeout=10, echo=False)
            b = pexpect.spawn("dotnet", [str(dll), "--connect"], encoding="utf-8", timeout=10, echo=False)
            try:
                a.expect(r"Порт: ([0-9]+).+?: ([0-9a-f]{32})"); port,key = a.match.groups()
                b.expect_exact("Порт из окна Aurora: "); b.sendline(port)
                b.expect_exact("Одноразовый код (скрытый ввод, Esc для отмены): ")
                b.sendline(key); del key
                a.expect(r"Номер клиента для сравнения: ([0-9a-f]{8})"); ta = a.match.group(1)
                b.expect(r"Сверь номер ([0-9a-f]{8})"); tb = b.match.group(1)
                if ta != tb: raise ValueError("Pair references disagree.")
                a.sendline("allow " + ta if mode == "allow" else "revoke")
                if mode == "allow":
                    b.expect_exact("BASIC_OK protocol=1 ping=pong status=basic session=closed")
                    a.expect_exact("Локальный host завершён: Closed.")
                else:
                    b.expect_exact("НЕДОСТУПНО:")
                    a.expect_exact("Локальный host завершён: Revoked.")
                a.expect(pexpect.EOF); b.expect(pexpect.EOF); a.close(); b.close()
                if a.exitstatus != 0 or b.exitstatus != (0 if mode=="allow" else 4): raise ValueError("Unexpected exit.")
                print(f"PASS interop {mode}: independent terminal ticket match; both test processes exited",flush=True)
            finally:
                for proc in (a,b):
                    with contextlib.suppress(Exception): proc.close(force=True)

if __name__ == "__main__":
    try: main()
    except Exception as exc:
        # Never stringify a PTY exception: its diagnostic buffer may contain a synthetic one-use secret.
        print("FAIL interop stage ("+type(exc).__name__+"); terminal buffers intentionally not logged.",file=sys.stderr)
        sys.exit(1)
