"""V20 topology and telemetry contract; synthetic counters, never a game or FPS result."""
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from test_v17_capture_limits import cap


class Proc:
    def __init__(self,pid,name,args=(),parent=None,generation=10):
        self.pid,self._name,self.args,self.parent,self.generation = pid,name,args,parent,generation
    def name(self): return self._name
    def cmdline(self): return [self._name,*self.args]
    def create_time(self): return self.generation
    def ppid(self): return self.parent


class IntegratedGamingScope(unittest.TestCase):
    def setUp(self):
        self.host = Proc(16,"nexora-host.exe")
        self.worker = Proc(41,"Nexora.exe",["--desktop-worker-v19"],parent=16,generation=15)

    def test_exact_host_worker_and_closed_studio(self):
        self.assertEqual(cap.require_integrated_scope("A",[]),{})
        for mode in ("B","C","D0","D"):
            self.assertEqual(cap.require_integrated_scope(mode,[self.worker,self.host]),{16:"native_host",41:"desktop_worker"})
        studio = Proc(42,"Nexora.exe")
        for group in ([],[self.host],[self.worker],[self.worker,self.host,studio],[self.worker,self.host,self.host]):
            with self.assertRaises(ValueError):
                cap.require_integrated_scope("B",group)
        with self.assertRaisesRegex(ValueError,"completely closed"):
            cap.require_integrated_scope("A",[self.host])

    def test_parent_and_generation_scope(self):
        self.worker.parent=123
        with self.assertRaisesRegex(ValueError,"newer child"):
            cap.require_integrated_scope("C",[self.worker,self.host])
        self.worker.parent=self.host.pid
        self.worker.generation=self.host.generation
        with self.assertRaisesRegex(ValueError,"newer child"):
            cap.require_integrated_scope("D",[self.worker,self.host])
        self.worker.generation+=1
        self.worker.args=["--desktop-worker-v19-qa"]
        with self.assertRaisesRegex(ValueError,"Studio closed"):
            cap.require_integrated_scope("D0",[self.worker,self.host])

    def test_aggregate_requires_each_measurement(self):
        self.assertEqual(cap.total_complete([],"usage"),0)
        self.assertEqual(cap.total_complete([{"usage":20},{"usage":0}],"usage"),20)
        self.assertIsNone(cap.total_complete([{"usage":20},{"usage":None}],"usage"))

    def test_process_reports_private_and_working_set_separately(self):
        class PermissionMissing(Exception): pass
        self.worker.cpu_percent=lambda:10
        self.worker.cpu_times=lambda:SimpleNamespace(user=1.5,system=.5)
        self.worker.memory_info=lambda:SimpleNamespace(rss=1024,private=256)
        self.worker.io_counters=lambda:SimpleNamespace(read_bytes=15,write_bytes=0)
        self.worker.num_threads=lambda:4
        def unavailable(): raise PermissionMissing
        self.worker.num_handles=unavailable
        with patch.object(cap, "psutil", SimpleNamespace(cpu_count=lambda:4,AccessDenied=PermissionMissing)):
            row=cap.sample_process(self.worker,"desktop_worker")
        self.assertEqual((row["working_set"],row["private_bytes"],row["cpu_system_pct"],row["cpu_seconds"]),(1024,256,2.5,2))
        self.assertEqual((row["handles"],row["threads"],row["generation_utc"],row["write_bytes"]),(None,4,15,0))

    def test_decoder_device_zero_is_valid_but_invalid_period_is_unavailable(self):
        class Api:
            def nvmlDeviceGetDecoderUtilization(self, _, usage, period):
                usage._obj.value=0; period._obj.value=400_000; return 0
        sensor=object.__new__(cap.Sensors)
        sensor.api=Api(); sensor.device=None; sensor.device_index=2
        self.assertEqual(sensor.video_decoder(),dict(device_index=2,usage_pct=0,sampling_period_us=400_000))
        class Wrong:
            def nvmlDeviceGetDecoderUtilization(self, _, usage, period):
                usage._obj.value=88; period._obj.value=0; return 0
        sensor.api=Wrong()
        self.assertIsNone(sensor.video_decoder())
        sensor.api=object()
        self.assertIsNone(sensor.video_decoder())
