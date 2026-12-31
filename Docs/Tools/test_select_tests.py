"""Checks select_tests.py: what it picks for files whose tests are known, and what a merge from master repeats.

    python Docs/Tools/test_select_tests.py
"""
import contextlib
import datetime
import io
import os
import re
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest import mock

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import editor_queue as eq  # noqa: E402
import quiet_unity  # noqa: E402
import select_tests as st  # noqa: E402

S = "Assets/Engine/Scripts/"
RENDER, UI, CAVES, GEOLOGY = S + "Render/GpuCuller.cs", "Assets/Scripts/UI/HudInput.cs", S + "WorldGen/Caves/CaveDecor.cs", S + "WorldGen/Geology/VolcanoShapes.cs"
SHARED, DOC, TILE = S + "VoxelConfig/Data/Voxel/Voxel.cs", "Docs/README.md", "Assets/Engine/Resources/Artwork/KenneyDerived/moss.png"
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
        self.assertEqual(st.BASE + st.WORLD, s.areas())
        self.assertLessEqual(set(s.slow()), {"Caves"})

    def test_a_shared_or_unknown_file_runs_every_plain_test_and_no_slow_one(self):
        for path in (SHARED, S + "Jobs/Chunk/ChunkPasses.cs", "Assets/Engine/Scripts/NewFolder/New.cs", "SomeNewFolder/file.txt"):
            s = picked(path)
            self.assertEqual(st.BASE + st.WORLD, s.areas(), path)
            self.assertEqual([], s.slow(), path)
            self.assertIn("PlayMode", s.parts, path)
            self.assertNotIn("Window", s.parts, path)

    def test_a_file_that_only_decides_when_work_runs_needs_no_world_test(self):
        for path in (S + "Settings/SchedulerSettings.cs", S + "Jobs/Core/JobWorkers.cs", S + "Jobs/Core/FrameBudget.cs", S + "Jobs/Core/DataJobStateHandler.cs"):
            self.assertEqual({*st.BASE, "PlayMode"}, set(picked(path).parts), path)

    def test_a_changed_fixture_brings_its_slow_tests_only_when_it_has_some(self):
        self.assertEqual(["Caves"], picked(st.TESTS + "RiverStretchTests.cs").slow())
        self.assertEqual([], picked(st.TESTS + "DensityCaveTests.cs").slow())

    def test_what_is_left_out_is_named(self):
        self.assertIn("PlayMode", st.left_out(picked(TILE)))
        self.assertIn("the plain tests of Terrain, Biomes, Water, Caves, Geology, Flora, Body, UI, Wind, Saves, Inventory, WorldStart", st.left_out(picked(RENDER)))
        self.assertIn("the plain tests of Body, UI, Wind, Saves, Inventory, WorldStart", st.left_out(picked(SHARED)))

    def test_the_estimate_grows_with_the_set(self):
        times = [st.minutes(picked(p)) for p in (DOC, TILE, RENDER, SHARED, S + "WorldGen/Core/Hash.cs")]
        self.assertEqual(sorted(times), times)
        self.assertEqual(0, times[0])

    def test_the_core_of_the_generator_runs_the_whole_world(self):
        s = picked(S + "WorldGen/Core/Hash.cs")
        self.assertEqual(st.BASE + st.WORLD, s.areas())
        self.assertEqual(s.has_slow & set(st.WORLD), set(s.slow()))
        self.assertNotIn("Window", s.parts)

    def test_the_edge_cases_of_the_body_run_for_what_moves_or_edits_round_it_only(self):
        play = lambda s: next((run[3] for run in st.unity_runs(s) if run[0] == "PlayMode"), "!^AreaBody$")
        for path in (S + "World/Collision/VoxelBoxMover.cs", S + "World/VoxelPlacement.cs", S + "World/ChunkManager.cs", "Assets/Scripts/Player/PlayerBody.cs",
                     "Assets/Engine/Tests/Shared/BodyWatch.cs", "Assets/Engine/Tests/PlayMode/PlayerEdgeCaseTests.cs"):
            self.assertIn("Body", picked(path).parts, path)
            self.assertNotIn("AreaBody", play(picked(path)), path)
        for path in (TILE, CAVES, RENDER, UI, SHARED, DOC, S + "WorldGen/Core/Hash.cs", S + "Jobs/Core/VoxelEngineScheduler.cs", S + "World/ChunkPool.cs", "SomeNewFolder/file.txt"):
            self.assertNotIn("Body", picked(path).parts, path)
            self.assertIn("!^AreaBody$", play(picked(path)), path)

    def test_the_page_of_the_controls_runs_for_the_menus_and_the_keys_only(self):
        play = lambda s: next((run[3] for run in st.unity_runs(s) if run[0] == "PlayMode"), "!^AreaUI$")
        for path in (UI, S + "Controls/KeyTable.cs", "Assets/InputSystem_Actions.inputactions", "Assets/Scripts/Player/LookController.cs",
                     "Assets/Scripts/Player/ControlSettings.cs", "Assets/Engine/Tests/PlayMode/ControlsPageTests.cs",
                     "Assets/Scenes/SampleScene.unity", "Assets/Art/Fonts/LilitaOne-Regular.ttf"):
            self.assertIn("UI", picked(path).parts, path)
            self.assertNotIn("AreaUI", play(picked(path)), path)
        for path in (TILE, CAVES, RENDER, SHARED, DOC, S + "World/ChunkManager.cs", "Assets/Scripts/Player/PlayerBody.cs"):
            self.assertIn("!^AreaUI$", play(picked(path)), path)

    def test_the_inventory_and_the_way_into_the_game_scene_run_for_their_own_files_only(self):
        for area, paths in {"Inventory": ("Assets/Scripts/Inventory/PlayerInventory.cs", S + "Inventory/BlockInventory.cs", "Assets/Scripts/UI/Hud/HudController.Hotbar.cs",
                                          "Assets/Scripts/Player/VoxelEditor.cs"),
                            "WorldStart": ("Assets/Scripts/Measuring/WorldStartProbe.cs", S + "World/GameScene.cs", S + "Diagnostics/WorldStartTimes.cs",
                                           "ProjectSettings/EditorBuildSettings.asset")}.items():
            for path in (*paths, "Assets/Scenes/SampleScene.unity"):
                self.assertIn(area, picked(path).parts, path)
            for path in (TILE, CAVES, RENDER, UI, SHARED, DOC, S + "World/ChunkManager.cs", S + "Diagnostics/GoalRunner.cs"):
                self.assertNotIn(area, picked(path).parts, path)

    def test_the_loader_runs_everything_and_the_saves(self):
        s = picked(S + "Jobs/Chunk/ChunkScheduler.cs")
        self.assertEqual({*st.BASE, *st.WORLD, "Saves"}, set(s.areas()))
        self.assertIn("Saves", picked(S + "World/Saves/KeptChunks.cs").parts)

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

    def test_churn_is_left_out_only_while_nobody_committed_it(self):
        settings, git = "ProjectSettings/ProjectVersion.txt", st.git
        try:
            for committed, expected in ((settings, set(picked(CAVES).parts)), ("", set())):
                st.git = lambda *a, c=committed: git(*a) if a[0] != "diff" and ("--others" not in a or "--cached" in a) else c if "abc" in a else settings if "HEAD" in a else ""
                self.assertEqual(expected, set(st.again("abc", [CAVES], RULES).parts))
        finally:
            st.git = git

    def test_on_master_every_change_since_the_tested_commit_counts(self):
        def fake(*words):
            return {"merge-base": "abc\n", "rev-parse": "abc\n"}.get(words[0]) or (RENDER if words[0] == "diff" and "old" in words else "")

        for head, expected in (("abc\n", set(picked(RENDER).parts)), ("branch\n", set())):
            shown = []
            with mock.patch.object(st, "git", lambda *w, h=head: h if w[0] == "rev-parse" else fake(*w)), mock.patch.object(st, "report", lambda s, *_: shown.append(set(s.parts))), \
                    mock.patch.object(sys, "argv", ["select_tests.py", "--tested", "old"]), mock.patch.object(sys, "stdout", mock.Mock()):
                st.main()
            self.assertEqual([expected], shown)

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
        for name, _, _, filters, _ in st.unity_runs(picked(CAVES, UI)) + st.big_runs():
            self.assertEqual(name in ("Slow", "SlowPlayMode", "Window", "Gate"), "!" not in filters, name)

    def test_only_the_timing_gates_start_on_the_screen(self):
        for run in st.unity_runs(picked(CAVES, UI)) + st.big_runs():
            args, editor, gate = st.command(run, "out"), run[0] == "Window", run[0] == "Gate"
            self.assertEqual(not editor and not gate, "-batchmode" in args, run[0])
            with mock.patch.object(st.quiet_unity, "QuietProcess") as quiet, mock.patch.object(st.subprocess, "Popen") as loud:
                st.start_unity(args, run[4])
            self.assertEqual((0, 1) if gate else (1, 0), (quiet.call_count, loud.call_count), run[0])
            if not gate:
                self.assertEqual(editor, quiet.call_args.kwargs["editor"], run[0])
            shown = st.shown_command(args, run[4])
            self.assertEqual((not gate, gate, editor), ("quiet_unity.py" in shown, "Unity.exe" in shown, "--editor" in shown), run[0])
        self.assertNotIn(st.SCREEN, {r[4] for r in st.big_runs(timing=False)})

    def test_the_slow_tests_have_their_own_run(self):
        self.assertEqual({"EditMode", "Slow", "PlayMode", "Window"}, {r[0] for r in st.unity_runs(picked(CAVES, UI))})
        self.assertEqual(["EditMode", "PlayMode"], [r[0] for r in st.unity_runs(picked(RENDER))])


    def test_a_start_waits_for_timing_runs_places_and_memory(self):
        def why(queue="", window=False, unitys=1, windows=0, free=10.0):
            return st.why_not_start(queue, window, unitys, windows, free)

        self.assertIsNone(why())
        self.assertIsNone(why("EDITOR2: TAKEN since 15:41 by x: tests, no window, no timing\n- 14:50 EDITOR: timing over\nEDITOR3: FREE, last: timing"))
        self.assertIn("EDITOR2", why("EDITOR: FREE\nEDITOR2: TAKEN since 15:41 by x: Timing of the leaves"))
        self.assertIn("EDITOR", why("EDITOR: TAKEN by x: ABBA, two builds"))
        for state in ("TIMING since 12:00 by x", "CLOSED, TIMING WINDOW since 12:00", "TAKEN by x: timings of the clouds", "TAKEN by x: goal run", "TAKEN by x: no window, timing of the leaves"):
            self.assertIsNotNone(why("EDITOR: " + state), state)
        for state in ("TAKEN by x: no window or timing", "TAKEN by x: no-timing", "TAKEN by x: fix of the timing gate, no timing", "TAKEN by x: tests, no ABBA"):
            self.assertIsNone(why("EDITOR: " + state), state)
        self.assertIn("4", why(unitys=4))
        self.assertIsNone(why(unitys=3))
        self.assertIn("1 may", why("LIMIT: 1 (the owner plays)"))
        self.assertIn("window", why(window=True, windows=1))
        self.assertIsNone(why(windows=1))
        self.assertIn("5.9 GB", why(free=5.9))

    def test_a_lock_line_is_taken_read_back_and_freed(self):
        with tempfile.TemporaryDirectory() as folder:
            queue = os.path.join(folder, "queue.md")

            def write(state):
                with open(queue, "wb") as file:
                    file.write(b"# Queue\r\nEDITOR: TAKEN since 10:00 by other: x\r\nEDITOR2: " + state + b"\r\n- 09:00 EDITOR2: old\xe4\r\n")

            write(b"FREE since 9:00")
            self.assertEqual((True, None), st.take_line(queue, "EDITOR2", "tests", "a run", 0))
            self.assertRegex(st.line_state(queue, "EDITOR2"), r"^TAKEN since .* by tests: a run, no timing$")
            self.assertIsNone(st.why_not_start("EDITOR2: " + st.line_state(queue, "EDITOR2"), False, 0, 0, 10))
            self.assertEqual((False, None), st.take_line(queue, "EDITOR2", "tests", "again", 0))
            self.assertIn("not free", st.take_line(queue, "EDITOR", "tests", "a run", 0)[1])
            self.assertIn("not free", st.take_line(queue, "EDITOR2", "test", "a run", 0)[1])
            write(b"FREE since 9:00. NEXT: trees")
            self.assertIn("NEXT: trees", st.take_line(queue, "EDITOR2", "tests", "a run", 0)[1])
            self.assertEqual((True, None), st.take_line(queue, "EDITOR2", "trees", "a run", 0))
            write(b"TAKEN since 10:00 2026-01-01 by other: x, asked for by tests")
            self.assertIn("not free", st.take_line(queue, "EDITOR2", "tests", "a run", 0)[1])
            self.assertIn("no line", st.take_line(queue, "EDITOR9", "tests", "a run", 0)[1])
            write(b"FREE since 9:00")
            sleep = st.time.sleep
            try:
                st.time.sleep = lambda _: write(b"TAKEN since 10:01 by other: quicker")
                taken, why = st.take_line(queue, "EDITOR2", "tests", "a run")
            finally:
                st.time.sleep = sleep
            self.assertFalse(taken)
            self.assertIn("quicker", why)
            write(b"FREE since 9:00")
            args = type("A", (), {"queue": queue, "line": "EDITOR2", "name": "tests"})
            seen = []
            with self.assertRaises(ZeroDivisionError):
                st.on_the_line(args, "a run", lambda: seen.append(st.line_state(queue, "EDITOR2")) or 1 / 0)
            self.assertIn("by tests", seen[0])
            self.assertTrue(st.line_state(queue, "EDITOR2").startswith("FREE"))
            st.on_the_line(args, "a run", lambda: write(b"TAKEN since 10:05 by other: TIMING"))
            self.assertEqual("TAKEN since 10:05 by other: TIMING", st.line_state(queue, "EDITOR2"))
            write(b"FREE since 9:00")

            def interrupted(_):
                raise KeyboardInterrupt

            try:
                st.time.sleep = interrupted
                with self.assertRaises(KeyboardInterrupt):
                    st.take_line(queue, "EDITOR2", "tests", "a run")
            finally:
                st.time.sleep = sleep
            self.assertTrue(st.line_state(queue, "EDITOR2").startswith("FREE"))
            writers = [threading.Thread(target=lambda n=n: [st.write_line(queue, "EDITOR", f"TAKEN by {n}", f"note {n} {k}") for k in range(10)]) for n in range(4)]
            for writer in writers:
                writer.start()
            for writer in writers:
                writer.join()
            self.assertEqual(40, len(set(re.findall(rb"note \d \d", st.read_queue(queue)))))
            self.assertEqual(["queue.md"], os.listdir(folder))
            with open(queue, "rb") as file:
                text = file.read()
            self.assertIn(b"old\xe4\r\n", text)
            self.assertNotRegex(text.decode("latin-1"), "[^\r]\n")

    def test_benchmarks_and_gates_are_timed_and_nothing_else(self):
        self.assertEqual(["Performance", "Gate"], [r[0] for r in st.big_runs() if st.is_timed(r)])
        self.assertEqual(["Performance", "Gate"], [r[0] for r in st.big_runs(tests=False)])
        self.assertEqual(7, len(st.big_runs()))
        self.assertEqual([], [r[0] for r in st.unity_runs(picked(CAVES, UI)) if st.is_timed(r)])
        self.assertTrue(st.is_timed(("Gate", "PlayMode", "Engine.Tests.PlayMode", "^Gate$", st.SCREEN)))

    def test_a_waiting_timing_lets_others_finish_and_nobody_begin(self):
        def why(state, line=None, alone=False, unitys=0):
            return st.why_not_start(f"EDITOR: TAKEN by me: x\nEDITOR2: {state}", False, unitys, 0, 10, line, alone)

        waits, runs = f"TAKEN by x: daily run, {st.WAITS}", "TAKEN by x: daily run, timing, runs now"
        self.assertTrue(st.is_timing(waits))
        self.assertIn("EDITOR2", why(waits))
        self.assertIsNone(why(waits, "EDITOR"))
        self.assertIn("EDITOR2", why(runs, "EDITOR"))
        self.assertIn("EDITOR2", why(waits, "EDITOR", True))
        self.assertIsNone(st.why_not_start(f"EDITOR2: {waits}", False, 0, 0, 10, begun=True))
        for state in ("TAKEN by x: tests, no timing", "shapes (local_1), tests, no timing", "**TAKEN** by x"):
            self.assertIn("still taken", why(state, "EDITOR", True), state)
        self.assertIsNone(why("CLOSED until tomorrow", "EDITOR", True))
        self.assertIsNone(why(f"TAKEN by x: y, {st.SECOND} EDITOR, no Unity open, no timing", "EDITOR", True))
        self.assertIsNone(why("FREE", "EDITOR", True))
        self.assertIn("1 other Unity", why("FREE", "EDITOR", True, 1))

    def test_a_timing_says_so_on_its_line_and_waits_until_it_is_alone(self):
        with tempfile.TemporaryDirectory() as folder:
            queue, unitys, seen, steps = os.path.join(folder, "queue.md"), {7}, [], []

            def lines(**states):
                with open(queue, "w") as file:
                    file.write("".join(f"{name}: {state}\n" for name, state in states.items()))

            def step(_):
                seen.append(st.line_state(queue, "EDITOR"))
                if steps:
                    steps.pop(0)()

            def time_it(patience=60):
                seen.clear()
                return st.may_time(queue, False, patience, "EDITOR", "me", "daily run")

            mine = "TAKEN since 10:00 2026-01-01 by me: daily run, no timing"
            with mock.patch.object(st.time, "sleep", step), mock.patch.object(st, "running_unitys", lambda: unitys), mock.patch.object(st, "running", lambda _: []), mock.patch.object(st, "free_gb", lambda: 10.0):
                # Another run finishes: first its Unity goes, then its line.
                lines(EDITOR=mine, EDITOR2="TAKEN by x: tests, no timing", EDITOR3="FREE")
                steps += [unitys.clear, lambda: st.write_line(queue, "EDITOR2", "FREE", "done")]
                self.assertIsNone(time_it())
                self.assertEqual(2, len(seen))
                self.assertTrue(all(st.WAITS in s and st.is_timing(s) for s in seen), seen)
                self.assertRegex(st.line_state(queue, "EDITOR"), "timing, runs now$")
                self.assertIn("timing run", st.take_line(queue, "EDITOR3", "late", "tests", 0)[1])
                # With everything free it still looks a second time after it wrote the line.
                lines(EDITOR=mine, EDITOR2="FREE")
                self.assertIsNone(time_it())
                self.assertEqual(1, len(seen))
                # Another timing goes first, and it sees that this one holds no Unity.
                lines(EDITOR=mine, EDITOR2="TAKEN by x: ABBA")
                steps += [lambda: self.assertIsNone(st.look(queue, False, "EDITOR2", True)), lambda: st.write_line(queue, "EDITOR2", "FREE", "done")]
                self.assertIsNone(time_it())
                self.assertIn(st.SECOND + " EDITOR2", seen[0])
                self.assertFalse(st.is_timing(seen[0]))
                self.assertIn(st.WAITS, seen[-1])
                # It gives up in the end, and stops when the line went to somebody else.
                lines(EDITOR=mine, EDITOR2="TAKEN by x: tests, no timing")
                self.assertIn("EDITOR2", time_it(0))
                steps.append(lambda: lines(EDITOR="TAKEN by y: tests, no timing", EDITOR2="FREE"))
                self.assertIn("not held", time_it())
                self.assertEqual("TAKEN by y: tests, no timing", st.line_state(queue, "EDITOR"))
                # A line that was held before says afterwards what it said before.
                lines(EDITOR=mine, EDITOR2="FREE")
                args = type("A", (), {"queue": queue, "line": "EDITOR", "name": "me"})
                st.on_the_line(args, "daily run", lambda: self.assertIsNone(time_it()))
                self.assertEqual(mine, st.line_state(queue, "EDITOR"))
                # What others wrote on it meanwhile stays, and a wait that somebody wrote over is announced again.
                lines(EDITOR=mine, EDITOR2="TAKEN by x: tests, no timing")
                steps += [lambda: lines(EDITOR=mine + ". NEXT: trees", EDITOR2="TAKEN by x: tests, no timing"), lambda: None, lambda: st.write_line(queue, "EDITOR2", "FREE", "done")]
                st.on_the_line(args, "daily run", lambda: self.assertIsNone(time_it()))
                self.assertIn(st.WAITS + ". NEXT: trees", seen[-1])
                self.assertEqual(mine + ". NEXT: trees", st.line_state(queue, "EDITOR"))
                lines(EDITOR=mine)
                st.on_the_line(args, "tests", lambda: lines(EDITOR=mine + ". NEXT: moss"))
                self.assertEqual(mine + ". NEXT: moss", st.line_state(queue, "EDITOR"))
                # A run that was killed left its timing on the line: the next run of the same name clears it.
                lines(EDITOR=f"TAKEN since 10:00 by me: daily run, {st.RUNS}")
                st.on_the_line(args, "tests", lambda: self.assertFalse(st.is_timing(st.line_state(queue, "EDITOR"))))
                self.assertTrue(st.line_state(queue, "EDITOR").startswith("FREE"))
                # queue.md that cannot be written ends the run, but keeps the results.
                with mock.patch.object(st, "write_line", side_effect=PermissionError("locked")), mock.patch.object(st, "refuse_open_project"):
                    lines(EDITOR=mine)
                    self.assertEqual([("Performance", 0.0, None, "locked")], st.execute(st.big_runs(tests=False)[:1], folder, queue, 1, "EDITOR", "me", "daily run"))
                # Without queue.md only the other Unitys count.
                unitys.add(7)
                steps.append(unitys.clear)
                self.assertIsNone(st.may_time(None, False, 60))

    def test_a_part_that_found_no_place_is_missing_and_not_broken(self):
        class Green:
            cases = [0]
            count, failed = lambda self, _: 1, lambda self: []

        with tempfile.TemporaryDirectory() as folder:
            args = type("A", (), {"log": os.path.join(folder, "log.md"), "window": True, "timing": False, "dry": False, "queue": None, "line": None, "name": None, "any_commit": False})
            names = [r[0] for r in st.big_runs()]
            for done, state in (([(n, 60.0, Green(), None) for n in names], "GREEN"),
                                ([(n, 60.0, Green(), None) for n in names[:-2]] + [(names[-2], 0.0, None, "EDITOR2 is still taken")], "PARTIAL"),
                                ([(names[0], 60.0, None, "does not compile")], "RED")):
                with mock.patch.object(st, "execute", lambda *_, **__: done), mock.patch.object(st, "git", lambda *_: "a" * 40), mock.patch.object(st, "uncommitted", list):
                    self.assertEqual(state != "GREEN", bool(st.big(args, folder)))
                with open(args.log) as file:
                    line = file.read().splitlines()[-1]
                self.assertIn(f" {state} ", line)
                self.assertEqual(state == "PARTIAL", "not started: Performance, Gate" in line)

    def test_the_numbers_for_the_start_can_be_read(self):
        self.assertGreater(st.free_gb(), 0)
        self.assertEqual(set(), st.with_a_window(set()))
        self.assertIsInstance(st.running_unitys(), set)

    def test_tests_that_did_not_run_are_named(self):
        def results(*cases):
            return type("R", (), {"cases": [{"classname": "Engine.Tests." + c, "methodname": m, "result": r} for c, m, r in cases]})

        there = st.slow_tests()
        self.assertEqual("Caves", there["RiverStretchTests.Rivers_AreSeldom"])
        self.assertIn("NoiseGraphCodeTests.ShippedCode_WithFilledRows_EqualsTheInterpreterAndKeepsItsStaticBounds", there)
        self.assertNotIn("Rivers_AreSeldom", st.missing_tests("Slow", "^Slow(Caves)$", results(("RiverStretchTests", "Rivers_AreSeldom", "Passed"))))
        self.assertIn("Rivers_AreSeldom", st.missing_tests("Slow", "^Slow(Caves)$", results(("RiverStretchTests", "Rivers_AreSeldom", "Skipped"))))
        self.assertIn(f"of {len(there)} slow", st.missing_tests("Slow", "^Slow$", results()))
        self.assertIsNone(st.missing_tests("Slow", "^Slow$", results(*[(*name.split("."), "Passed") for name in there])))
        self.assertEqual(6, len(st.play_mode_tests("Window")))
        self.assertIn("EveryPlant", st.missing_tests("Window", "^Window$", results()))
        plain = "^(AreaEngine|AreaCaves)$;" + st.NOT_EXPLICIT
        self.assertIsNone(st.missing_tests("EditMode", plain, results(("SkyTests", "A", "Passed"), ("CanyonTests", "B", "Failed"))))
        self.assertEqual("no test ran of Caves", st.missing_tests("EditMode", plain, results(("SkyTests", "A", "Passed"), ("CanyonTests", "B", "Skipped"))))


class Live(unittest.TestCase):
    """The queue and the daily log that the scripts make themselves, and the command for the queue."""
    TODAY = f"{datetime.datetime.now():%Y-%m-%d}"

    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.queue = os.path.join(self.folder.name, "queue.md")
        with open(self.queue, "w", encoding="utf-8", newline="\n") as file:
            file.write(st.NEW_QUEUE)
        self.unitys, self.heavy = set(), []
        for name, fake in (("running_unitys", lambda: self.unitys), ("running", lambda names: self.heavy), ("free_gb", lambda: 10.0)):
            patch = mock.patch.object(st, name, fake)
            patch.start()
            self.addCleanup(patch.stop)
        patch = mock.patch.object(st.time, "sleep", lambda _: None)
        patch.start()
        self.addCleanup(patch.stop)
        self.addCleanup(self.folder.cleanup)

    def do(self, *words):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = eq.main(["--queue", self.queue, *words])
        return code, out.getvalue()

    def text(self):
        return st.queue_text(self.queue)

    def args(self, **more):
        given = {"queue": self.queue, "line": None, "name": "me", "log": os.path.join(self.folder.name, "daily.md"), "window": False, "timing": False, "dry": False, "any_commit": False}
        return type("A", (), {**given, **more})

    def test_the_files_are_made_once_in_the_shared_git_folder(self):
        with mock.patch.object(st, "git", lambda *_: self.folder.name + "\n"):
            path = st.live_file("queue.md", st.NEW_QUEUE)
            self.assertEqual(os.path.normpath(os.path.join(self.folder.name, "infinitile", "queue.md")), os.path.normpath(path))
            st.write_line(path, "EDITOR", "TAKEN by x: y", "z")
            self.assertEqual(path, st.live_file("queue.md", st.NEW_QUEUE))
            self.assertEqual("TAKEN by x: y", st.line_state(path, "EDITOR"))
            self.assertIsNone(st.last_green(st.live_file("daily-tests.md", st.NEW_LOG)))
        self.assertEqual(4, len(re.findall(r"^EDITOR\d*: FREE$", st.NEW_QUEUE, re.M)))
        self.assertIsNone(st.why_not_start(st.NEW_QUEUE, False, 3, 0, 10))
        self.assertIsNone(st.why_not_start(st.NEW_QUEUE, False, 0, 0, 10, alone=True))

    def test_only_old_lines_with_a_date_leave_the_log(self):
        with open(self.queue, "a", encoding="utf-8", newline="\n") as file:
            file.write(f"- 2026-01-01 10:00 EDITOR: old\n- 09:00 EDITOR: no date\n- {self.TODAY} 00:01 EDITOR: young\n- 2026-01-01 is a date in a rule\n")
        st.write_line(self.queue, "EDITOR", "FREE", "new")
        text = self.text()
        self.assertNotIn(": old", text)
        for kept in (": no date", ": young", "in a rule", "EDITOR: new"):
            self.assertIn(kept, text)
        self.assertRegex(text, rf"\n- {self.TODAY} \d\d:\d\d EDITOR: new\n$")

    def test_a_session_without_a_line_gets_the_first_free_one(self):
        st.write_line(self.queue, "EDITOR", "TAKEN by x: tests, no timing", "x")
        st.write_line(self.queue, "EDITOR2", "FREE since 9:00. NEXT: trees", "x")
        self.assertEqual("EDITOR3", st.a_line_for(self.queue, "me"))
        self.assertEqual("EDITOR2", st.a_line_for(self.queue, "trees"))
        self.assertEqual("EDITOR", st.a_line_for(self.queue, "x"))
        args = self.args()
        st.find_the_line(args)
        self.assertEqual("EDITOR3", args.line)
        for n in ("2", "3", "4"):
            st.write_line(self.queue, "EDITOR" + n, "TAKEN by x: tests, no timing", "x")
        with self.assertRaises(SystemExit):
            st.find_the_line(self.args())

    def test_a_name_that_begins_another_is_another(self):
        st.write_line(self.queue, "EDITOR", "TAKEN since 10:00 2026-12-30 by wind leaves: tests, no timing", "x")
        self.assertEqual("EDITOR2", st.a_line_for(self.queue, "wind"))
        self.assertEqual("EDITOR", st.a_line_for(self.queue, "wind leaves"))
        self.assertEqual(1, self.do("free", "wind")[0])
        self.assertIn("wind leaves", st.line_state(self.queue, "EDITOR"))
        for note, mine in (("wind leaves", False), ("wind", True), ("moss, then wind.", True), ("wind (after its look)", True), ("windy", False)):
            st.write_line(self.queue, "EDITOR2", f"FREE since 9:00. NEXT: {note}", "x")
            self.assertEqual("EDITOR2" if mine else "EDITOR3", st.a_line_for(self.queue, "wind"), note)
            self.assertEqual(mine, st.take_line(self.queue, "EDITOR2", "wind", "y", 0)[0], note)
        self.assertIn("colon", self.do("take", "wind: x", "y")[1])

    def test_a_timing_that_did_not_begin_leaves_nothing_on_the_line(self):
        def stop(*_):
            raise KeyboardInterrupt

        for before in (None, "TAKEN since 10:00 2026-12-30 by me: pictures, no timing"):
            for stopped in (False, True):
                st.write_line(self.queue, "EDITOR", before or "FREE", "x")
                st.write_line(self.queue, "EDITOR2", "TAKEN by x: tests, no timing", "x")
                seen = []
                with mock.patch.object(st.time, "sleep", lambda s: stop() if stopped and s == 10 and not seen.append(st.line_state(self.queue, "EDITOR")) else None):
                    if stopped:
                        with self.assertRaises(KeyboardInterrupt):
                            self.do("take", "me", "gates", "--timing")
                        self.assertIn(st.WAITS, seen[0])
                    else:
                        self.assertIn("was not taken", self.do("take", "me", "gates", "--timing", "--minutes", "0")[1])
                state = st.line_state(self.queue, "EDITOR")
                self.assertTrue(state == before if before else state.startswith("FREE"), state)
                self.assertIsNone(st.limit_of(self.text()))
                self.assertIsNone(st.look(self.queue, False, "EDITOR3"))

    def test_a_second_call_leaves_a_running_one_alone(self):
        other = subprocess.Popen([sys.executable, "-c", "import sys; sys.stdin.read()"], stdin=subprocess.PIPE)
        self.addCleanup(other.wait)
        self.addCleanup(other.stdin.close)
        for words in (st.RUNS, st.WAITS, st.SECOND + " EDITOR2, no Unity open, no timing", "no timing"):
            state = f"TAKEN since 10:00 2026-12-30 by me: gates, process {other.pid}, {words}"
            st.write_line(self.queue, "EDITOR", state, "x")
            with self.assertRaisesRegex(SystemExit, "still at work"):
                st.on_the_line(self.args(line="EDITOR"), "tests", lambda: self.fail("it started"))
            self.assertIsNotNone(st.may_time(self.queue, True, 0, "EDITOR", "me", "gates"))
            self.assertIn("still at work", self.do("take", "me", "more", "--timing")[1])
            self.assertIn("still at work", self.do("free", "me")[1])
            self.assertEqual(state, st.line_state(self.queue, "EDITOR"))
            self.assertEqual(words == st.RUNS, st.limit_of(self.text()) is not None)
        # On a line taken by hand, a run that ends leaves the timing that began meanwhile.
        st.write_line(self.queue, "EDITOR", "TAKEN by me: work, no timing", "x")
        begun = f"TAKEN by me: gates, process {other.pid}, {st.RUNS}"
        st.on_the_line(self.args(line="EDITOR"), "tests", lambda: st.write_line(self.queue, "EDITOR", begun, "x"))
        self.assertEqual(begun, st.line_state(self.queue, "EDITOR"))
        other.stdin.close()
        other.wait()
        # It was killed: its line can be used again, but not while its Unity still runs.
        self.unitys.add(7)
        with self.assertRaisesRegex(SystemExit, "left something open: 1 Unity"):
            st.on_the_line(self.args(line="EDITOR"), "tests", lambda: self.fail("it started"))
        self.unitys.clear()
        st.on_the_line(self.args(line="EDITOR"), "tests", lambda: self.assertIn(f"tests, process {os.getpid()}, no timing", st.line_state(self.queue, "EDITOR")))
        self.assertTrue(st.line_state(self.queue, "EDITOR").startswith("FREE"))
        self.assertIsNone(st.limit_of(self.text()))
        self.assertFalse(st.is_python(4))

    def test_a_description_does_not_decide_what_a_timing_is(self):
        for what in ("caves without benchmarks", "leaves, no timing of the moss"):
            for words in (st.WAITS, st.RUNS, st.HOLD):
                self.assertTrue(st.is_timing(f"TAKEN by me: {what}, {words}"))
            self.assertEqual(0, self.do("take", "me", what, "--timing", "--minutes", "1")[0])
            self.assertIn(st.HOLD, st.line_state(self.queue, "EDITOR"))
            self.assertIn("ALL CLEAR", self.do("free", "me")[1])

    def test_take_minds_the_limit(self):
        self.do("limit", "on", "boss", "the owner plays")
        code, said = self.do("take", "me", "pictures")
        self.assertEqual((0, True), (code, "Mind the limit: LIMIT: 1 (boss" in said))
        self.assertIn("places are used up: LIMIT: 1 (boss", self.do("take", "other", "pictures")[1])
        self.assertTrue(st.line_state(self.queue, "EDITOR2").startswith("FREE"))
        self.assertEqual(0, self.do("take", "me", "more pictures")[0])
        self.do("free", "me")
        self.unitys.add(7)
        self.assertEqual(1, self.do("take", "other", "pictures")[0])

    def test_a_limit_a_timing_left_behind_can_be_lifted(self):
        st.change_queue(self.queue, lambda text: st.with_limit(text, "LIMIT: 1 (timing on EDITOR)"))
        self.assertIn("--anyway lifts it", self.do("limit", "off", "boss")[1])
        self.assertEqual(0, self.do("limit", "off", "boss", "--anyway")[0])
        self.assertIsNone(st.limit_of(self.text()))

    def test_take_and_free(self):
        self.assertEqual(0, self.do("take", "me", "pictures")[0])
        self.assertRegex(st.line_state(self.queue, "EDITOR"), "by me: pictures, no timing$")
        self.assertEqual(1, self.do("take", "other", "pictures", "--line", "EDITOR")[0])
        self.assertEqual(1, self.do("free", "other")[0])
        self.assertEqual(0, self.do("free", "me")[0])
        self.assertTrue(st.line_state(self.queue, "EDITOR").startswith("FREE"))
        self.assertNotIn("ALL CLEAR", self.text())
        with self.assertRaises(SystemExit), contextlib.redirect_stderr(io.StringIO()):
            self.do("take", "me", "timing of the leaves")

    def test_the_limit_belongs_to_who_set_it(self):
        self.assertEqual(0, self.do("limit", "on", "boss", "the owner plays")[0])
        self.assertRegex(self.text(), r"\nLIMIT: 1 \(boss, since .*: the owner plays\)\nEDITOR: ")
        self.unitys.add(7)
        self.assertIn("1 may", st.look(self.queue, False))
        self.assertEqual(1, self.do("limit", "off", "me")[0])
        self.assertIn("LIMIT: 1 (boss", self.text())
        self.assertEqual(0, self.do("limit", "off", "boss")[0])
        self.assertIsNone(st.limit_of(self.text()))
        self.assertEqual(1, self.do("limit", "off", "boss")[0])

    def test_all_clear_comes_only_when_the_timing_is_over(self):
        self.assertEqual(0, self.do("take", "me", "two parts", "--timing")[0])
        self.assertIn(st.HOLD, st.line_state(self.queue, "EDITOR"))
        self.assertIn("LIMIT: 1 (timing on EDITOR)", self.text())
        self.assertIn("timing run", st.look(self.queue, False, "EDITOR2"))
        self.assertEqual(1, self.do("limit", "off", "me", "--anyway")[0])
        # A part inside it leaves line and limit, also when it fails.
        for work in (lambda: self.assertIsNone(st.may_time(self.queue, True, 0, "EDITOR", "me", "gates")), lambda: 1 / 0):
            args = self.args()
            st.find_the_line(args)
            try:
                st.on_the_line(args, "gates", work)
            except ZeroDivisionError:
                pass
            self.assertIn(st.HOLD, st.line_state(self.queue, "EDITOR"))
            self.assertIn("LIMIT: 1 (timing on EDITOR)", self.text())
        self.assertNotIn("ALL CLEAR", self.text())
        # Something of it still runs: it is not freed.
        self.heavy.append("infinitile.exe")
        with mock.patch.object(st.time, "monotonic", iter(range(0, 10000, 40)).__next__):
            self.assertIn("still runs", self.do("free", "me")[1])
        self.assertIn(st.HOLD, st.line_state(self.queue, "EDITOR"))
        self.heavy.clear()
        self.assertEqual(0, self.do("free", "me")[0])
        self.assertIsNone(st.limit_of(self.text()))
        self.assertEqual(1, self.text().count("ALL CLEAR"))

    def test_no_all_clear_while_another_timing_or_a_limit_stands(self):
        args = self.args(line="EDITOR")
        time_it = lambda: self.assertIsNone(st.may_time(self.queue, True, 60, "EDITOR", "me", "gates"))  # noqa: E731

        def then_another():
            time_it()
            self.assertIn("LIMIT: 1 (timing on EDITOR)", self.text())
            st.write_line(self.queue, "EDITOR2", f"TAKEN by x: ABBA, {st.WAITS}", "x")

        for work, words in ((then_another, "EDITOR2 speaks of a timing"), (time_it, None)):
            with contextlib.redirect_stdout(io.StringIO()):
                st.on_the_line(args, "gates", work)
            self.assertTrue(st.line_state(self.queue, "EDITOR").startswith("FREE"))
            self.assertIsNone(st.limit_of(self.text()))
            last = self.text().splitlines()[-1]
            self.assertIn(f"NOT all clear: {words}" if words else "ALL CLEAR", last)
            st.write_line(self.queue, "EDITOR2", "FREE", "x")
        self.do("limit", "on", "boss", "the owner plays")
        with contextlib.redirect_stdout(io.StringIO()):
            st.on_the_line(args, "gates", time_it)
        self.assertIn("NOT all clear: it still says LIMIT: 1 (boss", self.text().splitlines()[-1])
        self.assertIn("LIMIT: 1 (boss", self.text())

    def test_a_command_runs_as_a_timing_and_frees_the_pc(self):
        seen = []

        def run(command):
            seen.append((command, st.line_state(self.queue, "EDITOR"), st.limit_of(self.text())))
            return subprocess.CompletedProcess(command, len(seen) - 1)

        with mock.patch.object(eq.subprocess, "run", run), mock.patch.object(eq, "git_bash", lambda: "B"):
            self.assertEqual(0, self.do("during", "me", "cost of moss", "--minutes", "1", "--", "bash", "x.sh", "--line")[0])
            self.assertEqual((["B", "x.sh", "--line"], "LIMIT: 1 (timing on EDITOR)"), (seen[0][0], seen[0][2]))
            self.assertIn(st.RUNS, seen[0][1])
            self.assertIn("ALL CLEAR", self.text().splitlines()[-1])
            self.assertIn("ended with 1", self.do("during", "me", "cost of moss", "--", "x")[1])
            self.assertEqual(2, self.text().count("ALL CLEAR"))
            # Somebody else is still at work: nothing runs.
            st.write_line(self.queue, "EDITOR2", "TAKEN by x: tests, no timing", "x")
            self.assertIn("still taken", self.do("during", "me", "cost of moss", "--minutes", "0", "--", "x")[1])
            self.assertEqual(2, len(seen))
        self.assertTrue(st.line_state(self.queue, "EDITOR").startswith("FREE"))
        self.assertTrue(eq.git_bash().lower().endswith("bash.exe"))

    def test_a_timing_waits_for_the_game_too(self):
        self.heavy.append("infinitile.exe")
        self.assertIn("infinitile.exe still runs", st.look(self.queue, True, "EDITOR", True))
        self.assertIsNone(st.look(self.queue, False, "EDITOR"))
        self.assertIn("infinitile.exe", self.do("take", "me", "gates", "--timing", "--minutes", "0")[1])
        self.assertTrue(st.line_state(self.queue, "EDITOR").startswith("FREE"))

    def big(self, done, again=None, **more):
        """One daily run whose parts end like this, and its line in the log."""
        class R:
            def __init__(self, red=()):
                self.red = list(red)
                self.cases = [{"fullname": n, "result": "Failed"} for n in red] + [{"fullname": "ok", "result": "Passed"}]
                self.count, self.failed = lambda _: 1, lambda: self.cases[:len(self.red)]

        def execute(runs, *_, only=None, **__):
            if only:
                r = R() if again else R([only])
                r.cases.append({"fullname": only, "result": "Passed" if again else "Failed"})
                return [(runs[0][0], 1.0, r, None)]
            return [(run[0], 60.0, R(done.get(run[0], ())), None) for run in runs]

        args = self.args(**more)
        with mock.patch.object(st, "execute", execute), mock.patch.object(st, "git", lambda *_: "a" * 40), mock.patch.object(st, "uncommitted", list), contextlib.redirect_stdout(io.StringIO()):
            code = st.big(args, self.folder.name)
        with open(args.log) as file:
            return code, file.read().splitlines()[-1]

    def test_tests_and_timing_of_one_commit_make_a_green_run_together(self):
        code, line = self.big({})
        self.assertEqual((0, True, True), (code, " PARTIAL " in line, "not run yet: Performance, Gate" in line))
        self.assertIn(" RED ", self.big({"Gate": ["g"]}, timing=True)[1])
        code, line = self.big({"Gate": ["g"]}, again=True, timing=True)
        self.assertEqual((0, True, True), (code, " GREEN " in line, "red once, passed alone: g" in line), line)
        self.assertNotIn("EditMode", line)
        self.assertIn(" RED ", self.big({"Gate": list("abcd")}, again=True, timing=True)[1])
        self.assertIn(" PARTIAL ", self.big({})[1])

    def test_up_to_three_red_tests_run_once_more_alone(self):
        runs = st.big_runs()
        slow, gate = (next(r for r in runs if r[0] == n) for n in ("Slow", "Gate"))

        def result(*cases):
            r = mock.Mock(cases=[{"fullname": n, "result": s} for n, s in cases])
            r.failed = lambda: [c for c in r.cases if c["result"] == "Failed"]
            return r

        asked = []

        def once_more(again, folder, *_, only=None):
            asked.append((again[0][0], only))
            return [(again[0][0], 1.0, result((only + "(1)", "Passed"), ("A.B", "Failed")), None)]

        with mock.patch.object(st, "execute", once_more), contextlib.redirect_stdout(io.StringIO()):
            done = [("Slow", 1.0, result(("F.T(1)", "Failed"), ("F.U", "Passed")), None), ("Gate", 1.0, result(("A.B", "Failed")), None)]
            self.assertEqual([("F.T(1)", True), ("A.B", False)], st.alone_again(done, [slow, gate], "x", self.args()))
            self.assertEqual([("Slow", "F.T"), ("Gate", "A.B")], asked)
            many = [("Slow", 1.0, result(*((f"F.T{n}", "Failed") for n in range(4))), None)]
            self.assertEqual([], st.alone_again(many, [slow], "x", self.args()))

    def test_show_names_the_unitys_and_says_when_a_line_is_missing(self):
        self.assertEqual("tree-x", eq.project_of(r'"C:\U\Unity.exe" -batchmode -projectPath "N:\a b\tree-x" -runTests'))
        self.assertEqual("tree-x", eq.project_of("Unity.exe -projectpath N:/a/tree-x/ -quit"))
        self.assertEqual("unknown project", eq.project_of("Unity.exe -batchmode"))
        self.unitys = {7}
        with mock.patch.object(eq, "whose", lambda ids: [(7, "tree-x", "10:00")]), mock.patch.object(eq, "at_the_pc", lambda: (0, "x")):
            out = self.do("show")[1]
            self.assertIn("Unity 7: tree-x", out)
            self.assertIn("ATTENTION: 1 running, but only 0 lines taken", out)
            st.write_line(self.queue, "EDITOR", "TAKEN by x: tests, no timing", "x")
            self.assertNotIn("ATTENTION", self.do("show")[1])
            log = self.args().log
            with open(log, "w", encoding="utf-8") as file:
                file.write(st.NEW_LOG + "- 2026-12-30 10:00 abc GREEN 38 min\n")
            with contextlib.redirect_stdout(io.StringIO()) as shown:
                eq.show(self.queue, log)
            self.assertIn("abc GREEN", shown.getvalue())

    def test_a_part_that_crashed_is_not_green_any_more(self):
        log = os.path.join(self.folder.name, "log.md")
        green = "- 2026-12-30 10:00 aaaaaaaa GREEN 9 min | Slow 5/5, Performance 3/3, Gate 9/9 | x\n"
        for more, left in (("RED 9 min | Performance 3/3, Gate - | FAILED Gate: crashed", {"Slow"}), ("PARTIAL 0 min | Performance - | not started: Performance, Gate", {"Slow", "Performance", "Gate"})):
            with open(log, "w", encoding="utf-8") as file:
                file.write(green + f"- 2026-12-30 11:00 aaaaaaaa {more}\n")
            self.assertEqual(left, st.done_before(log, "a" * 40), more)

    def test_dry_starts_and_writes_nothing(self):
        args, out = self.args(dry=True, timing=True), io.StringIO()
        with mock.patch.object(st, "execute", side_effect=AssertionError), mock.patch.object(st, "git", lambda *_: "a" * 40), mock.patch.object(st, "uncommitted", list), contextlib.redirect_stdout(out):
            self.assertEqual(0, st.big(args, self.folder.name))
        self.assertIn("Gate", out.getvalue())
        self.assertEqual(["queue.md"], os.listdir(self.folder.name))

    def test_the_same_code(self):
        for paths, same in (([DOC], True), ([], True), ([DOC, CAVES], False)):
            with mock.patch.object(st, "git", lambda *_: "\n".join(paths)):
                self.assertEqual(same, st.same_code("a" * 40, "b" * 40))
        self.assertTrue(st.same_code("aaaaaaaa", "a" * 40))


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


class QuietStart(unittest.TestCase):
    """The start itself, with a Python without a console in the place of Unity: nothing here opens a window."""
    PYTHON = re.sub(r"python(?=[\d.]*\.exe$)", "pythonw", sys.executable, flags=re.I)
    DESKTOP = ("import ctypes,sys;u=ctypes.WinDLL('user32');u.GetThreadDesktop.restype=ctypes.c_void_p;b=ctypes.create_unicode_buffer(99);"
               "u.GetUserObjectInformationW(ctypes.c_void_p(u.GetThreadDesktop(ctypes.WinDLL('kernel32').GetCurrentThreadId())),2,b,198,None);"
               "sys.exit(7 if b.value==sys.argv[1] else 8)")

    def test_the_command_line(self):
        self.assertEqual([quiet_unity.unity_exe(), "-batchmode", "-projectPath", quiet_unity.ROOT, "-quit"], quiet_unity.command(["-quit"]))
        given = ["-BatchMode", "-projectPath", quiet_unity.ROOT, "-quit"]
        self.assertEqual([quiet_unity.unity_exe(), *given], quiet_unity.command(given, "another project"))
        self.assertNotIn("-batchmode", quiet_unity.command(["-quit"], editor=True))
        with mock.patch.object(quiet_unity, "QuietProcess") as quiet:
            quiet.return_value.wait.return_value, quiet.return_value.returncode = 3, 3
            self.assertEqual(3, quiet_unity.main(["--minutes", "1", "--unity", "D:/U/Unity.exe", "-quit"]))
        self.assertEqual(["D:/U/Unity.exe", "-batchmode", "-projectPath", quiet_unity.ROOT, "-quit"], quiet.call_args.args[0])

    def test_a_process_runs_on_the_other_desktop_and_gives_its_exit_code(self):
        self.assertEqual(7, quiet_unity.QuietProcess([self.PYTHON, "-c", self.DESKTOP, quiet_unity.DESKTOP]).wait(30))

    def test_what_a_process_starts_is_there_too(self):
        nested = "import subprocess,sys;sys.exit(subprocess.run([sys.executable,'-c',*sys.argv[1:]]).returncode)"
        self.assertEqual(7, quiet_unity.QuietProcess([self.PYTHON, "-c", nested, self.DESKTOP, quiet_unity.DESKTOP]).wait(30))

    def test_a_process_can_be_stopped_and_measured(self):
        process = quiet_unity.QuietProcess([self.PYTHON, "-c", "import time;time.sleep(60)"])
        self.assertIsNone(process.poll())
        process.kill()
        self.assertEqual(1, process.wait(30))
        self.assertGreater(st.peak_gb(process)[0], 0)
        self.assertGreaterEqual(st.cpu_seconds(process), 0)

    def test_the_process_ends_with_the_script_that_started_it(self):
        code = f"import sys,time;sys.path.insert(0,{st.HERE!r});import quiet_unity as q;p=q.QuietProcess([{self.PYTHON!r},'-c','import time;time.sleep(60)']);print(p.pid,flush=True);time.sleep(60)"
        starter = subprocess.Popen([sys.executable, "-B", "-c", code], stdout=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
        kernel, _ = quiet_unity.windows()
        kernel.OpenProcess.restype = quiet_unity.wintypes.HANDLE
        started = kernel.OpenProcess(0x100000, False, int(starter.stdout.readline()))  # SYNCHRONIZE
        self.assertTrue(started)
        starter.kill()
        starter.communicate()
        self.assertEqual(0, kernel.WaitForSingleObject(started, 10000))
        kernel.CloseHandle(started)


if __name__ == "__main__":
    unittest.main()
