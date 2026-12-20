import os
from pathlib import Path
import tempfile
import unittest

from browser_cache_evidence import BLOCK_DATA_MAGIC, BLOCK_INDEX_MAGIC, inspect_closed_cache, move_owned_blockfile_cache


class BrowserCacheEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.temp = self.enterContext(tempfile.TemporaryDirectory())
        self.root = Path(self.temp)

    def write(self, name, magic):
        (self.root / name).write_bytes(magic.to_bytes(4, "little"))

    def test_requires_index_and_data_signature(self):
        self.write("index", BLOCK_INDEX_MAGIC)
        self.write("data_1", 42)
        self.assertEqual(inspect_closed_cache(self.root)["layout"], "unknown")
        self.write("data_1", BLOCK_DATA_MAGIC)
        self.assertEqual(inspect_closed_cache(self.root)["layout"], "chromium-blockfile-signature")
        (self.root / "0123456789abcdef_0").touch()
        self.assertEqual(inspect_closed_cache(self.root)["layout"], "mixed-signals")

    def test_does_not_follow_links(self):
        self.write("index", BLOCK_INDEX_MAGIC)
        self.write("other", BLOCK_DATA_MAGIC)
        os.link(self.root / "other", self.root / "data_1")
        self.assertEqual(inspect_closed_cache(self.root)["layout"], "unknown")

    def test_only_first_512_directory_entries(self):
        for i in range(520):
            (self.root / f"{i:016x}_0").touch()
        result = inspect_closed_cache(self.root)
        self.assertEqual(result["standaloneNames"], 512)
        self.assertTrue(result["inventoryCapped"])

    def test_missing_is_distinct(self):
        self.assertEqual(inspect_closed_cache(self.root / "none")["layout"], "incomplete")


    def test_move_is_confined_to_owned_http_cache(self):
        fixture = self.root / "NexoraV9Browser-generated"
        cache = fixture / "local" / "product" / "Default" / "Cache" / "Cache_Data"
        cache.mkdir(parents=True)
        nonce = "1" * 24
        (fixture / "fixture.txt").write_text(nonce, encoding="ascii")
        (cache / "index").write_bytes(BLOCK_INDEX_MAGIC.to_bytes(4, "little"))
        (cache / "data_0").write_bytes(BLOCK_DATA_MAGIC.to_bytes(4, "little"))
        neighbor = cache.parent / "other-owner-data"
        neighbor.write_text("unchanged", encoding="ascii")
        with self.assertRaises(ValueError):
            move_owned_blockfile_cache(fixture, cache, "2" * 24)
        with self.assertRaises(ValueError):
            move_owned_blockfile_cache(fixture, cache.parent, nonce)
        self.assertEqual(move_owned_blockfile_cache(fixture, cache, nonce), 2)
        self.assertFalse(cache.exists())
        self.assertEqual(neighbor.read_text(encoding="ascii"), "unchanged")
