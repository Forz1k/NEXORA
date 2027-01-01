import unittest
from verify_v2 import analyse, HEADER
class V2OracleTests(unittest.TestCase):
 def setUp(self):
    f=self.f=1_000_000;o=50_000_000
    self.s={'header':HEADER,'frequency':f,
      'rows':[dict(Qpc=o+i*20000,Type='Application',FrameMs=20.,BusyMs=19.,WaitMs=1.,ToDisplayMs=3.,DisplayedMs=20.) for i in range(1100)],
      'focus':[dict(Tick=o+100000*i,Foreground=True) for i in range(220)]}
    self.c=[(o+i*20000+1700,o+i*20000+1850,0,1) for i in range(1100)]
 def runor(self):return analyse(self.s,self.c,self.f)[0]
 def test_genuine_contiguous_display(self):
    result=self.runor();self.assertAlmostEqual(result['displayed_fps'],50);self.assertIsNone(result['application_rendered_fps']);self.assertIsNone(result['render_latency'])
 def test_not_displayed_is_not_zero(self):
    for p in self.s['rows']:p['ToDisplayMs']=p['DisplayedMs']=None
    result=self.runor();self.assertIsNone(result['displayed_fps']);self.assertIsNone(result['cpu_start_to_display_median_ms'])
 def test_zero_latency_can_be_measured(self):
    for p in self.s['rows']:p['ToDisplayMs']=0.
    self.assertEqual(self.runor()['cpu_start_to_display_median_ms'],0.)
 def test_missing_display_gap_breaks_cadence(self):
    self.s['rows'][300].update(DisplayedMs=None,ToDisplayMs=None);self.assertIsNone(self.runor()['displayed_fps'])
 def test_na_mismatch_rejected(self):
    self.s['rows'][77]['DisplayedMs']=None
    with self.assertRaisesRegex(ValueError,'status'):self.runor()
 def test_bad_source_cadence(self):
    self.c=self.c[::2]
    with self.assertRaisesRegex(ValueError,'diverge'):self.runor()
 def test_focus_unknown_worker(self):
    self.c[200]=(*self.c[200][:3],0)
    with self.assertRaisesRegex(ValueError,'foreground'):self.runor()
 def test_wrong_schema(self):
    self.s['header']=HEADER.replace('DisplayLatency','MsUntilDisplayed')
    with self.assertRaisesRegex(ValueError,'schema'):self.runor()
if __name__=='__main__':unittest.main()
