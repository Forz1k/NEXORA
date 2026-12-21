"""Artificial raw captures check experimental V16 matching; no game is run."""
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from test_presentmon import capture, pm

class GamingV16(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name); self.p=self.root/'manifest.json'
        self.doc=dict(schema=2,kind='synthetic',tool_version='fixture',application='game, fixture.exe',
                      scenario='controlled',duration_s=30,contrast='D0D',pairs=[])
        for i in range(5):
            pair={'order':'BA' if i%2 else 'AB'}
            for j,(side,mode) in enumerate((('baseline','D0'),('adaptive','D'))):
                pid=100+2*i+j; name=f'{pid}.csv'
                (self.root/name).write_bytes(capture(pid=pid))
                pair[side]=dict(csv=name,pid=pid,swap_chain='0xAB',start_s=1,context=dict(mode=mode,
                    scene_sha256='1'*64,load_binary_sha256='2'*64,load_config_sha256='3'*64))
            self.doc['pairs'].append(pair)
    def run_doc(self):
        self.p.write_text(json.dumps(self.doc));return pm.compare(self.p)
    def test_correct_d0d_withheld_short_tail(self):
        report=self.run_doc()
        self.assertEqual(report['median_paired_delta_pct']['mean_fps'],0)
        self.assertIsNone(report['median_paired_delta_pct']['low_0_1pct_fps'])
        self.assertIsNone(report['pairs'][0]['adaptive']['low_0_1pct_fps'])
        self.assertEqual(report['physical_validation'],'not established by analyzer')
    def test_unequal_load_refused(self):
        self.doc['pairs'][2]['adaptive']['context']['load_config_sha256']='4'*64
        with self.assertRaisesRegex(pm.InvalidBenchmark,'controlled load changed'): self.run_doc()
    def test_mismatch_and_unmatched_d_refused(self):
        self.doc['contrast']='AD'
        with self.assertRaisesRegex(pm.InvalidBenchmark,'D requires'): self.run_doc()
    def test_empty_oversubmitted_short_out_of_order(self):
        p=self.doc['pairs']; last=p.pop()
        with self.assertRaisesRegex(pm.InvalidBenchmark,'at least five'): self.run_doc()
        p.append(last); p[1]['order']='AB'
        with self.assertRaisesRegex(pm.InvalidBenchmark,'counterbalanced'): self.run_doc()
    def test_no_load_and_wrong_mode_refused(self):
        d=self.doc['pairs'][0]['baseline']['context'];d['load_binary_sha256']=None
        with self.assertRaisesRegex(pm.InvalidBenchmark,'missing controlled'): self.run_doc()
        d['mode']='A'
        with self.assertRaisesRegex(pm.InvalidBenchmark,'mode mismatch'): self.run_doc()
