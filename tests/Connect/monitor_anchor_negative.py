"""Reject the synthetic monitor marker on exact normal Windows publish output, even with hosted environment latches."""
import argparse, os, subprocess
from pathlib import Path
p=argparse.ArgumentParser()
p.add_argument("--exe",required=True,type=Path)
a=p.parse_args()
assert os.name=="nt" and os.environ.get("GITHUB_ACTIONS")=="true" and os.environ.get("RUNNER_ENVIRONMENT")=="github-hosted"
assert os.environ.get("NEXORA_CONNECT_MONITOR_HOSTED")=="1"
exe=a.exe.resolve()
assert exe.is_file() and not list(exe.parent.rglob("nexora-host.exe")), "normal output contains Host"
# Deliberately nonexistent certificates: exact unanchored build must reject the
# monitor lane before attempting certificate read or listener creation.
result=subprocess.run([str(exe),"--tls-loopback","unused.pfx","unused.pem","0"*64,"0"*64,
    "--synthetic-fixture-stdin","--synthetic-monitor-lab"],stdin=subprocess.DEVNULL,
    text=True,capture_output=True,timeout=10)
assert result.returncode==3 and "MONITOR_LAB_REJECTED; no listener started." in result.stdout and "CONNECT " not in result.stdout
print("PASS normal publication contains no adjacent Host; exact hosted latches cannot enable monitor")
