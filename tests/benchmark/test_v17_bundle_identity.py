"""Inert negative controls for V17 packager. Never assemble or execute a candidate."""
from pathlib import Path
import hashlib, json, runpy, tempfile, unittest, warnings
from zipfile import ZipFile
P=runpy.run_path(str(Path(__file__).resolve().parents[2]/'setup'/'package-physical-qa-v17.py'))

class V17BundleIdentity(unittest.TestCase):
    def setUp(self):
        self.t=tempfile.TemporaryDirectory();self.addCleanup(self.t.cleanup)
        d=Path(self.t.name);prefix=d/'innocuous-source.txt';prefix.write_bytes(b'Not a V16 payload')
        self.d=d;self.z=d/'inert-hosted.zip'
        with ZipFile(self.z,'w') as archive:archive.writestr('fixture.txt','none')
        self.kw=dict(v16=prefix,artifact=self.z,artifact_hash=hashlib.sha256(self.z.read_bytes()).hexdigest(),
                     run='123',commit='a'*40,tree='b'*40,repo=d,output=d/'never-written.zip')
    def blocked(self,part,**change):
        with self.assertRaisesRegex(ValueError,part):P['kit'](**(self.kw|change))
        self.assertFalse(self.kw['output'].exists())
    def test_baseline_commit_is_not_v17(self):self.blocked('Invalid new',commit=P['OLD'])
    def test_baseline_tree_is_not_v17(self):self.blocked('Invalid new',tree=P['OLDTREE'])
    def test_no_short_source_id(self):self.blocked('Invalid new',commit='aa')
    def test_no_fake_run_id(self):self.blocked('Invalid new',run='not-a-run')
    def test_wrong_hosted_digest(self):self.blocked('Hosted artifact SHA mismatch',artifact_hash='1'*64)
    def test_wrong_immutable_package(self):self.blocked('Frozen V16',**{})
    def test_duplicate_source_metadata(self):
        with warnings.catch_warnings():
            warnings.simplefilter('ignore')
            with ZipFile(self.z,'w') as a:a.writestr('A/BUILD_PROVENANCE.json','one');a.writestr('B/BUILD_PROVENANCE.json','two')
        with ZipFile(self.z) as a:
            with self.assertRaisesRegex(ValueError,'unique'):P['uniquely'](a,'BUILD_PROVENANCE.json')
    def test_reject_absent_provenance(self):
        with ZipFile(self.z) as a:
            with self.assertRaisesRegex(ValueError,'unique'):P['uniquely'](a,'BUILD_PROVENANCE.json')
if __name__=='__main__':unittest.main()
