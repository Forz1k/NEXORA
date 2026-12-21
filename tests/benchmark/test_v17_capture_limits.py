"""Optional NVML fields cannot invalidate otherwise usable FPS evidence."""
import importlib.util
import sys
import types
import unittest
from pathlib import Path
from unittest.mock import patch
from test_presentmon import pm

spec = importlib.util.spec_from_file_location('nexora_capture_tests', Path(pm.__file__).with_name('capture_pairs.py'))
cap = importlib.util.module_from_spec(spec)
# No external psutil dependency or GPU is required to exercise the sensor schema.
with patch.dict(sys.modules, {'analyze_presentmon': pm, 'psutil':types.ModuleType('psutil')}):
    spec.loader.exec_module(cap)

class CaptureLimits(unittest.TestCase):
    def sensor(self, api):
        sensor = object.__new__(cap.Sensors)
        sensor.api = api
        sensor.device = None
        return sensor
    def test_missing_util_and_failing_clock_do_not_hide_temperature_or_memory(self):
        class Api:
            def nvmlDeviceGetMemoryInfo(self, dev, out):
                out._obj[2] = 123 << 20; return 0
            def nvmlDeviceGetTemperature(self, dev, index, out):
                out._obj.value = 42; return 0
            def nvmlDeviceGetClockInfo(self, dev, index, out):
                return 3
        self.assertEqual(self.sensor(Api()).read(), [None, 123, 42, None])

    def test_unsigned_not_available_is_not_a_reading(self):
        class Api:
            def nvmlDeviceGetUtilizationRates(self, dev, out): out._obj[0] = 2**32 - 1; return 0
            def nvmlDeviceGetMemoryInfo(self, dev, out): out._obj[2] = 2**64 - 1; return 0
            def nvmlDeviceGetTemperature(self, dev, index, out): out._obj.value = 2**32 - 1; return 0
            def nvmlDeviceGetClockInfo(self, dev, index, out): raise OSError("temporarily unavailable")
        self.assertEqual(self.sensor(Api()).read(), [None] * 4)

    def test_capture_rejects_large_csv_before_parsing(self):
        from tempfile import TemporaryDirectory
        with TemporaryDirectory() as tmp:
            csv = Path(tmp)/"run.csv"
            with csv.open('wb') as f: f.truncate(cap.MAX_CSV_BYTES + 1)
            class Target:
                def name(self): return 'fixture.exe'
            with patch.object(cap, "psutil", types.SimpleNamespace(Process=lambda pid: Target(),cpu_percent=lambda:None)), \
                 patch.object(cap, "own_processes", return_value=[]), patch.object(cap, "record"):
                with self.assertRaisesRegex(pm.InvalidBenchmark, "byte limit"):
                    cap.capture(1, "A", "fixture.exe", csv, 30, {}, None, {})
