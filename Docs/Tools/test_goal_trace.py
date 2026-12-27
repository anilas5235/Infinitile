"""Checks goal_trace.py with made-up frames whose slow ones and their causes are known.

    python Docs/Tools/test_goal_trace.py
"""
import contextlib
import csv
import io
import os
import random
import re
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import goal_trace  # noqa: E402

HEAD = ("phase,frame,seconds,ms,x,stage,cut,gc,store_grows,builds_waiting,builds_in_flight,data_queue,light_queue,mesh_queue,"
        "bake_queue,cpu_ms,main_ms,main_wait_ms,render_ms,gpu_ms,present_at,done_at,loop Update,loop Update.Part,n BuildsStarted,n BuildsFinished,"
        "Voxel.Focus.Check ms,Voxel.Focus.Check n,Voxel.Evict ms,Voxel.Evict n").split(",")


def frames(phase, count, slow, every_check=100, timed=True):
    """count frames of 5 ms, a focus check every every_check frames; slow: frame number -> ms, spent in Voxel.Evict."""
    rows, seconds = [], 0.0
    for i in range(count):
        ms = slow.get(i, 5.0)
        row = dict.fromkeys(HEAD, "")
        row.update({"phase": phase, "frame": i, "seconds": f"{seconds:.4f}", "ms": ms, "loop Update": ms - 1})
        if timed and i % 3:  # every third frame has no timing
            row.update({"cpu_ms": ms, "main_ms": ms - 1, "render_ms": 2, "gpu_ms": 4})
        if i % every_check == 0:
            row.update({"Voxel.Focus.Check ms": 0.1, "Voxel.Focus.Check n": 1})
        if i in slow:
            row.update({"Voxel.Evict ms": ms - 5, "Voxel.Evict n": 1})
        rows.append([row[h] for h in HEAD])
        seconds += ms / 1000.0
    return rows


def run(rows, *arguments):
    """What the script prints for these rows."""
    path = os.path.join(tempfile.mkdtemp(), "made-up.csv")
    with open(path, "w", encoding="utf-8", newline="") as file:
        csv.writer(file).writerows([HEAD] + rows)
    out, old = io.StringIO(), sys.argv
    sys.argv = ["goal_trace.py", path, *arguments]
    try:
        with contextlib.redirect_stdout(out):
            goal_trace.main()
    finally:
        sys.argv = old
        os.remove(path)
        os.rmdir(os.path.dirname(path))
    return out.getvalue()


def picked(count, slow, slow_ms=8.33):
    rows = [[i, slow.get(i, 5.0)] for i in range(count)]
    chosen, normal = goal_trace.pick_slow(rows, 1, slow_ms)
    return sorted(r[0] for r in chosen), normal


class GoalTraceTest(unittest.TestCase):
    def test_every_slow_frame_is_found(self):
        for count, numbers in ((400, range(20, 28)), (60, [30]), (4000, range(0, 4000, 100)), (1000, range(0, 90, 10))):
            slow = {i: 20.0 for i in numbers}
            chosen, normal = picked(count, slow)
            self.assertTrue(set(slow) <= set(chosen), f"{count} frames, {len(slow)} slow: {chosen}")
            self.assertLessEqual(len(chosen), max(len(slow), count // 100))
            self.assertTrue(normal and all(r[1] == 5.0 for r in normal))

    def test_a_phase_without_slow_frames_shows_its_slowest(self):
        chosen, _ = picked(1000, {7: 8.0, 500: 7.0})
        self.assertEqual(10, len(chosen))
        self.assertTrue({7, 500} <= set(chosen))

    def test_a_phase_of_slow_frames_only(self):
        chosen, normal = picked(40, {i: 20.0 for i in range(40)})
        self.assertEqual(40, len(chosen))
        self.assertEqual([], normal)
        self.assertIn("too few frames to compare", run(frames("flight 20", 40, {i: 20.0 for i in range(40)})))
        self.assertIn("too few frames to compare", run(frames("stop", 1, {})))

    def test_the_numbers_and_the_cause(self):
        slow = {101 + 100 * i: 20.0 for i in range(8)}  # one frame after a focus check each
        text = run(frames("stand", 50, {}) + frames("stop after 20", 1000, slow), "--phase", "stop")
        self.assertNotIn("stand", text)
        self.assertIn("p50 5.00  p95 5.00  p99 5.00  max 20.00 ms;  over 8.33 ms: 8, over 16.7 ms: 8", text)
        self.assertIn("slow = the 10 slowest frames, from 5.00 ms on, 8 of them over 8.33 ms", text)
        self.assertIn("Voxel.Evict ms 8x", text)
        more = float(re.search(r"\| Voxel.Evict ms \| ([\d.]+)", text).group(1))
        self.assertAlmostEqual(8 * 15 / 10, more, 2)
        self.assertRegex(text, r"\n +0 ms: +10 of ", "all right after a check")

    def test_missing_timings_are_no_zeros(self):
        slow = {i: 20.0 for i in range(100, 130)}  # 10 of the 30 have no timing
        text = run(frames("flight 20", 1000, slow))
        self.assertIn("10 of 30 slow frames have no frame timing", text)
        self.assertRegex(text, r"\| cpu_ms \| 20.00 \| 5.00 \| \+15.00 \|")
        self.assertIn("GPU time over 80 % of the frame in 0 of 20 slow frames with a GPU time", text)
        self.assertIn("gpu     ?", text)

    def test_most_timings_missing_is_a_warning(self):
        rows = frames("flight 20", 1000, {})
        self.assertRegex(run(rows), r"\nframe timings: CPU in 666, GPU in 666 of 1000 frames; cpu_ms is 0.000 ms from ms")
        for row in rows[100:]:
            row[HEAD.index("gpu_ms")] = ""
        self.assertIn("WARNING: only frame timings: CPU in 666, GPU in 66 of 1000", run(rows))

    def test_timings_in_the_wrong_rows_are_a_warning(self):
        slow = {i: 5 + (i * 7 % 11) for i in range(1000)}
        rows = frames("flight 20", 1000, slow)
        for i, row in enumerate(rows):
            row[HEAD.index("gpu_ms")] = 4
        for shift in (1, 5):
            for i, row in enumerate(rows):
                row[HEAD.index("cpu_ms")] = slow[max(i - shift, 0)]
            self.assertIn(f"0.000 from the row -{shift}: the timings sit in the wrong rows", run(rows))
        for i, row in enumerate(rows):
            row[HEAD.index("cpu_ms")] = slow[i] - 0.1
        self.assertNotIn("WARNING", run(rows))

    def test_parts_and_times_after_the_start(self):
        rows = frames("flight 20", 1000, {i: 20.0 for i in range(100, 130)})
        for i, row in enumerate(rows):
            slow = 100 <= i < 130
            row[HEAD.index("loop Update.Part")] = 12 if slow else 1
            if i % 2:  # every second frame has none
                row[HEAD.index("present_at")] = 18 if slow else 4
                row[HEAD.index("done_at")] = 30 if slow else 6
        text = run(rows)
        self.assertIn("| done_at | 30.00 | 6.00 | +24.00 |", text)
        self.assertIn("| loop Update.Part | 12.00 | 1.00 | +11.00 |", text)
        self.assertIn("Voxel.Evict ms 30x", text, "neither is a marker")
        self.assertNotRegex(text.split("slowest 25")[1], "done_at|present_at")

    def test_steady_frames_are_no_warning(self):
        noise = random.Random(1)
        rows = frames("flight 20", 100, {})
        for _ in range(100):
            for row in rows:
                row[HEAD.index("ms")] = 16.67 + noise.uniform(-.02, .02)
                row[HEAD.index("cpu_ms")] = 16.67 + noise.uniform(-.02, .02)
                row[HEAD.index("gpu_ms")] = 4
            col = {name: i for i, name in enumerate(HEAD)}
            self.assertNotIn("WARNING", goal_trace.timings_line(col, rows))

    def test_a_build_without_timings(self):
        text = run(frames("flight 20", 1000, {i: 20.0 for i in range(100, 130)}, timed=False))
        self.assertNotIn("GPU time over", text)
        self.assertIn("no frame timings: the player was built without them", text)
        self.assertNotIn("WARNING", text)
        self.assertNotIn("| cpu_ms", text)


if __name__ == "__main__":
    unittest.main()
