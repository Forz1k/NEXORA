"""Inert packaging fixtures, deliberately not Windows executables or physical results."""
import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
CLI=Path(__file__).resolve().parents[2]/'setup'/'package-physical-qa-v16.py'
spec=importlib.util.spec_from_file_location('v16pack',CLI)
pack=importlib.util.module_from_spec(spec);spec.loader.exec_module(pack)

class Candidate(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup);self.logs=Path(self.temp.name)
        self.commit='5'*40;self.tree='7'*40
        self.pr=dict(source=dict(sourceCommit=self.commit,sourceTree=self.tree,sourceTreeVerifiedByCheckout=True,treesEquivalent=True),files=[],physicalAcceptance=False)
        self.proof=dict(ownerHardware=False,compiledCommit=self.commit,test='success',target='x86_64-pc-windows-msvc')
        for name in pack.STUDIO:
            path='managed-wpf-probe/'+name;data=b'NOT EXECUTABLE, SYNTHETIC PACKAGE TEST '+self.commit.encode()+name.encode()
            f=self.logs/'native-pilot-binaries'/path;f.parent.mkdir(exist_ok=True,parents=True);f.write_bytes(data)
            self.pr['files'].append(dict(path=path,bytes=len(data),sha256=pack.sha(data)))
            key={'Nexora.dll':'studioSha256','native-runtime/nexora-host.exe':'hostSha256','native-pilot/nexora_native_ffi.dll':'nativeSha256'}.get(name)
            if key:self.proof[key]=pack.sha(data)
        lab=bytearray(100);lab[:2]=b'MZ';lab[60:64]=(64).to_bytes(4,'little');lab[64:70]=b'PE\0\0\x64\x86'
        (self.logs/'native-pilot-binaries'/'nexora-cleanup-owned-qa.exe').write_bytes(lab)
        self.pr['files'].append(dict(path='nexora-cleanup-owned-qa.exe',bytes=len(lab),sha256=pack.sha(lab)))
        self.flush()
    def flush(self):
        (self.logs/'BUILD_PROVENANCE.json').write_text(json.dumps(self.pr))
        (self.logs/'native-pilot-proof.json').write_text(json.dumps(self.proof))
    def check(self):return pack.checked_payload(self.logs,self.commit,self.tree)
    def test_build_candidate_only_is_not_physical(self):
        payload=self.check();pins=json.loads(payload['BUILD_IDENTITY.json'])
        self.assertEqual(pins['physicalStatus'],'NOT_RUN');self.assertEqual(pins['baselineInner'],pack.INNER)
    def test_changed_binary_missing_dep_duplicate_refused(self):
        binary=self.logs/'native-pilot-binaries'/'managed-wpf-probe/Nexora.dll';data=binary.read_bytes()
        binary.write_bytes(data+b'x')
        with self.assertRaisesRegex(ValueError,'match provenance'):self.check()
        binary.write_bytes(data);d=self.pr['files'].pop(0);self.flush()
        with self.assertRaisesRegex(ValueError,'Missing'):self.check()
        self.pr['files'].extend([d,d]);self.flush()
        with self.assertRaisesRegex(ValueError,'duplicate'):self.check()
    def test_wrong_commit_tree_stale_v15_rejected(self):
        for c,t in [(self.tree,self.tree),(self.commit,self.commit),(pack.V15,self.tree)]:
            with self.assertRaises(ValueError):pack.checked_payload(self.logs,c,t)
    def test_smoke_proof_can_never_be_relabelled(self):
        self.proof['hostSha256']='0'*64;self.flush()
        with self.assertRaisesRegex(ValueError,'hosted pilot'):self.check()
