"""Windows operator-controlled capture. Only launch PresentMon, never the game or desktop controls."""
import argparse
import ctypes as ct
import atexit
import os
import hashlib
import csv
import io
import json
import subprocess
import stat
import time
import uuid
from pathlib import Path

import psutil
from analyze_presentmon import compare, analyze, swap_address, bounded_read, MAX_CSV_BYTES

LABELS = {"A": "NEXORA closed", "B": "ordinary profile", "C": "Gaming Boost",
          "D0": "ordinary profile + identical controlled background fixture",
          "D": "Gaming Boost + identical controlled background fixture"}
def bounded_hash(path, maximum):
    with path.open("rb") as f:
        size = os.fstat(f.fileno()).st_size
        if not 0 < size <= maximum or not stat.S_ISREG(os.fstat(f.fileno()).st_mode):
            raise ValueError("Selected fixture must be a bounded regular file")
        h = hashlib.sha256()
        for block in iter(lambda: f.read(1024*1024),b""): h.update(block)
        return h.hexdigest()

PM = Path(r"C:\Program Files\NVIDIA Corporation\FrameViewSDK\bin\PresentMon_x64.exe")


PIN = "809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a"
def identify_presentmon(path, from_override):
    digest = bounded_hash(path,100*1024**2)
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

    def _value(self, name, dest, get_value, maximum, *indices):
        # A legacy driver may omit an entry point or return NOT_AVAILABLE for just one field.
        try:
            if getattr(self.api, name)(self.device, *indices, ct.byref(dest)) != 0:
                return None
        except (AttributeError, OSError):
            return None
        value = get_value(dest)
        return value if 0 <= value <= maximum else None

    def read(self):
        util = self._value("nvmlDeviceGetUtilizationRates", (ct.c_uint * 2)(), lambda v: v[0], 100)
        used = self._value("nvmlDeviceGetMemoryInfo", (ct.c_uint64 * 3)(), lambda m: m[2], 2**64 - 2)
        temp = self._value("nvmlDeviceGetTemperature", ct.c_uint(), lambda v: v.value, 2**32 - 2, 0)
        clock = self._value("nvmlDeviceGetClockInfo", ct.c_uint(), lambda v: v.value, 2**32 - 2, 0)
        return [util, used // 1048576 if used is not None else None, temp, clock]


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


def record(path, args, target, own, timeout, load):
    samples = []
    started = time.monotonic()
    # Do not publish absolute tool/output paths (which may contain the Windows account name).
    report = dict(schema="nexora.presentmon.sensor.v17", collect="v1_metrics/no_track_input", samples=samples, timeout=timeout)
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
                if not target.is_running() or any(not p.is_running() for p in own) or (load is not None and not load.is_running()):
                    raise ValueError("Process exited")
                row = telemetry()
                row["nexora"] = [dict(pid=p.pid, exe=p.name(), cpu_system_pct=p.cpu_percent()/psutil.cpu_count(),
                    working_set=p.memory_info().rss, private_bytes=getattr(p.memory_info(),"private",None)) for p in own]
                if load is not None:
                    times=load.cpu_times()
                    row["controlled_load"]=dict(cpu_seconds=times.user+times.system,working_set=load.memory_info().rss)
                samples.append(row)
            if tool.returncode or not path.exists():
                raise RuntimeError(f"PresentMon failed ({tool.returncode})")
    except BaseException as error:
        report["error_type"] = type(error).__name__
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


def own_processes(pins):
    seen=[]
    for process in psutil.process_iter(["name"]):
        name=(process.info["name"] or "").casefold()
        if name in pins:
            if bounded_hash(Path(process.exe()),200*1024**2)!=pins[name]:
                raise ValueError("Unexpected running NEXORA build; do not capture")
            seen.append(process)
    return seen

def capture(pid, mode, app, path, seconds, context, load, pins):
    target = psutil.Process(pid)
    if target.name().lower() != app.lower():
        raise ValueError("Wrong game PID")
    own = own_processes(pins)
    if bool(own) != (mode != "A"):
        raise ValueError("A requires both Studio and Native Host closed; other modes require verified NEXORA")
    for p in own:
        p.cpu_percent()
    psutil.cpu_percent()
    args = [str(PM), "--process_id", str(pid), "--session_name", "Nexora" + uuid.uuid4().hex,
            "--timed", str(seconds+6), "--terminate_after_timed", "--no_console_stats",
            "--v1_metrics", "--no_track_input", "--output_file", str(path.resolve())]
    record(path, args, target, own, seconds + 18, load)
    if {(p.pid,p.create_time()) for p in own} != {(p.pid,p.create_time()) for p in own_processes(pins)}:
        raise ValueError("NEXORA process generation changed during capture")
    raw = bounded_read(path, MAX_CSV_BYTES)
    # Analyze the same size-limited snapshot used to select the swap chain.
    with io.StringIO(raw.decode("utf-8-sig"), newline="") as stream:
        chains = {r["SwapChainAddress"] for r in csv.DictReader(stream)
                  if r["ProcessID"] == str(pid) and float(r["TimeInSeconds"]) >= 3}
    if len(chains) != 1:
        raise ValueError("Ambiguous swap chain, manual review required")
    chain = chains.pop()
    analyze(raw, app, pid, swap_address(chain), 3, seconds)
    return dict(csv=path.name, pid=pid, swap_chain=chain, start_s=3,context=context)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("game_exe")
    parser.add_argument("scenario", help="repeatable benchmark, resolution, version and settings")
    parser.add_argument("contrast", choices=["AB", "AC", "BC", "D0D"])
    parser.add_argument("--studio-exe", type=Path, required=True, help="Verified installed Nexora.exe from selected candidate")
    parser.add_argument("--host-exe", type=Path, required=True, help="Verified native Host from selected candidate")
    parser.add_argument("--load-config", type=Path, help="Local configuration of a controlled fixture, required only for D0D; only its hash is recorded")
    parser.add_argument("--pairs", type=int, default=5, choices=range(5, 11))
    parser.add_argument("--seconds", type=int, default=60, choices=range(30, 601))
    args = parser.parse_args()
    if (args.contrast == "D0D") != bool(args.load_config):
        parser.error("D0D requires --load-config for the same controlled local workload")
    if not PM.is_file() or bounded_hash(PM,100*1024*1024) != PIN:
        parser.error("Use pinned bundled PresentMon 2.6.1 through NEXORA_PRESENTMON")
    tool_version = identify_presentmon(PM, from_override=True)
    modes = ("D0","D") if args.contrast == "D0D" else tuple(args.contrast)
    scene = hashlib.sha256(args.scenario.encode("utf-8")).hexdigest()
    fixed_load = None
    pins={"nexora.exe":bounded_hash(args.studio_exe,200*1024**2),"nexora-host.exe":bounded_hash(args.host_exe,200*1024**2)}
    folder = Path("captures-" + args.contrast + "-" + uuid.uuid4().hex)
    folder.mkdir()
    manifest = dict(schema=2, contrast=args.contrast, kind="external_capture", application=args.game_exe,
                    tool_version=tool_version,
                    scenario=args.contrast + " " + args.scenario, duration_s=args.seconds, pairs=[])
    spec = folder / "manifest.json"
    spec.write_text(json.dumps(manifest), encoding="utf-8")
    for i in range(args.pairs):
        pair = dict(order="AB" if i % 2 == 0 else "BA")
        for letter in pair["order"]:
            mode = modes["AB".index(letter)]
            pid = int(input(f"{mode}: verify {LABELS[mode]}, identical warmup and scene. PID (5s delay): "))
            load = None
            bin_hash = config_hash = None
            if args.load_config:
                load = psutil.Process(int(input("PID of the already started controlled fixture (not the game or NEXORA): ")))
                if load.pid == pid or load.name().casefold() in ("nexora.exe","nexora-host.exe"):
                    raise ValueError("Controlled background fixture must be separate")
                bin_hash = bounded_hash(Path(load.exe()),128*1024**2)
                config_hash = bounded_hash(args.load_config,1024**2)
                if fixed_load not in (None,(bin_hash,config_hash)): raise ValueError("Controlled fixture changed")
                fixed_load = (bin_hash,config_hash)
            context = dict(mode=mode,scene_sha256=scene,load_binary_sha256=bin_hash,load_config_sha256=config_hash)
            time.sleep(5)
            pair["baseline" if letter == "A" else "adaptive"] = capture(
                pid, mode, args.game_exe, folder / f"{i}-{mode}.csv", args.seconds,context,load,pins)
        manifest["pairs"].append(pair)
        spec.write_text(json.dumps(manifest), encoding="utf-8")
    (folder/"result.json").write_text(json.dumps(compare(spec), indent=2))


if __name__ == "__main__":
    main()
