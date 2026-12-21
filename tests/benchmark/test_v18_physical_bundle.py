"""Validate disjoint physical-preparation scopes with inert, non-executable receipts."""

import hashlib
import json
from pathlib import Path
import runpy
import tempfile
import unittest
from zipfile import ZipFile

PACKAGE = runpy.run_path(str(Path(__file__).resolve().parents[2] / "setup" / "package-physical-qa-v18.py"))


class V18PhysicalBundle(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.archive = self.root / "receipt.zip"
        self.source = "a" * 40
        self.tree = "b" * 40
        self.proof = dict(schema="nexora.scanner-four-lanes.v18", status="PASS", sourceCommit=self.source,
                          tree=self.tree, physicalAcceptance=False, data=[])
        orders = ["ABCD", "BCDA", "CDAB", "DABC"] * 2
        for i, order in enumerate(orders, 1):
            for lane in order:
                self.proof["data"].append(dict(lane=lane, round=i, order=order, count=520, payloadBytes=14560,
                                               scanNs=42, requestToCompleteFrameNs=50, verifyNs=5, planSha256="c" * 64))

    def write(self):
        raw = json.dumps(self.proof).encode()
        with ZipFile(self.archive, "w") as archive:
            archive.writestr("native-scanner-four-lanes-v18.json", raw)
        return hashlib.sha256(self.archive.read_bytes()).hexdigest(), raw

    def run_extended(self, expected, source=None):
        return PACKAGE["extended_receipt"](self.archive, expected, source or self.source, self.tree)

    def test_only_exact_frozen_runtime_version_markers_allow_dot_leaf(self):
        required = PACKAGE["RUNTIME_VERSION_MARKERS"]
        self.assertEqual(len(required), 2)
        for marker in required:
            self.assertTrue(PACKAGE["valid_name"](marker))
            self.assertIn(marker, PACKAGE["RUNTIME_REQUIRED"])
            self.assertFalse(PACKAGE["valid_name"](marker.replace("10.0.15", "10.0.16")))
        for invalid in ("runtime/.version", "app-local/.version", "../.version"):
            self.assertFalse(PACKAGE["valid_name"](invalid))

    def test_extended_absent_remains_optional(self):
        self.assertIsNone(PACKAGE["extended_receipt"](None, None, self.source, self.tree))

    def test_extended_closed_completed_evidence(self):
        expected, raw = self.write()
        self.assertEqual(raw, self.run_extended(expected))

    def test_extended_untrusted_digest(self):
        self.write()
        with self.assertRaisesRegex(ValueError, "digest mismatch"):
            self.run_extended("1" * 64)

    def test_extended_other_commit(self):
        expected, _ = self.write()
        with self.assertRaisesRegex(ValueError, "receipt unavailable"):
            self.run_extended(expected, "1" * 40)

    def test_partial_extended_evidence(self):
        self.proof["data"].pop()
        expected, _ = self.write()
        with self.assertRaisesRegex(ValueError, "Incomplete hosted"):
            self.run_extended(expected)

    def test_extended_wrong_order_rejected(self):
        self.proof["data"][3]["lane"] = "C"
        expected, _ = self.write()
        with self.assertRaisesRegex(ValueError, "order is invalid"):
            self.run_extended(expected)

    def test_differing_normalized_plans(self):
        self.proof["data"][3]["planSha256"] = "f" * 64
        expected, _ = self.write()
        with self.assertRaisesRegex(ValueError, "plans disagree"):
            self.run_extended(expected)

    def test_no_mislabelled_physical_result(self):
        self.proof["physicalAcceptance"] = True
        expected, _ = self.write()
        with self.assertRaisesRegex(ValueError, "receipt unavailable"):
            self.run_extended(expected)

    def test_absent_optional_app_local_scope(self):
        self.write()
        with ZipFile(self.archive) as archive:
            self.assertEqual("BLOCKED_PAYLOAD_NOT_INCLUDED",
                             PACKAGE["read_app_local"](archive, self.source, self.tree, None, {}))

    def test_app_local_payload_without_matching_proof(self):
        with ZipFile(self.archive, "w") as archive:
            archive.writestr("app-local-studio-v18/receipt.txt", "no hosted proof")
        with ZipFile(self.archive) as archive:
            with self.assertRaisesRegex(ValueError, "Expected one root receipt"):
                PACKAGE["read_app_local"](archive, self.source, self.tree, None, {})

    def test_immutable_v17_never_becomes_a_new_candidate(self):
        output = self.root / "should-not-exist.zip"
        with self.assertRaisesRegex(ValueError, "Invalid new build"):
            PACKAGE["kit"](self.root, self.archive, self.archive, "c" * 64, 10, 11, "d" * 40,
                          PACKAGE["V17_HEAD"], "d" * 40, None, None, output)
        self.assertFalse(output.exists())


if __name__ == "__main__":
    unittest.main()
