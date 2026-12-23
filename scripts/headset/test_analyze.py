import unittest
from datetime import datetime, timedelta, timezone

from analyze import batches


def samples(start, mv, state, count=5, session=None):
    epoch = datetime(2026, 1, 1, tzinfo=timezone.utc)
    return [
        [(epoch + timedelta(seconds=start + 2*i)).isoformat(), str(mv), str(state)]
        + ([] if session is None else [session])
        for i in range(count)
    ]


def run(rows):
    discharge = [(3500, 5), (3650, 16), (3700, 30)]
    charging = [(3450, 0), (3750, 2), (4000, 20), (4250, 85)]
    return list(batches(rows, discharge, charging))


class HeadsetTests(unittest.TestCase):
    def setUp(self):
        self.start = samples(0, 3650, 1) + samples(10, 3750, 3)

    def test_pause_preserves_floor_but_restarts_window_and_count(self):
        rows = self.start + samples(20, 4000, 3, 4) + samples(71, 3750, 3)
        result = run(rows)
        self.assertEqual(len(result), 3)
        self.assertEqual(result[-1][1:], (3750, 3, 16))

    def test_estimate_can_rise_above_floor(self):
        self.assertEqual(run(self.start + samples(63, 4000, 3))[-1][-1], 20)

    def test_legacy_gap_boundary(self):
        for gap, expected in [(12, 16), (13, 16), (45, 16), (300, 16), (301, None)]:
            with self.subTest(gap=gap):
                self.assertEqual(run(self.start + samples(18 + gap, 3750, 3))[-1][-1], expected)

    def test_explicit_session_overrides_time_heuristic(self):
        start = [row + ["A"] for row in self.start]
        for key, time, expected in [("A", 900, 16), ("B", 20, None), (None, 20, None)]:
            with self.subTest(key=key):
                self.assertEqual(run(start + samples(time, 3750, 3, session=key))[-1][-1], expected)

    def test_disconnect_full_and_new_charge(self):
        for state in (0, 7, 15):
            with self.subTest(state=state):
                rows = self.start + samples(20, 4200, state) + samples(30, 3750, 3)
                self.assertIsNone(run(rows)[-1][-1])
        self.assertEqual(run(samples(0, 4250, 7))[-1][-1], 100)
        rows = self.start + samples(20, 3700, 1) + samples(30, 3750, 3)
        self.assertEqual(run(rows)[-1][-1], 30)

    def test_no_stale_or_missing_baseline(self):
        for prefix in ([], samples(0, 3650, 1, 2), samples(0, 3650, 1)):
            self.assertIsNone(run(prefix + samples(60, 3750, 3))[-1][-1])

    def test_invalid_values_do_not_change_state_or_extend_lifetime(self):
        invalid = [["bad"], ["bad", "3650", "1"], ["2026-01-01", "3600", "1"]]
        invalid += samples(20, 3099, 1) + samples(40, 4401, 7) + samples(80, "NaN", 1)
        invalid += samples(15, 3650, 1, 1) + samples(18, 3650, 1, 1)
        self.assertEqual(run(self.start + invalid + samples(100, 3750, 3))[-1][-1], 16)
        self.assertIsNone(run(self.start + invalid + samples(320, 3750, 3))[-1][-1])

    def test_no_extrapolation_or_ambiguous_top_up(self):
        for mv in (3300, 4200, 4250):
            self.assertIsNone(run(self.start + samples(65, mv, 3))[-1][-1])
