import contextlib, csv, io, json, tempfile, unittest
from pathlib import Path
import verify_profile as v
class IndependentSourceOracle(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory();self.addCleanup(self.tmp.cleanup);self.p=Path(self.tmp.name)
        self.bins=[{'start':1000000+1000000*i,'end':2000000+1000000*i,'frames':50,'mean_ms':20.0} for i in range(4)]
        self.rows=[(1000000+i*20000,1000010+i*20000,0,1) for i in range(202)]
        self.journal={'quiet':True,'terminal_clear':1,'passed':True}
    def run_source(self):
        p=self.p
        with (p/'calls.csv').open('w',newline='') as f:
            w=csv.writer(f);w.writerow(['qpc_frequency',1000000]);w.writerow(['before','after','hr','foreground']);w.writerows(self.rows)
        (p/'bins-1.json').write_text(json.dumps({'hz':1000000,'bins':self.bins}))
        (p/'cycle-1.json').write_text(json.dumps(self.journal))
        with contextlib.redirect_stdout(io.StringIO()):v.main(p,p,1,p/'out')
    def test_exact(self):self.run_source();self.assertEqual(json.loads((self.p/'out').read_text())['direct_calls'],200)
    def test_contradictory_source(self):
        self.bins[1]['frames']=43
        with self.assertRaises(ValueError):self.run_source()
    def test_hidden_source(self):
        self.rows=[(*r[:3],0) if 9<n<40 else r for n,r in enumerate(self.rows)]
        with self.assertRaises(ValueError):self.run_source()
    def test_overlap(self):
        self.bins[2]['start']-=10000
        with self.assertRaises(ValueError):self.run_source()
    def test_did_not_clear(self):
        self.journal['terminal_clear']=0
        with self.assertRaises(ValueError):self.run_source()
if __name__=='__main__':unittest.main()
