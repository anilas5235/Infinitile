# Docs index

Which document holds what, and where new text goes. Layout of 2026-12-09 (docs cleanup, PRs #151–#159 and #161, review fixes in PR #164). The docs
live in `Docs/`, outside `Assets`, so Unity does not import them; the pipeline docs that describe the code as built
live in `Assets/Engine/Docs/`.

## Which doc for what

| You want | Read | Notes |
|---|---|---|
| How the world generator works and why (the shipped v2 density generator) | [WorldGenV2/index.html](WorldGenV2/index.html) | §0 and the contents; the parts are below |
| Architecture, noise graph, parameters, terrain density, biomes, surface rules, snow and ice, fluids and rivers (§1–§9) | [WorldGenV2/design.html](WorldGenV2/design.html) | Part A |
| Caves, ores, lava, aquifers, canyons, strata, geology, volcanoes and cave biomes (§10) | [WorldGenV2/caves.html](WorldGenV2/caves.html) | |
| Flora and templates, blending, tooling and the world report, moddability, determinism (§11–§15) | [WorldGenV2/flora-tools.html](WorldGenV2/flora-tools.html) | |
| Phases and their state, tests and measurements (§16–§17) | [WorldGenV2/plan.html](WorldGenV2/plan.html) | Part B; one row per phase in §16 |
| Owner decision intros, agent defaults (AD), earlier decisions, risks, sources (§18–§22) | [WorldGenV2/defaults-risks.html](WorldGenV2/defaults-risks.html) | Part C; the DEC rows themselves are in the register |
| Engine rules R1–R8, performance and scheduler pacing (`PERF-`, §E1.1), GPU culling (`CUL-`), lighting (`LGT-`), rotated voxels (`ROT-`), engine cleanup and engine ideas (§15, §16) | [EngineSpec.html](EngineSpec.html) | v1 section numbers kept; cite as "Engine spec §16.16" |
| Every decision `DEC-n` (WorldGen, Engine, Game), its status, and the **next free number** | [Decisions.html](Decisions.html) | "Next free and reserved" near the top |
| Game work for later: mechanics, worlds and persistence, content, polish, UI, audio, input (`GAME-n`) | [GameSpec.html](GameSpec.html) | |
| How the engine works today: layers, chunk pipeline, mesh and render, world generation pipeline | [Assets/Engine/Docs](../Assets/Engine/Docs) | `SystemOverview.md` first |
| The rules every session needs, and where things stand | [CLAUDE.md](../CLAUDE.md) | agent sessions read it by themselves |
| How work is organised: roles, sub sessions, briefs, Editor slots, owner sign-off | [CoordinatorWorkflow.md](CoordinatorWorkflow.md) | |
| What to do before a release, how it is made, and the releases so far | [Releases.md](Releases.md) | |
| The results of the full performance suite, one file per run, and how to start a run | [Performance/README.md](Performance/README.md) | |
| The art and review-sheet scripts | [Tools/README.md](Tools/README.md) | |
| Pictures of the Kenney voxel pack the game does not use (figures, items, 25 tiles) | [Art/kenney-voxel-pack](Art/kenney-voxel-pack) | CC0; outside `Assets`, so they are in no build |
| Step-by-step recipes for agents | the skills in [.claude/skills](../.claude/skills) | see below |

## Where new text goes

- **A new decision** (`DEC-n`): take the next free number (or one from your session's reserved block) in
  [Decisions.html](Decisions.html), add the row in numeric order as "How to use" there says, and update "Next free".
  The spec section the decision changes cites the DEC; it does not repeat the row. Numbers are never reused or
  renumbered (DEC-370 stays twice, cited as "DEC-370 (Video)" and "DEC-370 (Steep faces)").
- **A new agent default** (`AD-n`): a row in WorldGen v2 §19 ([defaults-risks.html](WorldGenV2/defaults-risks.html)).
- **As built**: the main text states the current state. Fix the section of the part file that describes the thing
  (no "planned" text left beside the new text), and put the phase's result once into its §16 row
  ([plan.html](WorldGenV2/plan.html)). Engine changes go into the Engine spec section and the pipeline doc the task
  changed.
- **Version log**: one line per PR, newest first, in each spec file you changed: WorldGen v2 in
  [index.html](WorldGenV2/index.html), the Engine spec and GameSpec in their "Version log" sections.
- **Requirement IDs** keep their names (`W2-…`, `PERF-…`, `GAME-…`); a new requirement takes the next number of its
  group in the spec that owns it.
- **Code comments** may cite `DEC-n`, `AD-n` and § numbers, never requirement IDs, dates, phase names or project history; a § outside the WorldGen v2 spec
  names its spec ("Engine spec §16.16"). Text the Editor shows (tooltips, labels, messages) carries no spec references
  at all. The rule is R8 in the [Engine spec](EngineSpec.html).
- A task session edits a spec only when its brief says so; otherwise it hands the text to the coordinator.

## Archive and stubs: never edit

- [Archive/](Archive): `WorldGenSpec-v1.html` (the v1 world generation spec, v1.26) and
  `WorldGenerationPipeline-v1.md` (the v1 pipeline doc). Kept for history; their live parts moved to the Engine spec,
  the register and the v2 pipeline doc.
- Stubs at the old paths `WorldGenV2Spec.html` and `WorldGenSpec.html` forward old links (`#s10-15` and the like) to
  the file that holds the anchor now.

New text never goes into the archive or a stub.

## Skills (recipes for agents)

| Skill | Load before |
|---|---|
| `pr-workflow` | committing, pushing, opening or updating a PR |
| `unity-cli` | driving an Editor from the shell: open, close, recompile, eval, Burst checks, `dotnet build` syntax check |
| `unity-tests` | running or judging Unity tests; which tests a PR needs, the daily run |
| `editor-queue-timing` | opening an Editor (lock lines, `editor_queue.py`) and any timing run |
| `playtest-screenshots` | Play mode from the shell, shots, moving the camera |
| `world-tour` | searching the whole generated world for faults, or saying how often something is in it |
| `new-voxel` | making, redrawing or reviewing a voxel and its tiles |
| `new-voxel-model` | giving a voxel a 3D shape (a JSON box model), or fixing bleeding, slits or flicker on one |
| `new-animation` | movement in the shaders without a change of voxels: wind, water, lava, light patterns; filming and measuring it |
| `new-particles` | small things that fly: crumbs, smoke, sparks, rain, falling leaves |
| `new-template` | making, reviewing or wiring a template (trees, bushes, reefs, icebergs) |
