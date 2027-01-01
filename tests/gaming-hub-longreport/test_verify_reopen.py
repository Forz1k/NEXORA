import csv,json,tempfile,unittest
from pathlib import Path
import verify_reopen as v
class IndependentReopenOracle(unittest.TestCase):
    def setUp(self):
        self.t=tempfile.TemporaryDirectory();self.addCleanup(self.t.cleanup);self.p=Path(self.t.name)
        self.tot={'Frames':600,'Excluded':2,'CoveredSeconds':10.0,'AveragePresentFps':60.0,'Low1PresentFps':35,'Low01PresentFps':None,'MaxWindowPresentFps':65,'CompletedWindows':9}
        self.s={'session':'x','stop':'ForegroundLost','frames':600,'excluded':2,'covered_seconds':10.0,'mean_present_fps':60.0,'low_1_present_fps':35,'low_01_present_fps':None,'peak_meter_fps':65,'meter_windows':9}
        self.direct=594;self.low01=''
    def write(self):
        def w(n,x):(self.p/n).write_text(json.dumps(x))
        w('GamingHub-e10-cycle-1.json',{'passed':True,'quiet':True,'source':'foreground-ended','totals':self.tot})
        w('GamingHub-E11-long-report.json',{'schema':3,'sessions':[{'Id':'x'}],'measured_windows':[],'profile_frames':[self.s]})
        w('GamingHub-E11-long-reopen.json',dict.fromkeys(['fresh_store_equal','cleared','ui_user_capture_disabled','real_session_ended'],True))
        w('GamingHub-e10-direct-1.json',{'sampled_bins':9,'direct_calls':self.direct})
        with (self.p/'GamingHub-E11-long-report.csv').open('w',newline='') as f:
            w=csv.writer(f);w.writerow(['profile_stop','measured_present_fps','profile_frames','profile_mean_present_fps','profile_low_1','profile_low_01']);w.writerow(['ForegroundLost','',600,60.0,35,self.low01])
    def test_exact(self):self.write();v.check(self.p)
    def test_cross_session(self):
        self.s['session']='other';self.write()
        with self.assertRaises(ValueError):v.check(self.p)
    def test_zero_placeholder(self):
        self.low01='0';self.write()
        with self.assertRaises(ValueError):v.check(self.p)
    def test_no_independent_target(self):
        self.direct=0;self.write()
        with self.assertRaises(ValueError):v.check(self.p)
if __name__=='__main__':unittest.main()
