"""Windows operator-controlled capture. Only launch PresentMon, never the game or desktop controls."""
import argparse
import ctypes as ct
import atexit
import os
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
          "D": "Gaming Boost + below-normal own sampling thread and adaptive sampling (no external tuning)"}
PM = Path(r"C:\Program Files\NVIDIA Corporation\FrameViewSDK\bin\PresentMon_x64.exe")


PIN = "809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a"
def identify_presentmon(path, from_override):
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    if digest == PIN:
        label = "Intel PresentMon 2.6.1 x64"
    elif from_override:
        raise ValueError("Expected official Intel PresentMon 2.6.1 x64")
    else:
        label = "NVIDIA FrameViewSDK-bundled PresentMon (version not verified)"
    return f"{label}; schema=PresentMon v1 metrics; sha256={digest}"


if "NEXORA_PRESENTMON" in os.environ:
    PM = Path(os.environ["NEXORA_PRESENTMON"]).resolve(strict=True)
    identify_presentmon(PM, from_override=True)


class Sensors:
    def __init__(self):
        self.device = ct.c_void_p()
        self.api = ct.CDLL(r"C:\Windows\System32\nvml.dll")
        if self.api.nvmlInit_v2():
            raise OSError("NVML unavailable")
        atexit.register(self.api.nvmlShutdown)
        if self.api.nvmlDeviceGetHandleByIndex_v2(0, ct.byref(self.device)):
            raise OSError("GPU unavailable")

    def read(self):
        util, mem, temp, clock = (ct.c_uint * 2)(), (ct.c_uint64 * 3)(), ct.c_uint(), ct.c_uint()
        return [None if self.api.nvmlDeviceGetUtilizationRates(self.device, ct.byref(util)) else util[0],
                None if self.api.nvmlDeviceGetMemoryInfo(self.device, ct.byref(mem)) else mem[2] // 1048576,
                None if self.api.nvmlDeviceGetTemperature(self.device, 0, ct.byref(temp)) else temp.value,
                None if self.api.nvmlDeviceGetClockInfo(self.device, 0, ct.byref(clock)) else clock.value]


try:
    sensors = Sensors()
except (OSError, AttributeError):
    sensors = None


def telemetry():
    cpu = psutil.cpu_percent()
    memory = psutil.virtual_memory()
    freq = psutil.cpu_freq()
    disk = psutil.disk_io_counters()
    gpu = sensors.read() if sensors else None
    return dict(time=time.time(), cpu_percent=cpu, reported_mhz=freq.current if freq else None,
                ram_bytes=memory.used, gpu_vramMiB_tempC_clockMHz=gpu, cpu_temp=None,
                disk_bytes=disk.read_bytes + disk.write_bytes if disk else None)


def record(path, args, target, own, timeout):
    samples = []
    started = time.monotonic()
    report = dict(args=args, samples=samples, timeout=timeout)
    tool = None
    try:
        with path.with_suffix(".log").open("xb") as log:
            tool = subprocess.Popen(args, stdout=log, stderr=subprocess.STDOUT,
                                    creationflags=subprocess.CREATE_NO_WINDOW)
            report["child"] = tool.pid
            while tool.poll() is None:
                left = timeout - (time.monotonic() - started)
                if left <= 0:
                    raise TimeoutError("PresentMon deadline")
                try:
                    tool.wait(timeout=min(1., left))
                    break
                except subprocess.TimeoutExpired:
                    pass
                if not target.is_running() or any(not p.is_running() for p in own):
                    raise ValueError("Process exited")
                row = telemetry()
                row["nexora"] = [(p.cpu_percent()/psutil.cpu_count(), p.memory_info().rss) for p in own]
                samples.append(row)
            if tool.returncode or not path.exists():
                raise RuntimeError(f"PresentMon failed ({tool.returncode})")
    except BaseException as error:
        report["error"] = str(error)
        raise
    finally:
        if tool is not None:
            if tool.poll() is None:
                tool.terminate()  # only the child for which Popen owns a process handle
                try:
                    tool.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    report["termination_unconfirmed"] = True
            report["exit"] = tool.returncode
        report["elapsed"] = time.monotonic() - started
        path.with_suffix(".json").write_text(json.dumps(report, indent=2))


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
    record(path, args, target, own, seconds + 18)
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
    tool_version = identify_presentmon(PM, from_override="NEXORA_PRESENTMON" in os.environ)
    folder = Path("captures-" + args.contrast + "-" + uuid.uuid4().hex)
    folder.mkdir()
    manifest = dict(schema=1, kind="external_capture", application=args.game_exe,
                    tool_version=tool_version,
                    scenario=args.contrast + " " + args.scenario, duration_s=args.seconds, pairs=[])
    spec = folder / "manifest.json"
    spec.write_text(json.dumps(manifest), encoding="utf-8")
    for i in range(args.pairs):
        pair = dict(order="AB" if i % 2 == 0 else "BA")
        for letter in pair["order"]:
            mode = args.contrast["AB".index(letter)]
            pid = int(input(f"{mode}: verify {LABELS[mode]}, identical warmup and scene. PID (5s delay): "))
            time.sleep(5)
            pair["baseline" if letter == "A" else "adaptive"] = capture(
                pid, mode, args.game_exe, folder / f"{i}-{mode}.csv", args.seconds)
        manifest["pairs"].append(pair)
        spec.write_text(json.dumps(manifest), encoding="utf-8")
    (folder/"result.json").write_text(json.dumps(compare(spec), indent=2))


if __name__ == "__main__":
    main()
