"""Run only on a GitHub-hosted Windows runner in newly created QA scratch."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time

from dataset import create


def run_scanner(binary, fixture, expected, source, cancel=False):
    args = [str(binary), str(fixture / "data"), str(expected["files"]),
            str(expected["logical_bytes"]), str(expected["expected_visited_including_subdirectories"])]
    if cancel:
        args.append("--cancel-after-first-batch")
    started = time.monotonic_ns()
    run = subprocess.run(args, check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                         timeout=90, text=True, encoding="utf-8")
    measured = json.loads(run.stdout)
    expected_scenario = "between-batch-cancel-and-close" if cancel else "cursor-only"
    if (measured.get("outcome"), measured.get("source"), measured.get("scenario")) != (
            "PASS", source, expected_scenario):
        raise ValueError(f"{expected_scenario}: invalid scanner outcome/source")
    if not cancel and any(measured.get(k) != expected[k] for k in ("files", "logical_bytes")):
        raise ValueError("scanner and dataset manifest differ")
    return {**measured, "child_wall_ns": time.monotonic_ns() - started}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", required=True, type=Path)
    parser.add_argument("--scratch", required=True, type=Path)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    if (sys.platform != "win32" or os.getenv("GITHUB_ACTIONS") != "true"
            or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted"):
        parser.error("this integration benchmark is for isolated hosted Windows only")
    if not re.fullmatch(r"[a-f0-9]{40}", args.commit) or not args.binary.is_file() or args.output.exists():
        parser.error("requires exact checked commit, prebuilt scanner and fresh output")
    args.scratch.mkdir(parents=False, exist_ok=False)
    report = {"schema": "nexora.scanner-hosted-benchmark.v11", "source": args.commit,
              "environment": "windows-hosted", "physicalAcceptance": False, "cases": [],
              "comparison": "NOT_RUN: no managed scanner with verified equal guarantees",
              "oneMillion": "NOT_RUN: hosted dataset budget",
              "coldCache": "NOT_RUN: fixture writes may warm the filesystem"}
    # Persist completed measurements even if a later gated case fails.
    try:
        for count in (10_000, 100_000):
            fixture = create(args.scratch, count, layout="nested")
            manifest = json.loads((fixture / "expected.json").read_text(encoding="utf-8"))
            row = {"manifest": manifest, "firstObserved": run_scanner(args.binary, fixture, manifest, args.commit)}
            report["cases"].append(row)
            row["repeat"] = run_scanner(args.binary, fixture, manifest, args.commit)
            row["cancellation"] = run_scanner(args.binary, fixture, manifest, args.commit, True)
        report["outcome"] = "PASS"
    except (ValueError, OSError, subprocess.SubprocessError) as error:
        report.update(outcome="FAILED", error=type(error).__name__)
        raise
    finally:
        args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
