#!/usr/bin/env python3
"""Offline, paired PresentMon v1 application-present analysis (stdlib only)."""
from __future__ import annotations

import argparse
import csv
import hashlib
import io
import json
import math
import re
import stat
import statistics
import sys
from pathlib import Path, PureWindowsPath

MAX_CSV_BYTES = 16 * 1024 * 1024
MAX_ROWS = 150_000
MAX_MANIFEST_BYTES = 64 * 1024
MIN_SAMPLES = 300
REQUIRED = ("application", "processid", "swapchainaddress", "timeinseconds", "msbetweenpresents")
METRICS = ("mean_fps", "low_1pct_fps", "low_0_1pct_fps", "p50_frame_ms", "p95_frame_ms", "p99_frame_ms")


class InvalidBenchmark(ValueError):
    pass


def require(condition, message):
    if not condition:
        raise InvalidBenchmark(message)


def strict_json(pairs):
    out = {}
    for key, value in pairs:
        require(key not in out, "duplicate manifest property")
        out[key] = value
    return out


def bounded_read(path, limit):
    require(not str(path).startswith(("\\\\", "//")), "use a local input folder")
    require(stat.S_ISREG(path.stat().st_mode), "input must be a regular file")
    with path.open("rb") as stream:
        raw = stream.read(limit + 1)
    require(0 < len(raw) <= limit, "empty input or byte limit exceeded")
    return raw


def finite_float(raw):
    # PresentMon uses dot-decimal ASCII; reject NaN, infinity and locale-dependent input.
    require(re.fullmatch(r"[+-]?[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?", raw) is not None,
            "non-numeric sample")
    value = float(raw)
    require(math.isfinite(value), "non-finite sample")
    return value


def swap_address(raw):
    match = re.fullmatch(r"0[xX]([0-9A-Fa-f]{1,16})", raw)
    require(match is not None and int(match[1], 16) != 0, "invalid swap-chain address")
    return int(match[1], 16)


def percent_at(sorted_ms, percentile):
    return sorted_ms[math.ceil(len(sorted_ms) * percentile) - 1]


def calculate(samples):
    ordered = sorted(samples)
    n = len(ordered)
    return {
        "mean_fps": 1000 / statistics.fmean(ordered),
        "low_1pct_fps": 1000 / statistics.fmean(ordered[-math.ceil(n / 100):]),
        "low_0_1pct_fps": 1000 / statistics.fmean(ordered[-math.ceil(n / 1000):]),
        "long_intervals_over_50ms": sum(x > 50 for x in ordered),
        "long_intervals_over_100ms": sum(x > 100 for x in ordered),
        "p50_frame_ms": percent_at(ordered, 0.50),
        "p95_frame_ms": percent_at(ordered, 0.95),
        "p99_frame_ms": percent_at(ordered, 0.99),
    }


def analyze(raw, application, pid, swap_chain, start_s, duration_s):
    end_s = start_s + duration_s
    rows = csv.reader(io.StringIO(raw.decode("utf-8-sig"), newline=""), strict=True)
    header = [name.strip().casefold() for name in next(rows, [])]
    require(len(header) == len(set(header)) and len(header) <= 128 and
            all(name in header for name in REQUIRED), "expected a PresentMon v1 seconds CSV header")
    app_col, pid_col, chain_col, time_col, frame_col = [header.index(name) for name in REQUIRED]
    dropped_col = header.index("dropped") if "dropped" in header else None
    drops = 0 if dropped_col is not None else None
    previous = None
    samples = []
    first_interval_start = last_interval_end = None
    for i, row in enumerate(rows, 1):
        require(i <= MAX_ROWS, "CSV row limit exceeded")
        require(len(row) == len(header), "unexpected CSV row width")
        if row[app_col].casefold() != application.casefold() or row[pid_col] != str(pid):
            continue
        if swap_address(row[chain_col]) != swap_chain:
            continue
        stamp = finite_float(row[time_col])
        interval_ms = finite_float(row[frame_col])
        require(0 <= stamp <= 86_400 and interval_ms >= 0, "invalid timestamp or negative frame interval")
        if previous is not None:
            measured_ms = (stamp - previous) * 1000
            require(measured_ms > 0 and 0.001 <= interval_ms <= 86_400_000, "non-increasing timestamps or zero inter-present interval")
            require(abs(measured_ms - interval_ms) <= 0.25, "missing or inconsistent target present interval")
            if previous >= start_s and stamp <= end_s:
                samples.append(interval_ms)
                if dropped_col is not None:
                    flag = row[dropped_col].strip().casefold()
                    require(flag in ("0", "1", "true", "false"), "unsupported Dropped field")
                    drops += int(flag in ("1", "true"))
                if first_interval_start is None:
                    first_interval_start = previous
                last_interval_end = stamp
        previous = stamp

    require(len(samples) >= MIN_SAMPLES, f"capture requires at least {MIN_SAMPLES} complete intervals")
    covered = last_interval_end - first_interval_start
    require(covered >= 0.98 * duration_s, "capture does not cover 98% of the requested window")
    return {"samples": len(samples), "sampled_seconds": covered, "presentmon_reported_dropped": drops, **calculate(samples)}


def checked_path(directory, raw):
    require(type(raw) is str and 0 < len(raw) <= 240, "invalid capture path")
    name = Path(raw)
    windows = PureWindowsPath(raw)
    require(not name.is_absolute() and not windows.drive and not windows.root and ":" not in raw and
            ".." not in name.parts and ".." not in windows.parts and name.suffix.casefold() == ".csv",
            "CSV paths must be relative to the manifest folder")
    result = (directory / name).resolve(strict=True)
    require(result.is_relative_to(directory), "CSV path escaped the manifest folder")
    return result


def compare(manifest_path):
    require(not str(manifest_path).startswith(("\\\\", "//")), "manifest must be local")
    manifest_path = manifest_path.resolve(strict=True)
    spec = json.loads(bounded_read(manifest_path, MAX_MANIFEST_BYTES), object_pairs_hook=strict_json)
    require(type(spec) is dict and type(spec.get("schema")) is int and spec["schema"] in (1, 2), "invalid manifest schema")
    v16 = spec["schema"] == 2
    fields = {"schema", "kind", "tool_version", "application", "scenario", "duration_s", "pairs"}
    if v16:
        fields.add("contrast")
    require(set(spec) == fields, "invalid manifest schema")
    if v16:
        require(spec["contrast"] in ("AB","AC","BC","D0D"), "D requires the identical-load, no-optimization D0 control")
    require(spec["kind"] in ("synthetic", "external_capture"), "mark synthetic or external_capture explicitly")
    for field in ("tool_version", "application", "scenario"):
        value = spec[field]
        require(type(value) is str and 0 < len(value) <= 160 and value.isprintable(), f"invalid {field}")
    application = spec["application"]
    require(re.fullmatch(r"[^/\\:]+\.exe", application, re.IGNORECASE) is not None,
            "application must be an executable basename")
    duration = spec["duration_s"]
    require(type(duration) in (float, int) and 30 <= duration <= 600, "duration must be 30–600 seconds")
    pairs = spec["pairs"]
    require(type(pairs) is list and 3 <= len(pairs) <= 20, "3–20 paired repeats are required")
    require(all(type(pair) is dict and set(pair) == {"order", "baseline", "adaptive"}
                and pair["order"] in ("AB", "BA") for pair in pairs), "invalid pair")
    require({pair["order"] for pair in pairs} == {"AB", "BA"}, "both AB and BA order are required")

    if v16:
        require(len(pairs) >= 5 and all(p["order"] == ("AB" if i % 2 == 0 else "BA") for i,p in enumerate(pairs)),
                "V16 requires at least five counterbalanced pairs")
    expected_context = None
    seen = set()
    result_pairs = []
    for index, pair in enumerate(pairs, 1):
        results = {"pair": index, "order": pair["order"]}
        for side in ("baseline", "adaptive"):
            run = pair[side]
            require(type(run) is dict and set(run) == ({"csv", "pid", "swap_chain", "start_s", "context"} if v16 else {"csv", "pid", "swap_chain", "start_s"}),
                    f"invalid run in pair {index}")
            require(type(run["pid"]) is int and 0 < run["pid"] <= 0xFFFFFFFF and
                    type(run["start_s"]) in (float, int) and 0 <= run["start_s"] <= 3600 and
                    type(run["swap_chain"]) is str, f"invalid capture selector in pair {index}")
            if v16:
                ctx = run["context"]
                require(type(ctx) is dict and set(ctx) == {"mode","scene_sha256","load_binary_sha256","load_config_sha256"},
                        "incomplete run context")
                mode_pair = ("D0","D") if spec["contrast"] == "D0D" else tuple(spec["contrast"])
                require(ctx["mode"] == mode_pair[0 if side == "baseline" else 1], "mode mismatch")
                valid_hash = lambda h: type(h) is str and re.fullmatch(r"[a-f0-9]{64}",h) is not None
                require(valid_hash(ctx["scene_sha256"]), "missing reproducible scene/settings id")
                if spec["contrast"] == "D0D":
                    require(valid_hash(ctx["load_binary_sha256"]) and valid_hash(ctx["load_config_sha256"]), "missing controlled-load identity")
                else:
                    require(ctx["load_binary_sha256"] is None and ctx["load_config_sha256"] is None, "unexpected load in unloaded contrast")
                sample_context = (ctx["scene_sha256"],ctx["load_binary_sha256"],ctx["load_config_sha256"])
                require(expected_context in (None,sample_context), "scene or controlled load changed between measured runs")
                expected_context = sample_context
            try:
                raw = bounded_read(checked_path(manifest_path.parent, run["csv"]), MAX_CSV_BYTES)
                digest = hashlib.sha256(raw).digest()
                require(digest not in seen, "a capture cannot be reused as another repeat")
                seen.add(digest)
                results[side] = analyze(raw, application, run["pid"], swap_address(run["swap_chain"]),
                                        run["start_s"], duration)
                if v16 and results[side]["samples"] < 5000:
                    results[side]["low_0_1pct_fps"] = None  # need at least five slowest intervals
            except (OSError, InvalidBenchmark, csv.Error, UnicodeError) as error:
                # OS errors can include real file names. Do not copy them into the report.
                reason = str(error) if isinstance(error, InvalidBenchmark) else type(error).__name__
                raise InvalidBenchmark(f"pair {index}, {side}: {reason}") from None
        a, b = results["baseline"], results["adaptive"]
        results["delta_pct_adaptive_vs_baseline"] = {m: 100 * (b[m] / a[m] - 1) if b[m] is not None and a[m] is not None else None for m in METRICS}
        result_pairs.append(results)

    return {
        "schema": spec["schema"],
        **({"contrast":spec["contrast"],"controls":"operator-selected scene and load identity, not proof of equivalent in-game events; 0.1% Low requires >=5000 intervals in every run"} if v16 else {}),
        "kind": spec["kind"],
        "physical_validation": "not established by analyzer",
        "metric_source": "PresentMon v1 application Present() intervals, not display FPS",
        "tool_version_user_supplied": spec["tool_version"],
        "requested_duration_s": duration,
        "pairs": result_pairs,
        "median_paired_delta_pct": {
            metric: statistics.median(pair["delta_pct_adaptive_vs_baseline"][metric] for pair in result_pairs) if all(pair["delta_pct_adaptive_vs_baseline"][metric] is not None for pair in result_pairs) else None
            for metric in METRICS
        },
        "range_paired_delta_pct": {
            metric: [
                min(pair["delta_pct_adaptive_vs_baseline"][metric] for pair in result_pairs),
                max(pair["delta_pct_adaptive_vs_baseline"][metric] for pair in result_pairs)
            ] if all(pair["delta_pct_adaptive_vs_baseline"][metric] is not None for pair in result_pairs) else None
            for metric in METRICS
        },
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    args = parser.parse_args()
    try:
        result = compare(args.manifest)
    except (OSError, ValueError, csv.Error, RecursionError) as error:
        # Keep terminal output safe even for malformed local inputs.
        reason = str(error) if isinstance(error, InvalidBenchmark) else type(error).__name__
        parser.exit(2, f"invalid benchmark: {reason}\n")
    print(json.dumps(result, indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
