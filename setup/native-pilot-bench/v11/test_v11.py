"""Lightweight tests for the benchmark tooling, separate from actual native Windows QA."""
from collections import Counter
import hashlib
import json
from pathlib import Path
import tempfile
import unittest

from compare import metric, validate_leg
from corpus import fixture_groups, generate, serialized
from dataset import allowed_parent, create


class BenchmarkToolTests(unittest.TestCase):
    def test_exact_corpus_count_outcomes_sizes_and_hashes(self):
        with tempfile.TemporaryDirectory() as d:
            parent = Path(d) / "corpora"
            generate(parent)
            manifest = json.loads((parent / "manifest.json").read_text())["groups"]
            for key, rows in fixture_groups().items():
                group = manifest[key]
                self.assertEqual(len(rows), 384 if key == "mixed" else 64)
                self.assertEqual(sum(r[2] == "1" for r in rows), len(rows) // 2)
                self.assertEqual(hashlib.sha256(serialized(rows)).hexdigest(), group["sha256"])
                sizes = lambda status: Counter(len(r[4]) // 2 for r in rows if r[2] == status)
                self.assertEqual(sizes("0"), sizes("1"))
            with self.assertRaises(FileExistsError):
                generate(parent)

    def test_validation_requires_exact_identity_count_accepted_and_one_positive_integer(self):
        obj = {"schema": "nexora.native-pilot.leg.v1", "engine": "rust", "source": "a" * 40,
               "cases": 64, "accepted": 32, "repeats": 6, "elapsed_ns": [20]}
        def parse(data):
            return validate_leg(json.dumps(data), "rust", "a" * 40, {"case_count": 64, "expected_accepted": 32}, 6)
        self.assertEqual(parse(obj), 20)
        for k, v in (("engine", "RUST"), ("source", "0" * 40), ("accepted", 31),
                     ("cases", 65), ("elapsed_ns", [True]), ("elapsed_ns", [1, 2]), ("elapsed_ns", [0])):
            with self.subTest(k=k, v=v), self.assertRaises(ValueError):
                parse(dict(obj, **{k: v}))

    def test_quantiles_do_not_invent_p99_from_twenty_values(self):
        self.assertIsNone(metric([2, 4])["p95_nearest_rank"])
        self.assertEqual(metric([2, 4])["median"], 3)
        self.assertEqual(metric(range(1, 21))["p95_nearest_rank"], 19)
        self.assertIsNone(metric(range(1, 21))["p99_nearest_rank"])
        self.assertEqual(metric(range(1, 101))["p99_nearest_rank"], 99)

    def test_million_requires_opt_in_and_symlink_parent_is_rejected(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d)
            with self.assertRaises(ValueError):
                create(path, 1_000_000, "flat")
            self.assertEqual(list(path.iterdir()), [])
            (path / "private").mkdir()
            try:
                (path / "link").symlink_to(path / "private", target_is_directory=True)
            except OSError:
                self.skipTest("cannot construct link on test host")
            with self.assertRaises(ValueError):
                allowed_parent(path / "link")
            self.assertEqual(list((path / "private").iterdir()), [])


if __name__ == "__main__":
    unittest.main()
