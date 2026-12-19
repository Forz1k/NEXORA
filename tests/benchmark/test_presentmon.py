"""Synthetic fixture coverage for the offline user-facing benchmark CLI."""
import csv
import importlib.util
import io
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

CLI = Path(__file__).resolve().parents[2] / "setup" / "analyze_presentmon.py"
SPEC = importlib.util.spec_from_file_location("presentmon", CLI)
pm = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(pm)


def capture(pid=123, step_ms=20, frames=None, mix=True, truncate=False, drop_row=None, bad_timing=None):
    text = io.StringIO(newline="")
    writer = csv.writer(text)
    writer.writerow(["Application", "ProcessID", "SwapChainAddress",
                     "TimeInSeconds", "msBetweenPresents", "Dropped"])
    if frames is None:
        frames = int((29.2 if truncate else 34) * 1000 / step_ms)
    for i in range(frames + 1):
        if i == drop_row:
            continue
        if mix and i % 99 == 0:
            writer.writerow(["other.exe", pid + 1, "0x999", "0", "0", 0])
            writer.writerow(["game, fixture.exe", pid, "0xAAA", "0", "0", 0])
        writer.writerow(["game, fixture.exe", pid, "0xAB",
                         f"{i * step_ms / 1000:.7f}", 0 if i == 0 else
                         bad_timing if i == 500 and bad_timing else step_ms,
                         1 if i % 11 == 0 else 0])
    return text.getvalue().encode("utf-8-sig")


class BenchmarkTests(unittest.TestCase):
    def test_present_and_tail_definitions(self):
        result = pm.calculate([10] * 990 + [20] * 9 + [40])
        self.assertAlmostEqual(result["mean_fps"], 1000 / 10.12)
        self.assertAlmostEqual(result["low_1pct_fps"], 1000 / 22)
        self.assertEqual(result["low_0_1pct_fps"], 25)
        self.assertEqual((result["p95_frame_ms"], result["p99_frame_ms"]), (10, 10))

    def test_select_process_swapchain_and_full_intervals_includes_dropped(self):
        result = pm.analyze(capture(), "GAME, Fixture.exe", 123, 0xAB, 1, 30)
        self.assertEqual(result["samples"], 1500)
        self.assertEqual(result["sampled_seconds"], 30)
        self.assertEqual(result["mean_fps"], 50)

    def test_truncation_and_missing_present_rejected(self):
        for raw in (capture(truncate=True), capture(drop_row=99), capture(bad_timing="0"), capture(bad_timing="NaN")):
            with self.subTest():
                with self.assertRaises(pm.InvalidBenchmark):
                    pm.analyze(raw, "game, fixture.exe", 123, 0xAB, 1, 30)

    def test_wrong_schema_and_wrong_target_refused(self):
        raw = capture()
        with self.assertRaises(pm.InvalidBenchmark):
            pm.analyze(raw.replace(b"TimeInSeconds", b"CPUStartTime"), "game, fixture.exe", 123, 0xAB, 1, 30)
        with self.assertRaises(pm.InvalidBenchmark):
            pm.analyze(raw, "game, fixture.exe", 123, 0xBB, 1, 30)

    def test_cli_repeated_pairs_and_privacy(self):
        with tempfile.TemporaryDirectory() as temp:
            top = Path(temp)
            manifest = {
                "schema": 1, "kind": "synthetic", "tool_version": "fixture",
                "application": "game, fixture.exe", "scenario": "synthetic scenario", "duration_s": 30, "pairs": [],
            }
            for index, adaptive_ms in enumerate([10, 20, 40]):
                pair = {"order": "BA" if index == 1 else "AB"}
                for k, side in enumerate(["baseline", "adaptive"]):
                    pid = 123 + 2 * index + k
                    name = f"private-{pid}.csv"
                    (top / name).write_bytes(capture(pid=pid, step_ms=adaptive_ms if k else 20))
                    pair[side] = {"csv": name, "pid": pid, "swap_chain": "0xAB", "start_s": 1}
                manifest["pairs"].append(pair)
            path = top / "manifest.json"
            path.write_text(json.dumps(manifest), encoding="utf-8")

            def cli():
                return subprocess.run([sys.executable, CLI, path], capture_output=True, check=False)

            result = cli()
            self.assertEqual(result.returncode, 0, result.stderr)
            doc = json.loads(result.stdout)
            self.assertEqual(doc["kind"], "synthetic")
            self.assertEqual(doc["median_paired_delta_pct"]["mean_fps"], 0)
            self.assertEqual(doc["range_paired_delta_pct"]["mean_fps"], [-50, 100])
            for private in (b"private-", b"game, fixture", b"synthetic scenario"):
                self.assertNotIn(private, result.stdout)
            manifest["pairs"][1]["adaptive"] = manifest["pairs"][0]["adaptive"]
            path.write_text(json.dumps(manifest), encoding="utf-8")
            result = cli()
            self.assertEqual(result.returncode, 2)
            self.assertEqual(result.stdout, b"")
            self.assertIn(b"cannot be reused", result.stderr)
            self.assertNotIn(b"private-", result.stderr)

    def test_path_escape_no_disk_access(self):
        for invalid in ("../escape.csv", "..\\escape.csv", "C:\\escape.csv",
                        "\\\\server\\share\\escape.csv", "/escape.csv", "good.csv:secret.csv"):
            with self.subTest(invalid=invalid):
                with self.assertRaises(pm.InvalidBenchmark):
                    pm.checked_path(Path("/"), invalid)


if __name__ == "__main__":
    unittest.main()
