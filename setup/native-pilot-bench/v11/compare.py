"""Compare exact-source Release validator binaries over V11's synthetic corpus."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import platform
import re
import statistics
import subprocess
import tempfile
import time

from corpus import fixture_groups, serialized

BOUND = 32 * 1024 * 1024


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def validate_leg(raw, engine, source, group, repeats):
    obj = json.loads(raw)
    expected = {"schema": "nexora.native-pilot.leg.v1", "engine": engine,
                "source": source, "cases": group["case_count"],
                "accepted": group["expected_accepted"], "repeats": repeats}
    if not isinstance(obj, dict) or any(type(obj.get(k)) is not type(v) or obj.get(k) != v for k, v in expected.items()):
        raise ValueError("parity/identity/count contract mismatch")
    ns = obj.get("elapsed_ns")
    if not isinstance(ns, list) or len(ns) != 1 or type(ns[0]) is not int or ns[0] <= 0:
        raise ValueError("leg did not provide one positive integer timing")
    return ns[0]


def metric(values):
    if not values:
        return None
    ranked = sorted(values)
    quantile = lambda q: ranked[math.ceil(q * len(ranked)) - 1]
    return {"fresh_processes": len(values), "minimum": ranked[0], "median": statistics.median(ranked),
            "p95_nearest_rank": quantile(.95) if len(values) >= 20 else None,
            "p99_nearest_rank": quantile(.99) if len(values) >= 100 else None,
            "maximum": ranked[-1]}


def one_leg(command, path, repeats, timeout):
    started = time.monotonic_ns()
    # Disk-backed outputs and a finite process deadline; exact trusted local build only.
    with tempfile.TemporaryFile() as stdout, tempfile.TemporaryFile() as stderr:
        proc = subprocess.run([*command, os.fspath(path), str(repeats), "1"],
                              stdout=stdout, stderr=stderr, timeout=timeout)
        ended = time.monotonic_ns()
        stdout.seek(0)
        if proc.returncode:
            stderr.seek(0)
            raise ValueError(f"{command[0]} returned {proc.returncode}: {stderr.read(2048).decode('utf-8','replace')}")
        raw = stdout.read(BOUND + 1)
        if len(raw) > BOUND:
            raise ValueError("child output exceeds limit")
    return raw, ended - started


def run(args, evidence):
    paths = {"dotnet": args.dotnet, "managed": args.managed, "rust": args.rust}
    managed_core = args.managed.parent / "Nexora.Core.dll"
    if not managed_core.is_file():
        raise ValueError("exact managed validator dependency is absent")
    paths["managed_core"] = managed_core
    if args.optimized_managed:
        paths["optimized_managed"] = args.optimized_managed
        paths["optimized_core"] = args.optimized_managed.parent / "Nexora.Core.dll"
    if args.rust_thin:
        paths["rust_thin"] = args.rust_thin
    if args.native_aot:
        paths["native_aot"] = args.native_aot
    if args.rust_fat:
        paths["rust_fat"] = args.rust_fat
    if args.ffi_library:
        paths["ffi_library"] = args.ffi_library.resolve(strict=True)
    commands = {
        "csharp": ([os.fspath(args.dotnet), os.fspath(args.managed)], "csharp"),
        "rust": ([os.fspath(args.rust)], "rust"),
    }
    for key, path, engine in [("csharp_optimized", args.optimized_managed, "csharp"),
                              ("csharp_native_aot", args.native_aot, "csharp"),
                              ("rust_thin", args.rust_thin, "rust"), ("rust_fat", args.rust_fat, "rust")]:
        if path:
            prefix = [os.fspath(args.dotnet)] if key == "csharp_optimized" else []
            commands[key] = ([*prefix, os.fspath(path)], engine)
    evidence["binary_sha256"] = {key: digest(path) for key, path in paths.items()}
    if args.ffi_library:
        commands["rust_ffi_from_csharp"] = (
            [os.fspath(args.dotnet), os.fspath(args.managed), "--ffi",
             os.fspath(paths["ffi_library"]), evidence["binary_sha256"]["ffi_library"]],
            "rust_ffi_from_csharp")
    manifest = json.loads((args.corpus / "manifest.json").read_text(encoding="utf-8"))
    groups = manifest["groups"]
    if manifest["schema"] != "nexora.synthetic-parity.v11" or set(groups) != set(fixture_groups()):
        raise ValueError("unexpected corpus groups")
    evidence["fixture_manifest_sha256"] = digest(args.corpus / "manifest.json")
    evidence["groups"] = {}
    for group_name in args.groups:
        group = groups[group_name]
        rows = fixture_groups()[group_name]
        if (group["filename"], group["case_count"], group["expected_accepted"]) != (
            group_name + ".tsv", len(rows), sum(r[2] == "1" for r in rows)
        ):
            raise ValueError("fixture manifest count or path mismatch")
        path = args.corpus / f"{group_name}.tsv"
        if digest(path) != group["sha256"]:
            raise ValueError("fixture content hash mismatch")
        if hashlib.sha256(serialized(rows)).hexdigest() != group["sha256"]:
            raise ValueError("fixture content differs from deterministic generator")
        result = evidence["groups"][group_name] = {"fixture": group, "observations": []}
        order = list(commands)
        for trial in range(args.trials):
            # Cycle start position and direction. Exactly alternates AB/BA for two variants.
            n = len(order)
            start = (trial // 2) % n
            rotated = order[start:] + order[:start]
            if trial % 2:
                rotated.reverse()
            for position, variant in enumerate(rotated):
                command, engine = commands[variant]
                raw, total_ns = one_leg(command, path, args.repeats, args.timeout)
                batch_ns = validate_leg(raw, engine, args.commit, group, args.repeats)
                result["observations"].append({"trial": trial + 1, "position": position + 1, "variant": variant,
                                               "elapsed_ns": batch_ns, "process_wall_including_validation_and_warmup_ns": total_ns,
                                               "ns_per_case": batch_ns / (args.repeats * group["case_count"])})
        result["summaries"] = {
            k: metric([r["ns_per_case"] for r in result["observations"] if r["variant"] == k]) for k in commands
        }
        if digest(path) != group["sha256"]:
            raise ValueError("fixture changed during test")
    if any(digest(path) != evidence["binary_sha256"][k] for k, path in paths.items()):
        raise ValueError("a validator input changed during test")
    if digest(args.corpus / "manifest.json") != evidence["fixture_manifest_sha256"]:
        raise ValueError("fixture manifest changed during test")
    return commands


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    for name in ("dotnet", "managed", "rust", "corpus", "output"):
        cli.add_argument("--" + name, type=Path, required=True)
    for name in ("optimized-managed", "native-aot", "rust-thin", "rust-fat", "ffi-library"):
        cli.add_argument("--" + name, type=Path)
    cli.add_argument("--commit", required=True, help="exact source commit embedded in each binary")
    cli.add_argument("--environment", required=True, choices=["linux-cloud", "windows-hosted", "windows-physical"])
    cli.add_argument("--trials", default=20, type=int, help="fresh processes for each variant and corpus group")
    cli.add_argument("--repeats", default=128, type=int)
    cli.add_argument("--timeout", default=20, type=int)
    cli.add_argument("--groups", nargs="+", choices=list(fixture_groups()), default=list(fixture_groups()))
    args = cli.parse_args()
    if not re.fullmatch(r"[a-f0-9]{40}", args.commit) or not 2 <= args.trials <= 128 or args.trials % 2 or not 1 <= args.repeats <= 16384 or not 1 <= args.timeout <= 120:
        cli.error("requires exact SHA, 2–128 even trials, 1–16384 repeats and 1–120 second deadline")
    if len(set(args.groups)) != len(args.groups):
        cli.error("choose each corpus group at most once")
    if platform.system() != ("Linux" if args.environment == "linux-cloud" else "Windows"):
        cli.error("declared environment and detected platform differ")
    record = {"schema": "nexora.native-validator-benchmark.v11", "source_commit": args.commit,
              "environment_declared_by_operator": args.environment, "platform": platform.platform(),
              "processor_description": platform.processor(),
              "scope": ("in-memory validators plus an isolated actual FFI validation leg; no scanner, IPC or whole-app conclusion"
                        if args.ffi_library else "in-memory validators; no scanner, no IPC/FFI and no whole-app performance conclusion"),
              "timer": "one timed batch per fresh process; ns per case is averaged, not per-request latency",
              "quantiles": "ordinary median; p95/p99 nearest rank only at n>=20 / n>=100 respectively",
              "trials": args.trials, "repeats_per_trial": args.repeats, "outcome": "FAILED"}
    with args.output.open("x", encoding="utf-8") as f:
        try:
            commands = run(args, record)
            record["variants"] = {k: "MEASURED" if k in commands else "NOT_RUN" for k in
                                  ("csharp", "rust", "csharp_optimized", "csharp_native_aot", "rust_thin", "rust_fat", "rust_ffi_from_csharp")}
            record["outcome"] = "PASS"
        except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as e:
            record["error"] = str(e)
        json.dump(record, f, indent=2)
        f.write("\n")
    if record["outcome"] != "PASS":
        raise SystemExit(record["error"])


if __name__ == "__main__":
    main()
