"""Offline fabricated fixtures only. No target, capture or hardware access."""
from pathlib import Path
import copy
import hashlib
import json
import math
import statistics
import sys
import tempfile
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'setup'))
import gaming_hub_ab as subject

class Evidence(unittest.TestCase):
    def fabric(self,blocks=5):
        d=tempfile.TemporaryDirectory();self.addCleanup(d.cleanup);root=Path(d.name)
        s=subject.plan(71,blocks,30);s.update(kind='synthetic_fixture',game_exe='Synthetic.exe',candidate_commit='f'*40)
        for k in s['controls']:
            if s['controls'][k] is None:s['controls'][k]=hashlib.sha256(k.encode()).hexdigest()
        c=subject.digest(json.dumps(s['controls'],sort_keys=True,separators=(',',':')).encode('ascii'))
        epoch=1800000000000
        for i,r in enumerate(s['runs']):
            e=epoch+40000*i;pid=1000+i;born=(e-10000+11644473600000)*10000
            r.update(pid=pid,creation_start_filetime=born,creation_end_filetime=born,swap_chain='0x101',start_s=0,
                     measured_start_epoch_ms=e,control_receipt_sha256=c)
            r['witness']={k:True for k in subject.WITNESS}
            step={'off':20.,'hidden':20.2,'compact':20.4,'expanded':25.}[r['mode']]
            lines=['Application,ProcessID,SwapChainAddress,TimeInSeconds,MsBetweenPresents']
            for j in range(math.ceil(30000/step)+1):
                lines.append('Synthetic.exe,%d,0x101,%.6f,%.3f'%(pid,j*step/1000,step))
            data=('\n'.join(lines)+'\n').encode();r['csv_sha256']=subject.digest(data)
            (root/r['csv']).write_bytes(data)
        return root,s
    def load(self,root,s):
        p=root/'plan.json';p.write_text(json.dumps(s),encoding='utf-8');return subject.evaluate(p)
    def test_cli_no_native_process_or_external_dependencies(self):
        import subprocess
        root,s=self.fabric();spec=root/'filled-plan.json';spec.write_text(json.dumps(s),encoding='utf-8')
        def cli(*args):
            return subprocess.run([sys.executable,'-B',subject.__file__,*map(str,args)],
                                  capture_output=True,text=True,timeout=10)
        a=cli('analyze',spec);self.assertEqual(a.returncode,0,a.stderr)
        receipt=json.loads(a.stdout);self.assertEqual(receipt['blocks'],5)
        self.assertNotIn(str(root),a.stdout);self.assertNotIn('Synthetic.exe',a.stdout)
        b=cli('controls-id',spec);self.assertEqual(b.stdout.strip(),receipt['controls_id'])
        q=cli('plan','--seed','71','--blocks','5','--seconds','30')
        self.assertEqual(len(json.loads(q.stdout)['runs']),20)
        s['runs'][0]['witness']['mode_observed']=False;spec.write_text(json.dumps(s),encoding='utf-8')
        refused=cli('analyze',spec);self.assertEqual(refused.returncode,2);self.assertFalse(refused.stdout);self.assertNotIn(str(root),refused.stderr)
    def test_exact_five_blocks_not_device_or_performance_pass(self):
        root,s=self.fabric();out=self.load(root,s)
        self.assertEqual(len(out['runs']),20);self.assertEqual(out['kind'],'synthetic_fixture')
        self.assertIn('not established',out['physical_qa']);self.assertEqual(out['anti_cheat_compatibility'],'NOT_VERIFIED')
        a=out['contrasts']['expanded'];f=a['frame_vs_off']
        self.assertAlmostEqual(f['mean_fps']['median'],-20.);self.assertEqual(f['mean_fps']['interpretation'],'inconclusive')
        self.assertIsNone(f['low_0_1pct_fps']['median']);self.assertEqual(f['over_100ms_per_min']['median'],0)
        self.assertIsNone(a['hardware_vs_off']['system_cpu_pct']['median'])
    def test_exact_intervals_family(self):
        self.assertIsNone(subject.median_interval(list(range(7))))
        self.assertEqual(subject.median_interval(list(range(8))),[0,7])
        self.assertEqual(subject.median_interval(list(range(16))),[2,13])
        root,s=self.fabric(8);out=self.load(root,s)
        self.assertEqual(out['contrasts']['expanded']['frame_vs_off']['mean_fps']['interpretation'],'outside')
        self.assertEqual(out['contrasts']['hidden']['frame_vs_off']['mean_fps']['interpretation'],'within')
        self.assertEqual(out['contrasts']['hidden']['frame_vs_off']['low_1pct_fps']['interpretation'],'outside')
    def test_balanced_reproducible_design(self):
        x=subject.schedule(884,8);self.assertEqual(x,subject.schedule(884,8));self.assertNotEqual(x,subject.schedule(50,8))
        for t in (x[:4],x[4:]):
            self.assertTrue(all(set(c)==set(subject.MODES) for c in zip(*t)))
            self.assertEqual(len(set((a,b) for row in t for a,b in zip(row,row[1:]))),12)
        with self.assertRaises(ValueError):subject.schedule(1,4)
    def test_gates_and_non_reuse(self):
        root,s=self.fabric();broken=[]
        for key,v in [('block',True),('control_receipt_sha256','2'*64),('creation_end_filetime',99),
                      ('csv','../unsafe.csv'),('csv_sha256','1'*64),('measured_start_epoch_ms',1800000000000),
                      ('mode','typo'),('hardware_csv','x.csv')]:
            t=copy.deepcopy(s);t['runs'][1][key]=v;broken.append(t)
        t=copy.deepcopy(s);t['runs'][1]['witness']['foreground_only']=False;broken.append(t)
        t=copy.deepcopy(s);t['runs'][1]['csv']=t['runs'][0]['csv'];t['runs'][1]['csv_sha256']=t['runs'][0]['csv_sha256'];broken.append(t)
        t=copy.deepcopy(s);t['controls']['observer_sha256']='a'*64;broken.append(t)
        for t in broken:
            with self.subTest(diff=next((k for k in t['runs'][1] if t['runs'][1][k]!=s['runs'][1][k]),'controls')):
                with self.assertRaises(ValueError):self.load(root,t)
    def test_scope_and_integrity_even_if_rehashed(self):
        root,s=self.fabric();r=s['runs'][0];p=root/r['csv'];raw=p.read_text();line=raw.splitlines()[40]
        for modified in (raw.replace(line,line.replace('0x101','0x102')),raw.replace(line,line.replace('Synthetic.exe','Other.exe')),
                         raw.replace(line+'\n',''),raw.replace(line,line.replace('1000','1001',1))):
            p.write_text(modified);r['csv_sha256']=subject.digest(p.read_bytes())
            with self.assertRaises(ValueError):self.load(root,s)
        short='\n'.join(raw.splitlines()[:-140]);p.write_text(short);r['csv_sha256']=subject.digest(p.read_bytes())
        with self.assertRaises(ValueError):self.load(root,s)
    def test_sensor_scope_and_timeweight(self):
        h='t_s,'+','.join(subject.HARDWARE)+'\n'
        src=(h+''.join(f'{t},{t},8,,0,1,\n' for t in [0,1,3,5,7,9,10])).encode()
        res=subject.hardware(src,0,10)
        self.assertAlmostEqual(res['system_cpu_pct']['mean_time_weighted'],5.)
        self.assertEqual(res['game_working_set_mib']['mean_time_weighted'],0)
        self.assertIsNone(res['system_used_ram_mib']['mean_time_weighted'])
        partial=subject.hardware(src,0,20);self.assertIsNone(partial['adapter_gpu_pct']['mean_time_weighted'])
        bad=(h+'0,1,2,3,4,5,1\n6,1,2,3,4,5,1\n').encode()
        self.assertEqual(subject.hardware(bad,0,6)['system_cpu_pct']['coverage_pct'],0)
        with self.assertRaises(ValueError):subject.hardware(src.replace(b',8,',b',180,'),0,10)
    def test_sensor_file_bound_and_no_reuse(self):
        root,s=self.fabric();h='t_s,'+','.join(subject.HARDWARE)+'\n';p=root/'sensor.csv'
        p.write_text(h+''.join(f'{i},50,20,6000,400,40,1\n' for i in range(31)))
        r=s['runs'][0];r['hardware_csv']=p.name;r['hardware_sha256']=subject.digest(p.read_bytes());r['hardware_time_basis']='aligned-to-csv-seconds'
        data=self.load(root,s);self.assertEqual(data['runs'][0]['hardware']['adapter_gpu_pct']['coverage_pct'],100.)
        s['runs'][1]['hardware_csv']=p.name;s['runs'][1]['hardware_sha256']=r['hardware_sha256'];s['runs'][1]['hardware_time_basis']='aligned-to-csv-seconds'
        with self.assertRaises(ValueError):self.load(root,s)
    def test_raw_tail_not_bucket_mean(self):
        root,s=self.fabric();r=s['runs'][0];rows=['Application,ProcessID,SwapChainAddress,TimeInSeconds,MsBetweenPresents'];t=0;raw=[]
        for i in range(6200):
            ms=0 if i==0 else 41 if i%177==0 else 5
            t+=ms;rows.append(f"Synthetic.exe,{r['pid']},0x101,{t/1000:.6f},{ms}")
            if ms and t<=30000:raw.append(ms)
        report=subject.analyze_run(('\n'.join(rows)+'\n').encode(),s['game_exe'],r,30)
        raw.sort(reverse=True);self.assertGreater(len(raw),5000)
        self.assertAlmostEqual(report['low_0_1pct_fps'],1000/statistics.mean(raw[:math.ceil(len(raw)*.001)]))
        self.assertAlmostEqual(report['low_1pct_fps'],1000/statistics.mean(raw[:math.ceil(len(raw)*.01)]))
        self.assertLess(report['low_1pct_fps'],report['mean_fps'])
if __name__=='__main__':unittest.main()
