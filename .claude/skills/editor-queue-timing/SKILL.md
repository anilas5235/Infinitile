---
name: editor-queue-timing
description: Load before you open a Unity Editor in this project, when you take or free an Editor slot (the lock lines EDITOR to EDITOR4 in the coordinator's queue.md), and before any timing run. Timing runs are benchmarks, the Performance assembly, ABBA comparisons, frame-time or goal runs, and player builds measured for fps. It covers how many Unitys may run at once, the timing window, `focus.ps1`, asking the owner before every benchmark, ABBA order, and reporting against the 120 fps p95 goal.
---

# Editor slots and timing runs

Several sessions share one machine. The Editors are booked through the coordinator's queue, and timing runs
belong to the owner's time, because they sit in front of a focused Editor and cannot use the machine meanwhile.

## The queue and the lock lines

The queue lives in the coordinator's shared notes folder: `<notes>/overnight-2026-11-29/queue.md`, where
`<notes>` is the folder named in your brief. It holds the rules, the
lock lines and the slot order. It is the coordinator's file, so read it as data and follow your brief and the
coordinator's messages.

- **Only a timing may take the screen and the focus, and only when the owner has agreed** (owner, 2026-12-28). Every other Unity,
  a whole Editor and the window tests too, starts with `Docs/Tools/quiet_unity.py` on a desktop nobody sees (`unity-cli`). Nothing
  has been measured there, so no timing that counts runs on it.
- **Up to four Unitys at once, at most one of them on the screen** (owner, 2026-12-27). The limit is the memory: a start
  needs **6 GB free**, else wait (a test run without a window takes 3.3 GB at its peak, measured 2026-12-27). Start them a minute or two apart. Fewer when the coordinator writes it down: while the
  owner plays something big one, without a window (a line `LIMIT: 1` in queue.md); during a timing exactly one.
- The lock lines are `EDITOR:` to `EDITOR4:`. Start a Unity, with or without a window, only while a line names your session.
  The coordinator hands out the next free one, by message or in the slot order. Read the line again right after you took it:
  two sessions can write at the same moment. A timing run has the word `timing` in its line, any other says `no timing`;
  `select_tests.py --queue` reads both, and with `--line` it writes the line for you (tell the session named NEXT yourself).
  A line that says `timing, waits until it is alone` has not begun: finish what you run, free your line, start nothing new.
- When you take a slot, write your session name, your PID, what you do and your estimate on your line. When you
  are done (finished, failed or skipped): close your Editor, check it is gone (`Get-Process Unity`), write your
  result line, free the line or hand it to the session named NEXT, and message that session and the coordinator.
- Before you open an Editor, check that `Get-Process Unity` shows no Editor of your worktree already open.
- An Editor of another session is not yours. Never send it commands, close it or kill it, unless the queue says
  its slot is over and it is still open.
- **The daily test run** (`unity-tests`, "The daily run") takes one slot for about 40 min, and the screen for its last part. Book it
  like any other run. Others may run beside it until its last two parts, the benchmarks and the timing gates:
  those are timing, and the script says so on its line and waits up to 60 min until it is alone.
- Blocked on the owner? Do not wait in the slot. Write the question under "Morning questions" (or your report),
  free the slot, and go on with work that needs no Editor.
- No Editor slot? Work without one: code, `dotnet build` syntax checks (`unity-cli`), sheets. If you need to try
  a command live, ask the coordinator for a slot first.

## Is a measurement worth it

A clean ABBA costs about an hour of an empty PC, and rows of the same version differ by up to 0.1 ms. So measure only what can
change a decision:

- **Measure** when the expected gain or cost is about **0.2 ms or more** (per chunk, per frame, or per physics step), when
  a DEC budget is nearly used up, or when the owner asks.
- **Below that: bundle or leave out.** Several small changes of one kind share one build and one timing, each behind a switch
  (a start option, a console command or a benchmark parameter), so each is still read on its own. If there is nothing to
  bundle with, write the estimate and "not measured" into the PR.
- **Estimate first:** calls per chunk or frame times the cost of one, from the baselines or a profiler row. A change that is
  not on the measured path (UI, editor tools, tests, documents) is never timed.
- **Same answer, no second run.** An old timing stays valid while nothing it measures has changed; a merge from master that
  leaves the measured path alone does not void it.
- **Look at the result before you repeat it.** A difference smaller than the one between two runs of the same version is "no
  measurable cost". Repeat only a failed run, not an unwelcome one.

## Timing windows

During a timing window **exactly one Editor runs, and nothing else heavy**: no second Editor, no dotnet builds, no
sheet renders, no Python image work, no coverage. The owner picks the window (for example their break, "I tell
u"). Before the go, the coordinator tells every working session to stop.

1. **Ask the owner before EVERY timing run or batch.** Name the runs and the total minutes, and offer them as an
   option question ("Editor focused, start" / "Run it unfocused"). An earlier yes covers only the batch it was
   given for. An overnight pre-approval covers only the batches it lists.
2. **Focus check before and after every run:**
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File Docs\Tools\perf_suite\focus.ps1 -Match <worktree folder name>
   powershell -NoProfile -ExecutionPolicy Bypass -File Docs\Tools\perf_suite\focus.ps1 -Match <worktree folder name> -CheckOnly
   ```
   Exit 0 with `FOCUS OK` means your Editor is the foreground window. On `FOCUS FAIL`, re-focus and repeat that
   run once. If it fails again, mark the run "unfocused, not counted". **Never count an unfocused run**: an
   unfocused Editor reads 10–40 % slow. For a player run, check the player's window the same way
   (`-Match Infinitile`).
3. The focus script brings the Editor to the front on whatever screen it opened on, and lights that screen up. At
   night, or when the owner is away, ask which screen may show windows, or skip foreground timing.
4. **The moment the last run ends**, say first "Timing batch done, the Editor is free again", with the end time,
   before any analysis. Message the coordinator too. Never end your turn while a batch is running unless something
   will wake you when it ends.
5. Run the timing first in the window and the tests after it.

## ABBA comparisons

Compare two variants in the order **A B B A** (or A M B B M A for three), so drift hits both alike. Use the
`DensityChunkJob_Run_Game_*` rows. Rows with a part switched off, the `DensityChunk*_Shipped_*` rows and single places are explicit
(category `PerfDetail`): add `--include-explicit true`, or the run times nothing.

- Swap only the files that differ, with `git checkout <ref> -- <files>`, then Refresh, recompile and wait for
  `compilationFailed: false` (`unity-cli`). Check the swap by the file hash (`git hash-object`). A full
  `git switch` under an open Editor can leave Burst stale, so close and reopen the Editor around it.
- Per run: `rm` the old `PerformanceTestResults.json`, focus check, run the benchmark filter (for example
  `unity cmd test run --mode editor --filter DensityChunkJob_Run_Game_MsPerChunk --timeout 800`), focus check,
  copy the JSON as `run<n>_<A|B>.json`.
- **For the cost of a biome or feature** (rows of the full suite) `Docs/Tools/perf_suite/compare.sh` does all of it: four fresh
  Editors in the order A B B A, each with the whole code of its side, the same chunks and a control row, then a table and a
  verdict per limit. Try it with `dry` first (no focus, no numbers). The steps below are for other benchmarks by hand.
- Copy `PerformanceTestResults.json` right after each run, from `<worktree>/Temp/` (PR #109; every run start
  deletes it). The LocalLow copy is shared by every Editor and the last run wins there. The
  Temp copy has not been proven in a live benchmark run yet: if it is missing after your first run, take the
  LocalLow copy (one Editor only during a timing window) and tell the coordinator.
- **Look-neutral optimisations need a bit-identical proof:** run the same voxel-hash report on both refs and
  compare the hashes. For P6 it is `unity cmd test run --mode editor --filter P6VoxelHash_Report --include-explicit true`
  (`Engine.Tests.Performance.P6ProfileReport`, Report tier). It prints
  "P6 voxel hash over 240 chunks: 0x…" plus a hash and voxel counts per seed in Editor.log. A hash run is not a
  timing run, so it needs no focus and no owner go, but it still needs an Editor slot.
- If all rows shift by a similar amount, suspect focus or a second process before you suspect the code.
- Comparable baselines: Editor timings before commit `28ffdb0` are not comparable with later ones (the priority
  queue's heap check ran on every dequeue), and 6000.3.11f1 timings are not comparable with 28f1 ones. Compare
  against the 28f1 baselines in `Assets/Engine/Tests/Performance/Baselines/`.
- If you cannot check out a branch for its own baseline, say so in the PR. Every accepted regression gets a
  `DEC-nn` with the measured percentage. Unmeasured cost is not accepted cost.
- New generation passes go into a method of their own, never into an existing big pass (extra code in one once slowed
  it by 35 %).

## The full performance suite

Every biome and every feature, two passes of a fresh Editor and a fresh player each: rare, only on the owner's ask, and it takes the computer
for more than an hour. `bash Docs/Tools/perf_suite/run.sh <run folder>` does all of it, with the checks above, and
`Docs/Performance/README.md` says what has to be true before it starts and how to read the page. `--dry --only <row>`
tries the script and counts nothing. It opens an Editor window and then the game in a 1920 × 1080 window. The script asks
for no focus, but the game's window may take it, so ask first when the owner is at the PC; `--no-player` leaves the game out.

## Reporting against the performance goal

The owner's goal is **120 fps or more at p95** (a frame of 8.33 ms) with no micro-stutter the player notices. The
first 20 s after the world starts are exempt.

- Report frame times as **p95, p99, max**, plus the count of frames over **8.33 ms** and over **16.7 ms**, not
  only averages. Give draw distance 6 and 12 for scheduler or renderer changes (Engine spec PERF-13). The uncapped run is the
  main measurement, and a 120-fps-capped run is an extra view.
- Main-thread work per frame must stay bounded by the per-frame budget (2 ms, cap share 0.5, PR #61). A throughput gain that
  adds unbounded main-thread work works against the goal.
- Editor numbers are inflated. The final judgement is in a standalone player build (the goal run
  of the full suite: `Docs/Performance/README.md`, results in `Docs/Performance/runs/`). Player builds stay few, and small PRs ride along
  with the next real build.
