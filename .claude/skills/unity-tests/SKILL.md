---
name: unity-tests
description: Load before you run, wait for or judge Unity tests in this project, and before you decide which tests a pull request owes. That covers Docs/Tools/select_tests.py (picks the tests from the changed files, runs them without a window, says what to repeat after a merge from master), the daily run of everything, areas and [SlowTest] for new tests, EditMode and PlayMode runs through `unity cmd test run`, reading TestResults.xml and Editor.log, known noise such as "Found N leak(s)" and Burst-off failures, and coverage runs in batch mode. Also load it when a test run hangs the pipeline, reports 0 tests or reports the previous run.
---

# Running the tests

Tests run **off the screen**: such a Unity takes up to 3.3 GB of memory and never the focus, so several may run at once.
**Only a timing may take the screen and the focus, and only when the owner has agreed** (owner, 2026-12-28): among the tests
that is the timing gates alone. Every run needs an Editor slot (`editor-queue-timing`). Read `unity-cli` first for the
forbidden commands and the restart recipe. Timing runs (benchmarks, frame-time recordings) are not tests in this sense:
they follow `editor-queue-timing` and need the owner's go every time.

## Which tests for which PR

A script picks them from the changed files. Do not pick by hand:

```bash
python Docs/Tools/select_tests.py          # what this branch needs, why, and the commands
# the same, and runs it (Editor closed); takes a free lock line and frees it at the end
python Docs/Tools/select_tests.py --run --name <session>
```

Start `--run` in the background (`run_in_background`), it can take longer than a shell call may. Before every start it reads
the queue, counts the open Unitys and the free memory, and refuses with a sentence when a timing runs, all places are taken
or less than 6 GB are free. Between its runs it waits up to 10 min for a place.
It takes the first line that is free or already yours; `--line EDITOR2` takes that one and no other. If you stop the script, free the
line (`editor_queue.py free <session>`) and check that its Unity is gone (`Get-Process Unity`).
**Do not end a run by force while its import workers are busy** (the start, an import): they can hang while Windows ends them and
go on eating processor time. On 2026-12-29 three did, 2.6 cores together, and neither `Stop-Process` nor `taskkill` helped, only the
owner as administrator. Let the import finish, or stop the script between two of its runs.

| The PR changes | What the script picks | About, with the Editor start |
|---|---|---|
| only documents, skills, review tools | nothing, and no Editor slot | – |
| only voxels, models, tiles, the tile tools | the `Smoke` fixtures and the shipped chunk hashes | 1 min |
| rendering, UI, player, commands, tools | every plain test of the engine, the light and the player, the chunk hashes, PlayMode without a window; a world area too when one of its tests uses the changed type | 5 min |
| world generation, biome, tree and template assets | all plain EditMode tests, the slow tests of the changed area (of every world area for the generator's core, graph and settings), PlayMode without a window | 13 to 17 min |
| something shared (jobs, settings, voxel data, packages, assembly definitions), or a file no rule names | all plain EditMode tests with the chunk hashes, PlayMode without a window; no slow tests | 12 to 16 min |

The edge cases of the player's body (area `Body`, about half a minute more) run only when a rule names them: for the mover, the
collision shapes, the voxel queries and edits, and the player's own scripts. Nothing else picks them, not even `All`.
The same holds for the area `UI`, about 15 s: the key table, the key names and the Controls page in the running game, for
changes to the menus, the controls, the input asset, the game scene and the interface's font. So do `Inventory` (what the
player carries, about 5 s) and `WorldStart` (the way into the game scene and the start probe, about half a minute).
And for the area `Saves`, about 100 s: edits, chunks that leave memory and come back, and the world's description, for changes to `ChunkManager`,
`VoxelWorld`, `World/Saves`, `WorldDescription` and `VoxelEngineProvider`.

Files that only decide **when** work runs, never what comes out (batch sizes, frame budget, loading queues), count as
rendering. The map names them one by one with the reason; a new one joins only when that is true of every line in it.

The times are from 2026-12-27; the longer ones are with three other Unitys running, which costs about 3 min of a whole set. A first compile adds about a minute.

- **What a green PR has not proven:** the script prints a line "Left to the daily run". Put it into the PR.
- **A changed benchmark, gate or report** is not part of any set. The script names the file; run that one yourself.
- **More is always allowed**, less is not. If a rule looks wrong, change `Docs/Tools/test_areas.json` in the same PR.
- **Window tests** (category `Window`: the HUD's layout, the real player's steps) are picked when the PR touches what they
  check: the UI, the player, the inventory, picking and placing, collision on the voxel data. `--run` runs them
  by itself, in a whole Editor on a desktop nobody sees (about 2 min): no question to the coordinator, no break of the owner.

### When a result stays valid

After a merge from master, or a fix after the run, ask the script with the commit the tests ran on:

```bash
python Docs/Tools/select_tests.py --tested <commit>
```

On master itself it names the tests for everything that changed since then.

- **Nothing to repeat** when only documents or code of another area came in. The old result counts; name both commits.
- **Repeat your parts** when master brought a change in an area of yours, or a shared file. If yours is the shared file,
  only the area that came in.
- **Your own later changes** always run their own tests again, uncommitted ones too; a changed document does not.
- Another world area came in beside your world change: only the chunk hashes, because two placements can meet.
- A look the owner accepted is not repeated for any of this, unless the change is visible.

### The daily run

Once a day one session runs everything on master, which covers every PR merged since the last green run. The coordinator starts it, asks the owner for the timing part, and reads the line. It has two parts:

```bash
git fetch && git switch --detach origin/master                       # in a clean worktree of its own, Editor closed
python Docs/Tools/select_tests.py --big --name <session>              # every test, no window, beside others: about 38 min
python Docs/Tools/select_tests.py --big --timing --name <session>     # benchmarks and timing gates, alone and on the screen: 10 to 12 min
```

- Run them in the background, in any order, also hours apart. `--dry` says what a call would do. `--window` does both in one call.
- **The second part is a timing:** the owner's go comes first, and nobody sits at the PC (`editor-queue-timing`). The script says so
  on its line, waits up to 60 min until it is alone, and gives the all-clear at the end.
- **The log** is `daily-tests.md` beside the queue (`editor_queue.py show` prints where, and its last lines). Every call adds one line: time, commit,
  GREEN, PARTIAL or RED, counts, the PRs since the last green run, failures. The second part turns the line GREEN when the first
  was green on the same code; commits that differ only in documents, skills and tools count as the same. What found no place stands
  there as "not started", and the line is PARTIAL.
- The benchmarks only show that they run; no limit is checked. For their numbers there is the full suite (`Docs/Performance/README.md`).
- It also fails when a slow test that exists is not among those that ran.
- **Up to three red tests run once more, each alone.** One that passes then does not make the line RED, but stands there as "red once,
  passed alone". The same name twice in a week is a fault to look for: only known noise (below) may do that.
- **RED:** the line names the failed tests and the PRs that can have done it. Tell the coordinator the test, the message and the
  PRs. Back to GREEN leads only a new run of that part, on the fixed master. The fix is a session and a PR of its own; the next PR
  waits for it only when it touches the same area.
- Before a release, the last line must be GREEN for the release commit.

## How the selection stays right

- **Every EditMode fixture has one area:** `[Category(TestAreas.Caves)]` and so on (`TestAreas.cs`). A world fixture gets
  the area whose code it checks. `TestAreasTests` fails when a new one has none.
- **Every file has a rule** in `Docs/Tools/test_areas.json`, the first that matches. `TestAreasTests` fails for a new
  folder without a rule and for a rule whose files are gone; `select_tests.py --check` says the same without Unity.
- On top, the script looks which world tests name a changed type, so a rule that is too narrow still brings them.
- **A test may take 5 s.** `select_tests.py --results <xml>` lists plain tests that have grown over it (`--run` prints it
  too; on a busy PC take a second run before you believe it). Make the test faster first: `Probes` makes many chunks at
  once, and most samples can shrink. If it needs the time, put `[SlowTest]` on it and keep one quick test of the same
  feature.

### A new area

For a new part of the game (items, mobs, far terrain, save games) or a part that outgrows `Engine`:

1. **One entry:** a constant in `TestAreas.cs`, like `public const string Items = Prefix + "Items";`. The script and the
   guard read the areas from there.
2. **The fixtures:** `[Category(TestAreas.Items)]` on each. Exactly one area per fixture.
3. **The files:** a line in `Docs/Tools/test_areas.json` above the general one of the same folder, the own area first:
   `{"path": "Assets/Engine/Scripts/Items/**", "run": ["Items", "Engine", "PlayMode"], "why": "items"}`.
   Without it the general line counts, and the area's slow tests wait for the daily run.
4. **Quick and long:** the plain tests of the area run in every code PR, so keep them at a few seconds altogether. The big
   version (a random walk of 100,000 steps, a whole world) gets `[SlowTest]`: it runs for changes to the area and once a day.

Only an area whose plain tests take minutes belongs into `"world"` at the top of the map: then only changes to the world
run it. An area in `"only_named"` runs only for the files whose rule names it, not for "every code change" or `All`; its
PlayMode tests carry the same category (`PlayModeTestTiers.Body`). Check with `python Docs/Tools/select_tests.py --check` and `python Docs/Tools/test_select_tests.py`.

| Category | Meaning |
|---|---|
| `Area…` | the fixture's area, plain |
| `Smoke` | the voxel and asset fixtures, plain |
| `Slow`, `Slow<Area>` | from `[SlowTest]`, explicit: daily run, and PRs in that area |
| `SlowPlayMode` | long PlayMode tests, explicit: daily run only |
| `Window` | PlayMode, explicit: needs a whole Editor with its window; runs on the hidden desktop |
| `Gate` | PlayMode timing gates, explicit: daily run |
| `Report` | prints values for tuning, explicit: on request |

## The commands behind it

`--run` starts Unity with `-batchmode -runTests` once for the plain tests, once for the slow ones, once for PlayMode, and a whole Editor for the window tests, and stops
a run that stands still. A run of your own (one fixture, a picture script) starts through `Docs/Tools/quiet_unity.py`, never with
`Unity.exe -batchmode`: that takes the focus from the owner (`unity-cli`, "Without the screen and the focus"). **Never put explicit tests (slow, window, gate) into one run with a `!` in the category filter:**
Unity then skips every one of them without a word, and the run is green. Its results are in `Logs/select_tests/`. This is the quickest way: no window, no pipeline, no polling.
Never add `-quit`. It needs the Library of the worktree (`unity-cli`) and no Editor open on it.

**In an Editor that is already open**, use the second list the script prints. Rules for `unity cmd test run`:

- `--filter` takes one name or one category (`--filter-type category`, exact), never `a|b`: run several commands.
- The name filter `Engine.Tests.EditMode` leaves out the benchmarks. Do not combine it with `--include-explicit true`: that
  runs the reports as well.
- Explicit categories (`Slow…`, `Window`, `Gate`, `Report`) need `--include-explicit true`.
- The benchmarks have parts of their own, explicit too: `PerfDetail` and `PerfFull` (`SystemOverview.md`). They are timing:
  only with the owner's go (`editor-queue-timing`).

Order of work: edit → recompile → EditMode → PlayMode → slow tests → play-test and screenshots, so hangs and crashes hit
as late as possible. Run PlayMode tests in an Editor that has not just held a manual Play session.

## Running and waiting in an open Editor

`select_tests.py --run` watches its Unity itself. The rest of this section is for `unity cmd test run`.

- **Start the watchdog with every run** (`unity-cli`, "Fail fast"): `watch-editor.ps1` in the background and
  hidden (Bash tool, `-WindowStyle Hidden`, never a window of its own), so a
  dead, stalled or crashed Editor shows up within 2–3 minutes, and its DONE line tells you an async run ended.
- **"Not responding" during a long EditMode run is normal.** Some single tests run for minutes on the main
  thread, so the Editor window stops answering while the run goes on. The watchdog in run mode counts that as
  busy while the Editor's CPU time or its log moves, and trips NOT RESPONDING only after 120 s with the window
  silent and both flat (`-HungSeconds`). Do not kill an Editor because the window looks frozen; trust the
  watchdog and `test status`. (Before 2026-12-11 it tripped on the window alone, four false trips in one day.)
- **Never run a long suite as a blocking foreground call.** Start the command in a background shell
  (`run_in_background`) and wait for its notification. Do not poll by sending other commands to the Editor
  meanwhile: any unknown command logs an error, and that fails the running test.
- **EditMode** (`--mode editor`) is synchronous. The command returns when the run ends and prints
  `N/M passed, … in Ns`. Editor.log shows `[TestResultCollector] Run finished: N total` too, but only the
  Editor opened last writes `Editor.log`, so with two Editors a wait loop on the log can miss your run's end.
  "Run started: 966" is the whole tree, not the filtered count. A wait loop on "Run finished" must count only
  lines after your run's "Run started" line, or it exits at once on an old run's line.
- A synchronous explicit run with `--timeout 900` hung again on #103 (the CLI printed nothing at 900 s while the
  Editor kept running). Run explicit and other long runs async.
- **PlayMode** must be async: `--mode playmode --async-tests true`. A synchronous PlayMode run is refused or
  reports 0/0 ("cannot run synchronously over HTTP"). `--detach` ran 0 PlayMode tests with 0.8.0. The log says
  "Run started: 104" but 80 finish, because the explicit ones are left out (80/80 in 316 s on #103). Then poll:
  ```bash
  sleep 15
  while unity cmd test status --detail summary 2>&1 | grep -q running; do sleep 15; done
  ```
  `test status` keeps showing the **previous** run until the new one has started. Trust it only after you have
  seen "running". The state is in your worktree's `Temp/pipeline_test_status.json`; the final results are in
  `Temp/TestResults.xml` next to it (see "Reading the results").
- **Run every long EditMode run async** (`--async-tests true`, then poll like PlayMode). A *synchronous* run over
  about 300 s makes the pipeline cancel its own wait ("Test execution timed out, cancelling…", later "Ignoring
  RunFinished from cancelled run"). The run itself finishes, but afterwards every main-thread command times out
  until a restart, and a larger `--timeout` did not reliably prevent it. On 2026-11-29 an async explicit run of
  1207 s did not hang: `test status` answered and `unity close` closed cleanly. If a sync run hung anyway, restart
  (`unity-cli`).
- `--include-explicit true` and `--async-tests true` are the 1.0.0 spellings. 0.8.0 used `--include_explicit` and
  `--async_tests` with `run_tests`, and those names are gone.

## Reading the results

Do not trust a log line alone, or "Ignoring RunFinished from cancelled run", which also appears for runs that
completed. Where the results land decides what is safe:

| Source | Where | Per worktree? |
|---|---|---|
| `test status` (async runs) | `<worktree>/Temp/pipeline_test_status.json`, read by `unity cmd test status` | **yes**: each Editor has its own |
| `test run` output (sync EditMode runs) | the command's own stdout: one record per test, then `editor: N/M passed, F failed, S skipped …` | **yes**: it is your call's output |
| `TestResults.xml` | `<worktree>/Temp/TestResults.xml`, written at every run's end by `WorktreeTestResults` (EditMode test assembly, PR #109) | **yes**: each Editor writes its own project's `Temp` |
| `PerformanceTestResults.json` | `<worktree>/Temp/PerformanceTestResults.json`, only when the run has performance samples | **yes** |
| shared copies of both | `%USERPROFILE%\AppData\LocalLow\anilas5235\Infinitile\` (`Application.persistentDataPath`, written by the Performance Testing package) | **no**: one folder for every Editor, the last run wins. Do not read it |

Both `Temp` files are deleted when a run starts, so a file that is there belongs to the last run that finished in
your worktree, and no file means no run has finished yet.

- **Live counts while a run goes:** `test status` (async runs). It stays the source for "is it still running"
  and for counts before the run ends. When the run has ended, save the failures:
  ```bash
  unity cmd test status --detail failures > "<scratchpad>/playmode-failures.txt" 2>&1
  ```
  `--detail summary` gives the counts only, `failures` the failed tests with messages, and `full` every test.
  A long EditMode run can go async the same way (`--mode editor --async-tests true`).
- **Sync EditMode runs:** redirect the command's output to a file in your scratchpad
  (`unity cmd test run … > "<scratchpad>/editmode.txt" 2>&1`) and read the summary line and the failed records
  from it.
- **Final counts and failures:** `<worktree>/Temp/TestResults.xml`. Copy it before your next run deletes it, and
  check `total` against your filter:
  ```bash
  R="<worktree>/Temp/TestResults.xml"
  cp "$R" "<scratchpad>/editmode.xml"
  PYTHONIOENCODING=utf-8 python -c "
  import re; t=open(r'<scratchpad>/editmode.xml',encoding='utf-8').read()
  m=re.search(r'<test-run [^>]*',t).group(0)
  print(' '.join(re.findall(r'(?:total|passed|failed|skipped|start-time|duration)=\"[^\"]*\"',m)))
  for f in re.finditer(r'<test-case [^>]*fullname=\"([^\"]*)\"[^>]*result=\"Failed\".*?<message><!\[CDATA\[(.*?)\]\]>',t,re.S): print('FAIL',f.group(1),'|',f.group(2)[:300])"
  ```
- Report counts as total / passed / failed / skipped, with the duration and the head commit, in the PR body.
- After the run, grep Editor.log for `Burst error`, `error CS` and `Crash!!!`. Pipe every look at the log through
  `grep -viE 'token|bearer|authorization'`: even a plain `tail` prints `[Licensing::…] access token` lines.
- Undo the churn a run leaves in your worktree before you commit:
  `git checkout -- ProjectSettings/ Assets/Engine/Shaders/Urp/Mats/`. See `pr-workflow` for the full list.

## Known noise (not a failure of your change)

| What you see | Why | What to do |
|---|---|---|
| `Found N leak(s) from callstack` after PlayMode | `LeakDetectionSetup` switches tracking off before the world frees its memory, so everything still alive is reported | Ignore it. To check for a real leak, comment out the restore line in `Assets/Engine/Tests/PlayMode/LeakDetectionSetup.cs` (do not commit), run the fixture, force a reload and expect 0 reports |
| Leak reports printed at "Begin MonoManager ReloadAssembly" | They belong to the previous domain | Ignore them |
| `PipelineThroughputTests` frame count over its limit (887 > 860, 889 > 860) or flight mesh share under 0.5 (0.42) | A second Editor or heavy CPU work ran at the same time | Re-run alone before you call it a regression |
| An allocation test fails with a stray GC allocation in the first run after a compile (seen in `BiomeTintTests.TintMap_WritesChunksWithoutAllocating`, on master too) | Cause unknown; it did not come back on the repeat | Repeat the test once. If it fails again, it is real: "Ad-hoc checks" says how to find it |
| One test fails with "Unhandled log message" | Another command or session logged an Editor error during it | Re-run it, and stop sending commands during runs |
| Dozens of unrelated failures, garbage indices, IndexOutOfRange in jobs | Stale Burst after a struct change | `unity-cli`, Burst traps |
| `NoiseGraphCodeTests.ShippedCode_IsUpToDate`, `TestCode_IsUpToDate`, `NoiseGraphBenchmark.GeneratedCode_IsUpToDate` fail with "… is out of date" | The Library-copy CRLF trick (`unity-cli`) added a line to the generated files | Strip the extra line from `ShippedNoiseGraphCode.cs`, `NoiseGraphTestCode.cs` and `NoiseGraphBenchmarkCode.cs` before the run |
| The run dies with "device removed" or "device lost", and Windows shows LiveKernelEvent 141 or a restart of the graphics driver | An old problem of the PC the project is made on, not of the code | Repeat the run it hit. No bug hunt |
| Every world test fails, ScriptableObjects null | A copied Library with stale MonoScripts | `unity-cli`, Library copy |

Expected failures with **Burst off** (coverage, the Burst-off check): 14 noise-graph tests (Mono float bits move
`GraphCodeHash`, so the shipped generated code no longer matches), `DataImporterTests.ShippedWorldGenSettings_*`
over their 180 s timeout (10–14 min each), and the PlayMode timing gates. A failure is Burst-only when it fails
with Burst on and passes with Burst off. That points to stale Burst or a Burst-only bug, not to the logic.

## Writing a test

- **See it fail once.** A new check, or a new shortcut that skips work, is proven only when the test turns red on purposely broken code:
  take out each condition once, then put it back. The benchmark chunks alone miss such errors.
- **A feature of the interface gets PlayMode tests**, not only tests of its logic (owner). Picture tests of a menu work without a
  window through `PanelSettings.targetTexture`. `WaitForEndOfFrame` never returns without a window and hangs the run: use `yield return null`.
- **Buttons:** never `InputTestFixture` in the PlayMode tests, it passes alone and breaks the whole run; use `PlayerButtonRig`. In the
  game, a flag "button is held" needs a `ButtonCancel.Hook`, or it sticks after the window lost the focus.
- A check of whole chunks looks at both sides of a chunk border.

## What no test in the Editor shows

- **Is a build on the disk when the game dies right after the player switched away?** `python Docs/Tools/save_kill_check.py --name <session>`,
  about 5 min, no window. Run it after changes to `WorldSaver`, `SavedChunks` or `KeptChunks.Disk`.
- **Something only the built game shows** (a fault the owner has there and no test has): look at a *copy* of the built game, without a new build. It is Mono, so
  a small assembly of your own can be put into `Infinitile_Data/Managed`, with its name in `ScriptingAssemblies.json` (type 16) and
  its start method in `RuntimeInitializeOnLoads.json` (loadTypes 0). It presses keys through `InputSystem.QueueStateEvent` on an added keyboard, takes pictures with
  `ScreenCapture` and writes what has the focus. Set `AutomatedRun.Active`, pass `-saves <a copy of the worlds>`, and start it with `quiet_unity.QuietProcess`. A
  changed `Game.Runtime.dll`, compiled against the same `Managed` folder, can be swapped in the same way.
- **A menu test that only walks the rule of the code misses what the player sees:** Delete stood right of Rename, and only down led there. Ask from
  the screen: what stands beside or below this, and does that key lead there (`MainMenuWaysTests.ButtonsSideBySide…`).

## Ad-hoc checks

Anything that loops over the world goes into an EditMode test that prints with `TestContext.WriteLine`. Run it
with a name filter. `unity cmd eval` has a 5 s main-thread limit, and file evals are forbidden (`unity-cli`). Mark
a test like that `[Explicit]` plus `[Category(TestTiers.Report)]` if it stays in the repo.

To find an allocation behind `AllocationTests.EngineStep_DoesNotAllocateDuringFlight`, use the profiler
`Recorder.Get("GC.Alloc")`: `FilterToCurrentThread()`, `enabled = true`, run the call, `enabled = false`,
`CollectFromAllThreads()`, then read `sampleBlockCount`. `GC.GetAllocatedBytesForCurrentThread()` always reads 0
under this Editor's Mono. Build log strings only after the probe ends. A probe inside
another probe switches the outer one off, so measure one call at a time.

For memory peaks, a background PowerShell loop over `Get-Process Unity` can write `PrivateMemorySize64` per second
to a CSV during a run. Line the peak up with the test start times in TestResults.xml. Private bytes is the number
to watch.

## Coverage (batch mode, owner pick (b) of 2026-11-29)

A coverage run needs a worktree **with no Editor open on it** and takes hours, so book it as an Editor slot. Use
command-line flags only, never Editor prefs and never eval files:

```
python Docs/Tools/quiet_unity.py -projectPath "<wt>" -runTests
  -testPlatform EditMode|PlayMode -testResults "<out>.xml" -logFile "<out>.log"
  -debugCodeOptimization --burst-disable-compilation -enableCodeCoverage -coverageResultsPath "<wt>\CodeCoverage"
  -coverageOptions "generateHtmlReport;generateAdditionalMetrics;dontClear;assemblyFilters:+Game.Runtime,+Engine.Editor,+Engine.Runtime"
  -testFilter "<regex>"
```

- A `-testFilter` regex that starts with `!` leaves those tests out. Leave out the timing gates and the
  fixtures that generate many chunks (24 on 2026-11-29): without Burst each of them takes minutes to hours.
- Coverage is written only when a run ends, so a killed run loses its data. Split the work into several
  runs with a cap each (`quiet_unity.py --minutes 30 …`). With `dontClear` they add up, and each run rebuilds
  `Report/Summary.md`.
- The last result is 68.0 % of lines (Engine.Runtime 78.8 %, the game code 70.5 %, Engine.Editor 12.4 %),
  1 h 44 min. A full Burst-off EditMode run is no longer practical (fixture 11 of 76 after 2 h 46 min).
- Headless `unity test --mode PlayMode` in batch mode crashed twice in `DomainUnloadAutoFree` (2026-10-25, before
  the fix). Coverage PlayMode passes ran without that on 2026-11-29.
