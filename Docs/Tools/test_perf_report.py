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

ROWS = ["Class.Ocean", "Class.Lowland", "Typical", "Biome.Jungle", "Biome.Desert", "Volcanic.maar", "Cave.geode", "Land.river"]
MS = {"generation": 7.0, "light": 2.5, "colliders": 4.0, "points": 2.0}


def write_run(folder, passes=2, scale=None, shift=None, rows=ROWS, noise=0.01, pinned=False, everyday=True, others=()):
    """A run folder as run.sh leaves it. scale: row/stage -> factor; shift: rows whose chunks lie elsewhere."""
    os.makedirs(folder, exist_ok=True)
    with open(os.path.join(folder, "run.json"), "w", encoding="utf-8") as f:
        json.dump({"date": "2026-12-30T01:00:00", "commit": "a" * 40, "workers": 13, "passes": passes, "only": "", "pinned": pinned, "checks": ["Focus held."], "others": list(others)}, f)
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
            samples.append({"row": row, "chunks": [{"x": at + i, "z": k} for k in range(8)], "lost": [], "pinned": pinned})
        head = {"Hardware": {"ProcessorType": "A CPU ", "ProcessorCount": 16, "GraphicsDeviceName": "A GPU", "SystemMemorySizeMB": 32768, "OperatingSystem": "An  OS", "DeviceName": "somebody"},
                "Player": {"GraphicsApi": "Direct3D11"}, "Editor": {"Version": "6000.3.28f1"}}
        for name, results in (("suite", tests), ("everyday", [{"Name": "x", "SampleGroups": [{"Name": "Intervals", "Samples": [1.0 + 0.001 * p] * 20}]}])):
            if name == "everyday" and not everyday:
                continue
            with open(os.path.join(folder, f"pass{p}", name + ".json"), "w", encoding="utf-8") as f:
                json.dump({**head, "Results": results}, f)
            with open(os.path.join(folder, f"pass{p}", name + ".xml"), "w", encoding="utf-8") as f:
                f.write("<r>" + "".join(f'<test-case name="Row(&quot;{row}&quot;)" result="Passed"/>' for row in rows) + "</r>")
        with open(os.path.join(folder, f"pass{p}", "samples.json"), "w", encoding="utf-8") as f:
            json.dump({"seed": 1337, "all": rows, "samples": samples}, f)
        with open(os.path.join(folder, f"pass{p}", "done"), "w", encoding="utf-8"):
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
        self.assertEqual(len(judged.findings), len(ROWS) * len(MS))
        self.assertIn("the passes differ by 26%", judged.findings[0].text)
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
            self.assertEqual(pr.main(["collect", os.path.join(self.tmp.name, "a"), "--out", runs]), 2, "never over an older result")
            path = out.getvalue().strip()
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
        self.assertEqual(sum(line.lstrip().startswith('"Biome.') for line in text.splitlines()), 2)


def sample_page(path):
    with tempfile.TemporaryDirectory() as tmp:
        old = pr.collect(write_run(os.path.join(tmp, "a")))
        new = pr.collect(write_run(os.path.join(tmp, "b"), scale={"Biome.Jungle/light": 1.2, "Volcanic.maar/generation": 1.7, "Cave.geode/points": 0.8}, shift=["Land.river"]))
        new["explained"]["Biome.Jungle/light"] = "The jungle has denser leaves since this version."
        with open(path, "w", encoding="utf-8") as f:
            f.write(pr.page(pr.Judged(new, old), "made up"))


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1].endswith(".html"):
        sample_page(sys.argv.pop(1))
    unittest.main()
