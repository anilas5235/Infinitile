"""Checks perf_suite/game_report.py with a made-up measurement whose slow places, limits and faults are known.

    python Docs/Tools/test_game_report.py [<file to write a sample page to>]
"""
import contextlib
import io
import json
import os
import shutil
import struct
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "perf_suite"))
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import game_report as gr  # noqa: E402
import perf_report as pr  # noqa: E402
import test_perf_report as made  # noqa: E402

RESULT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Performance", "runs", "2026-12-29-5264ebf7.json")
SIZE, START = "3840x2160", 1_000_000.0
FULL = {"size": [3840, 2160], "at": [0, 0], "monitor": [3840, 2160], "main_monitor": True}
PLACES = ["Biome.Forest", "Cave.rooted_trees", "Biome.Ocean"]


def part_folder(folder, name, draw, p95, card=97.0, rows=PLACES):
    """A finished tour: row -> p95. Every place takes 40 s: the turn ends at 12, its picture is there, the flight ends at 40."""
    os.makedirs(os.path.join(folder, name))
    gr.places(RESULT, os.path.join(folder, name + ".places"), ",".join(rows), None)
    stops, done = [], []
    for i, row in enumerate(rows):
        kinds = ["turn"] + (["above", "flight"] if row.startswith("Biome.") else [])
        parts = [made.like(made.EXAMPLE["stops"][0]["parts"][0], {"kind": k, "p50": 2, "p95": p95[row], "p99": p95[row] + 1, "max": 20.0, "over_stutter": 1, "near_low": 1.0}) for k in kinds]
        shot = os.path.join(folder, name, row + ".png")
        with open(shot, "wb") as f:
            f.write(b"\x89PNG\r\n\x1a\n\0\0\0\rIHDR" + struct.pack(">II", 3840, 2160))
        os.utime(shot, (START + i * 40 + 12,) * 2)
        done.append(START + i * 40 + 40)
        points = pr.read(RESULT)["places"][row]["points"][0]
        stops.append(made.like(made.EXAMPLE["stops"][0], {"row": row, "parts": parts, "shot": row + ".png", "points": points * (2 if row == "Biome.Ocean" else 1)}))
    with open(os.path.join(folder, name, "tour.json"), "w", encoding="utf-8") as f:
        json.dump(made.like(made.EXAMPLE, {"stops": stops, "draw": draw, "window": "3840 x 2160, FullScreenWindow"}), f)
    os.utime(os.path.join(folder, name, "tour.json"), (done[-1],) * 2)
    with open(os.path.join(folder, name + ".gpu.csv"), "w", encoding="ascii") as f:
        f.write("time,game,others,place_done\n")
        for second in range(len(rows) * 40):  # the last look comes before the last place is done
            in_place = (second - 1) % 40 + 1  # a look tells of the second before it
            busy = card if in_place <= 12 else 50.0 if in_place >= 26 else 80.0  # the turn, the flight, what lies between
            f.write(f"{START + second},{busy},1.0,{max([d for d in done if d <= START + second], default=0)}\n")
    finish(folder, name)


def finish(folder, name):
    for end, text in ((".window.json", json.dumps(FULL)), ("-others", "12 s of processor time in 100 s"), ("-others-top", "music 9 s"), (".done", "")):
        with open(os.path.join(folder, name + end), "w", encoding="utf-8") as f:
            f.write(text)


def whole_run(folder):
    os.makedirs(os.path.join(folder, "goal"))
    made.write_player(os.path.join(folder, "goal"), [], {}, 0, 1)
    shutil.rmtree(os.path.join(folder, "goal", "tour"))
    path = os.path.join(folder, "goal", "goal.txt")
    with open(path, encoding="utf-8") as f:
        text = f.read()
    with open(path, "w", encoding="utf-8") as f:
        f.write(text.replace("\n", "\nwindow at the start: 3840 x 2160, FullScreenWindow; display 3840 x 2160 at 60 Hz\nwindow: 3840 x 2160, FullScreenWindow; display\n", 1))
    os.utime(path, (START + 106,) * 2)
    with open(os.path.join(folder, "goal.gpu.csv"), "w", encoding="ascii") as f:
        f.write("time,game,others,place_done\n" + "".join(f"{START + s},{99.0 if s < 46 else 60.0},0,0\n" for s in range(107)))
    finish(folder, "goal")
    part_folder(folder, "tour12", 12, {"Biome.Forest": 9.0, "Biome.Ocean": 5.0, "Cave.rooted_trees": 7.0})
    part_folder(folder, "tour16", 16, {"Biome.Forest": 12.0}, rows=["Biome.Forest"])
    part_folder(folder, "again12", 12, {"Biome.Forest": 9.4}, rows=["Biome.Forest"])


class GameReport(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.TemporaryDirectory()
        self.folder = os.path.join(self.root.name, "run")
        whole_run(self.folder)
        self.addCleanup(self.root.cleanup)

    def change(self, name, **values):
        path = os.path.join(self.folder, name)
        data = pr.read(path)
        data.update(values)
        with open(path, "w", encoding="utf-8") as f:
            json.dump(data, f)

    def refused(self, part, words):
        with self.assertRaisesRegex(pr.Refused, words):
            gr.check(self.folder, part, SIZE, False)

    def test_a_good_run_counts(self):
        for part in ("goal", "tour12", "tour16", "again12"):
            gr.check(self.folder, part, SIZE, False)

    def test_another_picture_does_not_count(self):
        self.change("tour12.window.json", main_monitor=False)
        self.refused("tour12", "does not fill the main monitor")
        self.change("tour12.window.json", main_monitor=True, size=[3072, 1728])
        self.refused("tour12", "does not fill the main monitor")
        self.change("tour16/tour.json", window="1920 x 1080, FullScreenWindow")
        self.refused("tour16", "not 3840 x 2160")
        with open(os.path.join(self.folder, "again12", "Biome.Forest.png"), "wb") as f:
            f.write(b"\x89PNG\r\n\x1a\n\0\0\0\rIHDR" + struct.pack(">II", 1920, 1080))
        self.refused("again12", "picture of Biome.Forest is 1920 x 1080")

    def test_what_nobody_needs_does_not_cost_a_tour(self):
        os.remove(os.path.join(self.folder, "tour12", "Biome.Ocean.png"))
        os.remove(os.path.join(self.folder, "tour16.window.json"))
        os.remove(os.path.join(self.folder, "tour16.gpu.csv"))
        with contextlib.redirect_stdout(io.StringIO()) as out:
            for part in ("tour12", "tour16"):
                gr.check(self.folder, part, SIZE, False)
        self.assertIn("no picture of Biome.Ocean", out.getvalue())
        run = gr.collect(self.folder, RESULT, "a" * 40, SIZE, False)
        self.assertEqual(run["draws"]["16"]["Biome.Forest"]["parts"]["turn"]["card"], [None])
        self.assertIn("| ? | ? |", gr.page(run, pr.read(RESULT)))
        os.remove(os.path.join(self.folder, "goal.window.json"))
        self.refused("goal", "nobody saw the window")

    def test_another_run_of_the_day_keeps_its_file(self):
        path = os.path.join(self.root.name, "own")
        with contextlib.redirect_stdout(io.StringIO()):
            for change in (None, None, "again12.done"):
                if change:
                    os.remove(os.path.join(self.folder, change))
                gr.main(["collect", self.folder, RESULT, "a" * 40, SIZE, path])
        self.assertEqual(len([f for f in os.listdir(path) if f.endswith(".json")]), 2)

    def test_a_goal_run_in_a_window_does_not_count(self):
        path = os.path.join(self.folder, "goal", "goal.txt")
        with open(path, encoding="utf-8") as f:
            text = f.read()
        with open(path, "w", encoding="utf-8") as f:
            f.write(text.replace("window: 3840 x 2160, FullScreenWindow", "window: 3840 x 2160, Windowed"))
        self.refused("goal", "Windowed")

    def test_places_keep_eye_and_flight(self):
        path = os.path.join(self.root.name, "list.json")
        gr.places(RESULT, path, "", None)
        run, listed = pr.read(RESULT), pr.read(path)
        self.assertEqual(listed["seed"], run["seed"])
        self.assertEqual([s["row"] for s in listed["samples"]], list(run["places"]))
        for sample in listed["samples"]:
            place = run["places"][sample["row"]]
            self.assertEqual([*sample["eye"].values(), *list(sample["flight"].values())[:4]], place["at"])
            self.assertEqual(sample["flight"]["share"] > 0, "flight" in place["parts"], sample["row"])
        gr.places(RESULT, path, "", (2, os.path.join(self.folder, "tour12")))
        self.assertEqual([s["row"] for s in pr.read(path)["samples"]], ["Biome.Forest", "Cave.rooted_trees"])
        with self.assertRaisesRegex(pr.Refused, "Biome.Moon"):
            gr.places(RESULT, path, "Biome.Moon", None)

    def test_the_card_is_read_where_the_part_ran(self):
        run = gr.collect(self.folder, RESULT, "a" * 40, SIZE, False)
        for row in ("Biome.Forest", "Biome.Ocean"):
            parts = run["draws"]["12"][row]["parts"]
            self.assertEqual([parts[k]["card"][0] for k in ("turn", "above", "flight")], [98.0, 81.0, 51.0], row)
        self.assertEqual([p["card"] for p in run["goal"].values()][:2], [99.0, 60.0])
        self.assertEqual([gr.limit(c) for c in (97.0, 80.0, 50.0, None)], ["graphics card", "both", "processor", "?"])

    def test_the_page_names_what_is_too_slow(self):
        run = gr.collect(self.folder, RESULT, "a" * 40, SIZE, False)
        text = gr.page(run, pr.read(RESULT))
        self.assertIn("Draw distance 12: 2 of 3 places measured there reach 120 fps (p95 at most 8.33 ms). Over it: Biome.Forest.", text)
        self.assertIn("**9.00 / 9.40**", text)
        for part in run["draws"]["12"]["Biome.Forest"]["parts"].values():
            part["p95"] = [9.0, 5.0]
        self.assertIn("Draw distance 12: 2 of 3 places measured there reach 120 fps (p95 at most 8.33 ms). Over it in one of two looks only: Biome.Forest.", gr.page(run, pr.read(RESULT)))
        self.assertIn("Draw distance 16: 0 of 1", text)
        self.assertIn("Biome.Ocean +100%", text)
        self.assertNotIn("other programs", text)

    def test_the_suite_never_takes_it_for_a_run(self):
        path = os.path.join(self.root.name, "own")
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(gr.main(["collect", self.folder, RESULT, "a" * 40, SIZE, path]), 0)
        name = next(os.path.join(path, f) for f in os.listdir(path) if f.endswith(".json"))
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(pr.main(["report", name, "--alone"]), 2)


if __name__ == "__main__":
    if len(sys.argv) > 1 and not sys.argv[1].startswith("-"):
        with tempfile.TemporaryDirectory() as temp:
            whole_run(os.path.join(temp, "run"))
            with open(sys.argv.pop(1), "w", encoding="utf-8") as sample:
                sample.write(gr.page(gr.collect(os.path.join(temp, "run"), RESULT, "a" * 40, SIZE, True), pr.read(RESULT)))
    unittest.main()
