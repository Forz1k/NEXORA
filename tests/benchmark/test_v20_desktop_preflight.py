"""Integrity checks only. All ZIP payloads here are inert strings, never Windows executables."""
import hashlib
import pathlib
import shutil
import subprocess
import tempfile
import unittest
from zipfile import ZipFile

ROOT = pathlib.Path(__file__).resolve().parents[2]
RUNNER = ROOT / "setup/physical-v20/Start-NexoraV20DesktopQA.ps1"
PS = shutil.which("pwsh")
SOURCE = "1" * 40
TREE = "2" * 40
FIXED = {
    "app-local/Nexora.exe", "app-local/Nexora.dll", "app-local/Nexora.Core.dll",
    "app-local/Nexora.deps.json", "app-local/Nexora.runtimeconfig.json",
    "app-local/nexora-app-local.sha256", "app-local/hostfxr.dll", "app-local/hostpolicy.dll",
    "app-local/coreclr.dll", "app-local/PresentationFramework.dll",
    "app-local/native-runtime/nexora-host.exe", "app-local/native-pilot/nexora_native_ffi.dll",
    "fixtures/nexora-test-pattern.mp4", "fixtures/nexora-test-still.png",
    "fixtures/SYNTHETIC_MEDIA.json", "BUILD_PROVENANCE.json",
}


def sha(data):
    return hashlib.sha256(data).hexdigest()


@unittest.skipUnless(PS, "requires a portable PowerShell for inert staging checks")
class V20DesktopPreflight(unittest.TestCase):
    def exercise(self, mutation=None):
        members = {name: b"inert fixture only" for name in FIXED}
        members.update({"BUILD_SOURCE.txt": SOURCE.encode(), "BUILD_TREE.txt": TREE.encode(),
                        "RUNNER_EDITION.txt": (b"19" if mutation == "edition" else b"20")})
        manifest = "".join(f"{sha(data)}  {name}\n" for name, data in sorted(members.items())).encode()
        with tempfile.TemporaryDirectory() as work:
            archive = pathlib.Path(work) / "V20 кириллица fixture space.zip"
            if mutation == "dependency":
                members["app-local/Nexora.Core.dll"] += b" changed"
            if mutation == "missing":
                del members["app-local/native-runtime/nexora-host.exe"]
            if mutation == "unexpected":
                members["app-local/unexpected.txt"] = b"unlisted"
            with ZipFile(archive, "x") as z:
                for name, data in members.items():
                    z.writestr(name, data)
                z.writestr("SHA256SUMS.txt", manifest)
            outer = "f"*64 if mutation == "zip" else sha(archive.read_bytes())
            commit = "3"*40 if mutation == "commit" else SOURCE
            tree = "4"*40 if mutation == "tree" else TREE
            flags = ["-ConfirmOwnSurfaceCapture"] if mutation == "capture_without_stage" else []
            result = subprocess.run([PS,"-NoLogo","-NoProfile","-NonInteractive","-File",str(RUNNER),
                                     "-ProgramsZip",str(archive),"-ExpectedZipSha256",outer,
                                     "-ExpectedZipBytes",str(archive.stat().st_size),"-ExpectedManifestSha256",sha(manifest),
                                     "-ExpectedCommit",commit,"-ExpectedTree",tree,*flags], text=True,
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
        if mutation is None:
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn('"status":"VERIFIED_NOT_STARTED"', result.stdout)
            self.assertIn('"binaryStarted":false', result.stdout)
            self.assertIn('"runId":null', result.stdout)
            self.assertIn('"physicalAcceptance":false', result.stdout)
            self.assertIn('"schema":"nexora.physical.v20.desktop-preflight"',result.stdout)
        else:
            self.assertNotEqual(result.returncode, 0, result.stdout)
            self.assertNotIn("VERIFIED_NOT_STARTED", result.stdout)

    def test_exact(self): self.exercise()
    def test_wrong_zip(self): self.exercise("zip")
    def test_wrong_source(self): self.exercise("commit")
    def test_changed_dll(self): self.exercise("dependency")
    def test_unlisted_file(self): self.exercise("unexpected")
    def test_wrong_tree(self): self.exercise("tree")
    def test_v19_edition_cannot_be_substituted(self): self.exercise("edition")
    def test_missing_host(self): self.exercise("missing")
    def test_capture_marker_without_staging_rejected(self): self.exercise("capture_without_stage")


if __name__ == "__main__":
    unittest.main()
