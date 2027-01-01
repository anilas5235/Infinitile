# Chunk Pipeline (Overview)

```mermaid
flowchart LR
    A[Scheduler turn] --> B[Data Queue]
    B --> C[Generate Chunk Data
    World Gen]
    C --> D[Chunk Data Ready]
    D --> L[Light Job
    3 x 3 data ready]
    L --> E[Mesh Queue
    3 x 3 light ready]
    E --> G[Renderer GPU Build]

    X[SetVoxel Edit] --> Z[Incremental Light Update]
    X --> Y[Remesh Requested]
    Z --> Y
    Y --> E
```

The mesh stage builds nothing on the CPU: a dispatch claims partitions in the pool and asks the renderer for their
GPU builds (`MeshAndRenderPipeline.md`). No GameObject, collider or physics belongs to a chunk; the player collides with
the voxel data (`PlayerMovement.md`). An edit flags its partitions for remeshing directly,
and the light edit flags the partitions whose light it changed.

## Rings around the focus

`VoxelEngineScheduler` runs the stages round robin: data, light, mesh. Each stage needs the one
before it in the 3 x 3 neighbourhood of a chunk, so each stage reaches one ring less than the one before:

| Stage | Needs | Reaches (Chebyshev chunk distance) |
| --- | --- | --- |
| Data (`ChunkScheduler`) | nothing | `LoadDistance` = `DrawDistance + 3` |
| Light (`LightScheduler`) | 3 x 3 voxel data | `LoadDistance - 1` |
| Mesh (`PartitionBuilder` + GPU build) | 3 x 3 lit chunks | `DrawDistance` |

Strictly, `DrawDistance + 2` would be enough (light up to `DrawDistance + 1`, mesh up to `DrawDistance`); the extra
ring is slack, so lit neighbours are usually ready by the time a chunk enters the draw distance.

### Changing the draw distance at run time

Every distance above follows `ChunkSettings.ActiveDrawDistance`: the draw distance of the settings asset, unless an
override replaces it. The override is not serialized, so the asset keeps its value; the world clears it when it is
destroyed.

- **Before the world is built:** `VoxelWorld.RequestedDrawDistance` (static, 0 = the asset's) is the distance the
  next world is built with. The game sets it from the player's saved choice before the scene loads. Tests and the
  goal run set `AutomatedRun.Active`, and the world then ignores the request. Whatever is asked for, the world takes the
  largest distance up to it that the graphics card can hold, and logs a warning when it had to go lower.
- **While the world runs:** `VoxelWorld.ChangeDrawDistance(n)` (1 to 32) builds the world again in the running
  scene. It completes the running batches, evicts every chunk through the normal events, makes the chunk store,
  the chunk and partition pool and the schedulers anew, raises `DrawDistanceRebuilding`
  (the renderer makes its draw-distance-sized buffers anew, `MeshAndRenderPipeline.md`, version 1.10) and starts
  loading around the focus again; then `DrawDistanceChanged`. Edits stay ("Edited chunks stay" below), and the ground under
  the player is missing until the first chunks are built: the game holds the player meanwhile
  (`PlayerManager.HoldUntilGrounded`), unless that ground is too far below to be built. The same distance
  returns false and rebuilds nothing.
- **When it does not work.** `VoxelWorld.CanDrawAt` compares the interval store at a distance, the largest buffer, with the
  largest buffer the graphics card allows. A distance that does not fit returns false before anything is torn down. If the
  building fails for another reason, the world is torn down once more and built at the old distance; that is false too,
  and `DrawDistanceChanged` comes with the old distance, since the chunks are gone. The game saves the player's choice only
  after a true.

### When something fails

- **There is no world.** An error while the packages load, the world or its renderer is made, or both ways of a changed draw
  distance fail, goes to `WorldFailure`: the log gets the whole error, `Reason` its message. The importer (or
  `ChangeDrawDistance`) switches the world's object off, so nothing works on with half a world. The HUD shows a page over
  everything with the reason and Quit (`HudController.Status.cs`). The next start of the scene forgets it.
- **A chunk fails.** Its job gave no result, or handing its voxels or its light to the renderer threw. It leaves the store and is generated
  again a second later, three times in all, with one error in the log for the first failure and one when it is given up. Then
  `ChunkScheduler.GaveUp` keeps it out of the queue until the focus has been a load distance away. The count ends when the
  chunk's light has arrived. The chunks beside it get no light, and those two away no mesh.
- **A partition's build fails** (an error, or a failed read-back): the same three tries and two lines, in `VoxelWorldRenderer.BuildFailed`.
  Of partitions that are drawn together (`ChunkManager.SwapSides`) the second try is at once: the others are drawn without the
  failed one, and one looks through the world there until it comes.
- **A stage throws.** The error reaches Unity's log, and the next frame belongs to the stage after it.
- **The player waits.** After 4 s without ground the HUD says that the world is loading, or at once that the place could not
  be loaded (`VoxelWorld.CouldNotLoad`). A player who is not held reads that too when the chunk under its feet was given up
  (`VoxelWorld.IsLeftOut`), since it cannot move there.

## Scheduling

Each stage has a `JobStateHandler` with a priority queue (nearest to the focus first) and one batch in
flight (the mesh stage starts no job, so none of its batches is ever in flight). The scheduler gives one stage per frame a turn on the main thread, so a frame never pays for two stages:

- **A turn does everything the stage can do now** (`IPipelineStage.Update`): it collects the finished batch,
  refills the queue when it runs low (a scan of the stage's window, at the latest every fourth turn), and
  dispatches the next batch. The turn reports `StageTurn.Done` when it did main-thread work, `StageTurn.Cut` when
  the frame's budget ran out inside it, and `StageTurn.None` when the stage sleeps, its batch still runs or it may
  not dispatch. A stage with `None` costs no frame.
- **Work-conserving round robin** (`StageRing`). The scheduler starts with the stage after the one that worked
  last and takes the first stage that has work. With every stage busy each gets every third frame; a stage that
  is alone gets every frame.
- **Queues stay inside their windows.** The focus update removes the queued entries that left the stage's window
  before it re-sorts the rest, so no queue holds more than its window (mesh: the draw window, 25 × 25 chunks of 16
  partitions = 10 000 partitions at draw distance 12). A check every 0.5 s requests it when it finds the focus in
  another partition or facing another direction (the forward vector quantised to 45°). The update is six items of the frame's budget (Engine
  spec §16.16, DEC-116): prune and re-sort the data, light and mesh queues, the chunk store's eviction queue,
  the pool's chunk queue and its partition queue. The largest part of a sprint flight at draw 12 took 1.0–1.9 ms.
  The parts run at the start of the scheduler's frame, before any stage turn; while parts are left,
  no stage works, so no stage dispatches from a queue that still has the old order. A new request starts the
  parts again with the new focus. After a jump the evictions of the old place follow as further items (see "Lifetime
  rules"). When the world starts or is regenerated the update runs at once in one piece
  (`VoxelEngineScheduler.FocusUpdate`); `FocusInOneItem` makes every request do so, for measurements only.
- **The mesh stage waits for the renderer.** Every partition with voxels needs a GPU build. While more than twice
  the GPU build slots wait in the renderer (`PartitionBuilder.RendererBehind`), the mesh stage neither scans nor
  dispatches and passes the frame to the next stage. The partitions
  stay in the priority queue, which follows the focus, instead of piling up in the renderer's first-in-first-out
  list.
- **The mesh batch and the GPU build slots follow the draw distance.** `SchedulerSettings.MeshBatchSizeAt` and
  `BuildSlotsAt` scale the two asset values with the side of the draw window, up to 32 and 16; they are read once,
  when the world is built or its draw distance changes (`MeshAndRenderPipeline.md`, version 1.9). The data and light batch sizes are
  read once as well, with at least 1.
- **Jobs leave two processor threads free** (DEC-1131, AD-388). Unity has one worker per logical processor beside the
  main thread. A data and a light batch of 8 together kept all 15 workers of a 16-thread processor busy, and the main
  thread, the render thread and the graphics driver waited for a processor. `VoxelWorld` therefore lowers
  `JobsUtility.JobWorkerCount` by `SchedulerSettings.freeWorkerThreads` (shipped 2) when it starts, by at most a quarter
  of the workers (`JobWorkers.CountFor`: 15 → 13, 11 → 9, 7 → 6, 3 stay 3), and puts it back when it ends. The number
  holds for every job in the process. The batch sizes do not depend on it, and the benchmarks run on a single thread;
  measurements with a running world (goal run, render probe, PlayMode reports) do not compare with those made with all
  workers.
- **A partition without a voxel is not meshed.** `ChunkVoxelData.OccupiedPartitions` has one bit per partition of
  the chunk, set when generation or `SetVoxel` puts a voxel that is not air into it, and never cleared. The mesh
  stage takes a partition whose bit is clear from the queue and makes it active at once, without geometry
  (`PartitionBuilder.ApplyEmpty`): no GPU build. A dispatch makes at most four
  times the mesh batch size of such partitions active. `SetVoxel` sets the bit and flags the partition, so the first block placed
  in it meshes it like any other. Light changes and edits next to it do not flag it, because it has no face
  (`MeshAndRenderPipeline.md`, version 1.9).

### Main-thread budget per frame

The turn of a frame is bounded by time: `SchedulerSettings.mainThreadBudgetMs` (shipped 2 ms; 0 = no limit; read
once when the world is built), plus the spare time of a slow capped frame (`SchedulerSettings.cappedFrameSpareShare`)
and at most a share of a fast capped frame (`SchedulerSettings.fastCapBudgetShare`, see below).

- **A turn is made of items of work.** An item is: per chunk of a data batch, the wait for the jobs that read
  the chunk the full store evicts next (light job with its apply), that eviction, and adding
  the chunk with its upload to the renderer; the pool claim of one partition with voxels, the build request of a
  batch to the renderer, one partition without a voxel, one row of a queue scan, 32 entries the mesh dispatch takes from
  its queue (`MeshJobStateHandler.DefaultDequeueSlice`), the light of one chunk of a light batch, the start of a
  batch.
- **Under a budget a turn does not wait for a running job.** Before the data collect evicts a chunk that a
  running job still reads (the light job), the turn ends without an
  item and the stage looks again in the next frame (`ChunkScheduler.EvictionReadersRunning`). The stage keeps its place, so no
  other stage starts a job in between; the job finishes on the worker threads. Without a limit
  (`VoxelEngineScheduler.CompleteRunning`, tests) the collects wait as before.
- **`FrameBudget` is asked before every item.** The scheduler starts it once per frame. The first item of a
  frame always runs, so every frame makes progress; a later item runs only while time is left. It reads
  `Stopwatch.GetTimestamp` and allocates nothing.
- **A cut turn keeps its place.** The stage whose turn ran out of time is first in line in the next frame and
  continues where it stopped; the other stages wait until that turn is finished (`StageRing`). So a batch is
  applied completely and in order, and no stage sees a batch another stage has applied in part.
- **A started item is finished.** A frame can exceed the budget by one item. The largest item is
  the wait for the readers of a data eviction (its wait for the light job applies the rest
  of that job's batch). Until 2026-11-18 adding a whole data batch with its evictions was one item of 6 to 9 ms
  and a light batch was applied in one item (Engine spec §16.15). `ChunkScheduler.BatchAddInOneItem` and
  `LightScheduler.ApplyInOneItem` still switch those collects on, for measurements only.
- **The world can change between the frames of a cut turn** (focus update, an edit, an unload). A cut mesh
  dispatch checks the draw window again for its partitions without a voxel and drops the partitions that lost a
  chunk of their neighbourhood; a cut data collect checks again whether the store is
  still full before it evicts (an unload in between makes room, so it evicts nothing), and an edit reaches the
  chunks it already added while the chunks it did not add refuse it like any chunk that is not loaded. A mesh dispatch cut while it takes its partitions from the queue goes
  on filling the same batch in the next frame, with that frame's focus. A partition without a voxel that a cut
  mesh dispatch still holds and that got a block in the meantime is not made active empty: it is left to the next
  scan and meshed like any other flagged partition. A wake-up or a queue prune that arrives while a scan is cut
  makes the stage scan again instead of going to sleep after it.
- **Regenerating the world** (`VoxelWorld.Regenerate`) calls `CompleteRunning`, which completes and applies every
  running batch without the budget, a collect the budget cut included. Partitions a cut mesh dispatch still holds
  are dropped together with the old handlers.
- **Not part of the budget:** the renderer's GPU builds, which have their own slot count. The focus update is part
  of it since Engine spec §16.16 (see above).
- **A capped frame gives part of its spare time to the budget.** The budget is per frame, and a frame at 120
  frames per second is 8.33 ms; a frame cap with a longer period leaves that much more time in every frame. The
  budget of a capped frame is `mainThreadBudgetMs + cappedFrameSpareShare × (period − 8.33 ms)` (shipped share
  0.5): 6.17 ms under the 60 frames cap, 14.5 ms under 30, 2 ms under 120 or more and uncapped. With 0.5 about
  4 ms of a 60 frames frame stay free for the rest of the frame. While the budget is on and the share is above 0,
  `FrameCap` reads the cap in force every frame (vertical sync with the display's refresh rate wins over
  `Application.targetFrameRate`), so a cap changed at run time is followed from the next frame; vertical sync
  forced by the driver or by the Editor's game view is not seen and keeps the plain budget. The shipped game
  runs uncapped (vertical sync 0 in the one quality level, no target frame rate) unless the player picks a frame
  rate in the menu; only the PlayMode tests cap at 60. The share is read once when the world is built; 0 gives the
  plain budget in every frame.
- **A fast cap limits the budget.** A frame cap shorter than 8.33 ms leaves less time than the budget assumes, so
  there the budget is at most `fastCapBudgetShare × period` (shipped 0.3): 2 ms under 120 and 144 frames, 1.25 ms
  under 240, 1 ms under 300. The ceiling never raises the budget, and it does not apply uncapped (2 ms) or under a
  slower cap. With the two shares, the menu's frame rates give 6.17 ms (60), 3.39 ms (90), 2 ms (120), 1 ms (300)
  and 2 ms uncapped. 0 turns the ceiling off; it is read once when the world is built, like the other share.

The measured effect of the budget and of the share, and the frame-time goal, are recorded in the Engine
spec (`Docs/EngineSpec.html`, §E1.1).

### Tests

`FrameBudgetTests` (EditMode) holds the budget and the round robin with a counting clock, that a wake-up or
prune during a cut scan leads to another scan, the cap's period and the budget after the cap, including the
fast-cap ceiling and the shipped shares at the menu's frame rates. `DrawDistanceChangeTests` (PlayMode) holds that
`ChangeDrawDistance` builds the world again at the new size (load distance, interval store, build slots), keeps
the settings asset, rebuilds nothing for the same distance and gives the original sizes back.
`SchedulerBatchSizeTests` holds that a batch size of 0 in the settings does not stall the data or the light stage.

`PipelineThroughputTests` (PlayMode, capped at 60) holds:

- that the mesh batch and the build slots follow the draw distance (8 and 4 at draw distance 6, 16 and 8 at 12);
- the limit on the number of frames a fresh world may take, and that the columns near the focus are meshed
  before the rest of the window;
- that no partition without a voxel gets a GPU build;
- the queue limits in a flight and the meshed share of the draw window in a capped flight;
- the scheduler's share of a frame, twice: in an uncapped sprint flight p95 at most twice the budget (4 ms),
  which fails when the budget is lost; in the capped flight p95 at most the budget after the frame cap plus the
  budget (8.17 ms);
- that a world built under a tight budget is the same world.

`EmptyPartitionTests` covers a cut mesh dispatch, including a block placed in a partition it still holds, and a
cut dequeue loop: it loses no partition, builds none twice and takes an entry in every frame. It also holds that every
partition gets its build exactly once whatever the budget, with an edit between the claim and the request, and when
claims evict chunks of their own batch or beside it. `PartitionBuilderTests` holds the steps for one partition.
`DataCollectCutTests` cuts a data collect after every item: one chunk added per item while the store has room,
one eviction per chunk and no second one after a cut between eviction and add while it is full, no eviction
after an unload between two calls, an edit in an added chunk kept and one in a pending chunk refused, a cut
collect finished without a limit or disposed (the store and the scheduler release each chunk once), no item and
no eviction while a reader of the next eviction runs, and a light collect cut after every chunk (an edit in a
chunk the batch read applies the rest first).

### Measuring

- **Profiler markers** (`VoxelProfilerMarkers`, all named `Voxel.…`): `Voxel.Scheduler.{Data,Light,Mesh}`
  for the turn of each stage and `Voxel.Scheduler.{Collect,Scan,Dispatch}` for its three steps;
  `Voxel.Focus.Update` for the focus update and `Voxel.Focus.{Data,Light,Mesh,ChunkStore,Pool}` for its
  parts (in the attribution under the scheduler row "scheduler: stages + focus update (sum)"); `Voxel.MeshBuild.{Dequeue,Claim,Request}` for the parts of the
  mesh stage; `Voxel.DataGen.{EvictWait,Evict,Add}` for the
  items of the data collect; `Voxel.Wait.*` where the main thread waits for a
  job whose data is about to change.
- **The rig** (PlayMode test helpers): `PipelineProbe` samples per frame the queues, the stages' job states, the
  renderer's waiting builds, the scheduler's milliseconds, the cut frames, the effective budget, the largest item of
  work per frame with the stage it ran in (`FrameBudget.TimeItems`: the longest span between two asks of the
  budget, which the probe switches on; "largest scheduler item" in the log) and the dequeue
  counts (`MeshJobStateHandler.Dequeued`, with `TrackRequeues` for the entries a scan queues again);
  `FrameAttribution` splits each frame's time by marker; `FrameHierarchy` records the profiler hierarchy of the
  longest frames. A flight takes the focus out of the player and switches the player off, then flies the focus at
  y 245 with a pitch of 20° (`GoalRunRig.FlightHeight`, `FlightPitch`; y 200 until the v2 terrain, whose
  density ranges reach y 216 on the path, WorldGen v2 spec [§2.4](../../../Docs/WorldGenV2/design.html#s2-4)).
- **`PipelineMeasurementTests`** (PlayMode, explicit) prints the timings. It switches the game view's Gizmos off
  for the run and needs a focused Editor;
  an unfocused Editor reads slow.
- **The goal run in a player build** (`GoalRunner`, in `Scripts/Diagnostics`) runs the rig of the frame-time
  goal in a release player, outside the Editor. It starts only with the command-line flag `-goalrun`; without it
  nothing of it runs. The rig (`GoalRunRig`: flight height, pitch, speeds, phases) and the frame statistics
  (`FrameTimeStats`) are the ones the PlayMode tests use. Per draw distance (6, then 12) it loads a fresh world,
  stands 40 s, flies at 80 u/s for 30 s and stops until the world is built, then the same at 40 u/s; uncapped
  (vSync off, no target frame rate). It writes one text file per run: the machine, the window, the build
  (`build-info.txt`), whether the generated noise code or the interpreter ran, one table per draw distance in the column order of the probe's goal rows (p95, p99, max,
  frames over 8.33 ms and over 16.67 ms, world built after, meshed share near the focus and of the draw window),
  a verdict per phase (frames from 20 s after the world start are judged: p95 at most 8.33 ms) and the same rows
  as CSV. Frame times are the wall-clock time between frames. The scheduler's milliseconds per frame are not in
  it; the trace below has them.
- **The trace of the goal run** (`-goalrun-trace`, `FrameTrace`, AD-385) writes one CSV per draw distance next to the
  result, with a row per frame: its time, the time of each phase of Unity's player loop and of a few systems inside
  them (waiting for the last present, the physics step, the canvases, the renderers, the cameras' rendering, handing
  the frame over), the time and calls of every marker in `VoxelProfilerMarkers` (the parts of the focus update, the
  stages, evictions, job starts, uploads, page tables, culling), the builds started and finished, points copied, bytes
  uploaded, the scheduler's stage and queues, how many partitions the view comes to and how many came to them and left
  them since the row before (AD-402), the system's clock at the row's start (to lay a recording of Windows beside the
  rows), garbage collections, the GPU, main and render thread times, and when the
  GPU got its first work, the frame was presented and the GPU was done. The markers are `StageMarker`s: profiler
  markers that also add to the `StageClock` while a trace runs, because a release player records no profiler marker.
  Without a trace each costs one test of a static field. The rows go into arrays made before the run, and the file is
  written after the draw distance's last frame. A row runs from the start of the loop's Initialization phase to the
  next one, so a frame's time and its work stand in the same row. GPU and render thread times need a build with
  `-goalrunFrameTiming`; Unity hands them out some frames late, and they are matched to their row by their start.
  Unity stamps the start with the system's clock, while Mono's `Stopwatch` starts at 0 with the program, so the
  difference of the two clocks is measured and added (`SystemClockAhead`). A player with a window stamps a moment
  after the row's start and the Editor a moment before it; the CPU time, which follows the row's own time, tells which
  (`SitOneRowLate`). The result says how many rows have a CPU and a GPU time and warns below half. `python
  Docs/Tools/goal_trace.py <file>` compares the slow frames with the normal ones; it also warns when the timings are
  missing or fit a row up to eight away better.

- **The start of a world** (`WorldStartProbe` in `Assets/Scripts/Measuring`, DEC-1299) is timed in the same player:

  ```
  .\Infinitile.exe -startprobe <file> -screen-width 1920 -screen-height 1080 -screen-fullscreen 1
  ```

  It times the start with the program and then five more (`-startprobe-starts <n>`), each a fresh load of the game scene
  at the shipped draw distance, and quits. The file is a Markdown table with a row per start, in seconds since the scene
  was asked for: scene read, voxels registered, textures made, world stands (these four from `WorldStartTimes`), first frame
  over (until here the picture stands still), ground under the player there, player free, everything built. Beside them
  stands the longest frame between the first one and the free player, and below the table what one look at a column of the
  noise graph costs (`VoxelWorld.TrySampleColumn`), for the search of a start place (DEC-1285). The first row counts from
  the moment the scene woke up: Unity reads the first scene of a program, behind the splash screen, before any code runs, so
  "scene read" is not measured there and the start of the program is not in it. An error ends the player too, with exit
  code 1 and what was measured so far in the file. It is a timing.

#### Goal run on another machine

1. Build the player on the development machine: menu **Infinitile → Goal Run → Build Release Player (Mono)**
   (or IL2CPP; IL2CPP needs the Visual Studio C++ tools and a Windows SDK). The build lands in
   `Builds/Mono/` (or `Builds/IL2CPP/`) at the repository root, with `build-info.txt` naming the commit. The
   build is always x64, whatever architecture the Editor's build settings hold. A build leaves Unity's own
   changes in `ProjectSettings/` and `Assets/Settings/` (shader prefilter flags, preloaded assets); they are
   not part of a change.
2. Copy the whole folder `Builds/Mono/` to the other machine (any path; it needs write access next to the
   executable, otherwise the result goes to `%USERPROFILE%\AppData\LocalLow\anilas5235\Infinitile\`).
3. Close other programs, plug a laptop in, then start from a terminal in that folder:

   ```
   .\Infinitile.exe -goalrun -goalrun-label <machine-name>
   ```

   Do not touch mouse or keyboard and leave the window in front for the whole run (about 6 to 10 minutes; the
   file counts frames without focus). The player quits by itself when it is done. Optional: `-goalrun-draw 12`
   for one draw distance only, `-screen-width 1920 -screen-height 1080 -screen-fullscreen 1` for a fixed
   window, `-goalrun-timeout <minutes>` (default 30), `-goalrun-at <x>,<z>` to stand and start over another column
   than the spawn's (a landmark in view; compare such a run only with one of the same place),
   `-goalrun-free-workers <n>` for another number of free processor threads (0: as before DEC-1131; at most a quarter of the workers),
   `-goalrun-cull-unreachable on|off` to leave out or draw what no view can come to (AD-402), whatever the settings say, `-goalrun-trace` for a
   row per frame (above).
4. The result is `GoalRunResults/goal-run-<label>-<date>-<time>.txt` next to the executable. Send back that file
   and `Player.log` (`%USERPROFILE%\AppData\LocalLow\anilas5235\Infinitile\Player.log`).

## Light

- **Light job.** `LightJob` lights one chunk per index from the voxel data of its 3 x 3 neighbourhood
  over the box chunk +-14 (full height; a source 15 columns away contributes 0) and writes only that chunk's light,
  so no job writes another chunk's light.
  Sky columns are 15 without BFS; the BFS starts only at the frontier (under leaves and water, at overhangs and
  cliffs, at emitters). `ChunkManager.ApplyLight` sets `Chunk.LightReady`; `VoxelWorld.ChunkLightChanged` tells the
  renderer to upload the light.
- **Meshing waits for light.** `MeshJobStateHandler` only meshes a chunk whose 3 x 3 chunks are loaded and
  lit, because faces at chunk borders sample the neighbour's light.
- **The light job reads voxel data.** `ChunkManager.GetLightJobChunks` records the chunks the running batch
  reads. Before `SetVoxel` or `UnloadChunk` writes one of them, `ChunkManager.LightJobReading` makes the light
  scheduler complete *and apply* the batch. Applying only assigns light data, so it cannot re-enter an unload.
- **Edits.** `SetVoxel` raises `ChunkManager.VoxelsEdited`; `LightScheduler` runs `LightEditJob`
  synchronously (`Run()`) on the 3 x 3 chunks around the edited one (removal BFS, then re-propagation; box edits +-16, up to
  the light job's height limit). `SetVoxels` with at most `BulkEditLightThreshold` voxels, a falling plant for example, writes
  chunk by chunk: one event, one light edit and one voxel upload per edited chunk (AD-427). More go to the light job.
  Partitions whose light changed, or that touch a changed voxel, are flagged for remeshing. If one of the 3 x 3
  chunks is not lit yet, the lit ones are invalidated instead and re-lit by the light job.
- **Unloading invalidates neighbours.** A lit neighbour's light may hold edits of the unloaded chunk, which may come back
  without them (given up, DEC-1350), so `UnloadChunk` clears `LightReady` of the 8 neighbours. A chunk that was lit before
  (`Chunk.WasLit`) flags its and its neighbours' partitions for remeshing when it is lit again.

- **`VoxelsEdited` is for the light only.** `ChunkEdited` is the event for "this chunk differs from what the generator made":
  every kind of edit raises it, `WriteColumns` and big `SetVoxels` calls too, once per call and changed chunk, after the last write into it
  and before its upload, which can fail (AD-446). A long console fill makes many calls per frame: only note the position.

## Lifetime rules

- **The last look at a chunk** (AD-446). `ChunkManager.ChunkLeaving` is raised for every loaded chunk that goes, in `UnloadChunk`
  and for all chunks at once when the scene ends (`VoxelWorld.PrepareEnd`, before the registries go), while its data is there and
  nothing writes it. `VoxelWorld.ChunkLeaving` passes it on and
  says whether the chunk is given up (`ChunkScheduler.GaveUp`). A listener copies what it needs, and must not write voxels, load,
  or unload. If it throws, the error goes to the log and the chunk leaves all the same (AD-463): one unloaded only halfway would stop
  the loading for good.
- **Edited chunks stay** (`World/Saves/KeptChunks.cs`, AD-460…462). Every edited chunk and those up to 2 chunks round it are kept as
  long as the world lives. When one is unloaded, its voxel data is not freed: `KeptChunks.Leaving` takes it over, `PackChunkJob` packs it on
  a worker (`PackedChunk`: names instead of ids) and frees it. When the chunk is wanted again, `ChunkScheduler.Start` sees the copy and
  puts it into `UnpackChunksJob` instead of `DensityChunkJob`; the job waits for the packing by its dependency, and the copy goes once the chunk is in the
  store. So a kept chunk is in memory or has a copy, never both. `Regenerate` and a new draw distance unload everything the same way.
  Beyond `KeptChunks.ShippedMaxBytes` (256 MB) the oldest copies go: first of chunks nobody edited, then edited ones, with an error in the log
  and a line on the HUD (DEC-1350). After a rebuild all loaded chunks are copies at once, so until the world is loaded again it is twice as much.
- **In a saved world they are on the disk too** (`SavedChunks.cs`, `KeptChunks.Disk.cs`, AD-464…467). `KeptChunks` counts a version per chunk
  and knows which one the disk has: the same, then the chunk leaves without a copy and is read when it is wanted again. **A chunk the disk has is
  never generated:** `ChunkScheduler.MayLoad` keeps it out of the data stage while it is on its way, `WaitsForDisk` asks for it, and
  `TakeArrival` wakes the stage when it is there. `VoxelEngineScheduler.Idle` is false until then. A save copies one chunk per frame
  (`KeptChunks.StepSave`), a job packs it, and the one thread of `SavedChunks` deflates and writes. Only that thread touches the files and their
  tables; a `Snapshot` belongs to one thread at a time. Every way of changing a voxel has to raise `ChunkEdited`, or the change is not saved.
- **Eviction is by plain distance.** `ChunkManager` and `ChunkPool` reclaim the chunk or partition
  farthest from the focus. The view direction only orders work, never eviction.
- **After a jump the old place goes at once** (DEC-1220). The pool holds more than the draw window, so chunks stay
  active behind a flight and are there when the player turns. After a jump they would be pieces of the old place in the
  sky, for good wherever the window needs less than the whole pool: at draw distance 12 above block 416 or below block
  96, at 6 to 10 more often. A focus that moved more than `ChunkPool.MaxFlightChunks` (4) chunks between two checks has
  jumped. The scheduler then evicts every active chunk beyond the load distance, the farthest first, one item of the
  frame's budget each, right after the parts of the focus update. Without a jump that is one comparison per focus update.
- **A chunk the focus comes back to gets its colours again** (DEC-1221). A chunk that stays active behind a flight can
  lose its slot of the biome tint map to a chunk in front. `BiomeTintMap` remembers it, and the renderer writes it again,
  two per frame, once it is within the draw distance plus one.
- **Unloading raises the eviction event.** `ChunkManager.UnloadChunk` raises `OnChunkUnloaded`, which
  `VoxelWorld` forwards as `ChunkEvicted`, so the renderer releases the chunk's GPU buffer and render pages.
- **Chunk data is not written while a job reads it.** Before `SetVoxel` or `UnloadChunk` changes or disposes
  a chunk, `ChunkManager` makes the light scheduler complete the job that reads it.
- **Active means the geometry was requested.** `ChunkPool` holds one bit per partition and nothing else. A claimed
  partition keeps its remesh flag until its build is requested (`PartitionBuilder.Claim`, `Request`): a claim in a full
  pool can evict a chunk of the same batch or beside it, and a partition that then cannot be built stays active without
  geometry. The flag lets the next scan find it. The check and the request are in the same frame, so no eviction comes
  between them. The request consumes the flag, so an edit after it is built once more and one before it is in the build.
- **No `Allocator.Domain` memory inside a job.** Chunk voxel and light lists are created by the generation and
  light jobs on worker threads, so they use `ChunkLists.Allocator` (`Allocator.Persistent`). Domain memory
  allocated, grown or freed on a worker thread crashes the Editor at the next domain reload; the remaining
  `Allocator.Domain` allocations are made on the main thread.
