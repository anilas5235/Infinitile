# Infinitile

A voxel game in Unity 6000.3.28f1 (URP, Burst): an endless, Earth-like world out of its own generator, drawn by its own engine.
The repository `anilas5235/Infinitile` is **public**. The owner decides and judges; agent sessions do the work, one task each.

**Goals:** 120 fps at p95 (8.33 ms) without stutters you notice; at most 10 ms to generate a chunk (mean of the six classes).

**Where things stand:** `Docs/Releases.md` has the releases and the one in work, `Docs/GameSpec.html` §1 what comes next, `Docs/WorldGenV2/plan.html` §16
the world generator's phases, `gh pr list` the open work.

## Where to look

- `Docs/README.md`: which document holds what, and where new text goes.
- `Docs/CoordinatorWorkflow.md`: how work is split into sessions, the brief, what a coordinator does first.
- `Assets/Engine/Docs/SystemOverview.md`: how the engine works today. `Docs/Decisions.html`: every decision (`DEC-n`), also looks the
  owner turned down. Search it before you propose or change a look, a value or a rule.

## Rules for every session

**Git** (skill `pr-workflow`)
- Never commit to `master`: a `claude/<topic>` branch in a worktree, one PR per task. No rebase, force-push, `git stash` or `git reset --hard`.
- Stage files by name and leave out what the Editor rewrote. Never merge your own PR; the owner signs off every merge. Only documents,
  skills and helper scripts are merged by the coordinator without asking.
- Public: no names, e-mail addresses, local user paths, session ids, tokens or licence data in commits, PRs or files.

**Unity** (skills `unity-cli`, `editor-queue-timing`, `unity-tests`)
- Several sessions share one PC. Start a Unity only with a lock line of the queue (`python Docs/Tools/editor_queue.py show`) and with
  6 GB of free memory, at most four at once, and only through `Docs/Tools/quiet_unity.py` or a script that uses it: the focus stays
  with the owner.
- Only a timing may take the screen, and every timing needs the owner's yes first.
- `python Docs/Tools/select_tests.py` picks a PR's tests. Do not pick by hand, and do not run everything.
- Stop only programs you started. Every long run gets a time limit or a watchdog. No windows that pop up.

**Working with the owner**
- Bugs: find the cause and fix them. Looks and design: first a diagnosis with two to four options and a recommendation; build only the pick.
- The order for anything visible: build, a few targeted tests, an independent agent looks, the owner looks, and only then all the PR's
  tests, the timing, the DEC and the PR.
- Questions come in one batch, as options, the recommendation first. Not blocked? Decide small things yourself and say so.
- Write to the owner in German, short and in plain words; everything in the repository is in simple English. Pictures and films for the
  owner stay local, nothing is published without asking.
- Say what you verified and what not. "Merged", "green" and "faster" are checked, never assumed.

**What must last goes into the repository**, with the PR it belongs to: a decision into the register, a trap into the skill that covers
it, an open task into the spec. Notes folders, memory and sessions are deleted at any time.

## Skills

Load the skill before the step; it holds the recipe and the traps.

| Skill | Before |
|---|---|
| `pr-workflow` | committing, pushing, opening or updating a PR |
| `unity-cli` | driving an Editor from the shell, a Library copy, Burst or import trouble |
| `unity-tests` | running or judging tests, the daily run, writing a new test |
| `editor-queue-timing` | opening an Editor by hand, any timing, comparing costs |
| `playtest-screenshots` | Play mode, pictures of the game, moving the camera |
| `world-tour` | searching the generated world for faults |
| `new-voxel`, `new-voxel-model` | a block and its tiles; a block with a 3D shape |
| `new-template` | trees, bushes, reefs and other things of several blocks |
| `new-animation`, `new-particles` | movement in the shaders; small things that fly |
