"""Checks perf_report.py with made-up runs whose slow rows, moved rows and broken limits are known.

    python Docs/Tools/test_perf_report.py [<file to write a sample page to>]
"""
import contextlib
import copy
import io
import json
import os
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import perf_report as pr  # noqa: E402
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "perf_suite"))
import compare_eval as ce  # noqa: E402

ROWS = ["Class.Ocean", "Class.Lowland", "Typical", "Biome.Jungle", "Biome.Desert", "Volcanic.maar", "Cave.geode", "Land.river"]
EXAMPLE = pr.read(os.path.join(os.path.dirname(os.path.abspath(__file__)), "perf_suite", "tour-example.json"))  # a Unity test holds its names against the player's
MS = {"generation": 7.0, "light": 2.5, "points": 2.0}


def like(example, values):
    """The example with other values, and with no name it does not have."""
    assert not set(values) - set(example), f"not in tour-example.json: {set(values) - set(example)}"
    return {**example, **values}


def write_player(folder, visible, scale, noise, p):
    """What the player leaves in a pass folder: the goal run's report and the tour."""
    with open(os.path.join(folder, "goal.txt"), "w", encoding="utf-8") as f:
        f.write("Goal run of a player build\nfinished 2026-12-30 01:00:00 after 160 s; errors logged during the run 0\n\ncsv\n"
                "label,draw,phase,judged,frames,p95_ms,p99_ms,max_ms,over_16_67,near4_low,window_avg,built_or_settled_s,unfocused\n"
                'x,12,"build, first 20 s",0,5000,4,5,46.9,2,-1.000,-1.000,9.10,0\nx,12,stand 20-40 s,1,5000,3.9,4,11.4,0,-1.000,-1.000,,0\n'
                f"x,12,flight 80 u/s 30 s,1,13000,{3.5 * scale.get('goal', 1)},4.9,11.4,0,1.000,0.994,,0\nx,12,stop after 80,1,1,1.6,1.6,1.6,0,-1.000,-1.000,0.00,0\n")
    stops = []
    for row in visible:
        parts = []
        for kind in ["turn"] + (["above", "flight"] if row.startswith("Biome.") else []):
            p95 = 4.0 * scale.get(f"{row}/{kind}", 1) * (1 + noise * (p - 1))
            top = scale.get(f"{row}/{kind}/max", 9.0)
            parts.append(like(EXAMPLE["stops"][0]["parts"][0], {"kind": kind, "p50": p95 / 2, "p95": p95, "p99": p95 * 1.2, "max": top, "over_stutter": int(top > 16.67), "near_low": scale.get(f"{row}/{kind}/built", 1.0)}))
        stops.append(like(EXAMPLE["stops"][0], {"row": row, "parts": parts, "shot": row + ".png"}))
    os.makedirs(os.path.join(folder, "tour"))
    with open(os.path.join(folder, "tour", "tour.json"), "w", encoding="utf-8") as f:
        json.dump(like(EXAMPLE, {"stops": stops}), f)


def write_run(folder, passes=2, scale=None, shift=None, rows=ROWS, noise=0.01, pinned=False, everyday=True, others=()):
    """A run folder as run.sh leaves it. scale: row/stage -> factor; shift: rows whose chunks lie elsewhere."""
    os.makedirs(folder, exist_ok=True)
    with open(os.path.join(folder, "run.json"), "w", encoding="utf-8") as f:
        json.dump({"date": "2026-12-30T01:00:00", "commit": "a" * 40, "workers": 13, "passes": passes, "only": "", "pinned": pinned, "player": True, "checks": ["Focus held."], "others": list(others)}, f)
    for p in range(1, passes + 1):
        os.makedirs(os.path.join(folder, f"pass{p}"))
        tests, samples = [], []
        for i, row in enumerate(rows):
            groups = []
            for stage, ms in MS.items():
                middle = ms * (1 + 0.02 * i) * (scale or {}).get(f"{row}/{stage}", 1) * (1 + noise * (p - 1))
                groups.append({"Name": f"{row}/{stage}", "Samples": [middle * (1 + 0.001 * (r - 9.5)) for r in range(20)]})
            groups += [{"Name": f"{row}/{c}", "Samples": [100.0 + i]} for c in pr.COUNTS + ["chunks", "lost"]]
            tests.append({"Name": row, "SampleGroups": groups})
            at = 1000 if row in (shift or []) else 0
            samples.append({"row": row, "chunks": [{"x": at + i, "z": k} for k in range(8)], "lost": [], "pinned": pinned, "visible": row != "Volcanic.maar", "eye": {"x": at + i, "y": 140.6, "z": 0.5},
                            "flight": {"x": at, "y": 245, "z": 0, "yaw": 45, "share": 0.8 if row.startswith("Biome.") else 0}})
        head = {"Hardware": {"ProcessorType": "A CPU ", "ProcessorCount": 16, "GraphicsDeviceName": "A GPU", "SystemMemorySizeMB": 32768, "OperatingSystem": "An  OS", "DeviceName": "somebody"},
                "Player": {"GraphicsApi": "Direct3D11"}, "Editor": {"Version": "6000.3.28f1"}}
        for name, results in (("suite", tests), ("everyday", [{"Name": "x", "SampleGroups": [{"Name": "Intervals", "Samples": [1.0 + 0.001 * p] * 20}]}])):
            if name == "everyday" and not everyday:
                continue
            with open(os.path.join(folder, f"pass{p}", name + ".json"), "w", encoding="utf-8") as f:
                json.dump({**head, "Results": results}, f)
            with open(os.path.join(folder, f"pass{p}", name + ".xml"), "w", encoding="utf-8") as f:
                f.write("<r>" + "".join(f'<test-case name="Row(&quot;{row}&quot;)" result="Passed"/>' for row in rows) + "</r>")
        write_player(os.path.join(folder, f"pass{p}"), [r for r in rows if r != "Volcanic.maar"], scale or {}, noise, p)
        with open(os.path.join(folder, f"pass{p}", "samples.json"), "w", encoding="utf-8") as f:
            json.dump({"seed": 1337, "all": rows, "samples": samples}, f)
        for done in ("done", "player-done"):
            with open(os.path.join(folder, f"pass{p}", done), "w", encoding="utf-8"):
                pass
    return folder


class PerfReport(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)

    def run_of(self, name, **how):
        return pr.collect(write_run(os.path.join(self.tmp.name, name), **how))

    def edit(self, folder, file, change):
        path = os.path.join(folder, file)
        data = pr.read(path)
        change(data)
        with open(path, "w", encoding="utf-8") as f:
            json.dump(data, f)

    def refused(self, folder, words):
        with self.assertRaises(pr.Refused) as e:
            pr.collect(folder)
        self.assertIn(words, str(e.exception))

    def test_collect_keeps_the_passes_apart(self):
        run = self.run_of("a")
        a, b = run["rows"]["Class.Ocean"]["ms"]["generation"]["p50"]
        self.assertAlmostEqual(a, 7.0, 3)
        self.assertAlmostEqual(b, 7.07, 3)
        self.assertEqual(run["passes"], 2)
        self.assertEqual(run["rows"]["Typical"]["chunks"][1], [2, 1])

    def test_collect_keeps_no_name_of_the_machine(self):
        self.assertNotIn("somebody", json.dumps(self.run_of("a")))

    def test_collect_refuses_a_run_with_holes(self):
        folder = write_run(os.path.join(self.tmp.name, "rounds"))
        self.edit(folder, "pass2/suite.json", lambda d: d["Results"][3]["SampleGroups"][1]["Samples"].pop())
        self.refused(folder, "Biome.Jungle/light has 19 of 20")
        folder = write_run(os.path.join(self.tmp.name, "row"))
        xml = os.path.join(folder, "pass2", "suite.xml")
        with open(xml, encoding="utf-8") as f:
            text = f.read()
        for result, words in (("Passed", "or unknown ones: Biome.New"), ("Failed", 'Row("Biome.New") is Failed')):
            with open(xml, "w", encoding="utf-8") as f:
                f.write(text.replace("</r>", f'<test-case name="Row(&quot;Biome.New&quot;)" result="{result}"/></r>'))
            self.refused(folder, words)
        folder = write_run(os.path.join(self.tmp.name, "all"))
        self.edit(folder, "pass1/samples.json", lambda d: d["all"].append("Class.Slope"))
        self.refused(folder, "pass1: rows without a passed test, or unknown ones: Class.Slope")
        folder = write_run(os.path.join(self.tmp.name, "done"))
        os.remove(os.path.join(folder, "pass2", "done"))
        self.refused(folder, "pass2 is not finished")
        folder = write_run(os.path.join(self.tmp.name, "chunks"))
        self.edit(folder, "pass2/samples.json", lambda d: d["samples"][2]["chunks"][0].update(x=99))
        self.refused(folder, "other chunks for Typical")

    def test_same_run_changes_nothing(self):
        run = self.run_of("a")
        judged = pr.Judged(run, copy.deepcopy(run))
        self.assertEqual(judged.level, "green")
        self.assertEqual(set(judged.changes.values()), {0.0})

    def test_a_slower_stage_is_yellow_until_explained(self):
        old, new = self.run_of("a"), self.run_of("b", scale={"Biome.Jungle/light": 1.2})
        judged = pr.Judged(new, old)
        self.assertEqual([f.name for f in judged.findings], ["Biome.Jungle/light"])
        self.assertEqual(judged.level, "yellow")
        new["explained"]["Biome.Jungle/light"] = "More leaves."
        self.assertEqual(pr.Judged(new, old).level, "green")

    def test_a_change_within_the_spread_is_none(self):
        old, new = self.run_of("a", noise=0.04), self.run_of("b", noise=0.04, scale={"Biome.Jungle/light": 1.03})
        judged = pr.Judged(new, old)
        self.assertEqual(judged.changes["Biome.Jungle", "light"], 0.0)
        self.assertEqual(judged.findings, [])

    def test_passes_far_apart_hide_nothing(self):
        judged = pr.Judged(self.run_of("a", noise=0.3))
        self.assertEqual(len([f for f in judged.findings if f.name.split("/")[1] in MS]), len(ROWS) * len(MS))
        self.assertIn("Biome.Jungle/flight", [f.name for f in judged.findings])
        self.assertIn("the passes differ by 26%", next(f.text for f in judged.findings if f.name == "Class.Ocean/light"))
        old, new = self.run_of("b", noise=0.3), self.run_of("c", scale={"Biome.Jungle/light": 1.4})
        self.assertEqual([(f.name, f.text) for f in pr.Judged(new, old).findings], [("Biome.Jungle/light", "+22% against the last run, but its passes differ by 26%")])

    def test_a_pinned_run_stands_beside_the_run_of_its_chunks(self):
        runs = os.path.join(self.tmp.name, "runs")
        os.makedirs(runs)
        for name, date, how in (("old", "2026-12-01", {}), ("moved", "2026-12-20", {"shift": ROWS}), ("pinned", "2026-12-21", {"pinned": True}), ("next", "2026-12-22", {"shift": ROWS})):
            run = self.run_of(name, **how)
            run["date"] = date
            with open(os.path.join(runs, name + ".json"), "w", encoding="utf-8") as f:
                f.write(pr.dump(run))
        for name, expected in (("pinned", "old.json"), ("next", "moved.json"), ("moved", "old.json")):
            self.assertEqual(os.path.basename(pr.last_accepted(os.path.join(runs, name + ".json"))), expected, name)

    def test_moved_rows_are_not_judged_against_the_last_run(self):
        old, new = self.run_of("a"), self.run_of("b", scale={"Biome.Jungle/light": 1.5}, shift=["Biome.Jungle"])
        judged = pr.Judged(new, old)
        self.assertEqual(judged.moved, ["Biome.Jungle"])
        self.assertIn(f"{len(ROWS) - 1} rows compared with the last run, 1 moved", pr.page(judged))
        self.assertEqual(judged.findings, [])

    def test_limits(self):
        judged = pr.Judged(self.run_of("a", scale={"Volcanic.maar/generation": 1.7}))
        self.assertEqual([(f.level, f.name) for f in judged.findings], [("yellow", "Volcanic.maar/generation")])
        judged = pr.Judged(self.run_of("b", scale={"Class.Ocean/generation": 1.6, "Class.Lowland/generation": 1.6}))
        self.assertEqual((judged.level, judged.findings[0].name), ("red", "Six classes/generation"))

    def test_a_tour_with_holes_is_refused(self):
        def tour(name, change, words):
            folder = write_run(os.path.join(self.tmp.name, name))
            self.edit(folder, "pass2/tour/tour.json", change)
            self.refused(folder, words)

        tour("stop", lambda d: d["stops"].pop(), "no stop, or an unknown one: Land.river")
        tour("half", lambda d: d.update(finished=False, problem="stopped"), "did not finish: stopped")
        tour("short", lambda d: d.update(shortened=True), "cut short")
        tour("window", lambda d: d.update(window="1280 x 720, Windowed"), "not 1920 x 1080")
        tour("focus", lambda d: d["stops"][3]["parts"][2].update(unfocused=7), "Biome.Jungle/flight has 7 frames without the focus")
        tour("part", lambda d: d["stops"][3]["parts"].pop(), "Biome.Jungle was not toured whole")
        tour("errors", lambda d: d.update(errors=2, first_error="NullReferenceException: x\nat y"), "the game logged 2 errors, the first: NullReferenceException: x")
        tour("built", lambda d: d["stops"][0].update(problem="not built"), "Class.Ocean: not built")

    def test_a_goal_run_with_errors_is_refused(self):
        def goal(name, old, new, words):
            folder = write_run(os.path.join(self.tmp.name, name))
            path = os.path.join(folder, "pass2", "goal.txt")
            with open(path, encoding="utf-8") as f:
                text = f.read()
            self.assertIn(old, text)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text.replace(old, new))
            self.refused(folder, words)

        goal("errors", "during the run 0", "during the run 3", "the game logged 3 errors")
        goal("line", "errors logged during the run 0", "", "an unknown number of errors")
        goal("stop", "-1.000,-1.000,0.00,0", "-1.000,-1.000,-1.00,0", "stop after 80: the world was never built")
        goal("start", "-1.000,-1.000,9.10,0", "-1.000,-1.000,-1.00,0", "build, first 20 s: the world was never built")

    def test_a_flight_the_world_did_not_keep_up_with_is_yellow(self):
        judged = pr.Judged(self.run_of("a", scale={"Biome.Jungle/flight/built": 0.9, "Biome.Desert/flight/built": 0.995}))
        self.assertEqual([(f.level, f.name) for f in judged.findings], [("yellow", "Biome.Jungle/flight")])
        self.assertIn("only 90% of the world", judged.findings[0].text)
        self.assertIn("built<br>near it", pr.page(judged))

    def test_frame_times_have_the_goal_as_limit(self):
        judged = pr.Judged(self.run_of("a", scale={"Biome.Jungle/flight": 2.2, "Land.river/turn/max": 30.0}))
        self.assertEqual([(f.level, f.name) for f in judged.findings], [("red", "Biome.Jungle/flight"), ("yellow", "Land.river/turn")])
        judged = pr.Judged(self.run_of("b", scale={"goal": 2.5}))
        self.assertEqual([(f.level, f.name) for f in judged.findings], [("red", "Goal run/flight 80 u/s 30 s")])

    def test_slower_frames_are_yellow_at_the_same_place_only(self):
        old = self.run_of("a")
        judged = pr.Judged(self.run_of("b", scale={"Biome.Jungle/turn": 1.3}), old)
        self.assertEqual([(f.level, f.name) for f in judged.findings], [("yellow", "Biome.Jungle/turn")])
        judged = pr.Judged(self.run_of("c", scale={"Biome.Jungle/turn": 1.3}, shift=["Biome.Jungle"]), old)
        self.assertEqual(judged.findings, [])

    def test_the_players_half_is_checked_after_every_pass(self):
        folder = write_run(os.path.join(self.tmp.name, "half"))
        one = os.path.join(folder, "pass1")
        self.assertEqual(pr.main(["check-player", one]), 0)
        self.edit(folder, "pass1/tour/tour.json", lambda d: d["stops"][0]["parts"][0].update(unfocused=3))
        self.assertEqual(pr.main(["check-player", one]), 2)
        self.assertEqual(pr.main(["check-player", one, "--dry"]), 0)
        os.remove(os.path.join(one, "goal.txt"))
        self.assertEqual(pr.main(["check-player", one, "--dry"]), 2)
        self.assertEqual(pr.main(["check-player", one, "--dry", "--only"]), 0)

    def test_the_players_half_can_come_later(self):
        folder, out = write_run(os.path.join(self.tmp.name, "later")), os.path.join(self.tmp.name, "out")
        self.edit(folder, "run.json", lambda d: d.update(player=False))
        self.assertEqual(pr.main(["collect", folder, "--out", out]), 0)
        path = os.path.join(out, os.listdir(out)[0])
        result = pr.read(path)
        result["explained"] = {"Biome.Jungle/light": "known"}
        with open(path, "w", encoding="utf-8") as f:
            f.write(pr.dump(result))
        self.edit(folder, "run.json", lambda d: d.update(player=True))
        self.assertEqual(pr.main(["collect", folder, "--out", out]), 0)
        self.assertEqual((len(os.listdir(out)), pr.read(path)["explained"], "places" in pr.read(path)), (1, {"Biome.Jungle/light": "known"}, True))
        other = write_run(os.path.join(self.tmp.name, "other"), scale={"Biome.Jungle/light": 2})
        self.assertEqual(pr.main(["collect", other, "--out", out]), 2)

    def test_a_run_without_the_player_says_so(self):
        folder = write_run(os.path.join(self.tmp.name, "a"))
        self.edit(folder, "run.json", lambda d: d.update(player=False))
        run = pr.collect(folder)
        self.assertNotIn("places", run)
        self.assertEqual([f.name for f in pr.Judged(run).findings], ["Game/frame times"])
        self.assertIn("no frame times", pr.page(pr.Judged(run)))
    def test_everyday_benchmarks_far_apart_are_yellow(self):
        old, new = self.run_of("a"), self.run_of("b")
        old["everyday"]["Intervals"], new["everyday"]["Intervals"] = [1.0, 1.0], [1.0, 1.9]
        self.assertEqual([(f.level, f.name) for f in pr.Judged(new, old).findings], [("yellow", "Intervals")])
        new["everyday"]["Intervals"] = [1.2, 1.2]
        self.assertEqual([f.text for f in pr.Judged(new, old).findings], ["+20% against the last run"])

    def test_another_computer_or_setting_stands_first(self):
        old, new = self.run_of("a"), self.run_of("b", scale={"Biome.Jungle/light": 1.2})
        new["machine"]["gpu"], new["unity"], new["seed"], new["workers"] = "B GPU", "6000.4.1f1", 7, 11
        judged = pr.Judged(new, old)
        self.assertEqual([f.name for f in judged.findings], ["Run/Unity", "Run/seed", "Run/worker threads", "Run/graphics card", "Biome.Jungle/light"])
        self.assertEqual(judged.level, "yellow")
        self.assertIn("worker threads: 13 in the last run, 11 in this one", pr.verdict(judged))

    def test_nothing_compared_is_not_green(self):
        judged = pr.Judged(self.run_of("b", shift=ROWS), self.run_of("a"))
        self.assertEqual((judged.level, [f.name for f in judged.findings]), ("yellow", ["Run/comparison"]))
        self.assertEqual(pr.Judged(self.run_of("c")).level, "green", "the first run of all has nothing to compare with")

    def test_busy_other_programs_are_yellow(self):
        calm, busy = ({"where": f"Pass {n}, Editor", "used": used, "seconds": 700, "most": "opera 90 s"} for n, used in ((1, 200), (2, 900)))
        judged = pr.Judged(self.run_of("a", others=[calm, busy]))
        self.assertEqual([(f.level, f.name) for f in judged.findings], [("yellow", "Run/Pass 2, Editor")])
        self.assertIn("1.3 processor cores busy, most of it opera 90 s", judged.findings[0].text)

    def test_a_try_is_no_result(self):
        for name, how in (("one", {"passes": 1}), ("short", {"everyday": False})):
            folder = write_run(os.path.join(self.tmp.name, name), **how)
            with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()) as err:
                self.assertEqual(pr.main(["collect", folder]), 2)
                self.assertIn("a try, not a result", err.getvalue())
                self.assertEqual(pr.main(["collect", folder, "--out", os.path.join(folder, "try")]), 0)

    def test_exit_code_of_a_yellow_page_is_not_that_of_a_crash(self):
        path = os.path.join(self.tmp.name, "r.json")
        with open(path, "w", encoding="utf-8") as f:
            f.write(pr.dump(self.run_of("a", noise=0.3)))
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(pr.main(["report", path, "--alone"]), 10)

    def test_command_line_takes_the_last_accepted_run(self):
        runs = os.path.join(self.tmp.name, "runs")
        with contextlib.redirect_stdout(io.StringIO()) as out, contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(pr.main(["collect", write_run(os.path.join(self.tmp.name, "a")), "--out", runs]), 0)
            self.assertEqual(pr.main(["collect", os.path.join(self.tmp.name, "a"), "--out", runs]), 0, "the same passes again")
            path = out.getvalue().splitlines()[0]
            older = pr.read(path)
            older["date"], older["commit"] = "2026-12-28T01:00:00", "b" * 40
            with open(os.path.join(runs, "2026-12-28-bbbbbbbb.json"), "w", encoding="utf-8") as f:
                f.write(pr.dump(older))
            self.assertEqual(pr.main(["report", path]), 0)
        with open(os.path.splitext(path)[0] + ".html", encoding="utf-8") as f:
            self.assertIn("bbbbbbbb", f.read())
        self.assertIsNone(pr.last_accepted(os.path.join(runs, "2026-12-28-bbbbbbbb.json")))

    def test_dump_has_a_line_per_row_and_reads_back(self):
        run = self.run_of("a")
        text = pr.dump(run)
        self.assertEqual(json.loads(text), run)
        self.assertEqual(sum(line.lstrip().startswith('"Biome.') for line in text.splitlines()), 4, "two rows and two places")


def sample_page(path):
    with tempfile.TemporaryDirectory() as tmp:
        old = pr.collect(write_run(os.path.join(tmp, "a")))
        new = pr.collect(write_run(os.path.join(tmp, "b"), scale={"Biome.Jungle/light": 1.2, "Volcanic.maar/generation": 1.7, "Cave.geode/points": 0.8, "Biome.Jungle/flight": 2.2, "Land.river/turn/max": 30.0, "Biome.Desert/turn": 0.7}, shift=["Land.river"]))
        new["explained"]["Biome.Jungle/light"] = "The jungle has denser leaves since this version."
        with open(path, "w", encoding="utf-8") as f:
            f.write(pr.page(pr.Judged(new, old), "made up"))


class Compare(unittest.TestCase):
    """compare_eval.py: which starts count, and what is said against the limit."""

    def compare(self, limit, *more, stage="", **starts):
        """starts: _1A=(control, row) or (control, row, rows with the focus); stage: another one for the control"""
        with tempfile.TemporaryDirectory() as folder:
            with open(os.path.join(folder, "rows"), "w") as file:
                file.write(f"control|Biome.A|control|-{'|' + stage if stage else ''}\nmoss|Biome.B|moss|{limit}\n")
            for start, (control, row, *focus) in starts.items():
                done = os.path.join(folder, f"{start[1:-1]}-{start[-1]}", "pass1")
                os.makedirs(done)
                for name, group, value in (("control", "Biome.A", control), ("moss", "Biome.B", row)):
                    with open(os.path.join(done, name + ".json"), "w") as file:
                        json.dump({"Results": [{"SampleGroups": [{"Name": f"{group}/{name == 'control' and stage or 'generation'}", "Median": value}]}]}, file)
                with open(os.path.join(done, "focused"), "w") as file:
                    file.write("x 1\n" * (focus[0] if focus else 2))
                open(os.path.join(done, "done"), "w").close()
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                ce.main([folder, *more])
            return out.getvalue()

    CALM = {"_1A": (7.0, 8.0), "_2B": (7.02, 8.12), "_3B": (7.0, 8.10), "_4A": (7.0, 8.02)}

    def test_the_chunks_of_a_result_as_a_pinned_list(self):
        runs = os.path.join(os.path.dirname(os.path.abspath(pr.__file__)), "..", "Performance", "runs")
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "pinned.json")
            self.assertEqual(0, pr.main(["pinned", os.path.join(runs, "2026-12-29-5264ebf7.json"), path]))
            with open(path) as file:
                given = json.load(file)
        rows = {s["row"]: s for s in given["samples"]}
        self.assertEqual(73, len(rows))
        self.assertEqual({"x": 0, "z": -16}, rows["Class.Ocean"]["chunks"][0])
        self.assertNotIn("eye", rows["Class.Ocean"])
        self.assertEqual(130.6, round(rows["Biome.Jungle"]["eye"]["y"], 1))

    def test_the_limit(self):
        self.assertIn("+0.090 ms after the control's +0.010: HELD (0.3)", self.compare(0.3, **self.CALM))
        self.assertIn("OVER THE LIMIT (0.05)", self.compare(0.05, **self.CALM))
        self.assertIn("UNDECIDED against the limit 0.095", self.compare(0.095, **self.CALM))
        self.assertIn("HELD (0.3)", self.compare(0.3, stage="light", **self.CALM))
        self.assertIn("no limit", self.compare("-", **self.CALM))
        self.assertEqual("", self.compare(0.3, "--again", **self.CALM).strip())

    def test_a_disturbed_start_is_repeated_and_does_not_count(self):
        slow = {**self.CALM, "_3B": (7.4, 8.9)}
        self.assertEqual("B", self.compare(0.3, "--again", **slow).strip())
        said = self.compare(0.3, **slow)
        self.assertIn("NO VERDICT", said)
        self.assertIn("* 3-B was disturbed and does not count: control +5", said)
        slow["_r1B"] = (7.0, 8.10)
        self.assertEqual("", self.compare(0.3, "--again", **slow).strip())
        self.assertIn("+0.090 ms after the control's +0.010: HELD (0.3)", self.compare(0.3, **slow))
        self.assertEqual("A", self.compare(0.3, "--again", **{**self.CALM, "_4A": (7.0, 8.0, 1)}).strip())
        twice = {**self.CALM, "_5A": (7.0, 8.0), "_6B": (7.4, 8.9), "_7B": (7.4, 8.9), "_8A": (7.0, 8.0)}
        self.assertIn("LOOK: only starts of B", self.compare(0.3, **twice))
        self.assertEqual("B B", self.compare(0.3, "--again", **twice).strip())

    def test_a_trial_gets_no_verdict(self):
        self.assertIn("NO VERDICT", self.compare(0.3, _dryA=(7.0, 8.0, 0), _dryB=(7.0, 8.0, 0)))


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1].endswith(".html"):
        sample_page(sys.argv.pop(1))
    unittest.main()
