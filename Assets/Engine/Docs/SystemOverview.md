# Engine System Overview

This document is a quick orientation guide for future AI agents working on the voxel engine.
It summarizes the project structure, the main runtime systems, and the recommended order for reading and editing code.

## Read this first

This file is the high-level map of the codebase. For the runtime flow, read the pipeline docs in the order the
data flows:

1. [Chunk Pipeline](./ChunkPipeline.md): the rings around the focus, the scheduler and its frame budget, light,
   lifetimes and how the pipeline is measured.
2. [World Generation Pipeline](./WorldGenerationPipeline.md): the shipped v2 density generator, pass by pass, with
   the code locations and links into the WorldGen v2 spec.
3. [Mesh & Render Pipeline](./MeshAndRenderPipeline.md): start with its "Current state" section; the version
   entries below it are the history.
4. [Player Movement](./PlayerMovement.md): the player's body on the voxel data: walking, sneaking, swimming, flying.

The design and requirements live in the specs under `Docs/`: the WorldGen v2 spec in
[`Docs/WorldGenV2/`](../../../Docs/WorldGenV2/index.html) for the generator, `Docs/GameSpec.html` for the game,
[`Docs/EngineSpec.html`](../../../Docs/EngineSpec.html) for the engine rules and requirements R1–R8, PERF/CUL/LGT/ROT. The owner
decisions (DEC-xxx) are in [`Docs/Decisions.html`](../../../Docs/Decisions.html). The process recipes (tests, Editor, timing runs, PRs, voxels, templates) are the project skills in `.claude/skills/`.

## High-level architecture

The project is organized around a voxel world that is split into chunks and partitions.
The runtime flow is roughly:

1. **Generate.** A job per chunk computes terrain, caves, rock, surface and plants. A chunk depends only on the seed, its
   position and the settings, so neighbours fit together without reading each other.
2. **Light.** Once the 3 x 3 chunks around a chunk have their voxels, a job spreads sky and block light.
3. **Upload.** Voxels and light go to the GPU as compressed runs in one paged buffer (`ChunkIntervalStore`).
4. **Build.** A compute shader writes one point per visible face of a partition; partitions without voxels are skipped.
5. **Copy.** The points move into the pages of four global buffers: solid, transparent, foliage and leaves.
6. **Cull and draw.** The visible pages of each camera feed indirect draws, and the vertex shader expands each point into a quad.

An edit updates the light in place and sends the partitions it touches through steps 3 to 6 again.

The important idea is that the systems are decoupled:
- `VoxelWorld` owns world state and events.
- `VoxelEngineScheduler` coordinates work between the data, light, and mesh stages.
- `VoxelWorldRenderer` owns GPU-side render data and draw submission.
- `DataImporter` loads voxel definitions and builds registries used by both world generation and rendering.

## Folders of the repository

```
Assets/
├── Engine/             # The engine
│   ├── Docs/           # These documents
│   ├── Editor/         # Inspectors, world generation preview, performance suite, player builds
│   ├── Resources/      # Voxels, biomes, models, templates, noise graph, surface rules
│   ├── Scripts/        # The runtime code, folder by folder below
│   ├── Shaders/        # Compute and render shaders
│   └── Tests/          # EditMode, PlayMode and performance tests
├── EngineSettings/     # Settings assets: engine, world generation, biome set
├── Scenes/             # The game scene
├── Scripts/            # Game code outside the engine: player and UI
└── InputSystem_Actions.inputactions  # Input bindings
Docs/                   # Specifications, decisions, measurements, tools
```

## Main folders and responsibilities

### `World`
Core world state, chunk management, partition ownership, and world events.

Typical entry points:
- `VoxelWorld`
- `ChunkManager`
- `ChunkPool`
- `World/Collision` — the player's mover on the voxel data (`VoxelBoxMover`, `BodyWalk`; see `PlayerMovement.md`)

### `Controls`
Which key does what and the player's changes to it (`KeyTable`), and what to write on a key for the player's keyboard layout
(`KeyLabels`). The game puts the keys on the input actions (`KeyBindings` in
`Assets/Scripts/UI/Controls`).

### `Screens`
The game's window (`GameScreen`): mode, monitor and size as the player chose them (`ScreenChoice`), brought there step by step
(`ScreenSwitcher`) over the real window (`SystemScreen`) or, in the Editor and in tests, one that only remembers what it is
told (`PretendScreen`). The rules without a window are in `ScreenRules`; the size of the HUD is `HudScale`, the brightness
`PictureBrightness`. Decisions: AD-442…444 in `Docs/GameSpec.html`, GAME-45.

### `Jobs`
Async and scheduled work for generation, lighting, and meshing.

Important subareas:
- `Jobs/Core` — scheduler state machines and orchestration
- `Jobs/Chunk` — chunk data generation jobs
- `Jobs/Light` — initial light and edit light jobs (`LightJob`, `LightEditJob`, `LightScheduler`)
- `Jobs/Meshing` — claims partitions in the pool and requests their GPU builds (`PartitionBuilder`)

### `Render`
GPU-side rendering pipeline, render buffers, and partition-to-buffer copying.

Important entry points:
- `VoxelWorldRenderer`
- `RenderBufferManager`
- `RenderBuffer`
- `GpuCuller`
- `ChunkIntervalStore`
- `PointBuilderHandler`
- `CopyPointsHandler`
- `Render/Post` — the underwater fog and glass renderer features and post-process volume switching
  (`UnderwaterFogFeature`, `VoxelGlassFeature`, `PostProcessManager`, `VoxelPostProcessHandler`)
- Sky, light and water extras: `DayNightCycle`, `SkyPalette`, `VoxelClouds`, `VoxelCaustics`, `BiomeTintMap`
- Movement and particles: `VoxelWind`, `BreakCrumbs`, `ChimneySmoke`; `DetailLimits` holds how far such details reach
- `ViewWalk` — leaves out the partitions that no view can come to
  (see `MeshAndRenderPipeline.md`)

### `VoxelConfig`
Voxel definition assets, registries, voxel models, and editor tooling for authoring voxel content.

Important entry points:
- `DataImporter`
- `VoxelRegistry`
- `Voxel`
- `VoxelModel` (JSON box models in `Resources/VoxelDataPackages/<package>/Models`, baked into `QuadDef`s)
- `QuadRegistry`
- `VoxelPlant` (one asset per plant or loose piece in `<package>/Plants`: its voxels, what holds it, how it grows) and
  `VoxelPlantTable` (the same per voxel id; read on player and console edits only, see `PlantEdit`)

### `Data`
Chunk data containers shared by the jobs: `Chunk`, `ChunkVoxelData`, `ChunkLightData` (interval lists), and the packed light format (`VoxelLight`, `VoxelLightTable`).

### `Inventory`
`BlockInventory`: the player's blocks, 9 hotbar and 72 backpack slots of `BlockStack` (voxel id and a count, unlimited
in the creative mode), with swap, quick move, sort by kind, fill hotbar and a save by block name (`SaveData`, JSON), so
a save survives new voxels and changed ids. The game's `PlayerInventory` (`Assets/Scripts/Inventory`) holds and saves
it, the HUD shows it; the engine never reads it. A `Voxel`'s `category` (`VoxelCategory`) groups it in the
inventory's block list.

### `Settings`
Global engine and renderer settings used by scheduling, rendering, and pipeline configuration.

### `Utils`
Shared constants, math helpers, singleton/provider helpers, logging, and collections.

### `WorldGen`
The world generator, the density generator of the WorldGen v2 spec (settings: `WorldGenSettings.asset`); see
[`WorldGenerationPipeline.md`](./WorldGenerationPipeline.md) for the pass order. Its chunk job is
`Jobs/Chunk/DensityChunkJob.cs` (`DensityChunk.Run`).
- `WorldGen/Graph` — the noise graph: JSON form (`NoiseGraph`), `GraphCompiler`, interval rules, the Burst
  interpreter, the point program, `CompiledNoiseGraph`, and `ShippedNoiseGraphCode` (generated from
  `Resources/WorldGen/NoiseGraph.json` by the menu Infinitile → Generate Noise Graph Code)
- `WorldGen/Density` — the chunk passes: `DensityPasses` (2D outputs, 3D terrain), `BiomePasses`, the cave passes
  (`CavePass`, `CanyonPass`, `CaveCarverPass`, `SeaCavePass`, `WaterSkinPass`, `AquiferPass`, `FloorPoolPass`),
  `SurfacePass` (fill, fluids, snow and ice, surface rules), `FloraPass` with `FloraRing` and `FloraCarve`, and the
  locators and probes
- `WorldGen/Surface` — surface rule lists (`SurfaceRuleSet`, `Resources/WorldGen/SurfaceRules.json`), their
  compiler (`SurfaceRuleCompiler`) and leaf tests (`SurfaceRules`)
- `WorldGen/Biomes` — parameter boxes (`BiomeBox`), the compiled lookup (`BiomeLookup`), `BiomeLayout`, the layout
  validator, `BiomeMask`, `BiomeLocator`
- `WorldGen/Geology` — provinces and faults (`GeologyPass`, `GeologyLayer`), `FeatureList`, `Strata`, `Ponds`,
  `PetrifiedLogs`
- `WorldGen/Flora` — flora rules (`FloraRule`, `FloraConfigBuilder`) and template plants (`PlantTemplate`,
  `PlantTemplateLibrary`, `TemplateShape`; the JSON files are in
  `Resources/VoxelDataPackages/<package>/Templates/<Kind>/`)
- `WorldGen/Caves` — the carver shapes the density passes replay (`CanyonPath`, `CaveCarver`, `SeaCavePath`),
  `CaveConfig`
- `WorldGen/Noise`, `WorldGen/Blending` — seeded simplex noise; the DistanceBlend kernel
- `WorldGen/Settings` — `WorldGenSettings` (with `CaveSettings`, `StrataSettings`, the feature rows `FeatureType`), `BiomeSet`,
  the Burst mirror `WorldGenConfig`, canonical JSON
- The v1 height-field generator is gone (DEC-137, DEC-1243). Its history is in
  `Docs/Archive/WorldGenerationPipeline-v1.md`.

### `Commands`
The in-game console (`CommandConsole`, `CommandRegistry`, one `ConsoleCommand` per command: `teleport`, `setvoxel`,
`fill`, `locate`, `goto`, `template`, `regen`, `time`, player and mark commands). The HUD in `Assets/Scripts/UI` draws it.

### `Diagnostics`
Measurement support: `GoalRunner` and `GoalRunRig` (the goal run, see `ChunkPipeline.md`, "Measuring"),
`AutomatedRun`, `FrameTimeStats`, `PipelineStages`, `FrameTrace` (a row per frame of the goal run), `RenderProbe` with
`ProbePose` (what each layer costs at a place), `ReachCount` (see `MeshAndRenderPipeline.md`, 1.25 and 1.32) and
`WorldStartTimes` (when the parts of a world's start were done). A run that needs a fresh world loads the scene through
`World/GameScene`, by its name (DEC-1298).

### `Shots`
Screenshots from a JSON list of places (`ShotList`, `ShotRunner`), started by the console command `shots`.

### `ThirdParty`
The priority queue of the job state handlers (`JobStateHandler`).

### Game code outside the engine
`Assets/Scripts` (assembly `Game.Runtime`, DEC-1296): the player (`Player/`: controllers, `PlayerManager`, `VoxelEditor`),
what the player carries (`Inventory/`: `PlayerInventory` on the player, kept through an `IInventoryStorage`, today
`PlayerPrefs`, DEC-1297), the UI Toolkit HUD with the menu, the block list and the console (`UI/`), the saved worlds
(`Saves/`, below), and the start probe (`Measuring/`). It uses the engine's public API only; the test assemblies see the internals of both.

**Saved worlds** (AD-448, [game spec](../../../Docs/GameSpec.html) §3): `WorldSession.Current` is the world being played, its folder
and what it knows; null means nothing is read or written, as in tests, measuring runs and Play mode in the Editor. `WorldSaver`, an object of
the scene, wakes before `DataImporter`, asks for the world, puts the player back and saves. `SafeFile` is the one way to write such a file.
What was built is in `SavedChunks` (AD-464…467), which the session opens and the engine reads and writes; `WorldSaver` says when.

**Main menu** (`UI/Menu/`, GAME-12): the game starts in the scene `MainMenu`, which has no world (AD-473); `MenuScene.Load` leads back to it
from a world. `WorldList` reads every world on another thread and writes nothing, `WorldFolders` makes, renames and deletes them
(AD-471). `WorldOpener` holds and reads a world while the menu is still there, and only then the game scene takes it over, so what is wrong
with a world is said in the menu (AD-472); `WorldOpening` is the picture in between. The settings (`UI/Settings/SettingsPages`) are
a part of their own that the HUD and the main menu both show (AD-470). `MenuFocus` has the focus of both: its frame, scrolling after
it, and the rules where a key leads to.

## Core systems and what they do

### `VoxelWorld`
The central runtime world object.
It exposes events such as chunk changes, chunk data readiness, partition eviction, and partition build requests.
Most systems listen to these events instead of polling the world directly.

It is generated from its own `WorldDescription` (seed, name of the generator, settings; AD-447), not straight from the settings
asset: `VoxelWorld.Description` says what the running world is, `VoxelWorld.RequestedWorld` asks for another one before the scene
loads. `VoxelEngineProvider.ChunkDataScheduler` picks the generator by its name. For saving worlds it raises `ChunkEdited` and
`ChunkLeaving` (AD-446, [chunk pipeline](./ChunkPipeline.md)). `KeptChunks` keeps the edited chunks and those round them while the
world lives, also through `Regenerate` and a new draw distance; they are not on disk yet. `TryFindStart` gives the dry place a new
world starts at (`StartPlace`, AD-449): cheap looks into the noise graph, then one chunk generated on the spot and searched.

### `VoxelEngineScheduler`
Coordinates the major job pipelines as three stages:
- data generation
- light
- mesh building

Each frame gives one stage a turn (collect, scan, dispatch) through `StageRing`, bounded by a main-thread time
budget per frame (`FrameBudget`); see `ChunkPipeline.md`, "Scheduling". It also exposes queue counts and average
timings for diagnostics. Profiler markers and the PlayMode measurement rig are described in `ChunkPipeline.md`,
"Measuring".

### `ChunkScheduler`
Dispatches chunk data generation jobs.
It is used by the data job state handler.

### `LightScheduler`
Dispatches light jobs for chunks whose 3 x 3 neighbourhood has voxel data, applies the results to the chunks and
runs the incremental light update after each voxel edit (see `ChunkPipeline.md`).
It is used by the light job state handler.

### `PartitionBuilder`
Claims partitions in the pool and requests their GPU builds from the renderer. It makes partitions without a voxel active
without a build (`ApplyEmpty`) and reports when the renderer is behind (`RendererBehind`), so the mesh stage waits.
It is used by the mesh job state handler.

### `DataImporter`
Loads voxel data packages from `Resources/VoxelDataPackages`, registers voxel definitions, builds texture and quad registries, and exposes the resulting runtime render data.
This is the main setup point for voxel content.

### `VoxelRegistry`
Stores voxel render definitions, voxel IDs, texture arrays, quad arrays, and GPU buffers.
If you need voxel-to-render mapping or ID lookup, this is usually the place.
Turned voxels (logs on their side, an oven facing the player, an upper slab) are variant ids appended after all base voxels; `GetVariantTable()` gives `BaseOf`, `OrientationOf` and `VariantOf` for Burst code, and `VoxelPlacement` picks the variant for a click. Variant ids depend on the package, so resolve them at bake or test time and never store them (see `MeshAndRenderPipeline.md`, version 1.7).

### `VoxelWorldRenderer`
Owns the meshless GPU rendering path.
It manages render buffers for solid, transparent, foliage, and cut-out (leaf) data, copies point data into global buffers, and issues indirect draws.

### `RenderBufferManager`
Allocates and tracks global render buffers per material group.
It is responsible for page allocation, release, and buffer rebuilds.
Each `RenderBuffer` keeps a point count and a world-space AABB per page (`PageAllocator`, `PageBounds`).

### `GpuCuller`
GPU page culling (`PageCulling.compute`).
It keeps a `CameraCullState` per camera (frustum planes, visible page list and indirect args per render buffer), culls every buffer per camera and frame, and drives the optional shadow pass with light-extruded bounds.
`FrustumCulling` is the C# reference of the GPU test used by the tests.

### `ChunkIntervalStore`
One structured GPU buffer holding the compressed interval lists (voxel ids and light) of every loaded chunk, in pages of 512 elements handed out by `IntervalPages`. The renderer keeps an `IntervalRange` per
chunk list; the store grows (and copies on the GPU) only when the free pages run out.

### `PointBuilderHandler`
Builds point data for a partition from voxel data using compute shaders.
It uploads the page tables of the 3 × 3 chunks' lists, decompresses them from the interval store, runs the point
builder shader, and reads back point counts.

### `CopyPointsHandler`
Copies built point data into the target render buffers and prepares page metadata for shader consumption.

## Assemblies

- `Engine.Runtime` (`Assets/Engine/Engine.Runtime.asmdef`) — all runtime engine code under `Assets/Engine/Scripts`.
- `Engine.Editor` (`Assets/Engine/Editor/Engine.Editor.asmdef`) — editor tooling: custom inspectors
  (`VoxelConfig/`), the world generation preview, reports and the noise graph code generator
  (`WorldGen/`), the chunks of the performance suite (`Performance/`), and the player builds (`Build/`: `ReleaseBuild` for releases,
  `GoalRunPlayerBuild` for the goal run). All editor code lives in this folder; there are no `Editor` folders under
  `Scripts`.
- `Engine.Tests.EditMode`, `Engine.Tests.PlayMode`, `Engine.Tests.Performance` (`Assets/Engine/Tests/...`) — the
  test assemblies. Runtime internals they use are exposed with `InternalsVisibleTo` in `Scripts/AssemblyInfo.cs`.
- Which tests run when: every EditMode fixture names its area (`TestAreas`), tests of 5 s or more carry `[SlowTest]`, and
  PlayMode tests that need a window, measure time or run long are in `Window`, `Gate` and `Slow` (`PlayModeTestTiers`); these
  and the slow ones are explicit. The edge cases of the player's body (area `Body`) run only for changes that can move them. `Docs/Tools/select_tests.py` picks a pull request's tests from its changed files with the map
  `Docs/Tools/test_areas.json`, and runs everything once a day. `TestAreasTests` keeps areas and map complete. The rules and
  the commands are in the project skill `unity-tests`.
- The Performance assembly has three parts (DEC-1140, `PerfTiers`). A plain run times the everyday rows: the six
  chunk classes in every stage, the shipped point build and the micro benchmarks. `PerfDetail` holds the rows with a part
  switched off, single passes and single places; it runs on request, usually one test by name. `PerfFull` is the full
  suite, described below. The commands:

  ```
  unity cmd test run --mode editor --filter Engine.Tests.Performance --async-tests true --timeout 1800
  unity cmd test run --mode editor --filter <name of a PerfDetail row> --include-explicit true --async-tests true --timeout 1800
  unity cmd test run --mode editor --filter PerfFull --filter-type category --include-explicit true --async-tests true --timeout 3600
  ```

  Async runs report through `unity cmd test status`. Every run's
  results are in the project's own `Temp\TestResults.xml` (plus `Temp\PerformanceTestResults.json` when the run has
  performance samples), written by `WorktreeTestResults` in the EditMode test assembly; both are removed when a run
  starts. The performance package also writes a copy to
  `%USERPROFILE%\AppData\LocalLow\anilas5235\Infinitile\TestResults.xml`, but every worktree shares that folder, so
  with two Editors running tests the last run to finish wins there; read the `Temp` copy.

## The full performance suite

`FullPerfSuite` times every biome and every feature of the shipped world, one test per place: chunk job, light and
point build, each on one thread, and the points, pages and voxel runs the chunks make. Timings follow the project skill
`editor-queue-timing`: they need the owner's go and a focused Editor.

- **The rows** are in `PerfSamples` (`Editor/Performance/`). Every kind of content the shipped settings place is there
  as a row, as content that another row's chunks hold (`Carried`), or in `LeftOut` with a reason. `PerfSamplesTests` fails
  when a biome, a locate target, a template set or a cave counter has no entry. New content therefore needs one line there.
- **The chunks** are found by `PerfSampler`, always the same ones for the same generator, each checked for the row's
  content (`PerfFacts`): voxel names, plant templates, feature rows and the generator's work counters. A row whose content
  cannot be found fails. The Slow test `EveryRow_FindsItsContent` checks all rows without a timing.
- **The chunk list** of a run is `Logs/perf-suite/samples.json`. A run that finds a list at `Logs/perf-suite/pinned.json` times
  those chunks instead, so two versions are compared on the same places; it warns when they lost a row's content.
- **A whole run** is `Docs/Tools/perf_suite/run.sh`: two passes, each in a fresh Editor (DEC-1141), then one result file and
  one page from `Docs/Tools/perf_report.py`. In every pass a fresh player does the goal run and then the tour (`-perftour`,
  `PerfTour`, DEC-1144): it visits every place of the pass's chunk list and measures the frame times in one full turn, at a biome
  also from above and on a flight. `Docs/Performance/README.md` says how to start it and how to read the page.

## Important runtime entry points

If you are changing behavior, these are the places to inspect first:

- World startup and initialization:
  - `VoxelWorld`
  - `DataImporter`
  - `VoxelEngineScheduler`

- Chunk generation flow:
  - `ChunkScheduler`
  - `DataJobStateHandler`
  - `ChunkManager`

- Mesh generation flow:
  - `PartitionBuilder`
  - `MeshJobStateHandler`
  - `PartitionBuildRequest`

- Collision:
  - `CollisionShapes`
  - `VoxelBoxMover`

- Rendering flow:
  - `VoxelWorldRenderer`
  - `ChunkIntervalStore`
  - `PointBuilderHandler`
  - `CopyPointsHandler`
  - `RenderBufferManager`
  - `RenderBuffer`

- Voxel authoring / content setup:
  - `Voxel`
  - `VoxelModel`
  - `VoxelRegistry`

## Agent working rules

### Prefer the existing pipelines
Before changing code, read the relevant pipeline docs and follow the current architecture.
Do not introduce a new flow if an existing one already handles the task.

### Keep responsibilities separated
- World state should stay in world and component classes.
- Scheduling logic should stay in `Jobs/Core`.
- GPU render data should stay in `Render`.
- Content authoring data should stay in `VoxelConfig`.

### Respect event-driven flow
A lot of the codebase is driven by events such as chunk changes, chunk readiness, and partition requests.
When adding new behavior, hook into the existing events instead of polling where possible.

### Preserve GPU and job lifetimes
Many systems own native arrays, graphics buffers, or compute-shader resources.
When editing these systems, check disposal paths carefully.
Never allocate, grow or free `Allocator.Domain` memory inside a job: chunk lists that jobs create use
`ChunkLists.Allocator` (`Allocator.Persistent`), see `ChunkPipeline.md`, "Lifetime rules".

### Prefer minimal changes
The project already has a layered architecture.
When fixing or extending behavior, make the smallest change that fits the existing design.

## Quick mental model

Think of the project as three connected layers:

1. **World layer** — owns chunk data and requests work.
2. **Job layer** — turns requests into generated data, light, and build requests.
3. **Render layer** — turns partition output into GPU buffers and draws the final world.

If you keep that separation in mind, most changes become easier to place correctly.

## Useful files to open next

- `Assets/Engine/Scripts/World/VoxelWorld.cs`
- `Assets/Engine/Scripts/Render/VoxelWorldRenderer.cs`
- `Assets/Engine/Scripts/Jobs/Core/VoxelEngineScheduler.cs`
- `Assets/Engine/Scripts/VoxelConfig/DataImporter.cs`
- `Assets/Engine/Scripts/VoxelConfig/Registry/VoxelRegistry.cs`
- `Assets/Engine/Scripts/Settings/VoxelEngineSettings.cs`

## Notes for future agents

- Existing docs are intentionally pipeline-focused; keep new documentation consistent with that style.
- When adding new systems, document both the data flow and the ownership/lifetime of native resources.
- If a task touches rendering, check both the render pipeline docs and the `Render` folder code.
- If a task touches world generation or chunk lifecycle, check the scheduler and pipeline docs before editing.

