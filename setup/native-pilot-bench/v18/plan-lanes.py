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

def frame(reader, count):
    header = reader.read(HEADER.size)
    if len(header) != HEADER.size:
        raise ValueError("missing frame")
    magic, scan_ns, slots, selected = HEADER.unpack(header)
    if (magic != b"NXP18MAP" or scan_ns == 0 or slots != count
            or not 1 <= count <= MAX_ROWS or selected != count * 3 // 4):
        raise ValueError("invalid bounded frame header")
    rows = reader.read(count * ROW.size)
    if len(rows) != slots * ROW.size:
        raise ValueError("incomplete frame payload")
    return scan_ns, rows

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
    totals = dict(peakWs=None, privateCommit=None, peakPrivateCommit=None, cpu100ns=None,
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


class Child:
    def __init__(self, argv, count, frames):
        start = time.perf_counter_ns()
        self.process = subprocess.Popen(
            argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW,
        )
        self.started_ns = start
        self.responses = queue.Queue(1)
        self.finished = threading.Event()
        self.error = None
        def read():
            try:
                for _ in range(frames):
                    scan_ns, data = frame(self.process.stdout, count)
                    self.responses.put((scan_ns, data, time.perf_counter_ns()), timeout=TIMEOUT)
                if self.process.stdout.read(1):
                    raise ValueError("extra payload")
            except Exception as exc:
                self.error = exc
                try:
                    self.responses.put_nowait(exc)
                except queue.Full:
                    pass
            finally:
                self.finished.set()
        threading.Thread(target=read, daemon=True).start()

    def __enter__(self):
        return self

    def send(self, sequence):
        self.process.stdin.write(bytes([sequence]))
        self.process.stdin.flush()

    def receive(self):
        value = self.responses.get(timeout=TIMEOUT)
        if isinstance(value, Exception):
            raise value
        return value

    def finish(self):
        self.process.stdin.close()
        if self.process.wait(timeout=8) != 0:
            raise ValueError("planner worker failed")
        if not self.finished.wait(3) or self.error or self.process.stderr.read(1):
            raise ValueError("unexpected trailing data")

    def __exit__(self, typ, val, tb):
        if self.process.poll() is None:
            self.process.kill()
            self.process.wait(timeout=3)
        for stream in (self.process.stdin, self.process.stdout, self.process.stderr):
            stream.close()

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
    root = Path(tempfile.gettempdir()).resolve(strict=True)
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
    results, expected = [], None
    with Child(commands["D"], a.count, ROUNDS + 1) as host:
        for index, order in enumerate(["ABCD", *orders]):
            for tag in order:
                if tag == "D":
                    before = time.perf_counter_ns()
                    prior = process_totals(host.process)
                    host.send(index + 1)
                    scan_ns, rows, read_ns = host.receive()
                    resources = resource_report(process_totals(host.process), prior)
                else:
                    with Child(commands[tag], a.count, 1) as child:
                        before = child.started_ns
                        scan_ns, rows, read_ns = child.receive()
                        resources = resource_report(process_totals(child.process))
                        child.finish()
                verify_at = time.perf_counter_ns()
                digest = verify(rows, a.count, cutoff)
                verified_at = time.perf_counter_ns()
                if expected is None:
                    expected = rows
                if rows != expected:
                    raise ValueError("full normalized byte plans differ")
                if index:
                    results.append(dict(lane=tag, round=index, order=order, count=a.count,
                                        scanNs=scan_ns, requestToCompleteFrameNs=read_ns-before,
                                        verifyNs=verified_at-verify_at, payloadBytes=len(rows), planSha256=digest,
                                        resources=resources))
        host.finish()
    with Path(a.output).open("x", encoding="utf-8") as file:
        json.dump(dict(schema="nexora.scanner-four-lanes.v18", status="PASS", data=results,
                       sourceCommit=a.source, tree=a.tree, physicalAcceptance=False,
                       workload="synthetic NTFS, warmed; no forced cache reset",
                       timing="scan excludes pipe; A/B/C wall includes process start; D reused Host via private stdio",
                       caveat="request-to-complete-frame minus scan includes setup, serialization and transport, not pure IPC",
                       resourceCaveat="null is unavailable; lifetime peaks for D span earlier requests; I/O transfer counts include non-disk I/O",
                       nativeAllocationPeak=None), file, indent=2)
        file.write("\n")

if __name__ == "__main__":
    main()
