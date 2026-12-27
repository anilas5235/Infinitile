"""Checks select_tests.py: what it picks for files whose tests are known, and what a merge from master repeats.

    python Docs/Tools/test_select_tests.py
"""
import os
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import select_tests as st  # noqa: E402

S = "Assets/Engine/Scripts/"
RENDER, UI, CAVES, GEOLOGY = S + "Render/GpuCuller.cs", "Assets/Scripts/UI/HudInput.cs", S + "WorldGen/Caves/Worms.cs", S + "WorldGen/Geology/VolcanoShapes.cs"
SHARED, DOC, TILE = S + "Jobs/Core/VoxelEngineScheduler.cs", "Docs/README.md", "Assets/Engine/Resources/Artwork/KenneyDerived/moss.png"
RULES = st.load_rules()


def picked(*paths):
    return st.select(list(paths), RULES)


def repeated(own, incoming):
    return set(st.repeat(set(own), incoming, RULES).parts)


class Select(unittest.TestCase):
    def test_the_files_used_here_exist(self):
        for path in (RENDER, UI, CAVES, GEOLOGY, SHARED, DOC):
            self.assertTrue(os.path.exists(os.path.join(st.ROOT, path)), path)

    def test_documents_need_nothing(self):
        self.assertEqual({}, picked(DOC, ".claude/skills/unity-tests/SKILL.md").parts)

    def test_an_asset_needs_smoke_and_the_chunk_hashes(self):
        self.assertEqual({"Smoke", "ChunkHash"}, set(picked(TILE, TILE + ".meta").parts))

    def test_rendering_runs_the_engine_not_the_world(self):
        s = picked(RENDER)
        self.assertEqual(st.BASE, s.areas())
        self.assertIn("PlayMode", s.parts)
        self.assertNotIn("Window", s.parts)
        self.assertIn("Window", picked(UI).parts)

    def test_a_world_change_runs_every_plain_test_and_its_own_slow_ones(self):
        s = picked(CAVES)
        self.assertEqual(st.AREAS, s.areas())
        self.assertLessEqual(set(s.slow()), {"Caves"})

    def test_a_shared_or_unknown_file_runs_everything(self):
        for path in (SHARED, "Assets/Engine/Scripts/NewFolder/New.cs", "SomeNewFolder/file.txt"):
            s = picked(path)
            self.assertEqual(st.AREAS, s.areas(), path)
            self.assertEqual(s.has_slow, set(s.slow()), path)

    def test_the_core_of_the_generator_runs_the_whole_world(self):
        s = picked(S + "WorldGen/Core/Hash.cs")
        self.assertEqual(st.AREAS, s.areas())
        self.assertEqual(s.has_slow & set(st.WORLD), set(s.slow()))
        self.assertNotIn("Window", s.parts)

    def test_a_document_beside_code_takes_nothing_away(self):
        self.assertEqual(set(picked(SHARED).parts), set(picked(DOC, SHARED).parts))

    def test_a_fixture_other_fixtures_use_brings_their_area(self):
        self.assertIn("Flora", picked(st.TESTS + "CaveCarverTests.cs").parts)

    def test_a_pin_a_new_voxel_moves_stays_with_the_voxels(self):
        self.assertEqual({"Smoke", "ChunkHash"}, {p for p in picked(TILE, st.TESTS + "PointBuildTests.cs").parts})

    def test_a_type_the_world_tests_name_brings_their_area(self):
        self.assertIn("Caves", picked(S + "Render/CaveWaterTint.cs").parts)


class Repeat(unittest.TestCase):
    def test_other_areas_and_documents_repeat_nothing(self):
        self.assertEqual(set(), repeated([RENDER], [DOC, CAVES]))
        self.assertEqual(set(), repeated([CAVES], [RENDER]))
        self.assertEqual(set(), repeated([DOC], [SHARED]))

    def test_the_same_area_or_a_shared_file_repeats_the_branch(self):
        self.assertEqual(set(picked(RENDER).parts), repeated([RENDER], [UI]))
        self.assertEqual(set(picked(RENDER).parts), repeated([RENDER], [SHARED]))

    def test_two_world_areas_repeat_the_chunk_hashes(self):
        self.assertEqual({"ChunkHash"}, repeated([CAVES], [GEOLOGY]))

    def test_a_shared_branch_repeats_the_area_that_came_in(self):
        parts = repeated([SHARED], [CAVES])
        self.assertIn("Caves", parts)
        self.assertNotIn("Engine", parts)

    def test_own_later_changes_run_in_full(self):
        self.assertEqual(set(picked(RENDER).parts), repeated([RENDER, DOC], [RENDER]))
        self.assertEqual(set(), repeated([RENDER, DOC], [DOC]))

    def test_new_voxels_from_master_repeat_smoke(self):
        self.assertEqual({"Smoke", "ChunkHash"}, repeated([RENDER], [TILE]))


    def test_a_file_with_two_areas_counts_in_both(self):
        self.assertIn("Caves", repeated([S + "Render/CaveWaterTint.cs"], [CAVES]))
        self.assertEqual(set(picked(RENDER).parts), repeated([RENDER], [S + "Jobs/Light/LightPropagationJob.cs"]))

    def test_a_voxel_branch_repeats_its_minute_for_any_code(self):
        self.assertEqual({"Smoke", "ChunkHash"}, repeated([TILE], [CAVES]))
        self.assertEqual(set(), repeated([TILE], [DOC]))


class Runs(unittest.TestCase):
    def test_a_run_for_explicit_tests_leaves_nothing_out(self):
        for name, _, _, filters, _ in st.unity_runs(picked(SHARED)) + st.big_runs(True):
            self.assertEqual(name in ("Slow", "Window"), "!" not in filters, name)

    def test_the_slow_tests_have_their_own_run(self):
        self.assertEqual({"EditMode", "Slow", "PlayMode", "Window"}, {r[0] for r in st.unity_runs(picked(SHARED))})
        self.assertEqual(["EditMode", "PlayMode"], [r[0] for r in st.unity_runs(picked(RENDER))])


class Files(unittest.TestCase):
    def test_the_last_green_run_in_a_log(self):
        with tempfile.TemporaryDirectory() as folder:
            log = os.path.join(folder, "log.md")
            self.assertIsNone(st.last_green(log))
            with open(log, "w", encoding="utf-8") as file:
                file.write("# Daily\n- 2026-01-01 20:00 1111111a GREEN 30 min | x\n- 2026-01-02 20:00 2222222b PARTIAL 20 min | x\n- 2026-01-03 20:00 3333333c RED 30 min | x\n")
            self.assertEqual("1111111a", st.last_green(log))

    def test_a_failed_tear_down_counts(self):
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "r.xml")
            with open(path, "w", encoding="utf-8") as file:
                file.write('<test-run result="Failed"><test-suite fullname="All" result="Failed" site="Child"><test-suite fullname="X" result="Failed" site="TearDown">'
                           '<failure><message><![CDATA[broken]]></message></failure><test-case fullname="X.A" result="Passed" duration="0.1" /></test-suite></test-suite></test-run>')
            self.assertEqual([("X (TearDown)", "broken")], [(c["fullname"], c["message"]) for c in st.Results(path).failed()])

    def test_results_name_failures_and_slow_tests(self):
        case = '<test-case name="{0}" fullname="Engine.Tests.EditMode.X.{0}" result="{1}" duration="{2}"><properties>{3}</properties>{4}</test-case>'
        slow = '<property name="Category" value="Slow" />'
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "r.xml")
            with open(path, "w", encoding="utf-8") as file:
                file.write("<test-run>" + case.format("A", "Passed", "7,5", "", "") + case.format("B", "Passed", "9.0", slow, "")
                           + '<test-suite type="ParameterizedMethod" fullname="Engine.Tests.EditMode.X.D"><properties>' + slow + "</properties>"
                           + case.format("D(1)", "Passed", "9.0", "", "").replace("<test-case", '<test-case classname="Engine.Tests.EditMode.X" methodname="D"') + "</test-suite>"
                           + case.format("C", "Failed", "0.1", "", "<failure><message><![CDATA[wrong]]></message></failure>") + "</test-run>")
            r = st.Results(path)
        self.assertEqual(["Engine.Tests.EditMode.X.A"], [c["fullname"] for c in r.grown()])
        self.assertEqual(["wrong"], [c["message"] for c in r.failed()])


if __name__ == "__main__":
    unittest.main()
