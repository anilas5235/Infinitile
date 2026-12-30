---
name: unity-cli
description: Load before you drive a Unity Editor of this project from the shell. That covers opening, closing or restarting it, recompiling, `unity cmd eval`, Refresh, Burst checks, and a dotnet syntax check when no Editor is free. Also load it when a `unity cmd` call hangs or times out, when Burst runs old code, when ScriptableObjects load as null after a Library copy, when the Editor shows "Package Manager (busy…)", or when Editor.log has `Crash!!!`. It lists the forbidden commands, the per-command timeouts and the `watch-editor.ps1` watchdog that every long run starts at once.
---

# Unity CLI with an open Editor

Infinitile runs on Unity **6000.3.28f1**, the `unity` CLI (1.1.0 on 2026-11-29, it updates itself) and the
Editor package `com.unity.pipeline` **1.0.0**. `unity test` refuses while an Editor has the project open, so you
drive the running Editor with `unity cmd …` (`cmd` is short for `command`).

You open an Editor only while you hold an Editor slot. See the `editor-queue-timing` skill. For tests see
`unity-tests`, for Play mode and screenshots `playtest-screenshots`, for new voxels `new-voxel`.

## Forbidden

- **`unity cmd eval_file`, `unity cmd script eval --file …`, `unity cmd script run --file …`**: after a
  file-based eval, the next Refresh or domain reload has hung the Editor for good (≈150 % CPU, no log line, every
  command times out). Only a restart ends it. Put ad-hoc checks that need a file into an EditMode test that prints
  with `TestContext.WriteLine`.
- **Plain `unity recompile`**: with package 0.8.0 it sent an unknown command and waited for its 30 s timeout.
  Libraries made before 2026-11-19 still carry 0.8.0. Use `unity cmd recompile` (below).
- **`unity pipeline upgrade`**: it changes the package. Never run it unless the owner asks for it.
- **Unknown or guessed command names while a test runs.** An unknown command logs an Editor error, and every
  Editor error fails the test that is running ("Unhandled log message").
- **`Unity.exe -batchmode` by hand**: it takes the focus from whoever sits at the PC. Start it with `quiet_unity.py`
  ("Without the screen and the focus" below).
- **Printing the head of `Editor.log`.** It holds an access token. When you quote the log, filter out lines with
  `token`, `bearer` or `authorization` (`grep -viE 'token|bearer|authorization'`). Never print the licence or CLI
  auth output either.

## The CLI on a new PC

`winget install Unity.CLI`, then the owner signs in with `unity auth login`; `unity --version` shows that it is there (1.4.0 on
2026-12-30). The package `com.unity.pipeline` in the project answers its `unity cmd …`.

## Which Editor you talk to

- Every worktree runs its own Editor, and several can be open. `unity cmd` finds the Editor from the current
  folder's project. Run from your worktree (`cd` into it in the same Bash call), or pass `--project-path <worktree>`
  or `--pid <pid>`.
- `unity status` lists every Editor (port, project, version, PID). **Do not call it while a PlayMode run is
  going**: with older packages it logged an error that failed `GpuCullingTests`. Use `Get-Process Unity` to see
  which Editors are up; `python Docs/Tools/editor_queue.py show` names the worktree of each.
- Command names changed with pipeline 1.0.0 (`test run`, `capture game_view`, `editor invoke_menu`,
  `editor.playmode start`). The CLI still maps several old names (`recompile`, `recompile_status`, `eval`).
  With an Editor connected, `unity cmd --query <word>` searches the commands and
  `unity cmd --obsolete-command-names` lists the old-to-new mapping. Look a name up there before you use it in a
  script. Never guess.
- From PowerShell, `unity cmd eval -- '…'` loses the inner double quotes. Run evals from the Bash tool.

## Without the screen and the focus

**Only a timing may take the screen and the focus, and only when the owner has agreed** (owner, 2026-12-28). The one other case is an Editor the
owner wants to look into. Every other Unity starts through `Docs/Tools/quiet_unity.py`:

```bash
python Docs/Tools/quiet_unity.py --minutes 5 -runTests -testPlatform PlayMode -testFilter "MyTests" \
  -testResults "$(pwd -W)/Logs/my.xml" -logFile "$(pwd -W)/Logs/my.log"
```

With `-batchmode` Unity opens a hidden console window, and that window becomes the foreground window for 2 to 4 s: the owner
loses the keyboard in the middle of a game. `quiet_unity.py` starts Unity on a desktop of its own beside the one on the screen,
and no window there can get the focus. Import workers and compilers it starts are on it too. `select_tests.py --run` does the same by itself.

- **A whole Editor that nobody has to look at**, instead of `unity open`: `python Docs/Tools/quiet_unity.py --editor -logFile
  "$(pwd -W)/Logs/editor.log"`, started with `run_in_background` (the Editor ends with the script). It has its window on the
  other desktop. `unity cmd`, Play mode, `capture game_view` and `unity close` work, and `Application.isFocused` is true there.
  `unity open`, also with `--batchmode`, starts on the owner's screen: only for the two cases above.
- **Nothing has been measured on the other desktop.** Timing stays on the screen (`editor-queue-timing`).
- Unity has no command line option for the focus (manual of 6000.3).
- `--minutes`, `--editor` and `--unity <Unity.exe>` come first, all other arguments go to Unity. It adds `-batchmode` and `-projectPath` (this worktree) when they are missing, waits,
  and gives back Unity's exit code, 124 after `--minutes`. The shell's `timeout` around it works as well: Unity ends with the script.
- From another script: `quiet_unity.QuietProcess(args)`, used like `subprocess.Popen`.
- An Editor slot and the memory rule count as for any other start (`editor-queue-timing`).

## Open, close, restart

The steps with `unity open` are for an Editor on the owner's screen. For any other, start it with `quiet_unity.py --editor` in
place of step 2; the Hub, the ready loop, closing and the clean-up are the same.

Agents restart the Editor themselves when they really need to (owner, 2026-11-14). Good reasons: `Crash!!!` in
Editor.log, a hung pipeline where every `unity cmd` times out, or stale Burst that the toggle does not fix. Never
restart as a routine step, and never close an Editor the owner is working in. Tell the owner afterwards.

1. **Unity Hub must run first.** Without it, the Editor sits in "Package Manager (busy for N:NN)…" after a domain
   reload: `IPCStream (hubIPCService) … Timed out` in Editor.log, and the window title says busy. Check it:
   `Get-Process "Unity Hub"`. Start it plainly, minimized:
   `Start-Process "shell:AppsFolder\UnityTechnologies.UnityHub_2vrhnee42bhxm!UnityHub" -WindowStyle Minimized`, then check
   `Get-Process` again. The Hub is an app package: there is no `Unity Hub.exe` under `C:\Program Files` any more. Do not pass `--headless`: since 2026-12-05 the Hub reads it as a CLI call and exits at once ("'true' is
   not a Hub command" in `%APPDATA%\UnityHub\logs\info-log.json`).
2. Open (PowerShell, Windows path):
   `unity open "N:\…\<worktree>" --editor-version 6000.3.28f1 --until-ready --args "-logFile N:\…\<worktree>\Logs\editor.log"`.
   From Git Bash, the log path must be a Windows path too. Unity gets `-logFile` inside one `--args` string,
   so an MSYS path (`/n/…`, `$(pwd)`) reaches it unconverted and it shows "File access error: unable to open
   the specified log file". Build it with cygpath and keep MSYS conversion off:
   `MSYS_NO_PATHCONV=1 unity open "$(cygpath -w "$W")" --editor-version 6000.3.28f1 --until-ready --args "-logFile $(cygpath -w "$W")\Logs\editor.log"`
   (`W` = your worktree; a literal `N:/…/Logs/editor.log` also works, tested 2026-11-29).
   The first start compiles (about 1.5–2 min). The own `-logFile` keeps your log apart when a second Editor is open
   (otherwise both write `%LOCALAPPDATA%\Unity\Editor\Editor.log`). A worktree that is not in the Hub list gives a warning but opens.
3. Wait until it is ready, **5 min at most**. `--until-ready` can return while imports still run, so loop on an
   eval until it prints `idle`, then check `recompile_status` for `compilationFailed: false`. The output ends with
   an empty line, so match it with `grep -x`, never with `tail -1`. Start the watchdog (below) before the loop:
   ```bash
   ready=no; for i in $(seq 30); do
     timeout 20 unity cmd eval -- 'return UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating ? "busy" : "idle";' 2>&1 | grep -q -x idle && { ready=yes; break; }
     sleep 10; done
   echo "ready=$ready"   # "no" after 5 min: read the log tail and the watchdog line, never just wait longer
   ```
   A freshly opened Editor can show an empty scene, and Play mode then finds no player. Open the game scene first:
   `unity cmd scene open --path Assets/Scenes/SampleScene.unity`.
4. Close: `unity close "<worktree>"`. It exits **without saving**. If the Editor still answers and the owner might
   have edits open, ask first. If `close` fails on a hung Editor, end the big `Unity.exe` whose PID `unity close`,
   `unity status` or `Get-Process Unity` shows: `Stop-Process -Id <pid> -Force`. Check afterwards that it is gone,
   and wait about 20 s before the next `unity open`.
5. After a crash or kill, delete any leftover `Assets/InitTestScene<guid>.unity` and its `.meta`. A pending async
   test run resumes on its own after the restart.

A crashed Editor's log is copied to `%LOCALAPPDATA%\Temp\Unity\Editor\Crashes\Crash_<date>\Editor.log`. The live
`Editor.log` is replaced when the Editor starts again.

## Refresh and recompile

```bash
unity cmd editor invoke_menu --path "Assets/Refresh"   # picks up files edited outside Unity (1.0.0 name; 0.8.0 was `menu`)
unity cmd recompile                                   # answers up_to_date when nothing changed; then nothing reloads
until unity cmd recompile_status 2>&1 | grep -qE "status: (completed|up_to_date)"; do sleep 5; done
unity cmd recompile_status 2>&1 | grep -q "compilationFailed: false" || echo "COMPILE FAILED"
```

- Then grep Editor.log for `error CS` and `Burst error`.
- `recompile` without a script change does not reload the domain. To force a reload, change a script (append a
  comment line) and recompile.
- Asset files edited with sed are picked up by the Refresh above.

## Eval

`unity cmd eval -- '<C#>; return "ok";'` (1.0.0 name: `unity cmd script eval --code '…'`) runs on the main thread
and has a 5 s limit ("Main thread operation timed out after 5000ms"). Use it only for short reads and Play-mode
set-up, such as moving the camera, hiding the HUD or reading a column. World-scale loops (even 16 000
column samples) do not fit, so write an EditMode test for those. Keep each eval short. The CLI gives up after
30 s.

## Burst traps

- **Compile errors are silent.** A Burst error in any `[BurstCompile]` job or direct-call method appears only in
  Editor.log as `Burst error BC10xx`. After that, every job runs managed, 25× slower, and the tests stay green.
  After you add or change Burst code, grep for `Burst error`. Direct-call methods must not return structs and must
  not take `bool` (mark bool fields `[MarshalAs(UnmanagedType.U1)]`).
- **Burst can be off without a word** after the first Editor start on a new branch: jobs about 40 times slower, Burst reports "on",
  no error in the log, all tests green. Before a timing, or before you say "Burst is on", run
  `ShippedVolcanoChunks_KeepTheirHash` twice: the second takes about 1 s with Burst and 35 s without. If it is slow, switch Burst off and on.
- **Stale Burst after a CLI recompile.** This hits after struct layout changes (`WorldGenConfig`, `BiomeDef`,
  `CaveConfig` and other job structs), and after a failed compile round. The Burst job keeps running the OLD
  method body. Typical symptoms: garbage indices, `IndexOutOfRange` inside jobs, dozens of unrelated failures, a
  stale test count, or `Burst internal compiler error … Failed to resolve field` in the log. Fix it in this order:
  1. Confirm it: run the failing tests with Burst off
     (`unity cmd eval -- 'Unity.Burst.BurstCompiler.Options.EnableBurstCompilation = false; return "ok";'`). If they
     pass, switch Burst back on (`= true`). The toggle recompiles every job and sometimes fixes it.
  2. After a failed compile round, touch a file of `Engine.Runtime`, then Refresh, then recompile, then rerun.
  3. Otherwise restart the Editor at once. The restart was the only fix on 2026-10-26 and three times on
     2026-11-10.
  On 28f1 with pipeline 1.0.0, four swaps of method bodies and signatures (no struct change) via Refresh +
  recompile ran the new code every time (p6-optimise, 2026-11-29). Struct layout changes are the known risk.
  Burst can also be stale after a `git switch` or checkout of other code under an open Editor. Close and reopen
  around branch switches, or swap single files and recompile, as the ABBA script does.
- **Never allocate, grow or free `Allocator.Domain` memory inside a job.** Lists made on a worker thread crash
  the next domain reload in `DomainUnloadAutoFree` (Engine spec PERF-19). Use `Allocator.Persistent` there.
  `Allocator.Temp` inside a job lives until the whole job completes, so jobs that make a chunk per index run
  through `SlicedParallelFor`.
- **A new counter that reads 0 everywhere** is stale Burst until shown otherwise.
- **Compute shaders fail as quietly:** `?:` on a struct does not compile in HLSL, the kernel becomes invalid and every point test
  returns 0 points. Use `if`.

## Fail fast: timeouts, the watchdog, hang signatures

The owner's worry: a command goes off, nothing happens or the Editor breaks, and nobody notices for 15 minutes.
So every call has a short cap, and every long run has a watchdog that trips within 2–3 minutes.

**1. Every CLI call gets a timeout.** Wrap it in `timeout <s>` (coreutils, in the Bash tool) so the shell never
waits on a dead Editor. `unity cmd` also takes its own `--timeout <s>`. Numbers to use:

| Call | Cap |
|---|---|
| `eval`, `recompile_status`, `test status`, `console get`, `editor status` | 20 s |
| `recompile`, `editor invoke_menu`, `scene open`, `editor.playmode start` / `stop`, `capture game_view` | 60 s |
| `unity close` | 60 s, then kill the PID (step 4 above) |
| `unity open --until-ready` | `--timeout 300`, then the ready loop of step 3 (5 min at most) |
| a recompile wait (`recompile_status` loop) | 5 min in total |
| a synchronous EditMode `test run` | its own `--timeout`, only for runs under about 5 min. Run longer ones async (`unity-tests`) |

**2. Every long run starts the watchdog at once.** Long means tests, imports, recompile waits, Play-mode shot
loops, eval loops: anything you would wait on for more than a minute. Start it in the background in the same
step, so its exit wakes you:

```bash
# Bash tool with run_in_background: true. It exits with one line "WATCH <REASON>: ...".
powershell -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File .claude/skills/unity-cli/watch-editor.ps1 -Worktree "$(pwd -W)"
```

- **No window, ever.** Windows that pop up get in the owner's way. Start the watchdog, its dry run and any
  other helper PowerShell from the Bash tool (`run_in_background`), which gives it no console, with
  `-NoProfile -NonInteractive -WindowStyle Hidden`. Never `Start-Process powershell` without
  `-WindowStyle Hidden`, never `start`, `cmd /c start`, `run_in_terminal` or a terminal tab for it. As a safety
  net both scripts hide a console they own alone. Kill only watchdogs you started, by PID.

- It reads only process state, logs and `Temp/pipeline_test_status.json`, and sends nothing to the Editor, so
  it is safe next to a running test. It never prints the command line or tokens.
- Every 20 s it checks that the process is alive and `Responding`, the Unity Hub runs, the window title is not
  stuck on "busy", the CPU time of the Editor **and its import workers** grows, the Editor's log grows, and the
  new log lines show no failure signature.
- `-Mode run` (default) expects work: **STALL** when neither log nor CPU moves for `-StallSeconds` (120).
  Imports, Burst compiles and long single tests write little, but they burn CPU, so they do not trip it.
  **SILENT** trips when the CPU is busy but no log line came for `-SilentSeconds` (600), the eval_file pattern.
- In run mode a window that does not answer is **busy, not hung**, as long as the Editor works: its CPU time
  grows (at least `-MinCpuSeconds` 2 per 20 s check) or its own log grows or gets a newer write time.
  **NOT RESPONDING** trips only when the window does not answer AND CPU and log have both been flat for
  `-HungSeconds` (120). Long EditMode tests block the main thread, so Windows shows "Not responding" for
  minutes while the run goes on. On 2026-12-11 the old rule (window silent 180 s, CPU ignored) tripped four
  PR-tier runs at 227–272 s that then finished green.
- `-Mode health` is for an Editor that should sit idle (a Play session between shots): only DEAD, NOT
  RESPONDING (window silent for `-NotRespondingSeconds`, 180, whatever the CPU does), HUB and failure lines
  trip.
- It exits 0 with **DONE** when the run ends, so it doubles as the end signal of an async run. Start it right
  after you start the run you wait on, one watchdog per run:
  - **Async runs** (`--async-tests true`): only `Temp/pipeline_test_status.json` ends the wait, when it is
    rewritten after the watchdog started and says `completed` (`error` or `cancelled` trip TEST ERROR). Once the
    watchdog has seen the async run (its `Temp/pipeline_test_request.json`, or the old status file deleted), log
    lines no longer count.
  - **Sync runs**: a `[TestResultCollector] Run finished` line counts only if it was written after the watchdog
    started and closes an open run, one whose `Run started` came after the start, or the run already going at the
    start. An older `Run finished` in the same log, for example of an EditMode run before a PlayMode run, does not
    end the wait. Before 2026-11-29 it did: a watchdog exited DONE during a PlayMode run.
- The log checks need the Editor's own log. Open with `--args "-logFile <worktree>\Logs\editor.log"` as a
  Windows path (step 2; from Git Bash use `cygpath -w`). Pass the same file to the watchdog as `-LogFile`.
  With the shared `%LOCALAPPDATA%\Unity\Editor\Editor.log` it uses the file only if your Editor started it. Otherwise it says
  "log checks off, CPU only", and STALL, DEAD, NOT RESPONDING and HUB still work.
- Exit codes: 0 DONE, 1 STALL, 2 DEAD, 3 NOT RESPONDING, 4 COMPILE ERROR, 5 SAFE MODE, 6 CRASH, 7 HUB,
  8 BURST ERROR, 9 SILENT, 10 TEST ERROR, 11 BUSY TITLE, 20 no Editor found.
- Tested read-only on 2026-11-29 against two open Editors: an idle one tripped STALL after 40 s
  (`-StallSeconds 40`), a busy one ran clean, and a missing PID gave DEAD.
- `test-watch-editor.ps1` next to it is a dry run without Unity (about 4 min, Unity Hub must run): hidden dummy
  `powershell.exe` processes with transparent, off-screen windows that never take focus and have no taskbar
  button. They are busy on CPU, busy on the log, hung, stalled, and blocked in health mode,
  watched with short thresholds through `-ProcessName powershell.exe`. Run it after every watchdog change:
  `powershell -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File .claude/skills/unity-cli/test-watch-editor.ps1`
  (`-Only hung,stall` for single cases). Leave `-ProcessName` at `Unity.exe` for real runs.

**3. On a trip, act. Never just wait longer.** Read the log tail (filter tokens), match it with the table below,
then fix, restart (step 4 of "Open, close, restart") or report to the coordinator with the watchdog line. Stop
your own wait loop too. A tripped run is a failed run until you have shown otherwise.

| Signature | Cause | Fix |
|---|---|---|
| HUB, BUSY TITLE, "Package Manager (busy for N:NN)…", `IPCStream (hubIPCService) … Timed out` | Unity Hub not running at a domain reload | Start the Hub (step 1). If the title stays busy, restart the Editor |
| Every `unity cmd` times out, ≈150 % CPU, SILENT, after `eval_file` or another file-based eval | the file-eval hang at the next Refresh or reload | Restart. Never use file-based eval (Forbidden) |
| Every `unity cmd` times out, CPU near 0, STALL | a modal dialog, or the Hub hang above | Look at the window title and the log tail. Start the Hub, otherwise restart |
| NOT RESPONDING in run mode (window silent, CPU and log flat for 120 s) | a real main-thread hang, not a long test: those move CPU or log | Read the log tail, then restart |
| Windows says "Not responding" during a long EditMode run, but the watchdog stays quiet | a long test holds the main thread; CPU and log still move | Nothing. Wait for DONE |
| `unity cmd` finds no pipeline instance, DEAD or CRASH, `Crash!!!`, `DomainUnloadAutoFree` | Editor crash, often `Allocator.Domain` used inside a job | Restart, delete InitTestScene leftovers, read the crash log copy |
| A synchronous `test run` prints nothing at its timeout (300–900 s), main-thread commands hang, unknown ones still answer 400 | the pipeline hung on a long sync run, for example the explicit tier | Restart. Run long runs async (`unity-tests`) |
| `--mode playmode` refused, "cannot run synchronously over HTTP", or 0/0 | PlayMode needs `--async-tests true` | Rerun async and poll `test status` |
| BURST ERROR, `Burst error BC…`, tests 25× slow but green | a Burst compile error, so jobs run managed | Fix the code. See Burst traps |
| Garbage indices, `IndexOutOfRange` in jobs, `Failed to resolve field` | stale Burst after a struct change | The Burst traps steps: toggle, touch + recompile, restart |
| COMPILE ERROR, `error CS…` | your code | Fix it, then Refresh + recompile |
| SAFE MODE | compile errors at Editor start | Fix the code from a shell (no Editor commands work), then restart |
| "Asset Store license revoked" at the start | Hub or licence service | Restart your own Editor (helped twice). A lost Personal licence only the owner can bring back, in the Hub |
| Every ScriptableObject is null after opening a copied Library | Library copy | The Library copy recipe below |
| Dialog "File access error: unable to open the specified log file" at start, `unity open` never returns | a bad `-logFile` path, usually an MSYS path (`/n/…`) from Git Bash | Close the dialog, stop the orphaned `unity open` process, reopen with a Windows log path (step 2) |

## Library copy: every ScriptableObject loads as null

A new worktree has no `Library`. Copy the one of a worktree with the same Unity version **that has no Editor open** (`show` names the open
ones), before the first start:

```powershell
robocopy "<other worktree>\Library" "<your worktree>\Library" /E /MT:16 /NFL /NDL /NP
```

Exit codes below 8 are fine. Where there is none, the first start imports everything, which takes long.

A Library copied from another worktree saves the full import (2.1 GB, about 30 s to copy), but the copy can load
every project ScriptableObject as null. Signs: `PC_Renderer is missing RendererFeatures` in the log, and
`unity cmd asset find --type WorldGenSettings` lists nothing. Every world test then fails.

1. Check it after the first open: `unity cmd asset find --type WorldGenSettings` must list the asset.
2. If it lists nothing, append one CRLF to every tracked `Assets/*.cs`. `python Docs/Tools/crlf_toggle.py add` does it. Then
   `unity cmd editor invoke_menu --path "Assets/Refresh"` and `unity cmd recompile`.
3. If it is still empty, force-reimport. This happened on 2026-11-29 when the CRLF lines were added *before* the
   Editor opened: the start re-imported everything, and the MonoScripts were imported before the assemblies had
   compiled. Run one inline eval per folder (each under 5 s):
   `UnityEditor.AssetDatabase.ImportAsset("Assets/Engine/Scripts", UnityEditor.ImportAssetOptions.ImportRecursive | UnityEditor.ImportAssetOptions.ForceUpdate); return "ok";`
   Do `Assets/Engine/Scripts` and `Assets/Scripts`, then wait for the recompile. Then do `Assets/EngineSettings`,
   `Assets/Settings`, `Assets/Engine/Resources/VoxelDataPackages` and `Assets/Scripts/UI/Hud`. To check,
   `UnityEditor.AssetDatabase.GetMainAssetTypeAtPath("Assets/EngineSettings/VoxelEngineSettings.asset")` must not
   be null.
4. Before the tests, strip the extra line from the three generated files (`ShippedNoiseGraphCode.cs`,
   `NoiseGraphTestCode.cs`, `NoiseGraphBenchmarkCode.cs`). Otherwise the three `*_IsUpToDate` tests fail.
5. When you are done, close the Editor and run `python Docs/Tools/crlf_toggle.py remove`. Never commit the extra line endings.

## Syntax check without an Editor

`dotnet build Engine.Runtime.csproj -v:q -clp:ErrorsOnly -o <scratchpad>/build` takes 3–4 s. It runs no Burst and
no tests. The `.csproj` files are generated by an Editor and gitignored, so a worktree that has never been opened
has none. Use a worktree that has them, or wait for a slot. The other projects are `Engine.Editor`,
`Engine.Tests.EditMode`, `Engine.Tests.PlayMode`, `Engine.Tests.Performance` and `Assembly-CSharp`. **Never run
dotnet builds during a timing window.**

## Logs and result files

| What | Where |
|---|---|
| Editor log (compile, Burst, crashes, test start/finish) | `%LOCALAPPDATA%\Unity\Editor\Editor.log`, written by the Editor opened **last** |
| Live async test status, per worktree | `<worktree>\Temp\pipeline_test_status.json` (read with `unity cmd test status`) |
| Final test results of your worktree's last finished run | `<worktree>\Temp\TestResults.xml` |
| Performance results of that run (only when it has samples) | `<worktree>\Temp\PerformanceTestResults.json` |
| Shared copies of both (last run of ANY Editor wins; do not read) | `%USERPROFILE%\AppData\LocalLow\anilas5235\Infinitile\` |
| Crash dumps | `%LOCALAPPDATA%\Temp\Unity\Editor\Crashes\Crash_<date>\` |

Since PR #109 every Editor also writes `TestResults.xml` and `PerformanceTestResults.json` to its own project's
`Temp` folder and deletes both when a run starts, so read those. `unity cmd test status` stays the source for live
counts. With two Editors, `Editor.log` belongs to the one opened last,
so the other Editor's compile errors and Burst errors may not be in it. `unity-tests` says how to read results
safely.
