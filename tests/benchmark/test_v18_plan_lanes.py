import importlib.util
import io
from pathlib import Path
import unittest

P = Path(__file__).resolve().parents[2] / "setup/native-pilot-bench/v18/plan-lanes.py"
SPEC = importlib.util.spec_from_file_location("plan_lanes", P)
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)

def valid_rows():
    return b"".join(MODULE.ROW.pack(*( (0,0,0,0) if i % 4 == 0 else (1,i,99,64) ))
                    for i in range(520))

class PlanLanes(unittest.TestCase):
    def test_roundtrip_fixed_header_and_rows(self):
        rows = valid_rows()
        binary = MODULE.HEADER.pack(b"NXP18MAP", 100, 520, 390) + rows
        self.assertEqual(MODULE.frame(io.BytesIO(binary), 520), (100, rows))
        self.assertEqual(len(MODULE.verify(rows, 520, 100)), 64)

    def test_wrong_magic_truncation_or_frame_count(self):
        for blob in (
            MODULE.HEADER.pack(b"WRONGHDR", 100, 520, 390) + valid_rows(),
            MODULE.HEADER.pack(b"NXP18MAP", 100, 520, 390) + valid_rows()[:-1],
            MODULE.HEADER.pack(b"NXP18MAP", 100, 100001, 390),
        ):
            with self.assertRaises(ValueError):
                MODULE.frame(io.BytesIO(blob), 520)

    def test_reject_allocation_overclaim_duplicate_age_or_excluded(self):
        for i, record in [(0, (1, 2000, 98, 64)), (2, (1, 1, 99, 64)),
                          (3, (1, 3, 100, 64)), (5, (1, 5, 95, 128))]:
            rows = bytearray(valid_rows())
            MODULE.ROW.pack_into(rows, i * MODULE.ROW.size, *record)
            with self.assertRaises(ValueError):
                MODULE.verify(rows, 520, 100)

    def test_win_filetime_encodes_same_epoch_and_cutoff_units(self):
        stamp = MODULE.windows_file_time(123456700)
        self.assertEqual(stamp.dwHighDateTime << 32 | stamp.dwLowDateTime, 116444736001234567)
        for out_of_range in (-11644473600000000000, 2 ** 80):
            with self.assertRaises(ValueError):
                MODULE.windows_file_time(out_of_range)

    def test_resource_nulled_on_missing_or_decreasing_counter(self):
        before = {"peakWs": 100, "privateCommit": 80, "peakPrivateCommit": 90,
                  "cpu100ns": 10, "ioReadBytes": 40, "ioWriteBytes": None}
        after = {**before, "cpu100ns": 15, "ioReadBytes": 30, "ioWriteBytes": 12}
        repeated = MODULE.resource_report(after, before)
        self.assertEqual(repeated["cpuTime100ns"], 5)
        self.assertIsNone(repeated["ioReadTransferBytes"])
        self.assertIsNone(repeated["ioWriteTransferBytes"])
        self.assertEqual(repeated["processLifetimePeakWorkingSetBytes"], 100)
        fresh = MODULE.resource_report(after)
        self.assertEqual(fresh["cpuTime100ns"], 15)
        self.assertEqual(fresh["ioWriteTransferBytes"], 12)

class WireIntegration(unittest.TestCase):
    @staticmethod
    def owned(code, round_index=3, timeout=5):
        import sys
        return MODULE.Child([sys.executable, "-I", "-c", code], 520, 1, "B", round_index, timeout)

    def test_fragmented_reads_do_not_imply_end_of_frame(self):
        class Fragment(io.BytesIO):
            def read1(self, size): return super().read(min(5, size))
        rows = valid_rows()
        stats = {}
        self.assertEqual(MODULE.frame(Fragment(MODULE.HEADER.pack(b"NXP18MAP", 7, 520, 390) + rows),
                                     520, stats), (7, rows))
        self.assertEqual(stats, {"headerBytes": 24, "payloadBytes": 520 * 28})

    def test_partial_header_and_large_stderr_exit_with_evidence(self):
        code = ("import sys; sys.stderr.buffer.write(b'V18 owned plan failed: InvalidDataException/temp_root\\n'"
                "+ b'x'*200000); sys.stderr.buffer.flush(); sys.stdout.buffer.write(b'NXP'); sys.exit(7)")
        with self.assertRaises(MODULE.WorkerFault) as raised:
            with self.owned(code) as child:
                child.receive()
        r = raised.exception.receipt
        self.assertEqual((r["lane"], r["round"], r["request"], r["error"], r["headerBytes"],
                          r["exitBeforeCleanup"], r["finalExit"]), ("B",3,4,"eof_header",3,7,7))
        self.assertGreater(r["pid"],0)
        self.assertGreater(r["stderrBytes"], 200000)
        self.assertTrue(r["stderrTruncated"])
        self.assertIn("V18 owned plan failed: InvalidDataException/temp_root",r["stderr"])
        self.assertLess(len(str(r["stderr"])), 160)

    def test_timeout_keeps_observed_partial_bytes_and_separates_kill_from_crash(self):
        code = "import sys,time; sys.stdout.buffer.write(b'H'); sys.stdout.buffer.flush(); time.sleep(20)"
        with self.assertRaises(MODULE.WorkerFault) as raised:
            with self.owned(code, timeout=1.5) as child:
                child.receive()
        r = raised.exception.receipt
        self.assertEqual((r["error"],r["headerBytes"],r["exitBeforeCleanup"],r["processOutcome"]),
                         ("response_timeout",1,None,"still_running"))
        self.assertTrue(r["controllerKilled"])
        self.assertIsNotNone(r["finalExit"])

    def test_malformed_header_and_natural_eof_do_not_count_as_crashes(self):
        for code, fault, n in [("pass", "eof_header", 0),
                ("import sys; sys.stdout.buffer.write(b'x'*24)", "malformed_header", 24)]:
            with self.subTest(fault=fault), self.assertRaises(MODULE.WorkerFault) as raised:
                with self.owned(code) as child:
                    child.receive()
            self.assertEqual(raised.exception.receipt["error"],fault)
            self.assertEqual(raised.exception.receipt["headerBytes"],n)

    def test_preflight_valid_frame_with_nonzero_exit_is_not_a_pass(self):
        code = ("import sys,struct; sys.stdout.buffer.write(struct.pack('<8sQII',b'NXP18MAP',1,520,390)"
                "+ bytes(520*28)); sys.exit(4)")
        with self.assertRaises(MODULE.WorkerFault) as raised:
            with self.owned(code) as child:
                child.receive()
                child.finish()
        r = raised.exception.receipt
        self.assertEqual((r["error"],r["exitBeforeCleanup"],r["payloadBytes"]),("nonzero_exit",4,520*28))
