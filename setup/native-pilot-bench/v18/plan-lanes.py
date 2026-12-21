"""Measure four exact read-only planner lanes on one owned synthetic NTFS fixture.

A/B/C are fresh processes; D is an already-started, resident Native Host
using private inherited stdio (not the product's named-pipe transport).
"""
import argparse
import ctypes
from ctypes import wintypes
from functools import lru_cache
import hashlib
import json
import os
from pathlib import Path
import queue
import re
import sys
import struct
import subprocess
import tempfile
import threading
import time
import uuid

HEADER = struct.Struct("<8sQII")
ROW = struct.Struct("<IQQQ")
MAX_ROWS = 100_000
TIMEOUT = 180
ROUNDS = 8

class FrameFault(ValueError):
    def __init__(self, kind):
        super().__init__(kind)
        self.kind = kind


def frame(reader, count, progress=None):
    if not 1 <= count <= MAX_ROWS:
        raise FrameFault("invalid_request_size")
    stats = {} if progress is None else progress
    def exact(size, key, eof):
        out = bytearray()
        stats[key] = 0
        # A pipe read is allowed to be shorter than requested. read1() also lets the
        # controller observe genuinely partial headers on a stalled live process.
        read = getattr(reader, "read1", reader.read)
        while len(out) < size:
            part = read(min(size - len(out), 65536))
            if not part:
                raise FrameFault(eof)
            out.extend(part)
            stats[key] = len(out)
        return bytes(out)
    header = exact(HEADER.size, "headerBytes", "eof_header")
    magic, scan_ns, slots, selected = HEADER.unpack(header)
    if magic != b"NXP18MAP" or scan_ns == 0 or slots != count or selected != count * 3 // 4:
        raise FrameFault("malformed_header")
    return scan_ns, exact(count * ROW.size, "payloadBytes", "eof_payload")

def verify(rows, count, cutoff):
    ids = set()
    for i, (vol, ident, modified, size) in enumerate(ROW.iter_unpack(rows)):
        if i % 4 == 0:
            if (vol, ident, modified, size) != (0, 0, 0, 0):
                raise ValueError("excluded fixture included")
        elif not (ident and 0 < modified < cutoff and size == 64):
            raise ValueError("invalid normalized fact")
        elif (vol, ident) in ids:
            raise ValueError("duplicate identity")
        else:
            ids.add((vol, ident))
    if len(rows) != count * ROW.size:
        raise ValueError("unexpected record count")
    return hashlib.sha256(rows).hexdigest()

class MemoryCounters(ctypes.Structure):
    _fields_ = [
        ("cb", wintypes.DWORD), ("faults", wintypes.DWORD),
        ("peak_ws", ctypes.c_size_t), ("ws", ctypes.c_size_t),
        ("peak_paged", ctypes.c_size_t), ("paged", ctypes.c_size_t),
        ("peak_nonpaged", ctypes.c_size_t), ("nonpaged", ctypes.c_size_t),
        ("commit", ctypes.c_size_t), ("peak_commit", ctypes.c_size_t),
        ("private_commit", ctypes.c_size_t),
    ]


class IoCounters(ctypes.Structure):
    _fields_ = [(name, ctypes.c_uint64) for name in
                ("read_ops", "write_ops", "other_ops", "read_bytes", "write_bytes", "other_bytes")]


@lru_cache(maxsize=1)
def process_api():
    k = ctypes.WinDLL("kernel32.dll", winmode=0x800)
    mem, io, times = k.K32GetProcessMemoryInfo, k.GetProcessIoCounters, k.GetProcessTimes
    mem.argtypes = [wintypes.HANDLE, ctypes.POINTER(MemoryCounters), wintypes.DWORD]
    io.argtypes = [wintypes.HANDLE, ctypes.POINTER(IoCounters)]
    times.argtypes = [wintypes.HANDLE, *([ctypes.POINTER(wintypes.FILETIME)] * 4)]
    for fn in (mem, io, times):
        fn.restype = wintypes.BOOL
    return mem, io, times


def process_totals(owned):
    totals = dict(createdFileTime=None, peakWs=None, privateCommit=None, peakPrivateCommit=None, cpu100ns=None,
                  ioReadBytes=None, ioWriteBytes=None)
    # Popen retains this kernel handle; a PID re-open could measure a replacement process.
    if os.name != "nt" or not hasattr(owned, "_handle"):
        return totals
    try:
        mem, io, times = process_api()
        handle = wintypes.HANDLE(int(owned._handle))
        counters, queries = MemoryCounters(), IoCounters()
        counters.cb = ctypes.sizeof(counters)
        if mem(handle, ctypes.byref(counters), counters.cb):
            totals.update(peakWs=counters.peak_ws, privateCommit=counters.private_commit,
                          peakPrivateCommit=counters.peak_commit)
        if io(handle, ctypes.byref(queries)):
            totals.update(ioReadBytes=queries.read_bytes, ioWriteBytes=queries.write_bytes)
        created, exited, kernel, user = (wintypes.FILETIME() for _ in range(4))
        if times(handle, *(ctypes.byref(x) for x in (created, exited, kernel, user))):
            totals["createdFileTime"] = (created.dwHighDateTime << 32) + created.dwLowDateTime
            totals["cpu100ns"] = sum((x.dwHighDateTime << 32) + x.dwLowDateTime for x in (kernel, user))
    except (OSError, AttributeError, TypeError, ValueError):
        pass
    return totals


def windows_file_time(unix_ns):
    ticks = unix_ns // 100 + 116444736000000000
    if not 0 < ticks <= (1 << 64) - 1:
        raise ValueError("fixture timestamp is outside FILETIME bounds")
    return wintypes.FILETIME(ticks & 0xFFFFFFFF, ticks >> 32)


@lru_cache(maxsize=1)
def file_time_api():
    fn = ctypes.WinDLL("kernel32.dll", winmode=0x800).SetFileTime
    fn.argtypes = [wintypes.HANDLE, *([ctypes.POINTER(wintypes.FILETIME)] * 3)]
    fn.restype = wintypes.BOOL
    return fn


def stamp_owned_fixture(file, unix_ns):
    import msvcrt
    # Change time on the same exclusive CREATE_NEW handle, never reopen a pathname.
    file.flush()
    stamp = windows_file_time(unix_ns)
    handle = wintypes.HANDLE(msvcrt.get_osfhandle(file.fileno()))
    if not file_time_api()(handle, None, ctypes.byref(stamp), ctypes.byref(stamp)):
        raise OSError("owned fixture could not be timestamped")


def resource_report(totals, preceding=None):
    def delta(key):
        end = totals[key]
        start = 0 if preceding is None else preceding[key]
        return end - start if end is not None and start is not None and end >= start else None
    return dict(processLifetimePeakWorkingSetBytes=totals["peakWs"],
                privateCommitBytesAtReply=totals["privateCommit"],
                processLifetimePeakPrivateCommitBytes=totals["peakPrivateCommit"],
                cpuTime100ns=delta("cpu100ns"), ioReadTransferBytes=delta("ioReadBytes"),
                ioWriteTransferBytes=delta("ioWriteBytes"),
                interval="fresh process until reply" if preceding is None else "resident host; request to reply")


# Never retain an arbitrary command line, owner data or environment. Only these
# fixture-owned diagnostics can appear verbatim in an exported failure receipt.
STDERR_CAP = 4096
SAFE_LINE = re.compile(r"(?:V18 owned plan failed: [A-Za-z0-9_]{1,70}(?:/[a-z_]{1,40})?|"
                       r"V18 owned plan fixture: [a-z ]{1,80})\Z")


def bounded_stderr(data):
    lines = data.decode("utf-8", errors="replace").splitlines()
    return [s if SAFE_LINE.fullmatch(s) else "[unrecognized diagnostic redacted]" for s in lines[:12]]


class PlanMismatch(ValueError):
    def __init__(self, receipt):
        super().__init__("plan verification failed in lane {lane} round {round}".format(**receipt))
        self.receipt = receipt


class WorkerFault(ValueError):
    def __init__(self, receipt):
        super().__init__("lane {lane} round {round}: {error}".format(**receipt))
        self.receipt = receipt


class Child:
    def __init__(self, argv, count, frames, lane, round_index=0, timeout=TIMEOUT, worker_env=None):
        self.started_ns = time.perf_counter_ns()
        self.process = subprocess.Popen(
            argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), text=False, env=worker_env,
        )
        self.lane, self.round, self.timeout = lane, round_index, timeout
        self.request = round_index + 1
        self.frames = [dict(headerBytes=0, payloadBytes=0) for _ in range(frames)]
        self.generation = process_totals(self.process)["createdFileTime"]
        self.responses = queue.Queue(maxsize=frames + 1)
        self.error = None
        self.err_count = 0
        self.err_prefix = bytearray()
        self.finished = threading.Event()
        self.streams = (self.process.stdin, self.process.stdout, self.process.stderr)
        def drain_err():
            while True:
                block = self.process.stderr.read1(8192)
                if not block:
                    return
                self.err_count += len(block)
                self.err_prefix.extend(block[:max(0, STDERR_CAP - len(self.err_prefix))])
        def read():
            try:
                for progress in self.frames:
                    scan_ns, data = frame(self.process.stdout, count, progress)
                    self.responses.put_nowait((scan_ns, data, time.perf_counter_ns()))
                if self.process.stdout.read(1):
                    raise FrameFault("trailing_stdout")
            except (FrameFault, OSError) as exc:
                self.error = exc
                self.responses.put_nowait(exc)
            finally:
                self.finished.set()
        self.err_thread = threading.Thread(target=drain_err, daemon=True)
        self.out_thread = threading.Thread(target=read, daemon=True)
        self.err_thread.start()
        self.out_thread.start()

    def __enter__(self):
        return self

    def send(self, sequence):
        self.request, self.round = sequence, sequence - 1
        try:
            self.process.stdin.write(bytes([sequence]))
            self.process.stdin.flush()
        except (BrokenPipeError, OSError) as exc:
            raise FrameFault("request_pipe_closed") from exc

    def receive(self):
        try:
            value = self.responses.get(timeout=self.timeout)
        except queue.Empty as exc:
            raise FrameFault("response_timeout") from exc
        if isinstance(value, Exception):
            raise value
        return value

    def finish(self):
        self.process.stdin.close()
        try:
            rc = self.process.wait(timeout=8)
        except subprocess.TimeoutExpired as exc:
            raise FrameFault("exit_timeout") from exc
        self.err_thread.join(3)
        if rc != 0:
            raise FrameFault("nonzero_exit")
        if not self.finished.wait(3) or self.err_thread.is_alive():
            raise FrameFault("stream_close_timeout")
        if self.error:
            raise self.error
        if self.err_count:
            raise FrameFault("unexpected_stderr")

    def __exit__(self, typ, val, tb):
        # Record natural exit first. A timeout followed by controller kill isn't
        # a worker crash. Wait briefly on EOF for the original process exit.
        rc = self.process.poll()
        if rc is None and isinstance(val, FrameFault) and val.kind.startswith("eof_"):
            try:
                rc = self.process.wait(timeout=.5)
            except subprocess.TimeoutExpired:
                pass
        killed = False
        if self.process.poll() is None:
            self.process.kill()
            killed = True
        try:
            final = self.process.wait(timeout=3)
        except subprocess.TimeoutExpired:
            final = None
        self.err_thread.join(3)
        self.out_thread.join(3)
        for stream in self.streams:
            try:
                stream.close()
            except (BrokenPipeError, OSError):
                pass
        if val is not None and isinstance(val, (FrameFault, OSError)):
            i = self.round if len(self.frames) > 1 else 0
            stats = self.frames[min(i, len(self.frames) - 1)]
            condition = ("still_running" if rc is None else "normal_exit" if rc == 0 else
                         "crash" if rc < 0 or (os.name == "nt" and rc >= 0xC0000000) else "nonzero_exit")
            raise WorkerFault(dict(lane=self.lane, round=self.round, request=self.request,
                pid=self.process.pid, createdFileTime=self.generation,
                error=getattr(val, "kind", type(val).__name__), **stats, processOutcome=condition,
                exitBeforeCleanup=rc, controllerKilled=killed, finalExit=final,
                stderrBytes=self.err_count, stderr=bounded_stderr(self.err_prefix),
                stderrTruncated=self.err_count > STDERR_CAP)) from val


def main():
    arg = argparse.ArgumentParser(description=__doc__)
    for key in ("studio", "rust", "host", "output", "source", "tree"):
        arg.add_argument("--" + key, required=True)
    arg.add_argument("--count", type=int, default=520, choices=(520, 1_000, 10_000, 100_000))
    a = arg.parse_args()
    if os.name != "nt" or os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted":
        arg.error("this entry only runs in an isolated GitHub Windows runner")
    for identity in (a.source, a.tree):
        if len(identity) != 40 or any(c not in "0123456789abcdef" for c in identity):
            arg.error("exact commit and tree required")
    # All four workers authorize a direct child of the Windows API TEMP root.
    # Obtain the actual Win32 root before deriving a shared spelling.
    kernel = ctypes.WinDLL("kernel32.dll", winmode=0x800)
    gettemp = getattr(kernel, "GetTempPath2W", kernel.GetTempPathW)
    gettemp.argtypes = [wintypes.DWORD, wintypes.LPWSTR]
    gettemp.restype = wintypes.DWORD
    buf = ctypes.create_unicode_buffer(32768)
    used = gettemp(len(buf), buf)
    if not 0 < used < len(buf):
        raise OSError("Windows TEMP root unavailable")
    native_temp = Path(buf.value)
    if not native_temp.is_absolute() or not native_temp.samefile(Path(tempfile.gettempdir())):
        raise ValueError("fixture TEMP roots disagree")
    # .NET's Path.GetTempPath expands 8.3 names; Rust keeps the Win32
    # spelling and the scanner requires handle-canonical long paths. Give
    # the isolated children an identical spelling of the *same* true root;
    # neither API authorization nor handle-based ancestry checks are relaxed.
    # Do not follow a redirected ancestor to select a different fixture tree.
    for directory in (native_temp, *native_temp.parents):
        if directory.lstat().st_file_attributes & 0x400:
            raise ValueError("fixture TEMP chain is redirected")
    root = native_temp.resolve(strict=True)
    if not root.samefile(native_temp):
        raise ValueError("fixture TEMP identity changed")
    a.tempAliasNormalized = str(native_temp).casefold() != str(root).casefold()
    a.worker_env = dict(os.environ, TMP=str(root), TEMP=str(root))
    scope = root / ("NEXORA-plan18-" + uuid.uuid4().hex)
    scope.mkdir()
    folder = scope / "самопроверка" / "mp4-preview-cache"
    folder.mkdir(parents=True)
    now = time.time_ns()
    day = 86400 * 10**9
    cutoff = (now - day * 7) // 100 + 116444736000000000
    for i in range(a.count):
        leaf = f"preview-{i:032x}-{i:064x}.mp4" if i % 4 else f"защищён-{i}.bin"
        path = folder / leaf
        with path.open("xb") as file:
            file.write(bytes(64))
            stamp_owned_fixture(file, now - 8 * day)
    args = [str(scope), str(a.count), str(cutoff)]
    commands = {
        "A": [a.studio, "--qa-plan-frame-v18", "csharp", *args],
        "B": [a.studio, "--qa-plan-frame-v18", "rust", *args],
        "C": [a.rust, "--qa-plan-frame-v18", *args],
        "D": [a.host, "--qa-plan-pipe-v18", *args],
    }
    # Rotation balances each lane's position. The warm-up is excluded.
    orders = ["ABCD", "BCDA", "CDAB", "DABC"] * (ROUNDS // 4)
    results = []
    # Round zero gates measurements. Each fresh variant must produce a complete
    # validated frame before any of the eight rotated rounds can count.
    try:
        run_lanes(a, commands, cutoff, orders, results)
    except (WorkerFault, PlanMismatch) as exc:
        with Path(a.output).open("x", encoding="utf-8") as file:
            json.dump(dict(schema="nexora.scanner-four-lanes.v19.failure", status="FAILED",
                sourceCommit=a.source, tree=a.tree, physicalAcceptance=False, count=a.count,
                tempAliasNormalized=a.tempAliasNormalized,
                completedMeasuredRows=len(results), failure=exc.receipt), file, indent=2)
        print(str(exc), file=sys.stderr)
        return 1
    return 0


def run_lanes(a, commands, cutoff, orders, results):
    expected = None
    with Child(commands["D"], a.count, ROUNDS + 1, "D", worker_env=a.worker_env) as host:
        for index, order in enumerate(["ABCD", *orders]):
            for tag in order:
                if tag == "D":
                    before = time.perf_counter_ns()
                    prior = process_totals(host.process)
                    host.send(index + 1)
                    scan_ns, rows, read_ns = host.receive()
                    resources = resource_report(process_totals(host.process), prior)
                    fresh_complete_ns = None
                    child_id = (host.process.pid, host.generation)
                else:
                    with Child(commands[tag], a.count, 1, tag, index, worker_env=a.worker_env) as child:
                        before = child.started_ns
                        scan_ns, rows, read_ns = child.receive()
                        resources = resource_report(process_totals(child.process))
                        child.finish()
                        fresh_complete_ns = time.perf_counter_ns() - before
                        child_id = (child.process.pid, child.generation)
                verify_at = time.perf_counter_ns()
                try:
                    digest = verify(rows, a.count, cutoff)
                    if expected is not None and rows != expected:
                        raise ValueError("full normalized byte plans differ")
                except ValueError as exc:
                    raise PlanMismatch(dict(lane=tag, round=index, request=index + 1,
                        pid=child_id[0], createdFileTime=child_id[1], error="parity",
                        reason=str(exc), headerBytes=HEADER.size, payloadBytes=len(rows))) from exc
                verified_at = time.perf_counter_ns()
                if expected is None:
                    expected = rows
                if index:
                    results.append(dict(lane=tag, round=index, order=order, count=a.count,
                                        scanNs=scan_ns, requestToCompleteFrameNs=read_ns-before,
                                        verifyNs=verified_at-verify_at, payloadBytes=len(rows), planSha256=digest,
                                        resources=resources, pid=child_id[0], createdFileTime=child_id[1],
                                        freshProcessToExitNs=fresh_complete_ns))
        host.finish()
    with Path(a.output).open("x", encoding="utf-8") as file:
        json.dump(dict(schema="nexora.scanner-four-lanes.v18", status="PASS", data=results,
                       sourceCommit=a.source, tree=a.tree, physicalAcceptance=False, tempAliasNormalized=a.tempAliasNormalized,
                       workload="synthetic NTFS, warmed; no forced cache reset",
                       timing="scan excludes pipe; A/B/C wall includes process start; D reused Host via private stdio",
                       caveat="request-to-complete-frame minus scan includes setup, serialization and transport, not pure IPC",
                       resourceCaveat="null is unavailable; lifetime peaks for D span earlier requests; I/O transfer counts include non-disk I/O",
                       nativeAllocationPeak=None), file, indent=2)
        file.write("\n")

if __name__ == "__main__":
    sys.exit(main())
