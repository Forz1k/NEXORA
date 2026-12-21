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
