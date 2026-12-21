"""Portable manifest contract; no native binary or owner profile is run."""

import hashlib
import pathlib
import runpy
import tempfile
import unittest

SCOPE = runpy.run_path(str(pathlib.Path(__file__).resolve().parents[2] /
                           "setup/native-pilot-bench/v18_app_local_manifest.py"))


class ManifestTests(unittest.TestCase):
    def setUp(self):
        owned = tempfile.TemporaryDirectory()
        self.addCleanup(owned.cleanup)
        self.root = pathlib.Path(owned.name)
        for file in SCOPE["REQUIRED"] | SCOPE["LEGACY"]:
            self.write(file, b"fixture only\n")

    def write(self, name, data):
        file = self.root / name
        file.parent.mkdir(exist_ok=True, parents=True)
        file.write_bytes(data)
        return file

    def test_hash_paths_and_reverify_own_exclusions(self):
        digest = hashlib.sha256(b"fixture only\n").hexdigest().encode()
        before = SCOPE["make"](self.root)
        self.assertIn(digest + b"  coreclr.dll\n", before)
        self.assertNotIn(b"Nexora.dll", before)
        self.write(SCOPE["MANIFEST"], before)
        self.write("Nexora.dll", b"second trusted launch bytes; separately verified")
        self.assertEqual(SCOPE["make"](self.root), before)
        lines = before.decode().splitlines()[1:]
        names = [line.split("  ", 1)[1] for line in lines]
        self.assertEqual(names, sorted(names))

    def test_missing_critical_leaf(self):
        (self.root / "hostfxr.dll").unlink()
        with self.assertRaisesRegex(ValueError, "missing"):
            SCOPE["make"](self.root)

    def test_changes_are_visible_to_outer_verifier(self):
        before = SCOPE["make"](self.root)
        self.write("coreclr.dll", b"fixture drift")
        self.assertNotEqual(SCOPE["make"](self.root), before)
        self.write("extra-native.dll", b"fixture file")
        self.assertIn(b"extra-native.dll\n", SCOPE["make"](self.root))

    def test_link_refused(self):
        try:
            (self.root / "link.dll").symlink_to(self.root / "coreclr.dll")
        except OSError:
            self.skipTest("Owned symlinks unsupported by current test privileges")
        with self.assertRaisesRegex(ValueError, "ordinary"):
            SCOPE["make"](self.root)

    def test_empty_directory_and_case_collision(self):
        directory = self.root / "own-empty"
        directory.mkdir()
        with self.assertRaisesRegex(ValueError, "empty"):
            SCOPE["make"](self.root)
        directory.rmdir()
        if (self.root / "CORECLR.DLL").exists():
            self.skipTest("Case-insensitive filesystem reconciles test paths")
        self.write("CORECLR.DLL", b"conflicting fixture")
        with self.assertRaisesRegex(ValueError, "conflicting"):
            SCOPE["make"](self.root)


if __name__ == "__main__":
    unittest.main()
