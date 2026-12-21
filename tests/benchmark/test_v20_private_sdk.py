"""Pin exact hosted binary build provenance while honoring repo latestPatch."""
import pathlib
import runpy
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
allowed = runpy.run_path(str(ROOT / "setup/package-app-local-v19.py"))["allowed_stable_sdk"]


class AllowedStableSdk(unittest.TestCase):
    def test_exact_or_latest_patch_same_band(self):
        pin = {"version": "10.0.404", "rollForward": "latestPatch", "allowPrerelease": False}
        self.assertTrue(allowed(pin, "10.0.404"))
        self.assertTrue(allowed(pin, "10.0.405"))
        self.assertTrue(allowed(pin, "10.0.499"))

    def test_reject_downgrades_preview_wrong_feature_band_or_unknown_policy(self):
        pin = {"version": "10.0.404", "rollForward": "latestPatch"}
        for version in ("10.0.403", "10.0.500", "10.1.405", "11.0.405",
                        "10.0.405-preview.1", "10.0.004", "010.0.405", None):
            with self.subTest(version=version):
                self.assertFalse(allowed(pin, version))
        for mode in ("disable", "feature", "latestMajor", None):
            self.assertFalse(allowed({**pin, "rollForward": mode}, "10.0.405"))
