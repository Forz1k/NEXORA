"""Windows operator-controlled capture. Only launch PresentMon, never the game or desktop controls."""
import argparse
import hashlib
import csv
import json
import subprocess
import time
import uuid
from pathlib import Path

import psutil
from analyze_presentmon import compare, analyze, swap_address

LABELS = {"A": "NEXORA closed", "B": "wallpaper + widgets", "C": "Gaming Boost",
          "D": "Gaming Boost + process monitor with adaptive sampling"}
PM = Path(r"C:\Program Files\NVIDIA Corporation\FrameViewSDK\bin\PresentMon_x64.exe")


def telemetry():
    cpu = psutil.cpu_percent()
    memory = psutil.virtual_memory()
    freq = psutil.cpu_freq()
    disk = psutil.disk_io_counters()
    gpu = None
    try:
        line = subprocess.check_output(
            [r"C:\Windows\System32\nvidia-smi.exe", "--id=0",
             "--query-gpu=utilization.gpu,memory.used,temperature.gpu",
             "--format=csv,noheader,nounits"], timeout=3, creationflags=subprocess.CREATE_NO_WINDOW)
        gpu = list(map(int, line.decode().strip().split(",")))
    except (OSError, ValueError, subprocess.SubprocessError):
        pass
    return dict(time=time.time(), cpu_percent=cpu, reported_mhz=freq.current if freq else None,
                ram_bytes=memory.used, gpu_vramMiB_tempC=gpu, cpu_temp=None,
                disk_bytes=disk.read_bytes + disk.write_bytes if disk else None)


def capture(pid, mode, app, path, seconds):
    target = psutil.Process(pid)
    if target.name().lower() != app.lower():
        raise ValueError("Wrong game PID")
    own = [p for p in psutil.process_iter(["name"]) if (p.info["name"] or "").lower() == "nexora.exe"]
    if len(own) != int(mode != "A"):
        raise ValueError("Unexpected NEXORA process count")
    for p in own:
        p.cpu_percent()
    psutil.cpu_percent()
    args = [str(PM), "--process_id", str(pid), "--session_name", "Nexora" + uuid.uuid4().hex,
            "--timed", str(seconds+6), "--terminate_after_timed", "--no_console_stats",
            "--v1_metrics", "--no_track_input", "--output_file", str(path.resolve())]
    with path.with_suffix(".log").open("xb") as log, subprocess.Popen(
            args, stdout=log, stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW) as tool:
        samples = []
        while tool.poll() is None:
            time.sleep(1)
            if not target.is_running() or any(not p.is_running() for p in own):
                raise ValueError("Process exited")
            row = telemetry()
            row["nexora"] = [(p.cpu_percent()/psutil.cpu_count(), p.memory_info().rss) for p in own]
            samples.append(row)
        path.with_suffix(".json").write_text(json.dumps(samples))
        if tool.returncode or not path.exists():
            raise RuntimeError(f"PresentMon failed ({tool.returncode})")
    raw = path.read_bytes()
    with path.open(encoding="utf-8-sig", newline="") as stream:
        chains = {r["SwapChainAddress"] for r in csv.DictReader(stream)
                  if r["ProcessID"] == str(pid) and float(r["TimeInSeconds"]) >= 3}
    if len(chains) != 1:
        raise ValueError("Ambiguous swap chain, manual review required")
    chain = chains.pop()
    analyze(raw, app, pid, swap_address(chain), 3, seconds)
    return dict(csv=path.name, pid=pid, swap_chain=chain, start_s=3)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("game_exe")
    parser.add_argument("scenario", help="repeatable benchmark, resolution, version and settings")
    parser.add_argument("contrast", choices=["AB", "AC", "AD", "BC", "BD", "CD"])
    parser.add_argument("--pairs", type=int, default=5, choices=range(3, 11))
    parser.add_argument("--seconds", type=int, default=60, choices=range(30, 601))
    args = parser.parse_args()
    folder = Path("captures-" + args.contrast + "-" + uuid.uuid4().hex)
    folder.mkdir()
    manifest = dict(schema=1, kind="external_capture", application=args.game_exe,
                    tool_version="FrameViewSDK PresentMon v1 metrics " + hashlib.sha256(PM.read_bytes()).hexdigest(),
                    scenario=args.contrast + " " + args.scenario, duration_s=args.seconds, pairs=[])
    for i in range(args.pairs):
        pair = dict(order="AB" if i % 2 == 0 else "BA")
        for letter in pair["order"]:
            mode = args.contrast["AB".index(letter)]
            pid = int(input(f"{mode}: verify {LABELS[mode]}, identical warmup and scene. PID (5s delay): "))
            time.sleep(5)
            pair["baseline" if letter == "A" else "adaptive"] = capture(
                pid, mode, args.game_exe, folder / f"{i}-{mode}.csv", args.seconds)
        manifest["pairs"].append(pair)
        spec = folder/"manifest.json"
        spec.write_text(json.dumps(manifest))
    (folder/"result.json").write_text(json.dumps(compare(spec), indent=2))


if __name__ == "__main__":
    main()
