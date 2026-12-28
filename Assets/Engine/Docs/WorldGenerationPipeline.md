# World Generation Pipeline

How the shipped world generator runs today: the v2 density generator. This doc is the map from the code to the
WorldGen v2 spec ([`Docs/WorldGenV2/`](../../../Docs/WorldGenV2/index.html): design §1–§9, caves §10, flora and
tools §11–§15, plan and tests §16–§17, decisions and defaults §18–§22). The spec holds the design and the numbers;
the owner's decisions (DEC-xxx) are in [`Docs/Decisions.html`](../../../Docs/Decisions.html), the agent defaults
(AD-xxx) in spec §19. This doc only says what runs, in which order, and where it lives; every § below links into the
spec's part file. When the two
disagree, the code is right and the spec needs a fix.

The history of the old v1 height-field generator is archived in
[`Docs/Archive/WorldGenerationPipeline-v1.md`](../../../Docs/Archive/WorldGenerationPipeline-v1.md).

## At a glance

- **Which generator runs.** `WorldGenSettings.Generator` picks it (`WorldGenerator` in
  `Scripts/WorldGen/Settings/WorldGenEnums.cs`). The shipped asset `Assets/EngineSettings/WorldGenSettings.asset`
  sets `Generator: 1` = `Density` (DEC-167). The C# default is still `HeightField` (v1), so a settings object made
  in code or a test without the asset gets v1.
- **Who runs it.** `ChunkScheduler` (`Scripts/Jobs/Chunk/ChunkScheduler.cs`) schedules
  `DensityChunkJob<TPrograms>` (`Scripts/Jobs/Chunk/DensityChunkJob.cs`) for a batch of chunk positions, one
  chunk per `SlicedParallelFor` index. `DensityChunk.Run` in the same file is the whole pass order in one method:
  read it first.
- **The world.** A chunk is 32 × 512 × 32 voxels (`VoxelConstants.ChunkHeight` = 512, spec [§5.7](../../../Docs/WorldGenV2/design.html#s5-7)); the sea is at
  y 127 (`WaterLevel`). Everything a chunk needs from outside itself (biomes for the blend, the terrain under
  plants that reach in from neighbours, cave starts in other chunks) is recomputed from the same pure functions, so
  neighbouring chunks agree bit for bit without reading each other (spec W2-ARC-04).
- **The cost gate.** 10 ms per chunk on the benchmark fixture's mean (DEC-235, spec [§2.4](../../../Docs/WorldGenV2/design.html#s2-4), W2-PERF-01), measured
  with ABBA timing runs; see "Cost and how it is measured".

## Inputs

All inputs are data; nothing about the world's look is hard-coded in the passes.

| Input | Where | Read by |
|---|---|---|
| World settings: generator, blend, snow and ice, caves, aquifers, canyons, carver, ores, deep slate, veins, geodes, bedrock, strata, ponds, petrified logs, feature rows | `Assets/EngineSettings/WorldGenSettings.asset` (`WorldGenSettings`, `CaveSettings`, `StrataSettings`, the feature rows `FeatureType` in `Scripts/WorldGen/Settings/`) | `WorldGenSettings.ToConfig` → `WorldGenConfigBuilder` → the Burst mirror `WorldGenConfig` |
| Noise graph: every noise-derived value (climate, terrain shape, rivers, caves, aquifer, geology, rule noises) | `Assets/Engine/Resources/WorldGen/NoiseGraph.json` (`ShippedNoiseGraph`) | the graph compiler, then the generated code |
| Biomes: parameter boxes, blocks, flora rules, colours | `Assets/EngineSettings/BiomeSet_Default.asset` → `Resources/VoxelDataPackages/Standard/Bioms/*.asset` (`Biome`) | `BiomeLayout`, `FloraConfigBuilder` |
| Surface rule lists | `Assets/Engine/Resources/WorldGen/SurfaceRules.json` (`SurfaceRuleSet.Shipped`) | `SurfaceRuleCompiler` |
| Template plants (trees, bushes, boulders, logs, cacti) | `Resources/VoxelDataPackages/Standard/Templates/<Kind>/*.json` + `<Kind>.set.json` (`PlantTemplateLibrary`) | `TemplateShape`, via a biome flora rule's `TemplateSet` |
| Voxels and their plant ground class | `Resources/VoxelDataPackages/Standard/` (`DataImporter`, `VoxelRegistry`) | block ids for rules, ores, templates; `PlantGroundTable` |

The v1-only fields of `WorldGenSettings` (architecture, λ weights, height splines, `TerrainSplineSet_Default.asset`,
the v1 `Ores` list) stay in the asset until V7; the density generator ignores them. Its ores are
`CaveSettings.DensityOres`.

## Start-up: what is built once

`ChunkScheduler`'s constructor (density branch) does the managed work once per world, before the first chunk:

1. **Compile the graph** (`ShippedNoiseGraph.Compile` → `GraphCompiler`, spec [§3.4](../../../Docs/WorldGenV2/design.html#s3-4)) and bind its terrain outputs
   (`DensityTerrainGraph.TryCreate`). A graph error or a missing terrain output throws.
2. **Pick the programs.** `GraphEvaluator.HasGeneratedCode` checks that the generated struct `ShippedNoiseGraphCode`
   was made from this exact graph (code hash and table sizes). If yes the job runs
   `DensityChunkJob<ShippedNoiseGraphCode>`, else `DensityChunkJob<InterpretedPrograms>` (the Burst interpreter:
   the same bits, slower; spec [§3.7](../../../Docs/WorldGenV2/design.html#s3-7) measured +14 to +22 % on a terrain-plus-caves program
   against hand-written code). See "Noise graph".
3. **Validate the biome layout** (`BiomeLayoutValidator`, spec [§6.6](../../../Docs/WorldGenV2/design.html#s6-6)) and the blend's fit in the padding; errors throw.
4. **Bind the feature rows and strata rules** to the graph (`FeatureList.Bind`, `Strata.Bind`); errors throw.
5. **Compile the surface rules** for the layout's biomes (`SurfaceRuleCompiler.CompileShipped`, spec [§7](../../../Docs/WorldGenV2/design.html#s7)) and build
   the plant ground table from the voxel assets.

The result lives in `GeneratorConfig` / `WorldGenConfig` (native, `Allocator.Persistent`) and is read-only in the
jobs.

## The chunk job, in the order it runs

`DensityChunk.Run` runs these steps for one chunk on per-chunk scratch buffers (`DensityChunkBuffers`,
`Allocator.Temp`). The spec numbers the passes P1–P9 ([§2.2](../../../Docs/WorldGenV2/design.html#s2-2)); the code runs the terrain and the caves before the biomes.
They share only P1's lattice, so the order is free, and this one keeps the benchmark's terrain rows meaningful (the
comment on `Run`). The flowchart and the table follow the code.

```mermaid
flowchart LR
    A[P1 2D outputs<br>lattice ± 31] --> B[P1g geology<br>datum, features]
    B --> C[P4 terrain<br>3D density]
    C --> D[Caves, canyons,<br>carver, aquifer]
    D --> E[P2 biomes]
    E --> F[P3 blend]
    F --> G[P5 fill +<br>surface rules,<br>cut caves]
    G --> H[P6 deep rock,<br>strata, ores]
    H --> I[Ponds,<br>petrified logs]
    I --> J[P8 flora]
    J --> K[P7 bedrock]
    K --> L[P9 write runs<br>+ biome ids]
```

| # | Step | Code | Spec |
|---|---|---|---|
| 1 | **P1, 2D outputs**: the graph's 2D program on the padded corner lattice (stride 4, chunk ± 31: 25 × 25 corner columns), interpolated per column: climate (T, F, C, E, W), preliminary surface, factor, Δ window, river weight, rule noises, geology outputs | `DensityPasses.Columns` | [§2.2](../../../Docs/WorldGenV2/design.html#s2-2), [§3.6](../../../Docs/WorldGenV2/design.html#s3-6), [§4](../../../Docs/WorldGenV2/design.html#s4) |
| 2 | **P1g, geology facts**: province and its border weights, fault side, distance and region, fault throw; the strata datum; the feature list | `GeologyPass.Run`, `Strata.Datum`, `FeatureList.Run` | [§10.10](../../../Docs/WorldGenV2/caves.html#s10-10), [§10.11](../../../Docs/WorldGenV2/caves.html#s10-11) |
| 3 | **P4, 3D terrain density**: the corner program inside each corner column's y window, cells 4 × 8 × 4, trilinear interpolation, uniform-cell skipping; writes the solid flags and the heightmap | `DensityPasses.Terrain` | [§5.1](../../../Docs/WorldGenV2/design.html#s5-1)–[§5.6](../../../Docs/WorldGenV2/design.html#s5-6) |
| 4 | **Caves** (only with `Caves.Enabled`): noise caves (the graph's `cave_density` ≤ 0), canyons, the Minecraft-style cave carver, the sea-cave volume, the rock skin between carved air and water, sea caves flooded, the aquifer state of carved air with the seal, floor pools | `CavePass`, `CanyonPass`, `CaveCarverPass`, `SeaCavePass.Prepare`, `WaterSkinPass`, `SeaCavePass.Carve`, `AquiferPass`, `FloorPoolPass` | [§10.1](../../../Docs/WorldGenV2/caves.html#s10-1)–[§10.3](../../../Docs/WorldGenV2/caves.html#s10-3), [§10.8](../../../Docs/WorldGenV2/caves.html#s10-8), [§10.9](../../../Docs/WorldGenV2/caves.html#s10-9), [§10.13](../../../Docs/WorldGenV2/caves.html#s10-13), [§10.15](../../../Docs/WorldGenV2/caves.html#s10-15), [§10.17](../../../Docs/WorldGenV2/caves.html#s10-17) |
| 5 | **P2, biomes**: wetness test near sea level, box lookup per column with uniform 4 × 4 cells, dry-column rule; hard biome per column over the padded map | `BiomePasses.Biomes` | [§6](../../../Docs/WorldGenV2/design.html#s6) |
| 6 | **P3, blend**: per-column outputs, then DistanceBlend at stride 2 with the 4 largest weights and the border noise; skipped when the padded map holds one biome | `DensityPasses.ColumnOutputs`, `BiomePasses.Blend` | [§12](../../../Docs/WorldGenV2/flora-tools.html#s12) |
| 7 | **P5, fill and surface rules**: fluids and ice by the fluid rule, snow and the tree line, the rule lists top-down within the rule depth; then the caves are cut into the filled terrain (the cut after the rules) | `SurfacePass.Run` | [§7](../../../Docs/WorldGenV2/design.html#s7), [§8](../../../Docs/WorldGenV2/design.html#s8), [§9.1](../../../Docs/WorldGenV2/design.html#s9-1), [§10.16](../../../Docs/WorldGenV2/caves.html#s10-16) |
| 8 | **P6, deep rock and ores**: obsidian, deep slate | `ChunkJob.PlaceObsidian`, `ChunkJob.PlaceDeepSlate` | [§10.4](../../../Docs/WorldGenV2/caves.html#s10-4), [§10.6](../../../Docs/WorldGenV2/caves.html#s10-6) |
| 9 | **P6b, strata** over the rock hosts; the ore-free skin is saved | `Strata.Run`, `Strata.SaveOreFree` | [§10.10](../../../Docs/WorldGenV2/caves.html#s10-10) |
| 10 | **P6, veins and ores**: large veins, geodes, ore rules (each replaces only its host), then the ore-free skin is restored (DEC-367) | `ChunkJob.PlaceLargeVeins`, `PlaceGeodes`, `PlaceOres`, `Strata.RestoreOreFree` | [§10.6](../../../Docs/WorldGenV2/caves.html#s10-6) |
| 11 | **P6c / P6d**: ponds and salt pans, petrified logs | `Ponds.Run`, `PetrifiedLogs.Run` | [§10.10](../../../Docs/WorldGenV2/caves.html#s10-10) |
| 12 | **P8, flora**: single-block plants and multi-block template plants on the final ground, with the ring search for plants rooted in neighbour chunks | `FloraPass.Run` | [§11](../../../Docs/WorldGenV2/flora-tools.html#s11) |
| 13 | **P7, bottom layer** (bedrock at y 0–2) | `ChunkJob.ApplyBottomLayer` | [§10.7](../../../Docs/WorldGenV2/caves.html#s10-7) |
| 14 | **P9, write**: the voxel runs (`ChunkJob.WriteToChunkData`), the hard biome and the surface-source biome per column ([§6.8](../../../Docs/WorldGenV2/design.html#s6-8); the tint follows the material border, DEC-194) | `DensityChunkJob.Execute`, `DensityChunk.WriteBiomes` | [§2.2](../../../Docs/WorldGenV2/design.html#s2-2), [§6.8](../../../Docs/WorldGenV2/design.html#s6-8) |

Steps 8, 10 and 13 need caves on (the benchmark's `GameCaves.None` turns them off with the caves); the strata (9)
need the layout and the geology outputs; ponds and petrified logs need only the layout. `Run` returns `airFrom`, the layer from which the whole chunk is air
(DEC-232), raised over the flora; `WriteToChunkData` writes the layers above it as air runs without reading them.

`DensityProbeJob` runs the same `Run` up to a chosen pass (`DensityChunk.PassP1` … `PassFill`) and copies out the
intermediate buffers; the tests and benchmarks use it to look at or time one pass.

## The pieces

### Noise graph and generated code (spec [§3](../../../Docs/WorldGenV2/design.html#s3))

`Scripts/WorldGen/Graph/`. The graph is a JSON node list (`NoiseGraph`, `NoiseGraphJson`) with named outputs.
`GraphCompiler` resolves it (`GraphResolver`), folds constants, and emits the 2D (lattice) program, a corner
program per interpolated marker and the voxel program (spec [§3.4](../../../Docs/WorldGenV2/design.html#s3-4), W2-NG-09). The point program (`GraphPoints`)
runs the lattice program on any list of lattice columns, bit for bit as the chunk does; the datum, the feature
list, locate and the reports use it.
`GraphIntervals` runs a program on intervals; the terrain and cave passes use it to skip whole blocks that cannot
change sign. `GraphKernels` holds every operation's arithmetic once, so the interpreter, constant folding and
generated code give the same bits (`FloatMode.Strict`).

`ShippedNoiseGraphCode.cs` is generated C# of the shipped graph. After any change to `NoiseGraph.json` or to the
compiler, regenerate it with the menu **Infinitile → Generate Noise Graph Code** (`NoiseGraphCodeGenerator`).
`NoiseGraphCodeTests.ShippedCode_IsUpToDate` fails when it is stale; until it is regenerated the game
falls back to the slower interpreter (the hash no longer matches) and says so once in the log when a world starts (DEC-1240).

### 3D density (spec [§5](../../../Docs/WorldGenV2/design.html#s5))

`Scripts/WorldGen/Density/DensityPasses.cs` (`DensityLayout` holds every size: padding 32, lattice 25², biome span
96², flora ring 16). The terrain density is `preliminary_surface`, `factor` and a 3D noise term ([§5.1](../../../Docs/WorldGenV2/design.html#s5-1)). Each corner
column computes only inside its Δ window (Δup, Δdown); outside it the sign is known. Cells are 4 × 8 × 4; a cell
whose corners agree is filled without the voxel program ([§5.4](../../../Docs/WorldGenV2/design.html#s5-4)). The terrain pass writes `Solid` (1 terrain, 0 open)
and the heightmap; the cave passes later write 2 (carved air) and 3 (carved lava), the aquifer 4 (flooded) into the
same buffer (`DensityChunkBuffers`).

### Biomes and blend (spec [§6](../../../Docs/WorldGenV2/design.html#s6), [§12](../../../Docs/WorldGenV2/flora-tools.html#s12))

`Scripts/WorldGen/Biomes/`: `BiomeBox` (Minecraft-style parameter intervals), `BiomeLookup` (compiled grid,
one binary search per parameter), `BiomeLayout` / `BiomeLayoutData` (merged boxes, water mask, blocks per biome),
`BiomeMask` (256-bit biome sets), `BiomeLayoutValidator`. The passes are in `Scripts/WorldGen/Density/BiomePasses.cs`;
the kernel comes from `Scripts/WorldGen/Blending/`. The terrain never depends on the biomes, so a biome change
never moves the ground ([§2.1](../../../Docs/WorldGenV2/design.html#s2-1)). `BiomeLocator` and `BiomeColumnSampler` answer "where is biome X" and "what is at
(x, z)" without building chunks.

### Surface rules, snow, ice, fluids (spec [§7](../../../Docs/WorldGenV2/design.html#s7), [§8](../../../Docs/WorldGenV2/design.html#s8), [§9.1](../../../Docs/WorldGenV2/design.html#s9-1))

`Scripts/WorldGen/Surface/`: `SurfaceRuleSet` reads the JSON lists (conditions, actions), `SurfaceRuleCompiler`
merges them with the biome palette and compiles a decision graph per biome, `SurfaceRules` holds the leaf tests
(including the floor disks, `SurfaceDisks`). `SurfacePass` (in `Density/`) runs them per column from the top down
within the rule depth, after the fluid rule and the snow and ice of [§8](../../../Docs/WorldGenV2/design.html#s8) (`SurfacePass.ColumnClimate`). The caves are
cut after the rules ([§10.16](../../../Docs/WorldGenV2/caves.html#s10-16), DEC-454), so rules see uncut terrain and caves never leave a rule's block floating
over them.

### Caves, aquifer, entrances (spec [§10](../../../Docs/WorldGenV2/caves.html#s10))

`Scripts/WorldGen/Density/` holds the passes, `Scripts/WorldGen/Caves/` the shapes they replay: `CanyonPath`,
`CaveCarver` (Minecraft's carver rooms and tunnels, the entrances of [§10.15](../../../Docs/WorldGenV2/caves.html#s10-15)), `SeaCavePath`. The noise caves come
from the graph's `cave_density`; the canyon and carver passes replay every start within their reach, so a cave
from a neighbour chunk carves this chunk the same way. The carver's caves start only inside a cave system (the
graph's noise `cave_system`), and it keeps the top 12 blocks of flat columns and river beds, so caves open to the
surface on slopes only; the graph reads that slope from its input channel `surface_slope`, which P1 fills
([§10.19](../../../Docs/WorldGenV2/caves.html#s10-19-r2)). The aquifer decides what fills carved air (air, water or
lava) and seals it against terrain water with a lazy halo ([§10.8](../../../Docs/WorldGenV2/caves.html#s10-8), [§10.17](../../../Docs/WorldGenV2/caves.html#s10-17)). `CaveLocator` finds cave mouths for
`locate`. All switches are in `CaveSettings` (one header per feature in the Inspector).

### Geology, strata, ores (spec [§10.6](../../../Docs/WorldGenV2/caves.html#s10-6), [§10.10](../../../Docs/WorldGenV2/caves.html#s10-10), [§10.11](../../../Docs/WorldGenV2/caves.html#s10-11))

`Scripts/WorldGen/Geology/`: `GeologyPass` (P1g), `GeologyLayer` (the four provinces), `FeatureList` (salt domes,
plutons, dykes, sills, … as data rows), `Strata` (rock layers per column by y interval, the datum, the ore-free
skin), `Ponds`, `PetrifiedLogs`. The ore, deep-slate, vein and geode code is shared with v1 and lives in the
`ChunkJob` partial classes (`Scripts/Jobs/Chunk/ChunkGenerationCaves.cs`, `ChunkGenerationVeins.cs`); the density
generator calls it with its own rule list (`DensityOres`), ore regions and biome weights.

### Rivers (spec [§9.2](../../../Docs/WorldGenV2/design.html#s9-2))

Rivers are part of the graph: its river outputs fold the terrain into valleys and gorges (the PV fold), and the
river weight reaches the surface rules (`river_bed`, `frozen_river`) and the canyon pass (a canyon ends where it meets a river). There is
no separate river pass; `RiverReport` and `RiverTests` check them.

### Flora and template plants (spec [§11](../../../Docs/WorldGenV2/flora-tools.html#s11))

`Scripts/WorldGen/Density/FloraPass.cs`, with `FloraRing` (the uncut terrain around the chunk as its owners see
it) and `FloraCarve` (whether a neighbour chunk's caves carve a voxel). Every column of the chunk and of the ring
(16 around it) rolls its biome's flora rules; a multi-block plant rooted in the ring is placed only where its owner
chunk would place it, so plants cross chunk borders without seams ([§11.2](../../../Docs/WorldGenV2/flora-tools.html#s11-2)). Plants are placed last, on the final
ground. The ponds are cut after the ground the plants are decided on, so a multi-block plant whose ground the chunk's own pond or salt pan took is
left out, as long as it lies wholly inside the chunk ([§11.4](../../../Docs/WorldGenV2/flora-tools.html#s11-4)). The rules come from the biome assets (`FloraRule`, `FloraConfigBuilder`); a rule with a `TemplateSet`
places JSON template plants (`PlantTemplate`, `PlantTemplateLibrary`, Burst form `TemplateShape`): at most
17 × 17 columns (8 from the anchor) and 40 high, 8 orientations, palette swaps per rule ([§11.5](../../../Docs/WorldGenV2/flora-tools.html#s11-5)). The recipe for
new templates is the project skill `new-template`. The v1 parametric trees (`TreeShape`, species) are not used by
the density generator.

## Memory and lifetimes

- Per chunk: `DensityChunkBuffers.Allocate(…, Allocator.Temp)` once in `DensityChunk.Generate`, disposed there after
  `Run`; the voxel and
  biome arrays of the job are `Allocator.Temp` too. Nothing is allocated per column or cell (W2-ARC-03).
- `FloraRing` uses `Allocator.Persistent` and is disposed in the same call.
- Never allocate `Allocator.Domain` inside a job (DEC-103; see `ChunkPipeline.md`, "Lifetime rules").
- The scheduler owns the compiled graph and its config (with the surface rules and the plant ground table) and
  disposes both in `ChunkScheduler.Dispose`.
- Big report and sweep jobs run through `SlicedParallelFor`, so their `Allocator.Temp` memory is freed per slice.

## Cost and how it is measured

- **Gate:** 10 ms per chunk, the mean over the benchmark fixture's chunk classes with everything on (DEC-235,
  W2-PERF-01). No main-thread work per frame; the job runs under the scheduler's budget (W2-PERF-02,
  `ChunkPipeline.md`).
- **Fixture:** a frozen graph (`Assets/Engine/Tests/Fixtures/DensityFixture/NoiseGraph.json`, seed 1337) and fixed
  chunk lists per class (`Editor/WorldGen/DensityFixture.cs`), so tuning the shipped graph does not move the fixture's
  hashes and counters (spec [§17.5](../../../Docs/WorldGenV2/plan.html#s17-5)). The timing rows of the
  game's job use the chunk lists with the shipped graph: they follow the game, and tuning moves them. Only
  `BiomePassBenchmark` stays on the frozen graph.
- **Rows:** `Tests/Performance/DensityChunkBenchmark.cs`. The row for a change to the game's job is
  `DensityChunkJob_Run_Game_MsPerChunk`. On request (category `PerfDetail`, `--include-explicit true`):
  `DensityChunkJob_Run_Game_CaveParts_MsPerChunk` with `None` (no caves), `WithoutOres` and `All`, and the `*_Shipped_*` rows,
  which time single passes on the shipped graph. Every biome and feature has its row in `FullPerfSuite` (`SystemOverview.md`). Also `BiomePassBenchmark`, `NoiseGraphBenchmark`, `LightJobBenchmark`,
  and the `P6ProfileReport`.
- **Procedure:** ask the owner first (the Editor must be focused), one Editor, ABBA order against master, report
  p50 and p95 per class (project skill `editor-queue-timing`). Each phase's measured rows and the running budget are
  in spec [§2.4](../../../Docs/WorldGenV2/design.html#s2-4) and the phase rows of [§16](../../../Docs/WorldGenV2/plan.html#s16); every accepted cost increase is its own DEC.
- **Work counters:** every pass counts its work (`DensityWorkCounters`); EditMode tests assert them per class, so a
  change in the work shows without a timing run (W2-TST-05).

## Tests

All EditMode, in `Assets/Engine/Tests/EditMode/`; the slow and print-only ones are in the `Slow` and `Report`
categories (see `SystemOverview.md`, "Assemblies").

| Area | Tests |
|---|---|
| Graph | `NoiseGraphCompilerTests`, `NoiseGraphNodeTests`, `NoiseGraphEquivalenceTests`, `NoiseGraphCodeTests`, `GraphSlopeTests`, `NoiseTests`, `HashAndSimplexTests` |
| Terrain | `DensityTerrainTests` (voxel hash of the fixture chunks, W2-ID-05; work counters), `RiverTests` |
| Biomes | `BiomeLayoutTests`, `ShippedBiomeLayoutTests`, `BiomePassesTests`, `LocateSeveralTests` |
| Surface | `SurfaceRuleTests`, `DensityCutTests`, `DensityOceanTests`, `BottomLayerTests` |
| Caves | `DensityCaveTests`, `DensityAquiferTests`, `DensityWaterSkinTests`, `CanyonTests`, `CaveCarverTests`, `CaveLocatorTests` |
| Geology, ores | `GeologyLayerTests`, `FaultTests`, `FeatureListTests`, `StrataTests`, `OreRegionTests` |
| Flora | `DensityFloraTests`, `DensityTemplateFloraTests`, `PlantTemplateTests`, `FloraDensityFactorTests` |
| Reports (explicit) | `WorldReportTests`, `DensityLookReportTests`, `DensityCaveReportTests`, `DensityFloraReportTests`, `DensityHallSpotsReportTests`, `DensityTunnelOptionsReportTests` |
| v1 | `V1BurstEntryPointTests` only (a Burst error in a v1 entry point turns Burst off for every job) |

## Tools

- **Preview window** (menu Infinitile, World Generation Preview; `Editor/WorldGen/WorldGenerationPreviewWindow*.cs`):
  the tab Graph outputs (validator messages, program sizes, work counters, every output, the density cross-section)
  and the tab Layout with the biome boxes (spec [§13.1](../../../Docs/WorldGenV2/flora-tools.html#s13-1), [§13.2](../../../Docs/WorldGenV2/flora-tools.html#s13-2)).
  An edited setting redraws the views by itself, Rebuild does it by hand. Its Gallery panel and `TreeGallery` serve the v1 trees.
- **Reports** (`Editor/WorldGen/`): `BiomeWorldReport`, `BiomeSweep`, `RiverReport`, `SnowReport`, `StrataReport`,
  `GeologyReport`, `FeatureReport`, run through the report tests (spec [§13.3](../../../Docs/WorldGenV2/flora-tools.html#s13-3), [§13.4](../../../Docs/WorldGenV2/flora-tools.html#s13-4)).
- **Templates:** `TemplateCandidates` (template files from the v1 parametric trees) and the scripts in
  `Docs/Tools` (`new-template` skill).
- **In game:** the console's `locate` / `goto` (biome, river, frozen river, cave mouth, highest peak; spec [§13.6](../../../Docs/WorldGenV2/flora-tools.html#s13-6))
  and `template` (place a template, lay out a garden, save a plant as a template), in `Scripts/Commands/`; see the
  `playtest-screenshots` skill.

## The v1 code still in the tree

The v1 height-field generator still compiles and runs when `Generator == HeightField`: `ChunkJob` (and its
`ChunkGeneration*.cs` partials), `WorldGen/Core` (`WorldSampler`), `WorldGen/Classify`, `WorldGen/Height`, most of
`WorldGen/Caves` (`Caverns`, `Worms`, `LavaPockets`, `CaveColumns`) and `TreeShape`. It stays until the switch
phase V7, which deletes it (DEC-137: delete with v1; spec [§16](../../../Docs/WorldGenV2/plan.html#s16) V7). Parts the density generator reuses stay:
`WriteToChunkData`, the ore / vein / geode / deep-slate / bottom-layer code, `WorldGen/Noise`, `WorldGen/Blending`,
`Hash` and `HashSalts`. Do not extend v1 code; put new generation work in the density passes.

## Where to change what

| To change | Edit | Then |
|---|---|---|
| Terrain shape, climate, rivers, cave noise | `Resources/WorldGen/NoiseGraph.json` | regenerate the graph code; check the reports and the look |
| Which biome sits where | the biome assets' boxes | `ShippedBiomeLayoutTests`, the layout tab |
| Surface blocks, snow, beaches | `Resources/WorldGen/SurfaceRules.json`, biome blocks | `SurfaceRuleTests` |
| Cave features, ores, strata | `WorldGenSettings.asset` (Caves, Strata, Features) | the cave or strata report |
| Plants | biome flora rules; template files | `new-template` skill |
| A pass's code | its file in `Scripts/WorldGen/Density/` or `Geology/` | the pass's tests, the work counters, a timing run after the owner's go |
