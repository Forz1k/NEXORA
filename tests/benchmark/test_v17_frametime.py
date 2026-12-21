"""Synthetic inputs check measurement contracts, never physical FPS evidence."""
import unittest
from test_presentmon import capture, pm

class V17Frametime(unittest.TestCase):
    def test_strict_buckets_and_median(self):
        metrics = pm.calculate([10, 20, 50, 51, 100, 101])
        self.assertEqual((metrics['p50_frame_ms'], metrics['long_intervals_over_50ms'], metrics['long_intervals_over_100ms']), (50, 3, 1))

    def test_dropped_counts_only_selected_complete_intervals(self):
        raw = capture(step_ms=20)
        stats = pm.analyze(raw, 'game, fixture.exe', 123, 0xAB, 1, 30)
        self.assertEqual(stats['presentmon_reported_dropped'], sum(i%11 == 0 for i in range(51,1551)))
        self.assertEqual(stats['samples'], 1500)  # all valid presents, not only displayed ones
        self.assertEqual(stats['mean_fps'], 50)
        self.assertEqual(stats['long_intervals_over_50ms'], 0)
        self.assertIsNone(pm.analyze(raw.replace(b',Dropped', b',Other'), 'game, fixture.exe', 123, 0xAB, 1, 30)['presentmon_reported_dropped'])
        with self.assertRaises(pm.InvalidBenchmark):
            pm.analyze(raw.replace(b',1\r\n', b',unknown\r\n'), 'game, fixture.exe', 123, 0xAB, 1, 30)
