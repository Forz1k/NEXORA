"""Inert input contracts: test only local Git metadata and dummy JSON receipts."""
import hashlib
import io
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest
from zipfile import ZipFile

entrypoint = Path(__file__).resolve().parents[2] / "setup" / "verify-qa-git-provenance.py"
code = runpy.run_path(str(entrypoint))


class QaGitProvenance(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        workspace = tempfile.TemporaryDirectory()
        cls.addClassCleanup(workspace.cleanup)
        cls.root = Path(workspace.name)
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        env.update(GIT_AUTHOR_NAME="Fixture", GIT_AUTHOR_EMAIL="fixture@example.invalid",
                   GIT_COMMITTER_NAME="Fixture", GIT_COMMITTER_EMAIL="fixture@example.invalid")

        def git(*args, content=None):
            return subprocess.check_output(["git", "-C", str(cls.root), *args], input=content, env=env).decode().strip()

        git("init", "--quiet", "--object-format=sha1")
        empty = git("mktree", content=b"")
        obj = git("hash-object", "-w", "--stdin", content=b"QA fixture\n")
        cls.tree = git("mktree", content=f"100644 blob {obj}\tdata.txt\n".encode())
        initial = git("commit-tree", empty, "-m", "seed")
        cls.base = git("commit-tree", cls.tree, "-p", initial, "-m", "base")
        cls.head = git("commit-tree", cls.tree, "-p", initial, "-m", "feature with identical content")
        cls.tested = git("commit-tree", cls.tree, "-p", cls.base, "-p", cls.head, "-m", "hosted")
        cls.wrong_tree = git("commit-tree", empty, "-p", cls.base, "-p", cls.head, "-m", "different tree")
        cls.reverse = git("commit-tree", cls.tree, "-p", cls.head, "-p", cls.base, "-m", "wrong parent order")
        cls.stacked_head = git("commit-tree", cls.tree, "-p", cls.base, "-m", "stacked feature")
        cls.stacked_tested = git("commit-tree", cls.tree, "-p", cls.base, "-p", cls.stacked_head, "-m", "hosted stacked")

    def setUp(self):
        self.artifact = self.root / "receipt.zip"
        self.receipt = dict(schemaVersion=2,sourceCommit=self.head,testedCommit=self.tested,
                            sourceTree=self.tree,testedTree=self.tree,environment="github-hosted-windows",
                            sourceRelationship="pr-merge-second-parent",sourceTreeVerifiedByCheckout=True,
                            treesEquivalent=True,physicalAcceptance=False)
        self.kw = dict(repo=self.root, artifact=self.artifact, base=self.base, source=self.head, tested=self.tested)

    def write(self, separate=None, receipt_text=None, omit=False):
        with ZipFile(self.artifact, "w") as archive:
            archive.writestr("source-identity.json", receipt_text or json.dumps(self.receipt))
            if not omit:
                archive.writestr("BUILD_PROVENANCE.json", json.dumps({"source": self.receipt if separate is None else separate,
                                                                     "physicalAcceptance": False}))
        self.kw["artifact_sha256"] = hashlib.sha256(self.artifact.read_bytes()).hexdigest()

    def check_rejected(self, reason):
        with self.assertRaisesRegex(code["InvalidEvidence"], reason):
            code["verify"](**self.kw)

    def test_exact_cli_reads_same_tree_without_claiming_physical(self):
        self.write()
        cmd = [sys.executable, str(entrypoint)]
        for k, v in self.kw.items():
            cmd += ["--" + k.replace("_", "-"), str(v)]
        proof = json.loads(subprocess.check_output(cmd))
        self.assertEqual("EXACT_HOSTED_TREE_VERIFIED", proof["status"])
        self.assertEqual([self.base,self.head], proof["testedParents"])
        self.assertFalse(proof["baseIsAncestorOfHead"])
        self.assertFalse(proof["physicalAcceptance"])
        self.assertFalse(proof["binaryStarted"])
        result = subprocess.run(cmd + ["--require-stacked"], capture_output=True)
        self.assertEqual(2, result.returncode)
        self.assertFalse(result.stdout)
        self.assertIn(b"not in the PR head ancestry", result.stderr)

    def test_explicit_stacked_contract(self):
        self.kw.update(source=self.stacked_head,tested=self.stacked_tested,require_stacked=True)
        self.receipt.update(sourceCommit=self.stacked_head,testedCommit=self.stacked_tested)
        self.write()
        self.assertTrue(code["verify"](**self.kw)["baseIsAncestorOfHead"])

    def test_size_changed_refused_during_digest(self):
        for data, length in [(b"one", 2), (b"", 1)]:
            with self.subTest(data=data, length=length):
                with self.assertRaisesRegex(code["InvalidEvidence"], "length changed"):
                    code["digest_exact"](io.BytesIO(data), length)

    def test_wrong_external_digest(self):
        self.write()
        self.kw["artifact_sha256"] = "1" * 64
        self.check_rejected("SHA-256 disagrees")

    def test_outdated_pinned_base(self):
        self.write()
        self.kw["base"] = self.head  # not a distinct, exact base
        self.check_rejected("three distinct")

    def test_stale_but_distinct_base(self):
        self.write()
        self.kw["base"] = self.stacked_head
        self.check_rejected("pinned base/head parents in order")

    def test_reverse_parent_order(self):
        self.kw["tested"] = self.reverse
        self.receipt["testedCommit"] = self.reverse
        self.write()
        self.check_rejected("pinned base/head parents in order")

    def test_merge_tree_mismatch(self):
        self.kw["tested"] = self.wrong_tree
        self.receipt["testedCommit"] = self.wrong_tree
        self.write()
        self.check_rejected("not identical")

    def test_disagreeing_receipts(self):
        self.write(separate=self.receipt | {"testedTree": "a" * 40})
        self.check_rejected("source receipts disagree")

    def test_unavailable_complete_provenance(self):
        self.write(omit=True)
        self.check_rejected("Expected one root receipt")

    def test_duplicate_json_key(self):
        self.write(receipt_text='{"x":0,"x":1}')
        self.check_rejected("Duplicate JSON receipt field")

    def test_claimed_physical_rejected(self):
        self.receipt["physicalAcceptance"] = True
        self.write()
        self.check_rejected("Required hosted Windows PR-merge provenance")


if __name__ == "__main__":
    unittest.main()
