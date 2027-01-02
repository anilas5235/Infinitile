# Mesh & Render Pipeline (Overview)

This doc is a version log: each "Version" entry below records one change as it was built and is left as written.
Read this section first; it says what runs today and which entries describe it.

## Current state

The world is drawn without meshes, and nothing is built on the CPU for physics (1.33). A voxel reaches the screen like this:

1. **Chunk data on the GPU.** The voxel and light interval lists of every loaded chunk live in one paged buffer,
   the `ChunkIntervalStore` (Version 1.5).
2. **Partition build.** When the scheduler's mesh step takes a partition (32 × 32 × 32 voxels, 16 per chunk), it
   requests the GPU build; partitions without voxels are not built (Versions 1.8, 1.9). Partitions that an edit at their
   common border changed are built and drawn together (1.36). `PointBuilderHandler` decompresses only the box that the point builder
   reads from the 3 × 3 chunks' lists (`BuildPrepBox`, Version 1.6), and `PointBuilder.compute` writes a 28-byte
   point per visible face or model quad into a build slot. Turned voxels are ids of their own (1.7), shapes are JSON
   box models baked into the quad table (1.15), small plants get a random offset (1.14), points under water carry
   the caustics flag (1.17).
3. **Render buffers.** `CopyPoints.compute` copies the points into pages of four global `RenderBuffer`s (solid,
   transparent, foliage, cut-out), each with a point count and a world-space box per page (`RenderBufferManager`,
   Versions 1.2, 1.3, 1.24). The solid points are grouped by face direction on the way, and each solid page carries
   a mask of the directions it holds (1.26). The leaves are sorted too, the faces between two leaf blocks last (1.43).
4. **Cull and draw.** `GpuCuller` culls the pages per camera on the GPU (`PageCulling.compute`) and fills the
   indirect arguments (1.3); a solid page whose directions all face away from the camera is skipped (1.26), and a page with
   nothing but faces between leaf blocks where leaves are far (1.43). Partitions no view can come to can be left out too (1.35, on as shipped). Each
   layer is drawn with indexed indirect draws, one per material, through one shared quad index buffer, and the vertex
   shader pulls each point and expands it into its quad, once per corner (1.2, 1.25); it also sways plants and leaves in the wind (1.37, 1.40). From some distance on
   things stand still or are drawn more simply (`DetailLimits`, 1.41). The bounds Unity gets for these draws
   lie round the camera, so blocks are drawn at any distance from the origin. Materials and passes per layer:
   solid, liquids, glass (1.11, 1.12); the cut-out leaves have a layer of their own (1.24).
5. **Shading.** Propagated block and sky light with smooth corners over the day and night (1.4), face shade (1.11),
   biome tints of water, grass, plants and litter (1.12, 1.13), the sky with sun, moon, stars and clouds (1.16; the
   clouds right after the skybox, writing depth, 1.22, 1.29, heap clouds with domes and a veil, 1.30, ended at the terrain, 1.31), caustics on shallow floors (1.17); underwater fog and glass in
   `Render/Post`. Seen from inside a clear liquid (water), the surface is Snell's window, as opaque as from above,
   running into a mirror that closes with distance and angle; lava shows only its hot fog (1.22), and the fog pass takes light out per block of water and per
   channel (1.21), adds a vignette and a wobble; seen from above, the surface hides what the fog would, and water tops
   carry anti-tiling and shading waves (1.19). In a biome with an air fog (the cloud forest) a mist lies over the
   world, the low sky and the clouds before the horizon fog (1.23). The player targets voxels with a voxel ray against each voxel's drawn
   box, plants and corals included, and the hit box gets a thin outline (1.20); stairs are picked and outlined at
   their parts, tall grass at its upper half too, and the outline is widened on screen (1.27).
   Blocks the player breaks throw crumbs: one instanced draw while any fly (1.38). The deep sea's chimneys smoke: one
   instanced draw while one is near (1.39).
   For looking at the engine, `borders chunks` and `borders partitions` in the console draw their borders round the camera as
   lines (`WorldBorders`, one draw; off, it holds nothing): 4 chunks or 2 partitions to each side, or as many as a number behind says.
   `detail` shows and sets the distances of 1.41, `detail mark on` colours what lies beyond them.
6. **Sizes.** Build slots, pool, interval store and render buffers are sized from the draw distance and rebuilt
   when it changes at run time; `VoxelWorldRenderer.GpuMemory` reports the engine's GPU memory (1.9, 1.10).

### Drawing order

The voxel draws have bounds round the camera, so URP's sorting by distance says nothing about them: it takes them for the
nearest of their queue and draws them last in it. What has to lie over a liquid needs a later queue. The order, for every
new thing that is drawn:

| Step | What | Where it is set |
| --- | --- | --- |
| Geometry | solid voxels, opaque things such as block crumbs | queue 2000 |
| AlphaTest | plants, leaves, the chimneys' smoke (cut out, it writes depth) | queue 2450 |
| after the skybox | clouds (they write depth where they are opaque enough), then glass | `VoxelGlassFeature` |
| before the transparents | the liquids' depth: whatever lies behind a liquid's surface fails the depth test from here on | `VoxelGlassFeature` |
| Transparent | liquids | queue 3000 |
| Transparent+1 | the outline of the targeted voxel; the borders of chunks and partitions (console `borders`) | queue 3001, `TargetOutline.shader`, `WorldBorders.shader` |
| Transparent+2 | blended particles, over water and outline | queue 3002, nothing yet |
| after the transparents | the glass in front of a liquid, once more | `VoxelGlassFeature` |

The CPU side (the queues, the scheduler's pacing, the light jobs) is in
[`ChunkPipeline.md`](./ChunkPipeline.md).

**How to read the versions.** Versions 1.0–1.2 are superseded history: the pipelines they describe were replaced
as a whole (each carries a note). From Version 1.3 on, each entry adds to the state before it or replaces a part of
it, and says so; an earlier entry is not edited when a later one replaces part of it, so names and numbers in it can
be out of date (for example the 8 partitions and 256-voxel height of the chunks before the 512-high world).

# Version 1.0 (Chunks)

> **Superseded history.** A Unity mesh per chunk with a ShaderGraph material; replaced by the partitions of
> Version 1.1 and the meshless draw of Version 1.2. See "Current state" for today.

## Mesh Pipeline

```mermaid
flowchart LR
    D[Request Chunk] --> E[Mesh Queue]
    E --> F[Build Chunk Render 
    & Collider Mesh
CPU Job]
F --> G[Render Mesh Applied]
G --> H[Bake Collider Queue]
H --> I[Bake Collider
CPU Job]
I --> J[Collider Applied]
```

### Description

In version 1.0, the mesh pipeline is built around whole chunks.
Each chunk generates its own render mesh and collider mesh on the CPU, and the pipeline applies them in sequence.

Advantages:

- Very simple data flow and easy to reason about.
- Low draw call count because each chunk uses a single render mesh.

Trade-offs:

- Any small change can force a full chunk rebuild.
- Updates become slower and less responsive as the world grows.

## Render Pipeline (Texture Array, ShaderGraph)

```mermaid
flowchart LR
subgraph CPU["CPU (one-time setup)"]
    direction LR
    A[Voxel Registry 
    Data] --> B[Build Texture2D
    Array]
    B --> C[Bind Array +
    Material Properties]
end

subgraph GPU
    direction LR
    T[Vertex] --> U[Extract Texture
    Index & Sample
    Texture Array]
    U --> V[Apply AO
    ...]
    V --> W[Output Color]
end
```

### Description

In version 1.0, rendering uses classic mesh rendering per chunk with a Texture2D Array bound to a ShaderGraph material.
Each voxel face stores texture indices, and the shader samples the correct layer from the texture array.

Advantages:

- Simple authoring workflow in ShaderGraph.
- Good visual flexibility without changing mesh topology.

Trade-offs:

- Rendering is still tied to fully built meshes.

# Version 1.1 (Partitions)

> **Superseded history.** Point meshes per partition with vertex pulling; replaced by the compute-shader build and
> meshless draw of Version 1.2. See "Current state" for today.
## Mesh Pipeline
```mermaid
flowchart LR
    D[Request Partition] --> E[Mesh Queue]
    E --> F[Build Partition Render 
    & Collider Mesh
CPU Job]
F --> G[Render Mesh Applied]
G --> H[Bake Collider Queue]
H --> I[Bake Collider
CPU Job]
I --> J[Collider Applied]
```

### Description

In version 1.1, the pipeline switches from chunks to partitions.
This solves the main v1.0 problem: small edits no longer force a full chunk rebuild, because only the affected
partitions need new mesh data.

Advantages:

- Faster and more responsive updates after edits.
- Less CPU work per change because only local partitions are rebuilt.

Trade-offs:

- Each partition adds render overhead and more draw calls.
- Many visible partitions can quickly become expensive, especially with multiple materials.

## Render Pipeline (Vertex Pulling, Point Mesh)

```mermaid
flowchart LR
subgraph CPU["CPU (one-time setup)"]
    direction LR
    A[Voxel Registry 
    Data] --> B[Build Texture2D
    Array]
    B --> C[Bind Array +
    Material Properties]

    A --> D[Build Quad
    Buffer]
    D --> E[Bind Buffer +
    Material Properties]
end

subgraph GPU
    direction LR
    L[Point] --> M[Extract Quad
    Index & Sample
    Quad Buffer]
    M --> O[Expand to Quads
    Geometry Shader]
    O --> U[Extract Texture
    Index & Sample
    Texture Array]
    U --> V[Apply AO
    & Lighting
    ...]
    V --> W[Output Color]
end
```

### Description

In version 1.1, rendering shifts toward vertex pulling, where shaders fetch packed vertex data from buffers instead of
relying only on classic mesh attributes.
The geometry stage expands primitives for rendering and keeps CPU-side mesh binding lighter.

Advantages:

- Lower CPU mesh management overhead compared to fully traditional mesh binding.
- Smaller Meshes
- Better control over data layout in GPU buffers.

Trade-offs:

- Geometry stage overhead can limit scalability.
- Geometry Stage is not supported on all platforms.
- Draw call pressure remains high with many visible partitions. (Fixed by Unity's SRP batcher)

# Version 1.2 (Compute Shaders)

> **Superseded history.** The idea still stands (points built by compute shaders into global buffers, drawn
> without meshes by vertex pulling), but the culling, the chunk data upload and the buffer handling described
> here were replaced from Version 1.3 on. See "Current state" for today.
## Mesh Pipeline
```mermaid
flowchart LR
subgraph CPU["CPU"]
    direction LR
    D[Request Partition] --> E[Mesh Queue]
    E --> F[Build Collider Mesh 
    CPU Job]
    F --> H[Bake Collider Queue]
    H --> I[Bake Collider
    CPU Job]
    I --> J[Collider Applied]

    K[Reserve Global Buffer Space]
    B[Compute Shader Queue]
end

subgraph GPU
    direction LR
    E --> B
    B --> C[Build Vertex Buffer]
    C --> K
    K --> L[Copy Vertex to Global
    & ReBuild Indices]
end   
```

### Description

In version 1.2, compute shaders take over the render-data generation path.
This solves the main v1.1 problem: the partition approach still caused too many draw calls and too much CPU-side mesh
overhead, so the pipeline moves the heavy work to the GPU and global buffers.

Advantages:

- Much lower CPU cost for generating render data.
- Better scalability when many partitions are visible at once.
- Fewer draw calls thanks to global buffers and indirect-style rendering.

Trade-offs:

- More complex shader, buffer, and synchronization logic.
- Debugging becomes harder than with a classic mesh pipeline.

## Render Pipeline (Meshless Draw, Global Buffers, Index Vertex Pulling)

```mermaid
flowchart LR
subgraph CPU["CPU"]
    direction LR
    
    A[Voxel Registry 
    Data] --> B[Build Texture2D
    Array]
    B --> C[Bind Array +
    Material Properties]

    A --> D[Build Quad
    Buffer]
    D --> E[Bind Buffer +
    Material Properties]

    A --> F[Build Shape
    Buffer]
    F --> G[Bind Buffer +
    Material Properties]

    H[VoxelWorldRenderer] --> I[Prepares & administers
    Global Buffers]
    I --> J[Issue Indirect Draw
    - every frame]
end

subgraph GPU
    direction LR
    K[IndexID
    6 per Point
    -Vertex Pulling] --> L[Get Point 
    from Buffer over
    IndexBuffer]
    L --> M[Extract Quad
    Index & Sample
    Quad Buffer]
    M --> O[Pick correct Vertex
    from Quad Data]
    O --> U[Extract Texture
    Index & Sample
    Texture Array]
    U --> V[Apply AO
    & Lighting
    ...]
    V --> W[Output Color]
end
```

### Description

In version 1.2, rendering becomes fully meshless and GPU-driven.
Instead of building and binding traditional meshes per partition, compute shaders process voxel data directly and build
compact vertex/index buffers in global GPU memory.
The render pipeline then issues a single indirect draw call, with shaders performing vertex pulling to fetch and expand
quad data for rasterization.

Advantages:

- Strong reduction of CPU render setup work—no mesh binding overhead per partition.
- Much better scaling for large numbers of visible partitions through global buffer management.
- Lower draw call overhead through batched indirect rendering instead of per-partition draws.
- Unified GPU-driven path simplifies CPU-side rendering logic.
- No Geometry Shader needed.

Trade-offs:

- Higher implementation complexity (compute pipeline, buffer synchronization, indirect args management).
- Harder debugging and profiling compared to traditional mesh-based rendering.
- Requires support for compute shaders and indirect rendering on target platforms.

# Version 1.3 (GPU Page Culling)

## Render Pipeline (Per-Camera Frustum Culling of Pages)

```mermaid
flowchart LR
subgraph CPU["CPU (VoxelWorldRenderer, per camera that renders)"]
    direction LR
    A[Partition allocated
    in RenderBuffer] --> B[PageAllocator stores
    count + AABB per page]
    B --> C[RebuildBuffers uploads
    _CountsPerPage + _PageBounds
    when dirty]
    D[beginCameraRendering] --> E[GpuCuller.BeginCamera
    frustum planes per camera]
    E --> F[Per RenderBuffer:
    Cull + DrawProceduralIndirect
    main list, ShadowCastingMode.Off]
    F --> G[Shadows on: second Cull with
    extruded AABB + ShadowsOnly draw]
end

subgraph GPU
    direction LR
    H[CullPages kernel
    1 thread per page] --> I[Skip pages with
    0 points]
    I --> J[AABB vs 6 planes
    optional light extrusion
    or _CullingEnabled = 0]
    J --> K[Append page index
    to _VisiblePages]
    K --> L[CopyCount into
    args 4]
    L --> M[WriteArgs kernel
    vertex count = pages x 256 x 6]
    M --> N[Vertex shader pulls
    page = _VisiblePages slot / 256
    degenerate triangle past count]
end
```

### Description

Version 1.3 replaces the old `Culling.compute` / `ReBuildBuffers.compute` pair (one index per point, rebuilt on
every page change) with per-page frustum culling that runs once per camera and frame.

- **Page bounds.** `PageAllocator` keeps, next to the point count, the world-space AABB of the partition
  that owns each page (`PageBounds`, 24 bytes). `RenderBuffer.RebuildBuffers` uploads both arrays only when a page
  was allocated or released.
- **Cull kernel.** `PageCulling.compute` tests every page with points against the six camera planes
  (positive-vertex test, conservative at edges) and appends the surviving page indices to an append buffer. The
  counter is copied into slot 4 of the indirect args and a one-thread kernel writes the vertex count, so the CPU
  never reads anything back for the draw.
- **Vertex pulling.** The vertex shader maps `vertexID / 6` to a slot, the slot to a page through
  `_VisiblePages`, and emits a degenerate triangle for slots past the page's point count. Visible pages are drawn
  densely, empty slots cost nothing on the raster side.
- **Per-camera state.** `GpuCuller` owns a `CameraCullState` per camera (planes plus a `CullList` with
  append buffer, args and property block per render buffer). States are created on first sight and released when
  the camera is destroyed or has not rendered for 300 frames.
- **Shadows.** With `RendererSettings.shadows` not `Off` and a main light, every buffer is culled a second
  time with the AABB extruded along the light direction by the shadow distance and drawn `ShadowsOnly`; the main
  pass stops casting but still receives shadows. The mechanics are in place; the voxel shaders have no
  `ShadowCaster` pass yet, so this path does not produce shadows until one is added.
- **Debugging.** `RendererSettings.gpuCulling` (default on) and `VoxelWorldRenderer.GpuCulling` fall back
  to "every page with points is visible" (an Inspector check-box on `VoxelWorldRenderer`; no key switches it).
  The visible / allocated pages per layer and buffer are read back asynchronously, a few frames late
  (`CollectCullingStats`, `GetCullingStats`); the `ShowCullingOverlay` check-box that drew them on screen was removed
  in PR #43. The HUD's Culling panel (F3) shows the page counts. The Scene view
  camera culls with its own frustum, so nothing ever looks missing from it (1.42).
- **Tests.** `FrustumCulling` is the C# reference of the GPU test (EditMode `FrustumCullingTests`); the
  PlayMode `GpuCullingTests` read the GPU set back for 50 random camera poses and compare it page by page, check
  the shadow list, the fallback, the camera life-cycle, that every camera culls with its own view, the allocation-free draw path and log culling
  on/off frame times at a fixed viewpoint. `FrustumCullingBenchmark` records the CPU reference cost.

Advantages:

- Draw work scales with what the camera sees instead of with everything loaded.
- No per-page-change rebuild of an index buffer; the per-frame cost is one small dispatch per buffer and camera.
- Scene, preview and reflection cameras each get a correct visible set without CPU bookkeeping.

Trade-offs:

- Page bounds are partition bounds, so a page is as coarse as its partition; sparse partitions are drawn whole.
- Each camera holds its own append buffer and args per render buffer (a few KB each).
- The conservative plane test keeps boxes that straddle a frustum corner; Hi-Z occlusion culling is future work.

# Version 1.4 (Lighting)

## Light Pipeline (Propagated Voxel Light, Smooth Corners, Day/Night)

```mermaid
flowchart LR
subgraph CPU["CPU (LightScheduler, Burst)"]
    direction LR
    A[Chunk + 8 neighbours
    have voxel data] --> B[LightJob per chunk
    box chunk ± 14
    sky scan + frontier + BFS]
    B --> C[ChunkLightData
    interval list, sky/R/G/B]
    C --> D[LightReady: mesh once
    3 x 3 chunks are lit]
    E[SetVoxel] --> F[LightEditJob.Run
    two-queue update
    edit ± 16]
    F --> C
    C --> G[ChunkLightChanged
    upload light buffer]
end

subgraph GPU
    direction LR
    G --> H[BuildPrep: id
    BuildPrepLight: id or light << 16
    Version 1.6: BuildPrepBox, one pass]
    H --> I[BuildPoints: per face corner
    average of front, sides, diagonal
    skipping opaque]
    I --> J[PointData.packed.y = sky or R << 16
    packed.w = G or B << 16]
    J --> K[Fragment: interpolate corners,
    curve, sky x brightness x tint
    vs block RGB, ambient, x AO]
end
```

### Description

Version 1.4 adds propagated voxel light. Light is computed on the CPU once per chunk and on edits. On the GPU it is
only unpacked and interpolated, so day and night never re-propagate anything.

- **Data.** Every voxel has 16 bits of light: one 4-bit level each for sky, red, green and blue
  (`VoxelLight`, channel c at bits 4c, sky is c = 3). `ChunkLightData` stores them as an interval list in the same
  Flatten order as the voxel data. Each voxel definition has `lightAttenuation` (0 clear … 15 opaque, the default)
  and `lightEmission` (RGB). `VoxelRegistry` turns them into a `VoxelLightTable` for the jobs, and the attenuation
  also goes into `GPUVoxelDef` (80 bytes).
- **Initial light.** `LightJob` lights one chunk from the voxel data of its 3 × 3
  neighbourhood. It runs over a box of chunk ± 14 columns at full height (`LightRegion`), surrounded by an opaque
  sentinel ring. Light loses at least one level per step, so a source 15 columns away contributes 0: the result is
  exact and every chunk can be lit independently and in parallel.
  - Sky without BFS: every voxel above a column's highest non-clear voxel is 15.
  - BFS seeds:
    - the first non-clear voxel under the sky part;
    - sky voxels next to a taller neighbour column that has non-opaque voxels at that height;
    - emitters.
  - BFS: each channel of a neighbour becomes max(current, source − 1 − attenuation). Sky 15 moves down into a clear
    voxel without loss.
- **Scheduling.** `LightScheduler` batches chunks whose 3 × 3 neighbourhood has voxel data. The load
  distance is the draw distance + 3, so the outermost drawn chunks can be lit. A partition is meshed only when its
  chunk and the 8 neighbours are lit. Unloading a chunk invalidates the lit neighbours that read it.
- **Edits.** `SetVoxel` runs `LightEditJob` synchronously, after any job that reads those chunks has
  completed. All voxels an edit changes in one chunk go through one job (AD-427). Per channel it uses the two-queue method in a
  box of the edits ± 16, up to the height limit of the light job:
  - a removal BFS clears the light that may have come through the edited voxels;
  - light is then re-propagated from the border, the edited voxels' neighbours and the cleared voxels' own sources.

  Partitions whose light changed are remeshed. The result equals a full recomputation (tested over 500 random
  edits, and for groups).
- **GPU light.** The renderer uploads each chunk's light intervals into the shared interval store, like the
  voxel data (two lists per chunk, see Version 1.5). `PointBuilder.compute` decompresses the voxel ids (`BuildPrep`), then
  ORs the light into the upper 16 bits of the same uint (`BuildPrepLight`). A neighbour lookup therefore fetches
  id and light at once (Version 1.6: `BuildPrepBox` writes both in one pass, see below). A build without a light
  list for every chunk is invalid.
- **Smooth light.** For each face corner, `BuildPoints` averages every channel over the front voxel,
  the two side neighbours and the diagonal, with rounding.
  - It skips opaque voxels (attenuation 15), and the diagonal too when both sides are opaque, so light never leaks
    through a closed corner.
  - If every voxel is opaque, the corner gets the brighter, per channel, of the front voxel's own light and the light on the side
    the front voxel leaves open (`VoxelDef.OpenSides`, from `VoxelRegistry.OpenSides`: over a slab, beside an upright one, over and
    in front of stairs), averaged over the cell there and the one beside it towards the corner, if that cell is open (DEC-1382).
    These are walls and floors beside slabs and stairs: their cells are opaque and hold no light, and the part of the wall above a
    slab faded into black.
  - Inner and foliage quads use the voxel's own light; for an opaque voxel, the per-channel max of its six
    neighbours.
  - Above the world counts as air with sky 15.
  - The 16 corner nibbles go into `PointData.packed.y` (sky | R << 16) and `.w` (G | B << 16), each channel as the
    four corners up-left, up-right, down-right, down-left (UV space, like AO). The point size is unchanged.
  - `PointLightPacking` is the C# port of the accessors and the corner average, used by the round-trip tests.
- **Shading.** The solid, cut-out and transparent shaders (Version 1.11) compute the light per
  fragment. They interpolate each channel's corner levels bilinearly and apply the curve 0.85^(15 − level).

  ```
  light = max(curve(sky) × _VoxelSkyBrightness × _VoxelSkyTint, curve(RGB))
  light = max(light, _VoxelAmbient) × AO      (× glow in the transparent shader)
  ```

  `DayNightCycle` (on the main directional light in `SampleScene`) drives the three globals and the light's
  rotation from `timeOfDay` and `speed`. The default speed is a 20-minute day. Without the component, the
  renderer sets full daylight (`VoxelLightingGlobals.SetDefaults`).
- **Tests and benchmarks.**
  - EditMode `LightPropagationTests`: emitter falloff, walls, media, channels, sky columns, frontier vs
    exhaustive seeding, 3 × 3 vs 5 × 5 border exactness, 500 random edits vs a full recomputation.
  - `PointLightPackingTests` and `DayNightCycleTests`.
  - `LightJobBenchmark`: 0.73 ms per chunk on natural terrain, 9.0 ms in the emitter-cavity worst case, with the
    BFS computing all four channels at once in byte lanes (see `Tests/Performance/Baselines/README.md`).

Advantages:

- Coloured block light and sky light with soft corners at no extra point size.
- Day/night is three shader globals; nothing is recomputed when the time changes.
- Chunk light is exact across borders and can be computed in parallel; edits stay local and synchronous.

Trade-offs:

- Each light job processes about 3.5 times its chunk's column count (the ± 14 margin) and uses about 3 MB of
  temporary memory.
- A chunk can be meshed only after its neighbours are lit, so the load distance is three chunks beyond the draw
  distance.
- Light changes need a remesh of the affected partitions, because the corner values are baked into the points.

# Version 1.5 (Shared Interval Store)

## Chunk Data on the GPU (One Paged Buffer Instead of One Buffer per Chunk)

```mermaid
flowchart LR
subgraph CPU["CPU (VoxelWorldRenderer)"]
    direction LR
    A[ChunkDataChanged /
    ChunkLightChanged] --> B[ChunkIntervalStore.Upload
    resize the list's pages]
    B --> C[IntervalPages
    free pages, page lists]
    D[Partition build] --> E[Page tables of the
    3 x 3 chunks' 18 lists]
end

subgraph GPU
    direction LR
    B --> F[Interval store
    one uint2 buffer,
    pages of 512]
    E --> G[BuildPrep / BuildPrepLight
    Version 1.6: BuildPrepBox
    interval k = page k >> 9]
    F --> G
end
```

### Description

Until version 1.4, the renderer kept one `GraphicsBuffer` per chunk list (voxel ids and light), taken from a pool
created at start-up. A list longer than the pool's default length (8 intervals per column) created a new buffer at
runtime, and with it a managed allocation. Every pooled buffer was as large as that default, whatever its chunk
needed.

- **Staging.** A Burst job writes a list in the store's format before the upload (AD-428).
- **Store.** `ChunkIntervalStore` holds every list in one structured `uint2` buffer of 512-element pages (4 KB).
  A list is the header (interval count, last end) followed by its (value, exclusive end) nodes, as before.
- **Pages.** `IntervalPages` hands out the pages; a list's pages need not be adjacent.
  - An update keeps the pages the list still needs and adds or frees pages only at its end.
  - New pages are handed out lowest first, so a fresh list usually gets one run of pages and one `SetData`.
  - The renderer keeps an `IntervalRange` (slot and length) per chunk list.
- **Kernels.** Per partition build, `PointBuilderHandler` writes the page tables of the 18 lists back to back into a
  small buffer. `BuildPrep` and `BuildPrepLight` read interval k at
  `store[_CompPages[_CompPagesOffset + (k >> 9)] * 512 + (k & 511)]` (Version 1.6: `BuildPrepBox`, through a
  header of table offsets).
- **Growth.** If the free pages do not suffice, the store allocates a larger buffer, copies the old one on the GPU
  (`CopyIntervals`) and logs it. It started with 17 pages per list (8 intervals per column), two lists per chunk the
  `ChunkManager` can hold, the same memory as the former pool. Caves and the denser terrain later outgrew that: the goal
  run's sprint flight grew the store twice at draw distance 12, and each grow was a 17–23 ms frame. It now starts with
  41 pages per list (20 intervals per column, `InitialIntervalsPerColumn`): 100,450 pages (411 MB) at draw distance 12
  and 43,378 pages (178 MB) at 6, against flight peaks of 75,620 and 33,926 pages.
- **Measured** (PlayMode allocation flight test in the game scene): 6935 of 17986 pages used at the peak (39 %). No growth, 0/300
  allocating frames. Upload about 71 µs per chunk list as before. The prep dispatch takes about 22 µs per build
  instead of 20 µs (page-table upload).

Advantages:

- No managed object per chunk upload, whatever the list length.
- Memory follows the actual list lengths; a long list just takes more pages.
- Free pages are shared by all chunks; there is no fragmentation by buffer size.

Trade-offs:

- One more indirection per interval read in the prep kernels, and a page-table upload per build.
- Growth copies the whole store on the GPU and allocates once.

# Version 1.6 (Partition Box Prep)

## Decompressing Only What BuildPoints Reads

```mermaid
flowchart LR
subgraph CPU["CPU (PointBuilderHandler.PrepareBox)"]
    direction LR
    A[Partition build] --> B[Header: start of each
    list's page table
    + the 18 page tables]
end

subgraph GPU
    direction LR
    B --> C[BuildPrepBox
    one thread per box column:
    binary search, then walk the runs]
    D[Interval store] --> C
    C --> E[34 x 34 x 34 box
    id or light << 16]
    E --> F[BuildPoints]
end
```

### Description

Until version 1.5, every partition build decompressed all 9 chunks of the 3 × 3 neighbourhood into 9 buffers of
32 × 256 × 32 uints: `BuildPrep` wrote the ids, `BuildPrepLight` then read and rewrote every uint to add the light.
`BuildPoints` reads only the partition and a 1-voxel border of it (a face corner or AO lookup is at most one voxel
away along each axis).

- **Box.** `BuildPrepBox` writes just that border box, 34 × 34 × 34 uints (`BOX_SIZE`), id and light in one pass.
  Box position = partition-local position + 1, index `(bx * 34 + bz) * 34 + by`; `_BoxOriginY` is the world y of
  box layer 0 (the partition's base − 1).
- **Kernel.** One thread per box column (34 × 34). The column's chunk follows from its x and z: the partition spans
  its chunk in x and z, so the border columns lie in the neighbours. Per list (ids, light) the thread finds the
  interval of its first voxel by a binary search, then walks the runs up the column. Layers below the world read
  as air, layers above it as air with sky 15.
- **Page tables.** `_CompPages` starts with 18 entries, the start of each list's page table in the same buffer
  (voxel lists, then light lists, in `PartitionBuildRequest` order), followed by the tables.
- **Lookup.** `get_voxel_safe` maps a position to the box; anything outside reads as air (never reached).
- **Memory.** One 154 KB buffer per handler instead of 9 × 1 MiB.
- **Measured** (EditMode probe, 3 runs; GPU times are 200 back-to-back builds until the GPU is done):
  - issuing the prep on the CPU: 10.1–10.6 µs → 2.9–3.4 µs;
  - prep on the GPU: about 3.86 ms → 23–26 µs per build;
  - whole build until its counts are read back: 4.23 ms → 0.42 ms.
- **Tests.** `PointBuildTests` hashes the points of three partitions (world bottom, surface with every voxel type,
  world top), recorded with the old kernels; they pass unchanged. `IntervalStoreTests` checks every box voxel of
  all 8 partitions of a chunk read through scattered pages and after a growth step.

# Version 1.7 (Rotated voxels)

## Turned Variants as Voxel Ids of Their Own

```mermaid
flowchart LR
subgraph Registry["VoxelRegistry.FinalizeRegistry"]
    direction LR
    A[Base voxels
    ids unchanged] --> B[RegisterVariants
    per base: facing index,
    then top/bottom]
    B --> C[Variant VoxelDef
    base values,
    turned quads]
    B --> D[VoxelVariantTable
    BaseOf / OrientationOf / VariantOf]
end
C --> E[GPUVoxelDef buffer
+ quad buffer]
D --> F[Jobs, flora bake,
placement]
```

### Description

A voxel asset can turn: `facing` is None, Axis (3 orientations, like a log), Horizontal (4 fronts), Full (6
fronts) or Slab (lying, or upright at one of the 4 sides), and `topBottom` adds an upper half (to a slab only the one
that lies, so it has 6 orientations). Each turned orientation is a voxel id of its own, so the chunk
data, the interval lists, the light and the point builder stay one `ushort` per voxel and need no extra bits.

- **Ids.** `RegisterVariants` runs after all base voxels are registered and appends the variants: base order, then
  facing index, then top/bottom. Base ids never change. Variant ids depend on the package, so nothing stores them:
  the flora bake, the placement and the tests resolve them through the `VoxelVariantTable` (Burst-friendly native
  arrays: `BaseOf`, `OrientationOf`, `VariantOf`). Data that is ever persisted stores the base id plus the
  orientation. An orientation the base does not have gives the base id.
- **Names.** A variant's name is its base name plus a suffix (for example `std:LogOak#x`, `#-z`, `#u` for an upper half);
  if that does not fit into 32 bytes or is taken, it falls back to `#<base>.<orientation>` and logs a warning.
- **Orientation byte.** Bits 0–2 are the facing index (axis Y 0, X 1, Z 2; fronts +Z 0, +X 1, −Z 2, −X 3, +Y 4,
  −Y 5; a slab lies 0, open to +X 1, −Z 2, −X 3, +Z 4), bit 3 is the upper half (`VoxelOrientation`). `Rotation` gives the integer rotation of the authored shape:
  the upper half is 180° about Z, applied before the facing.
- **Geometry.** A variant copies its base's `VoxelDef` (mesh layer, collision, light, glow, surface alpha, fog) and
  gets the base quads turned about the voxel centre: `QuadRegistry.RegisterRotated` adds each (quad, rotation) pair
  once, after all authored quads, and the identity returns the quad itself. Positions, normal, up and right turn,
  the UVs stay with their corners, so the texture, the AO basis and the corner light turn with the quad. Each quad
  moves to the draw condition its turned normal points to (`VoxelOrientation.Remap`), so the face culling works on
  the turned shape.
- **Face culling.** A neighbour hid a face whenever it was in the same or a lower mesh layer. That is wrong for a
  slab, which covers only half a face. `GPUVoxelDef` (now 88 bytes) carries `HidesNeighbourFaces`, set for full
  cubes only; a partial shape (slab, plant) leaves its neighbours' faces drawn. Turning a full cube keeps it a full
  cube, so every variant has its base's flag.
- **Placement.** `VoxelPlacement.Resolve` picks the variant for a click like Minecraft: Axis follows the clicked
  face, a front faces the player, top/bottom takes the clicked half. A variant in the hotbar is placed as its base
  would be; picking a voxel returns its base.
- **Generation.** A template's palette names the orientation of its logs, and a turned template turns them
  (`PlantTemplateLibrary.Turn`).

Trade-offs:

- The registry, the voxel def buffer and the quad buffer grow by the variants; nothing per chunk grows.
- Adding or removing a rotatable voxel shifts every later variant id, which is why ids are never stored.

# Version 1.8 (Paced Partition Builds)

## The Mesh Step Follows the GPU Build Slots

```mermaid
flowchart LR
    Q[Mesh queue
    nearest first,
    inside the draw window] -->|batch, only while
    pending <= 2 x slots| J[CMeshBuildJob
    collider mesh]
    Q -->|same dispatch| P[Renderer pending list
    first in, first out]
    P --> S[GPU build slots
    BuildSlotsAt of the draw distance]
    S -->|read-back, a few frames| R[Pages + draw]
    P -. pending count .-> Q
```

### Description

A meshed partition takes two things: the collider mesh job on the CPU and the point build on the GPU. The renderer
builds one partition per slot (`SchedulerSettings.BuildSlotsAt(DrawDistance)` slots since version 1.9, each with
its own counter buffers of about 8 MB) and a slot is busy until its read-back returns, a few frames later. The mesh step used to
hand over its batches without looking at the renderer. One dispatch schedules the collider mesh job and requests the
GPU builds of the same partitions (`CMeshBuildScheduler.Start`), so both run side by side.

- **Pacing.** The renderer reports the number of partitions that wait for a slot
  (`VoxelWorld.PendingPartitionBuilds`). The mesh step dispatches its next batch only while at most two rounds of
  slots wait (`CMeshBuildScheduler.RendererBehind`); meanwhile it neither scans nor dispatches, but still collects a
  finished batch. Two rounds keep the slots busy between two mesh batches; the
  rest of the backlog stays in the mesh queue, which is re-sorted around the focus and pruned to the draw window
  on every focus update. The renderer's list is first in, first out and cannot follow the focus.
- **Throughput.** With the scheduler of `ChunkPipeline.md` ("Scheduling") the mesh step is no longer bound to one
  batch per twelve frames. The GPU build slots are the limit now: a slot finishes a partition about every second
  frame. So the shipped settings went from a mesh batch of 8 with 4 slots to 16 with 8, a mesh batch being two
  rounds of slots. Fresh world at draw distance 12 and 60 frames per second (2026-11-14):

  | Scheduler | Mesh batch / slots | Frames | Seconds | Partitions per frame |
  | --- | --- | --- | --- | --- |
  | old (one sub-step every fourth frame) | 8 / 4 | 7553 | 125.9 | 0.66 |
  | work-conserving | 8 / 4 | 2532 | 42.8 | 1.98 |
  | work-conserving | 16 / 8 (shipped) | 1345 | 22.4 | 3.72 |
  | work-conserving | 32 / 16 | 1037 | 17.3 | 4.82 |

  With 32 / 16 the collider bake becomes the limit (its queue peaks at 2802 in a flight) and applying a mesh
  batch of 32 takes up to 21 ms of main-thread time in one frame, against 12 ms with 16. (Measured before the
  main-thread budget of `ChunkPipeline.md`; a batch is now applied over several frames, one pool claim per item of
  the budget.)
- **Without a renderer** (EditMode tests, a disabled renderer) the count is 0 and the mesh step never waits.

Trade-offs:

- The collider mesh of a partition is produced by the same batch as its GPU build request, so the pacing also
  delays collider meshes behind the GPU builds. Near partitions come first in both, so the focus column is still
  collidable first.
- More slots raise the throughput at about 8 MB of GPU memory per slot: 66 MB for the 8 shipped slots, 33 MB
  before.

# Version 1.9 (Sizes From the Draw Distance, Partitions Without Voxels)

## Mesh Batch and Build Slots Follow the Draw Distance

### Description

The mesh batch and the GPU build slots only have to be as large as the draw distance needs. Flying across a chunk
border exposes one row of the draw window, `2 x DrawDistance + 1` chunks, so that side length is the work the mesh
step has to keep up with.

- **Rule.** `SchedulerSettings.meshingBatchSize` and `partitionBuildBatchSize` are given for
  `referenceDrawDistance` (shipped: 16 and 8 at 12). `MeshBatchSizeAt(drawDistance)` and `BuildSlotsAt(drawDistance)`
  scale them with the side of the draw window, rounded to the nearest, at least 1:

  | Draw distance | 2 | 4 | 6 | 8 | 12 | 16 | 24 | 40 |
  | --- | --- | --- | --- | --- | --- | --- | --- | --- |
  | Mesh batch | 3 | 6 | 8 | 11 | 16 | 21 | 31 | 32 |
  | GPU build slots | 2 | 3 | 4 | 5 | 8 | 11 | 16 | 16 |
  | GPU memory of the slots (MB) | 17 | 25 | 33 | 41 | 66 | 91 | 132 | 132 |

- **Caps.** Scaling up stops at a mesh batch of 32 and 16 slots (`MaxScaledMeshBatchSize`, `MaxScaledBuildSlots`):
  beyond that the collider bake and the main-thread time of applying one batch are the limit (version 1.8). A value
  the asset sets above a cap is used as it is.
- **When.** Both are read once, when the world is built: `CMeshBuildScheduler` sizes its result map with the batch
  and takes its pacing limit (two rounds of slots) from the slots, `VoxelWorldRenderer` creates one point builder
  with its GPU buffers per slot (`VoxelWorldRenderer.BuildSlots`). A draw distance changed in a running world
  builds the world and these sizes again (version 1.10).
- **No scaling.** `referenceDrawDistance = 0` uses the two values as they are; the test rigs do that.
- **Other batch sizes stay fixed.** Data, light and collider bake did not limit a fresh world or a flight at draw
  distance 6 or 12, so they are not scaled.
- **Why these sizes.** They are the smallest that keep up with a sprint flight (80 units per second) and have the
  first build over well inside 20 s. Measured in the Editor without a frame cap (2026-11-14; a player build is
  faster): the world is built while the player stands, then the flight runs for 30 s.

  | Draw distance | Mesh batch / slots | World built after | Mesh queue in flight: peak / at the end | Meshed share of the draw window in flight | Flight frame ms p95 / p99 |
  | --- | --- | --- | --- | --- | --- |
  | 12 | 8 / 4 | 10.7 s | 3070 / 2643 | 0.58 | 13.9 / 16.3 |
  | 12 | 12 / 6 | 7.3 s | 1644 / 1195 | 0.80 | 15.0 / 17.1 |
  | 12 | 16 / 8 (derived) | 5.6 s | 336 / 156 | 0.97 | 14.1 / 16.4 |
  | 6 | 4 / 2 | 3.6 s | 236 / 82 | 0.93 | 7.7 / 10.2 |
  | 6 | 8 / 4 (derived) | 2.5 s | 131 / 0 | 0.98 | 7.4 / 10.1 |
  | 6 | 16 / 8 | 1.4 s | 88 / 0 | 0.99 | 7.8 / 10.5 |

  With smaller sizes the mesh queue grows during the flight and the edge of the draw window stays unbuilt. The
  frame time of the flight does not depend on the sizes: a larger batch is not what makes a frame long.
- **Frame time (goal: 8.33 ms at the 95th percentile, stable from 20 s after the world start).** Standing, 20 s to
  40 s after the start: p95 5.1 ms, p99 6.7 ms, 13 of 5082 frames over 8.33 ms at draw distance 12; p95 4.6 ms and
  no frame over 8.33 ms at 6. In the sprint flight the goal is met at 6 (p95 7.4 ms, 3 % of the frames over
  8.33 ms) and missed at 12 (p95 14.1 ms, 42 % over 8.33 ms, 0.8 % over 16.67 ms). The long frames come from
  main-thread work that is done in one piece: applying a data batch (2.4 ms on average, up to 8.7 ms) and applying
  a mesh batch (2.4 ms, up to 5.9 ms). These numbers are from before 2026-11-15: since then a main-thread budget
  per frame bounds that work (`ChunkPipeline.md`, "Main-thread budget per frame", with the numbers measured
  with it).

## Partitions Without Voxels Are Not Built

```mermaid
flowchart LR
    Q[Mesh queue] --> V{Voxel in the
    partition?}
    V -->|no: bit clear| E[Active at once
    empty mesh, collidable]
    V -->|yes| J[CMeshBuildJob
    + GPU build request]
    J --> C{Collider mesh
    has vertices?}
    C -->|no| N[Collidable
    without bake]
    C -->|yes| B[Collider bake]
    S[SetVoxel places a block] -->|sets the bit,
    flags the partition| Q
```

### Description

At draw distance 12 almost half of the partitions of the draw window hold only air (the sky above the terrain).
They used to go through the whole mesh step: a mesh job, a GPU build slot with its read-back, and a place in the
collider bake queue, all for nothing to draw and nothing to collide with.

- **Occupancy bit.** `ChunkVoxelData.OccupiedPartitions` has one bit per partition of the chunk. `AddVoxels`
  (generation) and `SetVoxel` (edits) are the only writers of voxel data; both set the bit of every partition a
  voxel that is not air goes into. The bit is never cleared: a partition the player dug empty is still built, to an
  empty mesh.
- **Why air alone decides.** Every face belongs to the voxel it is a face of, in the point build and in the
  collider mesh. A partition without a voxel therefore has no geometry and no collider, whatever its neighbours
  hold.
- **What is skipped, per stage:**

  | Partition | Mesh job | GPU build | Collider bake |
  | --- | --- | --- | --- |
  | no voxel (bit clear) | skipped | skipped (not requested) | skipped |
  | voxels, collider mesh without a vertex (water, plants, no open solid face) | runs | runs | skipped |
  | voxels with an open solid face | runs | runs | runs |

- **Mesh step.** `MeshJobStateHandler` sorts the partitions it takes from the queue: those with voxels fill the
  batch, those without are claimed in the pool and are active at once (`CMeshBuildScheduler.ApplyEmpty`). They do
  not count against the batch; one turn takes at most four batches of them, so a turn stays bounded. The
  dequeue loop asks the frame's budget for every 32 entries (`MeshJobStateHandler.DefaultDequeueSlice`): in the
  Editor an entry costs 5.2 to 5.4 µs in a capped flight at draw distance 12 (2026-11-15, an upper bound), so a
  slice stays below 0.2 ms and a loop of up to 79 entries below 0.45 ms. A loop the budget cut continues in the
  next frame and completes its batch before it is dispatched.
- **Priority queue check.** `GenericPriorityQueue.Dequeue`
  checks the whole heap (`IsValidQueue`, O(capacity)) only with the scripting define `PRIORITY_QUEUE_VALIDATE`
  (Project Settings > Player > Other Settings > Scripting Define Symbols); add it to hunt a corrupted queue.
  Until 2026-11-15 the check ran in every build with `DEBUG`, so in the Editor: an entry of the mesh dispatch
  cost 37 to 57 µs, a dequeue loop took up to 3.7 ms in one piece and was sliced every four entries, and the
  pool claims cost several times what they do now. Editor timings from before that change are not comparable
  with timings after it. The cheap checks (empty queue, null node) still run under `DEBUG`.
- **Collider state.** A partition without a collider is marked collidable right away
  (`MarkCollidableWithoutCollider`), so `VoxelWorld.IsCollidable` means "the collider is ready: baked, or known to
  be empty" and nothing waits for a bake that never comes. A meshed partition whose last solid face went loses its
  old collider the same way, without a bake.
- **Renderer.** No GPU build is requested for a partition without a voxel, so the renderer has no pending entry
  and no slot for it; it never waits for one.
- **Wake-up.** `SetVoxel` sets the bit and always flags the edited partition, so the first block placed in an air
  partition meshes it. `ChunkManager.FlagReMesh` (light changes) and the flags for the neighbours of an edit skip a
  partition without a voxel: it has no face that could change.
- **Pool.** A skipped partition is claimed like a meshed one, so the pool's count, its priority threshold and the
  eviction are unchanged, and "world built" (every partition of the draw window active) is reached as before.
- **Measured** (Editor, draw distance 12, 60 frames per second, 2026-11-14): of the 5000 partitions of a fresh
  world 2398 (48 %) hold no voxel and take no mesh job and no GPU build; 495 more need no bake.

  | | Before the skip | With the skip |
  | --- | --- | --- |
  | Fresh world | 1346 frames / 22.5 s | 703 frames / 11.7 s |
  | Fresh world: mesh queue peak / bake queue peak | 3128 / 1134 | 1661 / 483 |
  | Sprint flight through a building world: mesh queue peak | 3503 | 2366 |
  | Sprint flight: meshed share of the columns within 4 of the focus | 0.68 | 0.93 |
  | World complete after the flight stops | 15.7 s | 3.6 s |

Trade-offs:

- The bit is conservative: it is set for a partition that holds only water or plants, and it stays set after the
  last block is removed. Such partitions take the mesh job and the GPU build; only the bake is skipped.
- A claim in a full pool can reclaim a pooled chunk and unload its data, so the mesh step drops the partitions of
  the batch it is filling that lost a chunk of their neighbourhood; the next scan picks them up again.

# Version 1.10 (Draw Distance at Run Time, GPU Memory Readout)

## The Renderer Rebuilds Its Draw-Distance-Sized Buffers

### Description

The player can change the draw distance in the game's menu (`VoxelWorld.ChangeDrawDistance`,
`ChunkPipeline.md`). The world builds itself again in the running scene, and the renderer follows.

- **What is sized from the draw distance.** The GPU build slots and their point builders, the partition pool, the
  interval store (version 1.5), the request arrays, the three render buffer managers (solid, transparent,
  foliage), the culler and the copy pass. `VoxelWorldRenderer.CreateResources` makes all of them;
  `ReleaseResources` disposes them. `Awake` and `OnDestroy` call the two.
- **On a change.** The world first evicts every chunk, so the renderer releases its lists and pages through the
  normal events. Then it raises `DrawDistanceRebuilding`; the renderer drops its pending partition builds and runs
  `ReleaseResources` and `CreateResources` with the new distance. The world then loads again around the focus,
  and the uploads and builds fill the new buffers as for a fresh world.
- **Sizes.** The interval store starts with 41 pages per list (version 1.5) for every chunk the store can hold:

  | Draw distance | 4 | 6 | 8 | 10 | 12 | 16 |
  | --- | --- | --- | --- | --- | --- | --- |
  | Interval store (MB) | 121 | 178 | 245 | 323 | 411 | 621 |
  | GPU build slots | 3 | 4 | 5 | 7 | 8 | 11 |

  Going back to a distance gives the same sizes again. The render buffers start small and grow with the world as
  before.

## GPU Memory Readout

`VoxelWorldRenderer.GpuMemory` (public, read-only) returns a `GpuMemory` value with the bytes of the engine's own
GPU buffers, counted as `count × stride` of each `GraphicsBuffer`:

- the interval store: bytes, pages, pages in use, the peak in use and how often it grew (`IntervalStoreUsed` and
  `IntervalStorePeak` as 0 to 1);
- the render buffers: count per layer and bytes;
- the build slots: count and bytes;
- the rest: culler, copy pass and the voxel registry's buffers;
- `TotalBytes`, the sum.

It works in every build, unlike Unity's "Gfx Used Memory" counter, which a release player does not have. The
HUD shows both: the engine's buffers always, Unity's counter only where it is valid. Reading it allocates nothing;
it returns an empty value while the renderer is not running.

`DrawDistanceChangeTests` (PlayMode) holds that the store and the build slots follow a change and come back to
their sizes, and that the world is uploaded again after it.

# Version 1.11 (Cut-Out Leaves, Face Shade, Glass Pass, Liquid Top)

## Description

Leaves looked flat and their inner faces cut through each other: they were blended in the transparent queue with
all six faces of every block drawn, so the faces sorted at random. Version 1.11 (DEC-118 in `Docs/Decisions.html`) draws them
like opaque blocks with holes.

- **Draws per layer.** Each `RenderBuffer` is drawn once per material of its manager, from the same culled pages.

  | Layer | Material (shader) | Queue | What it draws |
  | --- | --- | --- | --- |
  | Solid | `VoxelSolidMat` (`Custom/VoxelShader`) | Geometry | everything |
  | Transparent | `VoxelCutout` (`Custom/CutoutVoxel`, `_VoxelPass` 3) | AlphaTest | the cut-out points (leaves) |
  | Transparent | `VoxelTransparent` (`Custom/TransparentVoxel`) | Transparent | liquids (pass `UniversalForward`) |
  | Transparent | same, pass `VoxelGlass` | after the skybox | glass and other blended see-through voxels |
  | Transparent | same, pass `VoxelGlassOver` | after the transparents | the glass again, over liquid pixels |
  | Foliage | `VoxelFoliage` (`Custom/CutoutVoxel`, `_VoxelPass` 0) | AlphaTest | everything |

  `RenderBufferManager.WithCutoutPass` gives the transparent manager its two materials (cut-out first). The
  `VoxelGlass` pass is not drawn by URP's own passes: `VoxelGlassFeature` (on `PC_Renderer`)
  draws it at `AfterRenderingSkybox`, so glass is in the opaque colour copy that a liquid
  surface in front reads. Glass is not in the depth copy (accepted). Glass writes no depth, so a liquid surface
  behind it is still drawn. The liquid pass marks its pixels in the stencil (bit 64); the feature's second pass,
  `VoxelGlassOver` at `AfterRenderingTransparents`, draws the glass again on those pixels where it lies in front of
  the liquid's surface (depth test against the liquid's depth), so the liquid does not cover it. Glass under the
  surface fails that depth test and shows through the liquid as before. Where a liquid lies behind glass, the
  glass is also in the colour copy the liquid shows, so it counts twice there; in the play-test shots this did not
  show. Without a cut-out material `RenderBufferManager.WithCutoutPass` logs a warning (leaves would not be
  drawn). In each pass the vertex shader collapses the quads that belong to another pass to one point, which the
  rasteriser drops.
- **Cut-out.** `Voxel.alphaCutout` (set on the eight leaf voxels) marks a transparent-layer voxel as cut out
  (`VoxelDef.AlphaCutout`). Its points carry the cut-out flag (`PointData.packed.z` bit 14). `CutoutVoxel` clips
  at `_Cutoff` 0.5, writes depth, draws both sides (`Cull Off`), and a back face takes the shade of the face it
  shows. Its `DepthOnly` pass clips too, so the depth copy has the holes.
- **Which voxels are cut out.** Every voxel whose texture alpha is only 0 or 1 draws cut-out (audit of
  2026-11-18). On the transparent layer these are the eight leaf voxels (`RendererSettings.cutoutMaterial`,
  `VoxelCutout.mat`). The whole foliage layer (grass, flowers, ferns, reeds, mushrooms, wheat, dead bush, rocks,
  torch) is cut out through `VoxelFoliage`. Glass (glints at alpha 0.2–0.4), water (0.8) and lava (0.94) stay
  blended. `VoxelFoliage` and `VoxelCutout` share the shader but not the material: the foliage buffer draws all
  its points (`_VoxelPass` 0) without face shade, the transparent buffer only its cut-out points (`_VoxelPass` 3)
  with it. Each buffer is drawn once per material either way, so one material would not save a draw.
- **Face rules** (`should_render_face` in `PointBuilder.compute`):
  - a full cube in the same or a lower layer hides the face (stone keeps its face towards water or leaves);
  - two cut-out cubes share one face: the one towards +x, +y or +z;
  - two different see-through voxels keep both faces (water against leaves or glass);
  - the same see-through voxel culls; turned variants of one voxel count as the same (`GPUVoxelDef.BaseId`).
- **Face shade.** `_FaceShade` = (top, bottom, x sides, z sides) = (1, 0.62, 0.8, 0.88) on the solid, leaves and
  transparent materials; the foliage material has (1, 1, 1, 1), so plants keep their look. `face_shade` in
  `VoxelShaderCommon.hlsl`:
  - with the sun below the horizon (or no URP sun) the fixed values; a slanted quad blends by its normal;
  - while the sun is up, by the face's angle to the sun (`_VoxelSunDirection`, half Lambert): the bottom value
    facing away from it, the top value facing it, so the sunny side is the brightest and the shade moves with the
    day; the blend from the fixed values takes the sun's rise to a height of 0.2 (`SUN_SHADE_RISE`);
  - it darkens only the sky light (`calc_voxel_light`), so a torch lights every side of a block alike;
  - a face seen from its back (`SV_IsFrontFace`, leaves, glass and liquids) takes the shade of the opposite face,
    so the underside of a water surface is shaded like a bottom face;
  - `RendererSettings.faceShadeStrength` (global `_VoxelFaceShadeStrength`, set every frame by
    `VoxelWorldRenderer`, shipped 0.65) pulls the result towards 1: 0 lights every face alike, 1 is the full shade.
- **Mipmaps.** `TexRegistry` builds the texture array with the mip chain of its sources (the smallest mip count
  among them). A tile with fewer levels than the others logs a warning naming it. The 38 leaf and plant tiles have `mipMapsPreserveCoverage`, so their alpha coverage stays the same
  per mip and far leaves do not thin out.
- **Liquid top.** A liquid (category Liquids, `VoxelDef.Liquid`) whose upper neighbour is not the same voxel and
  not a full opaque block is a liquid top (`packed.z` bit 15). The vertex shader lowers its top corners by
  `LIQUID_SURFACE_DROP` 0.1 (`VoxelRenderConstants.LiquidSurfaceDrop`); `VoxelPostProcessHandler.IsLiquidTop`
  uses the same rule (a slab or other partial solid on the water still lowers it) for the under-water check.
- **Liquid step.** Where a liquid's side face stands above a lower liquid's surface (a lava flow, a spring's
  terraces), the block between the two would show as a 0.1 line. The point builder marks that face
  (`is_liquid_step`, `packed.x` bit 30), and the vertex shader pulls its lower corners down to the lower surface and
  moves the face 0.002 blocks out of the plane it shares with the block below.
- **Packed z.** ao u8 | volume fog slot u6 | cut-out u1 | liquid top u1 | surface alpha u8 | glow u8. The volume
  fog slots shrink from 8 to 6 bits (63 liquids with fog).
- **Tests.** `PointBuildTests.BuildPoints_SeeThroughFaceRules` (GPU build of small scenes: face counts and the
  two flags), `BuildPoints_LiquidSteps_ReachTheLowerSurface`, `LiquidTop_CameraMatchesDrawnSurface` (camera check = drawn surface, also under slabs) and
  `GpuVoxelDefs_CarryTheBaseVoxel`; `RenderDataTests` (cut-out materials in queue AlphaTest, the three voxel
  shaders compile, the shipped face shade strength, both glass passes and the feature on both renderers, the
  missing cut-out material warning, `GPUVoxelDef` 100 bytes); `RegistryTests.TexRegistry_TileWithFewerMips_WarnsAndNamesIt`; `GpuConstantsTests` (`MESH_LAYER_TRANSPARENT`, `VOLUME_FOG_SLOT_MASK`,
  `LIQUID_SURFACE_DROP`).

# Version 1.12 (Simple Liquids, Biome Water Tint)

## Description

The owner found the water wrong as a whole and asked for a simple, Minecraft-like look with no complex vertex
shader (DEC-119 in `Docs/Decisions.html`, 2026-11-20). Version 1.12 replaces the liquid pass of Version 1.11: no colour grading
of the scene behind, no depth fade to opaque, no Snell's window, no opaque colour copy.

- **Liquid surface** (`TransparentVoxel.shader`, pass `UniversalForward`). An alpha-blended surface, lit like every
  other voxel (AO, propagated light, face shade, glow, horizon fog):
  - **Pattern.** The voxel's texture is sampled twice in world space (top and bottom faces by x/z, the sides by
    their horizontal axis and y), scrolled in two directions by `_Time.y × flowSpeed` (on the sides both run
    down), and averaged. Gradients come from the unscrolled coordinates, so the mip level stays steady. Fragment
    shader only; the vertex shader passes the quad's normal (`nointerpolation`).
  - **Colour.** The texture's mean colour is its last mip. A biome-tinted liquid takes the biome water colour and
    carries the pattern as a luminance ratio to the mean (`k = lum(pattern) / lum(mean)`, scaled by
    `patternStrength`); any other liquid keeps its texture colour with the pattern scaled about the mean. Both are
    multiplied by `tint`.
  - **Alpha** = texture alpha × `surfaceAlpha`. Seen from outside, one scene-depth read raises it towards
    `depthAlpha` over `depthFadeDistance` blocks of scene behind the surface (the short depth tint), so deep water
    reads darker. Two more terms (v1.19, owner 2026-12-11: far kelp showed from above but not from inside): a
    Schlick Fresnel term (F0 0.02) makes the surface opaque towards grazing angles, and the scene behind fades over
    the liquid's sight like the underwater fog (alpha = 1 − (1 − alpha) × exp(−(path / sight)²), path = the view
    ray's length through the liquid), so from above one sees no further into the water than from inside it.
    Then the owner asked for less visible tiling and simple, gentle waves (2026-12-11, picked live): on a water top
    the second pattern sample turns by 37° and scales by 0.77 (axis-aligned, the two samples beat every 4 blocks),
    the pattern's contrast varies over about 23 blocks (value noise) and calms with the distance (since 1.41 the pattern ends at 64 blocks); four long,
    slow sine swells (wavelengths 17, 11, 7, 5 blocks, steepness 0.075, deep-water speed × 0.35) tilt the normal in
    the fragment shader, which shades the surface against the sun and feeds the Fresnel term. The geometry stays flat
    (DEC-119). `_VoxelLiquidWaves` (x wave shade, y speed, z anti-tiling, w = 1 for the look from above) is set by
    `VoxelPostProcessHandler.ApplySettings` from `RendererSettings.waterWaveShade` (0.5), `waterWaveSpeed` (1) and
    `waterAntiTiling` (1); `PlainLook` sets it to 0, the plain surface of DEC-119 (for the cost report).
    Seen from below, the surface is the same tinted surface; the underwater fog covers the rest.
- **Volume slot** (`VoxelRegistry.VolumeFogDef`, `_VoxelVolumeFog`, 36 bytes): tint (float3), biome tint, depth
  fade, depth alpha, flow speed, pattern strength, sight (1 / the liquid's underwater fog density, 0 = none). A transparent voxel that is not cut out gets a slot when it is a
  liquid (category Liquids), has a depth fade or has underwater fog. The names stay from Version 1.11.
- **Voxel settings.** `Voxel.liquidSurface` (`VoxelLiquidSurface`: tint, biomeTint, flowSpeed, patternStrength,
  depthAlpha), shown for liquids in the voxel inspector. `VoxelPostProcessData` keeps only the fog
  (enableFog, fogColor, fogDensity, depthDarkening, sceneTint); the grading fields are gone.
- **Biome per column.** The chunk job keeps the hard biome of every column with the chunk
  (`ChunkVoxelData.Biomes`, 32 × 32 bytes, index `z + x × 32`, `DensityChunkJob`), freed with the chunk.
  `Biome.WaterColor` and `Biome.WaterFogColor` give each biome its colours; `VoxelWorld` keeps them in config
  order (`BiomeWaterColors`, `BiomeWaterFogColor`, `BiomeColorsVersion`; since Version 1.13 the colours are a
  `BiomeTintPalette`).
- **World tint map** (`WaterTintMap`; Version 1.13 replaces it with `BiomeTintMap`, see there). A repeating sRGB texture with one texel per block column, `2 × draw
  distance + 4` chunks a side (28 chunks, 896² texels, 4.2 MB with mips at draw distance 12; 68 chunks, 24.9 MB at 32). A chunk owns the slot its position falls on (`((c mod N) + N) mod N` per axis); the drawn square never
  puts two chunks on one slot. `VoxelWorldRenderer` writes a chunk's colours before it builds the chunk's first
  partition (`EnsureWaterTint`, marker `Voxel.GpuUpload.WaterTint`): 1,024 pixels into a 32 × 32 staging texture,
  then `Graphics.CopyTexture` into the slot. An evicted chunk is forgotten, new biome colours (a regenerated world)
  forget all, and a draw distance change makes a new map. Globals `_VoxelWaterTint` and `_VoxelWaterTintParams`
  (x = 1 / size, z = blend mip). The map keeps mips 0–2 (`BlendMip` 2: one texel per 4 × 4 columns, never across
  a chunk); `UpdateMips` rebuilds them in `LateUpdate` when chunks were written that frame. The shader reads it by
  world x/z: four bilinear taps two blocks apart diagonally from mip 2, so the colour blends over about 16 blocks
  between biomes. The biome colours stay close to one blue (owner, 2026-11-20); only the Swamp is murky.
- **Underwater.** `UnderwaterFogFeature` keeps its exp² fog with depth darkening. `VoxelPostProcessHandler` no
  longer sets Lift/Gamma/Gain or Colour Adjustments; for a biome-tinted liquid the fog colour is the mean of the
  biomes' water fog colours over 16 × 16 blocks around the camera (4 × 4 columns, 4 blocks apart, in linear light,
  again when the camera's column changes). `sceneTint` (Water 0.8) tints the scene behind the fog with the fog
  colour's hue and the depth darkening, so near blocks look blue as well; Water's fog is a saturated blue
  (0.02, 0.30, 1.0) at density 0.02.
- **Pattern tile.** Water uses an own greyscale tile, `KenneyDerived/water_ripples.png` (16 px per block, alpha 0.8,
  `Docs/Tools/make_water_pattern.py`), with pattern strength 1; the Kenney water tile was almost flat.
- **Opaque copy off.** No shader reads `_CameraOpaqueTexture` any more, so `PC_RPAsset` has
  `m_RequireOpaqueTexture: 0` (the depth texture stays on for the depth tint). Glass is still drawn after the
  skybox and before the transparents, so a liquid surface in front blends over it; the double-counted glass of
  Version 1.11 is gone.
- **Liquid depth pre-pass.** `PageCulling.compute` appends the visible pages in a different order every frame, so
  two liquid faces behind each other (a lake's floor and its surface, seen from an air pocket under it, or water
  through water across a chunk border) blended once or twice by that order: whole partitions flickered. The
  `VoxelLiquidDepth` pass of `TransparentVoxel.shader` (`ColorMask 0`, `ZWrite On`, `Cull Off`, the liquid vertex
  shader, no alpha test) writes the liquids' depth first; `VoxelGlassFeature` draws it at
  `BeforeRenderingTransparents`, between the glass pass and the transparents. The forward pass then draws only the
  nearest liquid face per pixel (`ZTest LEqual`). The depth texture is copied after the opaques, so the depth tint
  still sees the floor. Without `VoxelGlassFeature` in the renderer the flicker comes back (owner's pick
  "Depth pre-pass", 2026-11-20). Cost: one depth-only draw of the liquid pages per frame. Measured with the
  goal run (bef7c14 / 28c7163 / 28c7163 / bef7c14, Editor, draw 12): standing over the sea the GPU frame is
  0.3 to 0.4 ms longer (3.21, 3.20 against 2.83, 2.92 ms avg; frame p95 5.99, 5.80 against 5.02, 5.50 ms), the
  main camera's URP render 0.03 ms; in the flights the difference stays inside the spread.
- **Liquid depth pulled towards the camera.** A liquid face next to leaves (or glass) lies in the plane of the
  leaf face, and the two quads split into triangles along different diagonals, so from inside the water whole
  triangles of the leaf showed through the water surface and changed as the camera moved. `vert_filtered` pulls
  every liquid vertex `LIQUID_DEPTH_PULL` (1/128 block, at most half the distance) towards the camera along its
  view ray: its place on screen stays the same, only its depth changes, so the liquid face wins against a face in
  its own plane and no seams open. (A first try moved the faces 1/64 block into their block; that opened a visible
  seam at every corner of a water body and was dropped.) The depth pre-pass has `Offset 1, 1`, so the forward
  pass, compiled separately, always passes for the nearest face. Checked in Play mode: camera in water next to a
  leaf wall (green triangles before, an even water surface after) and a water corner on sand (no seam).
- **Icon.** The water tile is a grey pattern, so `Voxel.DisplayTint` (a liquid's surface tint, with biome tint
  times `Biome.DefaultWaterColor`) colours its inventory and hotbar icon (`BlockIcon.Set`).
- **Tests.** `WaterRenderingTests` (the chunk job keeps the column biomes, tint map size and slot wrap, the pixel
  layout and fallback, ensure/forget/new colours, a written chunk read back from the GPU, one mip rebuild after
  writes, the fog colour average, opaque copy off and depth on, the shipped water asset, biome colours close to one
  blue); `RegistryTests.VoxelRegistry_LiquidsAndDepthFades_GetVolumeSlots`
  (slot rules and the 36-byte entries); `RenderDataTests.VolumeFogDef_MatchesTheShadersVolumeFog`,
  `RenderDataTests.TransparentMaterial_HasGlassPassForTheGlassFeature` (also the liquid depth pass) and the shader
  compile check.
- **Measured** (2026-11-20, Editor, focused, `FrameTimeGoal_MainThread_IsAttributed` at draw distance 12, uncapped;
  master, branch, branch, master in one session; branch / second master run): standing frame p95 5.14, 4.33 / 4.35 ms;
  flight 80 u/s p95 7.66, 7.57 / 7.57 ms; flight 40 u/s p95 6.69, 6.59 / 6.52 ms. The GPU frame is 0.05 to 0.13 ms
  longer on average (the liquid pass), the main thread is unchanged within the spread, and the tint upload costs
  0.016 ms per frame on average (p95 0.099 ms) in the 80 u/s flight. The underwater fog pass is not in this run
  (the rig stays above the terrain).

# Version 1.13 (Biome Grass and Plant Tint)

## Description

The owner asked for the per-biome colour of the water on grass and plants as well (DEC-122 in `Docs/Decisions.html`,
2026-11-20): grass tops and sides and the green plants take a biome colour, Minecraft style, from grey tiles. Tree
leaves are not tinted (spec idea 16.8 stays open); flowers, mushrooms, rocks, wheat, the torch and the dead plants
(GrassFDead, DeadBush) keep their colours. Version 1.13 extends the water tint of Version 1.12 to three layers; WorldGen v2 DEC-206 (2026-11-25) adds a
fourth, litter: `std:LitterLeaves` is a grey tile coloured per biome (`Biome.LitterColor`, default the old brown).

- **Palette** (`BiomeTintPalette`). Per layer (0 water, 1 grass, 2 plants, 3 litter, the values of `VoxelBiomeTint`) the
  colour of every biome in config order, kept in linear light, and a default per layer (`Biome.DefaultWaterColor`,
  `DefaultGrassColor` #7cc24a, `DefaultFoliageColor` #6aae3a: the Plains colours) for columns without a biome or a
  biome the palette lacks. `Biome.GrassColor` and `Biome.FoliageColor` are new fields; every shipped biome has its
  pair (plants a shade darker than the grass). `VoxelWorld.BiomeTintPalette` is rebuilt with a new version when
  the biomes change.
- **Tint map** (`BiomeTintMap`, was `WaterTintMap`). A repeating sRGB `Tex2DArray` render texture with one slice
  per layer and one texel per 4 × 4 block columns (8 × 8 texels a chunk, the mean of its 16 columns in linear
  light), `2 × draw distance + 4` chunks a side: 224² texels × 4 slices (3 before DEC-206), 0.8 MB at draw distance 12 (Version 1.12:
  4.2 MB with mips), 4.8 MB at 32. No mips: the texels are what the old blend mip held, so `UpdateMips` and its
  `LateUpdate` call are gone. A chunk's blocks (one per layer) go into one 8 × 32 staging texture (`FillPixels`, pixel
  `x + (z + layer × 8) × 8`) and from there with one `Graphics.CopyTexture` call per layer into its slot; the slices are
  cleared to the layer defaults. `VoxelWorldRenderer.EnsureBiomeTint` writes the chunk and its eight neighbours
  that are loaded before the chunk's first partition is built (marker `Voxel.GpuUpload.BiomeTint`), so a chunk
  border never blends with the default colour. Globals `_VoxelBiomeTint` (the array) and `_VoxelBiomeTintParams`
  (x = 1 / size in blocks). `biome_tint_color(positionWS, layer)` in `VoxelShaderCommon.hlsl` takes the four
  bilinear taps two blocks apart from mip 0 (the same blend over about 16 blocks). The liquid shader reads slice 0 per
  vertex with `biome_water_color`: 16 taps eight blocks apart, so one water body changes its colour over about 40 blocks
  (DEC-1196); the cave water's colour is mixed in at the same vertex.
- **Which texture is tinted.** The packed point data has no free bit, so the tint goes by texture: the registry
  keeps a tint word per texture of each texture array (`TexRegistry.TintWords`, `_VoxelTexTint`, a
  `StructuredBuffer<uint>` per layer material): bits 0–1 the layer, bit 2 masked, bits 16–31 the slice of the mask
  in `_VoxelTintMasks` (a `Texture2DArray` of the voxels' `biomeTintMask` overlays, one clear slice when there is
  none). A texture registered again with another word keeps its first and logs an error, so every voxel that shares
  a tile is tinted the same way. A transparent voxel asking for a tint logs a warning and stays untinted.
- **Face rule** (`Voxel.BiomeTintOf`). One texture for every face (AllSame): every face, through the
  mask if one is set. Top/bottom/sides or six sides: the top fully, the bottom never, the sides through the mask,
  or fully without one. Turned variants use the original face.
- **Shaders.** `SolidVoxel.shader` and `CutoutVoxel.shader` run `vert_tinted` in the forward pass only (the depth
  passes keep `vert`): it reads the word and, for a tinted texture, the biome colour / `TINT_GREY_MEAN` (0.70) into
  a `float3` varying, with the mask slice as a `nointerpolation uint`. The fragment shader multiplies the albedo
  before AO and light, `albedo × lerp(1, tint, mask alpha)`, the mask sampled with the albedo's gradients (taken
  outside the branch). An untinted texture costs the buffer read in the vertex shader and nothing per pixel.
- **Grey tiles** (`Docs/Tools/make_tint_tiles.py`, from the Kenney tiles). Every tinted pixel is turned grey with
  its relative luminance kept and the mean scaled to a linear 0.70, so a biome colour is the mean the tinted part
  shows before light. A grass side has its grass band greyed and an overlay with alpha 255 on that band and 0 on the
  dirt (DXT5); the solid tiles are saved without alpha (DXT1). Tiles: `grass_top_tint` (Grass tops),
  `dirt_grass_tint` + overlay, `grass1_tint` (GrassFSwamp), `grass2_tint` (Fern),
  `grass3_tint` (GrassFTall), `grass4_tint` (GrassF), `grass_tan_tint` (GrassFDry), `reeds_tint` (Reeds),
  `reeds_tall_tint` and `reeds_tall_top_tint` (ReedsTall, ReedsTallTop). The two tall reed tiles take the scale of
  `reeds_tint` instead of a mean of their own, so the parts join without a step and match the short reed.
- **Folded blocks.** With the colour from the biome, the per-biome grass blocks were the same block: GrassDry,
  GrassJungle, GrassSwamp and GrassTaiga are now Grass; StoneGrassyTaiga is StoneGrassy (now tinted too);
  GrassFTallDry and GrassFTallJungle are one GrassFTall. Their tiles are gone from `make_tiles.py`.
- **Icons and tools.** `Voxel.DisplayTint` is the default layer colour / 0.70 for a tinted voxel;
  `DisplaySideTint` is white when the overlay carries the tint. `BlockIcon.Set` takes a side tint and an overlay
  drawn over both side faces, so a grass icon shows green on the top and on the band and brown dirt. The voxel
  inspector shows `biomeTint` and, when set, `biomeTintMask`.
- **Tests.** `BiomeTintTests` (palette defaults and config order; tint map size and slot wrap; the pixel layout per
  layer, the linear 4 × 4 mean and the defaults; ensure/forget/new palette; every slice of a written chunk read back
  from the GPU; no allocation; the face rule and the icon tints; tint words and mask slices of the registry, the
  clear fallback slice, a texture with two tints, a tinted transparent voxel; the shipped voxels, the folded blocks,
  the grey tiles' mean, the overlays' binary alpha and the biome colours). The tint map tests left
  `WaterRenderingTests`.
- **Measured** (2026-11-21, Editor, unattended: the owner was away, the Editor was brought to the front by script
  and stayed there; `FrameTimeGoal_MainThread_IsAttributed` at draw distance 12, uncapped; master, branch, branch,
  master): the frame p95 stays within the run spread (standing 20–40 s 4.14 / 4.33 ms master, 4.22 / 4.13 ms branch;
  flight 80 u/s 7.50 / 7.75 and 7.74 / 7.59 ms; flight 40 u/s 6.38 / 6.88 and 6.54 / 6.53 ms). The GPU frame is
  0.13 ms longer standing (3.11 → 3.24 ms on average). The tint upload (`Voxel.GpuUpload.BiomeTint`, under the GPU
  build dispatch, outside the scheduler budget) is about five times the water-only upload: in the 80 u/s flight
  0.080 ms per frame on average, p95 0.46 ms, max 1.9 ms (master 0.016 / 0.10 / 0.47 ms).

# Version 1.14 (Random Plant Offset)

## Description

A field of small plants stood on the block grid: every tuft in the middle of its block, in straight rows. The owner
agreed (2026-12-06) to shift small plants inside their block by a fixed random amount per block column, as Minecraft
does with short grass, flowers and ferns. The tiles stay as they are; only where the point sits changes.

- **Voxel field** `Voxel.randomOffset` (`VoxelRandomOffset`: `None`, `Sideways`, `SidewaysAndDown`), copied into
  `VoxelDef.RandomOffset` and the GPU definition (`GPUVoxelDef.RandomOffset`, the last word; the struct grows from
  100 to 104 bytes).
- **Point build** (`PointBuilder.compute`, `plant_offset`). For a voxel with an offset, the points of its always-drawn
  quads (the Cross shape) move by a hash of the world column (x, z): 16 steps per axis from −1/6 to +1/6 of a block
  along x and z (`PLANT_OFFSET_MAX`, `VoxelRenderConstants.PlantOffsetMax`), and for `SidewaysAndDown` 16 steps
  from 0 down to −0.2 blocks (`PLANT_OFFSET_DOWN_MAX`, `PlantOffsetDownMax`). The hash has no y, so every block of a
  column shares the shift and stacked plant blocks stay on top of each other. Face quads, light and AO are
  unchanged (the light is still the voxel's own). The shift is part of the point position, so it is the same after a
  reload or a rebuild and costs nothing in the vertex shader.
- **Which voxels** (owner's picks, 2026-12-06): `SidewaysAndDown` on GrassF, GrassFDry, GrassFSwamp, GrassFDead and
  Fern; `Sideways` on the four Flowers, the three Mushrooms, DeadBush, GrassFTall, Rock and RockMossy. Wheat, the
  torch and every block shape keep none. The sea plants (DEC-746) and the reeds, short and tall, are `Sideways` too.
- **The limit** was a quarter of a block until the tall reeds; the owner then set 1/6 for every plant (DEC-1074).
- **Page bounds.** `PageBounds.FromPartition` grows by 1/6 along x and z on both sides and by 0.2 below, so a shifted
  plant on a partition's edge is never culled with its page.
- **Tests.** `PointBuildTests.BuildPoints_RandomOffsetShiftsPlants` (both modes: an 8 × 8 field and a stacked block,
  shifts within the limits, one shift per column, different shifts between columns, the drop only for
  `SidewaysAndDown`, a voxel without an offset on the grid), `GpuConstantsTests.PlantOffsets_MatchTheShader`,
  `RenderDataTests.GpuVoxelDef_Is108Bytes` (stride 104 in this version, 108 since Version 1.15; the test was
  renamed with it), `PointBuildTests.GpuVoxelDefs_CarryTheBaseVoxel`, the page bounds in
  `FrustumCullingTests` and `RenderDataTests`. The recorded surface case of `BuildPoints_MatchesRecordedPoints`
  (partition 3, which holds every voxel type) was re-recorded, because its plant points now carry the shift.

# Version 1.15 (Voxel Models)

## Description

The shape of a voxel was a `VoxelShape` asset listing `QuadDefinition` assets, one ScriptableObject per quad, typed
in by hand: 9 shapes and 32 quads. A detail voxel (a sea pickle, a coral fan) needed new quad assets with corner
coordinates worked out on paper, and every quad of a voxel was drawn the same way. Version 1.15 (WorldGen v2 spec
§18.22, DEC-650…659, 2026-12-09) replaces them with JSON box models in the style of Minecraft's block models, baked
into the same quad table at registry load, and gives each quad a flags word for glowing parts, light and ambient
occlusion. The point format (28 B), the GPU voxel definition (108 B) and the vertex shader stay as they were.

### The format

A model is a `.json` file under `Resources/VoxelDataPackages/<package>/Models/`, imported as a `TextAsset` and set in
`Voxel.model`. Coordinates are texels, 1/16 of a block, from the block's lower corner; x east, y up, z south (the
voxel's front, +Z). Unknown keys are errors, so a typo never passes silently.

```json
{
  "random_rotation": true,
  "ambientocclusion": true,
  "elements": [
    { "from": [6, 0, 6], "to": [10, 6, 10],
      "rotation": { "origin": [8, 0, 8], "axis": "y", "angle": 22.5, "rescale": false },
      "faces": {
        "up":    { "uv": [6, 6, 10, 10], "texture": "#tip", "glow": 200, "light_emission": 9, "ao": false },
        "south": { "cullface": "south", "rotation": 90 }
      } }
  ]
}
```

| Key | Where | Meaning |
|---|---|---|
| `elements` | model | the boxes, baked in order |
| `ambientocclusion` | model | default `true`; the `ao` of faces without one |
| `random_rotation` | model | default `false`; the always-drawn quads turn by a quarter turn about y, picked per column |
| `cut_at_wall` | model | default `false`; what turned boxes put behind the back plane z = 0 is cut off there, the UVs with it. A leaning crystal can then start inside the wall it grows from: no gap at its foot, and no corner outside the block (page bounds end there). Works for quads whose one side lies behind the plane; any other one that reaches behind it is left out with a warning |
| `pick_in_block` | model | default `false`; the player targets the voxel only up to its block's top although it draws higher, so the next part of a plant can be aimed at through its leaves |
| `comment` | model, element | ignored |
| `from`, `to` | element | the box's corners, −16 … 32 each, `from` ≤ `to`; a box flat on one axis is one plane |
| `top` | element | `[x1, z1, x2, z2]`, −16 … 32: the box's upper end where it differs from the lower one, so its four sides lean and still meet in shared edges (the bands of a loose stone; DEC-1096). A side shows the part of its `uv` rectangle inside its leaning edges: the rectangle spans the side at its widest, nothing is squeezed. The box's own footprint counts as no `top`. Not for planes |
| `rotation` | element | one turn of the box: `origin` (texels), `axis` `x`/`y`/`z`, `angle` strictly between −90 and 90 (any value, not only Minecraft's 22.5 steps), `rescale` stretches the two other axes by 1 / cos(angle) so a turned plane still spans the block. A list of such turns is applied in order (`"rotation": [ { … }, { … } ]`), for a box that leans in two directions or a slanted face on a leaning box (the tips of the geode crystal clusters) |
| `faces` | element | `up`, `down`, `south` (+z), `north` (−z), `west` (−x), `east` (+x); a missing face is not drawn |
| `uv` | face | `[u1, v1, u2, v2]` in texels from the tile's bottom-left; a reversed pair mirrors. Without it, the part of the tile at the box's place, seen from outside |
| `rotation` | face | 0, 90, 180, 270: the tile turns clockwise on the face |
| `texture` | face | a slot, `"#name"` (below); without it the voxel's texture mode picks by box side |
| `cullface` | face | `up` … `east`: the face is drawn only when the neighbour on that side does not hide it. Without it the face is always drawn |
| `glow` | face | 0 … 255, the quad's glow (emissive look) |
| `light_emission` | face | 0 … 15, the least block light of the quad's corners |
| `ao` | face | `false` skips ambient occlusion for this quad |

There are no parent models and no blockstates: turned forms come from `Voxel.facing` and `topBottom` (Version 1.7),
which turn the baked quads.

### Baking (`VoxelModel.Bake`, at registry load)

- **Faces to quads.** Each face becomes one `QuadDef`: four corners in the order the vertex shader builds its two
  triangles, a UV per corner, the normal, up and right (the AO and corner-light axes, as before) and the flags.
  Element rotation turns the corners about the origin (Unity's left-handed sense, as an Euler angle).
- **Draw condition.** A face with a `cullface` goes into that direction's range (`VoxelDef.Up` …), a face without one
  into `Always`. A `cullface` that does not match the face's turned normal logs a warning and the face is drawn
  always, so a turned face is never culled by the wrong neighbour.
- **Left out.** A face of zero area (the top of a plane) and, with `cut_at_wall`, a face that is not cut to four corners, with a warning; a face of an unturned box that lies flat
  against another unturned box covering it whole (the faces between two stacked boxes) without one.
- **Textures.** `Voxel.TextureFor(slot, face)`: a named slot is one of `all`, `top`, `bottom`, `side`, `front`,
  `back`, `left`, `right` or an entry of `Voxel.textureSlots` (name and texture, for parts like a pickle's tip). A
  slot without a texture logs a warning and its face is not drawn. Without a slot the texture mode picks by the box
  side the face is on, and the biome tint follows that box side too (Version 1.13's face rule). The texture mode
  AllUnique (one texture per quad asset) is gone (DEC-657); no voxel used it.
- **Errors.** A voxel without a model, or with one that does not parse, logs an error naming the model, the key and
  the voxel, and draws nothing; the registry goes on.
- **Full cubes.** `VoxelDef.HidesNeighbourFaces` is set when the baked quads close all six block faces, each culled
  towards its side, as before.

### The quad table and the flags word

- **QuadDef** (`Data/Mesh/QuadDef.cs`, `QuadData` in `VoxelCommon.hlsl`) grows from 116 to 120 bytes by `flags`.
  `QuadRegistry` keeps every distinct quad once, compared by value (positions, normals, UVs, flags), so the models'
  quads share entries; the quad id the points carry is its index. Turned variants register turned copies, as
  before. The voxels register their quads by draw condition in the order always, right, left, up, down, front, back.
- **Flags** (`QuadFlags`, the `QUAD_*` defines in `VoxelGpuConstants.hlsl`): bits 0–7 glow, bits 8–11 least block
  light, bit 12 no AO. A plain face has 0. In `add_quads` (`PointBuilder.compute`) the point glows with the larger of
  the voxel's and the quad's glow; a quad with least block light has the red, green and blue corner light raised to
  it (`raise_block_light`, sky light unchanged), so a glowing tip lights itself in a dark cave without giving light
  to the world (that is still `Voxel.lightEmission`); a no-AO quad skips the eight `ao_occludes` reads and gets AO 0, for
  inner quads that would otherwise darken where they touch the ground. The baker sets bit 12 by itself for a quad whose
  normal, up and right all cut to 0 as integers (stones, crystals and other shapes that lean in every direction, and an
  axis that rounding leaves just under 1): its eight reads would all hit its own cell (DEC-1123).
- **Cost of a quad.** One GPU thread builds all quads of its voxel in turn, so a model's quad count is the length of
  that thread, however few such voxels a partition holds. A quad inside the voxel therefore reads no neighbour for its
  light (`[branch]` in `add_quads`); a `?:` or `&&` around the lookups would run them all, because HLSL evaluates both
  sides.
- **Random rotation.** For a model with `random_rotation` the registry appends the always-drawn pairs three more
  times, turned one, two and three quarter turns about the block's vertical centre line; `VoxelDef.Always` still
  counts one set. The GPU definition marks it with `RANDOM_ROTATION_BIT` (4) in its random-offset word (bits 0–1 keep
  `VoxelRandomOffset`), and `BuildPoints` adds `(column_hash >> 12 & 3) × count` to the range start. The hash is the
  random offset's (Version 1.14), split into `column_hash` and `plant_offset`, whose bits 0–11 it already used, so a
  plant with both shifts and turns by one hash, the same for every block of a column. Cost: three more sets of quad
  pairs per such voxel, nothing per point.

### The shipped models

Each model keeps the GUID of the shape asset it replaces, so the voxel assets only rename the field (`shape` →
`model`) and keep their reference. They bake to the quads the shapes had: the same corners with the same UVs and
normals (`VoxelModelTests.ShippedModels_BakeToTheQuadsOfTheShapesTheyReplace`); only the corner order of some quads
differs, which changes the triangle diagonal of a flat quad and nothing on screen.

| Model | Boxes | Used by |
|---|---|---|
| `Cube` | one full box, six culled faces | every block |
| `Half` | lower half, top always drawn, five culled faces; its top lies as a block's since the planks, before it showed the tile turned | every slab |
| `Layer` | 2/16 high, top always drawn | SnowLayer (stretched for its heights, Version 1.18) |
| `Torch` | a 2/16 stick 10/16 high, four sides and the top (UV 7…9, 8…10) | torch |
| `Flat` | one plane 1/16 in front of the back face, facing south | vines, wall moss, lichen |
| `Cross` | two planes turned ±45° about y with rescale | small plants, kelp |
| `CrossTall` | as Cross, 2 blocks high, the tile stretched over both | GrassFTall, SeagrassTall |
| `Fan` | four blades leaning out 21.4° about x and z | none (the coral fans until DEC-1119) |
| `WallFan` | two blades off the back wall at −22.5° and +10.4° about x | none (the coral wall fans until DEC-1119) |
| `SeaPickle1` … `SeaPickle4`, `TubeSponge` | 1 to 4 upright boxes, written by `Docs/Tools/box_shapes.py` (sides show the box's rectangle of the tile, the top its top row or the square above it) | sea pickles, tube sponge |
| `TubeWorm` (added for V6v S6, 2026-12-22) | eight leaning worms, each a tube and a slimmer plume that comes out of it (80 quads), written by `Docs/Tools/box_shapes.py`; five worms in the tile, three stand twice; `random_rotation`, so a group of tufts does not repeat | tube worm |
| `GypsumCrystalCluster` (added for V6c C5, 2026-12-23) | seven slanted crystals of unlike length and thickness that grow out of the back wall towards +Z (35 self-lit quads, no ambient occlusion; the shafts start inside the wall and `cut_at_wall` ends them on it), written by `Docs/Tools/box_shapes.py` (`WALL`); the voxel has facing Full and the top/bottom toggle, so it sits on floor, walls and ceiling in two looks each | gypsum crystal cluster |
| `AmethystCluster`, `QuartzCluster`, `CitrineCluster`, `CelestineCluster` (added for the geodes, 2026-12-23) | four to six leaning crystals each, a form of its own per crystal: a shaft of four sides and a four-sided tip cut out of the tile (8 quads a crystal: 48, 40, 32, 32; not self-lit), written by `Docs/Tools/box_shapes.py` (`Point`, `WALL`); the tips need the list form of `rotation`, the feet `cut_at_wall`; facing Full and the top/bottom toggle as above | the four geode crystal clusters |
| `MushroomRed`, `MushroomBrown`, `MushroomTan`, `BracketFungus` (added 2026-12-25, DEC-1098…1101) | tapering boxes: a stem (4 quads) in a cap with sloping sides, an underside and a top, with a rim of its own for red and brown (14 quads) and painted on for the three tan ones (30 quads); three half-round shelves out of the back wall towards +Z (27 quads). Boxes narrowed by `top`, so the leaning sides share their edges; written by `Docs/Tools/solid_shapes.py`. The faces use the texture slot `#body`; the voxel's `all` stays the flat sprite, which only the inventory icon shows. The mushrooms have `random_rotation` | the voxels of the same names (`Cross` and `Flat` before) |
| `CoralBranchPink`, `CoralBranchYellow`, `CoralBranchBlue` (added 2026-12-25, DEC-1102…1104) | a forked bush of leaning boxes out of one foot: four branches and eight twigs of 5 quads (60 quads), nine twigs for the yellow one (65 quads). Written by `Docs/Tools/solid_shapes.py`, texture slot `#body`, `random_rotation` | the standing corals of these colours, living and dead (`Cross` before); the dead ones have a grey tile |
| `CoralFanPink`, `CoralFanYellow`, `CoralFanBlue` (added 2026-12-25, DEC-1121) | a forked sea fan of three arms and six twigs (45 quads), a scroll of nine leaning panels with a second one inside (45 quads), a closed fan of seven ribs (35 quads). Written by `Docs/Tools/solid_shapes.py`, texture slot `#body`, `random_rotation` | the coral fans of these colours, living and dead (`Fan` before); the dead ones have a grey tile |
| `CoralWallFanPink`, `CoralWallFanYellow`, `CoralWallFanBlue` (added 2026-12-25, DEC-1120) | a leaning sea fan (45 quads), two half cups one above the other (40 quads), four veined leaves (44 quads). Written by `Docs/Tools/solid_shapes.py`, texture slot `#body`, `cut_at_wall` | the coral wall fans of these colours, living and dead (`WallFan` before) |
| `LooseStones` (added 2026-12-25, DEC-1095) | three stones, two with bevelled edges: five boxes narrowed by `top` (23 quads), tipped and turned with their stone; the feet lie up to 1.4 texels under the floor, so a tipped stone shows no gap; `random_rotation`; written by `Docs/Tools/box_shapes.py` (`STONES`). The faces use the texture slot `#stones`; the voxel's `all` stays the flat sprite, which only the inventory icon shows | Rock, RockMossy (crossed planes before) |
| `CubeGlowingShaded` (added for V6c C5, 2026-12-23) | as `CubeGlowing` (a full self-lit block), but its faces light themselves unevenly: top and x sides 15, z sides 14, underside 13. The face shade works on sky light only, so evenly lit blocks merge into one flat shape; the voxel's own light must stay at or below 13 | gypsum crystal |
| `LilyPad` (added in V6b S4, 2026-12-12) | one plane at y −1 texel, up and down faces, `random_rotation`: the voxel stands in the air above the water, whose top is lowered by 1.6 texels (1.11), so the pad lies 0.6 texel over the surface | lily pad |
| `Petals` (added in V6b S4, 2026-12-12) | one plane at y 0.25 texel, up face only, `random_rotation`; an inset top, so it takes the ground's smooth light and AO | pink petals |
| `PointedDripstone`, `PointedBasalt`, `Icicle`, each with `…Base`, `…Frustum` and `…Tip` (added 2026-12-25, DEC-1115…1117) | a piece of a bent rock column: rings of leaning sides, open at both ends, in the outline the piece below ends in. Dripstone and basalt: two rings of four sides (8 quads a piece); ice: one ring of six sides and a thinner cone of four beside it (10 quads, the tip 6). The top/bottom variant hangs. Written by `Docs/Tools/solid_shapes.py`, texture slot `#body`, `random_rotation` | the voxels of the same names (`CrossTurned` before) |
| `ReedsStraps`, `ReedsStems` (added 2026-12-25) | the lower part of the tall reeds. Dry: as CrossTall with `pick_in_block`, its planes 0.06 texel off the diagonals, because its leaves reach into the block of the top part, whose planes stand on them; cut at the block's top, the upper halves with `ao` false, so the ground's ambient occlusion has faded out at the joint (4 quads; the lower ones show the tile's lower half, `uv` counts from the bottom). Two dry ones on each other, which only the console can place, share their planes. In water (`Voxel.inLiquidModel`): as Cross, with the texture slot `stems` | tall reeds |

**In-liquid variants.** They draw the dry voxel's quads and take its target box, unless the voxel names an
`inLiquidModel`: then every orientation is baked from that model, with its own quads, target box and random rotation. The flora rules' drawn height still comes from the dry model, so keep a rule's plant in water to a model of one block.
Its faces take the voxel's textures or name one of its `textureSlots`.

### Removed

`VoxelShape`, `VoxelQuad`, `QuadDefinition` (with its custom inspector), the `Standard/Shapes` folder (9 shape and 32
quad assets, plus the 5 box shapes and their 65 quad assets of the ocean voxels, moved when master was merged in on
2026-12-09) and `Voxel.GetQuadsAndTextures`. `Docs/Tools/box_shapes.py` writes models now. `Voxel.model` replaces `Voxel.shape`; the voxel inspector shows the
model and the texture slots.

### Tests

- `VoxelModelTests`: the nine shipped models against the old quads, the five box models against the quads
  `box_shapes.py` wrote; parse errors name the model and the bad key or
  value; cullface picks the draw condition and a mismatched one warns; zero-area faces and inner faces drop; UV
  rect, rotation and mirror land on the right corners; auto-UV on a box side; element rotation with and without
  rescale; the flags word and the model's AO default; the registry's four random-rotation sets with the cull ranges
  after them; named texture slots and the warning for an empty one; a voxel without or with a broken model.
- `PointBuildTests.BuildPoints_QuadFlagsSetGlowLightAndAo` (GPU: glow, raised corner light and no AO on the flagged
  quad, a plain quad of the same voxel occluded by a stone) and `BuildPoints_RandomRotationTurnsPerColumn` (one of the
  four sets per column, the same up a column, all four over 64 columns). `BuildBlocks` takes any registry.
- `RenderDataTests.QuadDef_Is120Bytes`, `GpuConstantsTests` (the four new defines), `RegistryTests` (quads shared by
  value, flags part of the value), and the registry fixtures build models from JSON strings.
- The recorded hashes of `BuildPoints_MatchesRecordedPoints` pass unchanged: the four partitions (world bottom, the
  surface with every voxel type, the world top) give bit-identical points, quad ids included, because the baked
  quads come in the order the shape assets listed them and equal quads were shared before as well.

# Version 1.16 (Sky Over the Day, Pixel Sun and Moon, Stars, Blocky Clouds)

## Description

The sky was one blue gradient multiplied by the light tint, with a round sun disc: dawn and dusk turned it grey-brown
and the night was a flat dark blue. The owner picked a new sky on 2026-12-09 from offline mock-ups and judged it in
the game: colours of their own for day, dusk and night with a glow on the sun's side, an 8 × 8 pixel sun and moon with
a soft halo, pixel stars, and blocky clouds four blocks thick. Everything is drawn in the shaders; no art from packs.

- **Keys and blend** (`SkyPalette`). The sky material (`VoxelSky.mat`, shader `Engine/VoxelSky`) holds keys: horizon
  and zenith colours for day, dusk and night, the glow colour and strength, the star density, the sun and moon sizes
  and halos, and the cloud colours for day, dusk and night. Every frame `VoxelWorldRenderer.UpdateSkyGlobals` blends
  them by the sun's height (the y of the direction towards the URP main light): day once the sun is 0.35 high, dusk at
  the horizon, night 0.22 below it. The glow is strongest with the sun just under the horizon (−0.03) and gone 0.45
  away; the stars fade in from 0.05 to −0.2. `VoxelLightingGlobals.SetSky` hands the result to the shaders as globals
  in linear colour (`_VoxelHorizonColor`, `_VoxelZenithColor`, `_VoxelSkyGlowColor`, `_VoxelSkyParams`,
  `_VoxelSkyBodies`, `_VoxelSkyRotation`, `_VoxelCloudColor`). Without a sun light the sky stays at day and shows no
  bodies or stars; without a sky material it is plain white. The `DayNightCycle` needs no change: it turns the light.
- **One sky function** (`VoxelSky.hlsl`, included by `VoxelShaderCommon.hlsl`). `sky_color(dir)` is the gradient with
  the glow on the sun's side and low in the sky, the stars, the halos, the sun and the moon. The skybox draws it and
  the horizon fog uses it, so fully fogged terrain shows exactly the sky behind it, sun and stars included. The sky is
  no longer multiplied by the voxel light: the keys carry the night's darkness. The fog's sky colour is only worked out
  where the fog is above 0 (a dynamic branch); the horizon fog itself stays off in the shipped settings (world tour 3).
- **Sun, moon and stars** live in the sun light's own frame (`_VoxelSkyRotation`, the inverse of the light's
  rotation): the sun at −z, the moon at +z, so all three turn together over the day and the squares keep their edges
  along their path. The bodies are 8 × 8 texel squares (half-sizes 0.065 and 0.05 as tangents): the sun a yellow core
  in an orange rim that warms with the glow, the moon pale grey-blue with a darker rim and six crater texels. The
  stars are one square per chosen cell of a cube around the sky frame (160 cells per face edge, 4.5 % of cells), of
  their own size, place and brightness from a hash, faded out near the horizon.
- **Clouds** (`VoxelClouds`, shader `Engine/VoxelClouds`, material `VoxelClouds.mat`, `RendererSettings.cloudMaterial`
  and `clouds`). A 256 × 256 R8 cloud map (one texel per cell, two octaves of value noise that wrap, cloud above 0.6,
  about a third of the cells) is made once with the renderer's resources and set as the global `_VoxelCloudMap`. A
  full-screen triangle per camera, queued after the transparent voxels (`Transparent+100`), finds each pixel's ray,
  its span inside the layer (bottom at y 300, 4 blocks thick, cells 12 blocks, drifting 0.6 blocks per second along
  +x) and walks the cells with a 2D DDA (at most 64). The face it hits is shaded like a voxel face (top 1, bottom 0.72,
  x sides 0.9, z sides 0.82) in the cloud colour, with opacity 0.8 that fades out between 600 and 1200 horizontal
  blocks. The scene depth hides a cloud behind terrain as far as that terrain is not fogged, so mountains stand in
  front of clouds and fully fogged terrain shows the clouds behind it. The pass allocates nothing per frame.
- **Tests.** EditMode `SkyTests`: the blend is day, dusk and night at their heights with no jump at the horizon, the
  glow and the stars by the sun's height, `Evaluate` reads the material keys, no bodies or stars without a sun, the
  cloud cells are deterministic, cover 10–45 % and tile across the map's edges, a size that cannot wrap is refused,
  and the map is a point-filtered repeating R8 texture.

# Version 1.17 (Caustics Under Water)

## Description

Shallow sea, lake and river floors were hard to read: one flat colour under the water. The owner agreed
(2026-12-09) to try the light pattern of the surface waves (caustics) on faces under water, on its own branch, and
judges it in the game.

- **Which faces** (`PointBuilder.compute`, `casts_caustics`). A point carries the caustics flag (`packed.x` bit 31)
  when it is a face whose front voxel is a liquid that lets the sky's light through and does not glow (water, not
  lava; an in-liquid plant counts as its water), or a quad inside a voxel that stands in such a liquid (sea plants).
  Not the block of a plant that breaks the surface (`goes_on_above`: an in-liquid plant whose next part, with the same
  random offset, stands dry above it, as a tall reed; a quarter turn per column alone does not count, so a coral under
  a hanging column keeps its caustics). It reaches 0.1 blocks over the surface, so it takes the light of
  the part above and no caustics; else that strip showed as a band on the stem (AD-360).
  The liquid's own faces never carry it. The texture index keeps 14 bits (`get_tex_index` masks `0x3FFF`; a texture
  array holds at most 2048 layers). The flag is the cheap signal the shader needs: no world height test, so lakes and
  rivers above the sea get it and dry ground below the sea level does not.
- **Pattern** (`Render.VoxelCaustics`). A 256 × 256 single-channel tile made at start (no asset): the edges of a
  wrapping Voronoi diagram of 6 × 6 jittered cells, 1 on an edge and falling to 0 over 14 texels (squared). One tile
  spans 8 blocks (`CAUSTICS_PERIOD`). The shader samples it twice, the second copy turned, 1.27 times smaller and
  drifting the other way, and keeps the darker of the two: the lines break up and join as they drift. The
  brightness is cut into flat steps (`causticsSteps`, default 2: half and full) with crisp edges, like the flat
  shapes of the Kenney tiles; `causticsTexelsPerBlock` can snap it to chunky texels instead (0 = off).
- **Light** (`VoxelShaderCommon.hlsl`, `caustics_amount`, `calc_voxel_light`). The pattern multiplies the sky light
  part only: `sky light × (1 + pattern × weight × strength × fade)`. It so follows the sky light down into the
  water and with day and night, never lights a face that a torch lights alone, and `fade` takes it from full at
  `causticsSkyFull` (default 13) to nothing at `causticsSkyCutoff` (default 9), so deep water, trenches and caves stay dark. It keys on the
  sky light value, not a depth, so it works with any light loss per water voxel. `weight` is 1 on a floor, the side
  strength (default 0.4) on a wall or a plant's quad, 0 on a ceiling. The pattern is projected onto the horizontal
  plane along a slant (`CAUSTICS_SLANT`), so it runs on from a floor up the walls.
- **Cost.** Faces without the flag skip the two lookups (a branch per face, so the work stays coherent); the
  gradients for the mip level are taken before the branch. The keyword `VOXEL_CAUSTICS` (`multi_compile` in the
  forward passes of `SolidVoxel` and `CutoutVoxel`) compiles it out when off.
- **Settings** (`RendererSettings`, read every frame by `VoxelWorldRenderer` like the face shade): `caustics`,
  `causticsStrength` 1.2, `causticsSideStrength` 0.4, `causticsSkyCutoff` 9, `causticsSkyFull` 13, `causticsSteps` 2, `causticsSpeed` 1,
  `causticsTexelsPerBlock` 0. Off or strength 0 disables the keyword.
- **Owner picks (DEC-663, 2026-12-09).** On by default (the keyword switches it off), strength 1.2, full from sky 13
  and gone at sky 9. With the water's sky light falling one level per 3 water blocks, that is full down to about 6
  deep and gone at about 18 deep. The owner chose it over full from sky 12, gone at sky 7 (about 24 deep).
- **Measured cost (DEC-664, 2026-12-09; the owner said "measure, then merge").** `CausticsCostReport` (PlayMode,
  Report tier, explicit) renders the same views with the caustics on and off in 12 interleaved rounds, four
  1920 × 1080 views per frame, one focused Editor, and takes the median GPU frame time. Per view: a whole screen of
  shallow Ocean floor seen from just under the surface +0.234 ms (3.92 → 4.86 ms for four views), a river from
  above +0.030 ms, dry land (control) +0.010 ms. The ocean view is the worst case: every pixel is a face under
  water. The point build gets one more voxel lookup per face; it was not timed. `VoxelWorldRenderer.DrawCaustics`
  switches them off for one frame without touching the settings, for this comparison.
- **Tests.** `PointBuildTests.BuildPoints_CausticsUnderWater` (floor and wall under water, under a sea plant, not
  under lava, not in air, not the water's faces, sea plant quads yes, dry plant no, texture index kept);
  `CausticsTests` (the tile is deterministic, wraps without a seam and is a thin web; the texture wraps with mips;
  `CAUSTICS_PERIOD` matches; the setting switches the keyword). The recorded surface case of
  `BuildPoints_MatchesRecordedPoints` (partition 3, which holds water) was re-recorded, because faces under its water
  carry the flag.

# Version 1.18 (Snow Layers: Eight Heights, Occlusion)

## Description

A snow layer was 2/16 high, with SnowLayerHalf as a second height, and both drew wrong next to other blocks: they
cast ambient occlusion like full cubes, their top took a flat light, and faces against them that nobody could see
were still built. Version 1.18 (DEC-682…685, 2026-12-09) fixes the occlusion and gives a layered voxel all eight
heights of 2/16 each.

- **Heights are voxel ids** (`Voxel.layers`, `Voxel.layersFull`, `VoxelRegistry.RegisterLayerVariants`). A voxel with
  `layers` > 1 (SnowLayer: 7) gets height variants after the turned and the in-liquid variants: its model stretched
  in y by 2…n (`VoxelModel.Stretched`), named `std:SnowLayer#2` … `#7`; the eighth height is the voxel in
  `layersFull` (Snow). `VoxelVariantTable` keeps the heights of a base in consecutive ids
  (`LayersOf`, `LayerCount`, `WithLayers`). Base ids stay as they were; SnowLayerHalf is removed (the base ids after
  it move down by one). A layered voxel may have no facing, top/bottom or in-liquid variants.
- **Stacking** (`VoxelPlacement.Stacked`). Placing a layer on a layer of the same base adds the heights; eight or more
  becomes `layersFull`.
- **Floor height** (`VoxelDef.FloorHeight`, `VoxelModel.FloorHeight`). A model that is one unturned box from the
  floor across the whole block, all six faces present, has a floor height in texels (2 for one snow layer, 8 for a
  slab, 16 for a cube); other shapes have 0. A turned variant that moves +y has 0. The GPU voxel definition carries it
  after `HidesNeighbourFaces` and grows from 108 to 112 bytes.
- **Faces between layers** (`should_render_face`, `PointBuilder.compute`). Between two solid voxels with a floor
  height that do not hide faces, the up face is hidden (the one above covers it), the down face drawn, and a side
  face drawn only where the neighbour is lower. Before, only full cubes culled.
- **AO from full cubes only** (`ao_occludes`). A voxel darkens its neighbours' corners only if it hides faces (a full
  cube), so slabs, snow layers and plants no longer cast AO.
- **AO on inset tops: half a block** (DEC-687). The neighbour bits of an inset top come from the voxels at its own
  level (its own cell's neighbours, also for a slab, whose light comes from the cell above). A voxel there counts if
  its floor-standing box rises at least half a block (8 texels) above the top: a full block beside 1 to 4 layers or a
  slab, 5 to 7 layers beside a one-layer snow, never a lower layer. A graded weight (a 32-byte point with a u8 per
  corner) was built and dropped: the dark band it was meant for came from the uv blend below.
- **Corner AO and light blend by the face position** (DEC-688). The fragment shaders blended the four corner AO
  levels and the smooth corner light over the tile uv. A model face that turns or mirrors its texture (the layer
  top, then also the slab's, `"uv": [16, 0, 0, 16], "rotation": 90`) then put the corner values on the wrong corners, a dark diagonal
  half on every block. `fetch_vertex_data` now gives `faceUv`, the corner's place along `quad.right` and `quad.up`
  (0 to 1 across the block), and Solid, Cutout and Transparent blend AO and light over it. Cube faces render as
  before; the point format stays 28 bytes.
- **Inset tops** (`QuadFlags.Inset`, bit 13, `QUAD_FLAG_INSET`). A horizontal quad strictly inside the block that
  spans it in x and z (the top of a slab or a layer) carries the flag. `add_quads` lights it with the smooth corner
  light like a face, read from the voxel's own cell if that is not opaque (a snow layer) and from the cell in
  front otherwise (a slab, whose own cell is opaque); its AO reads the own cell's neighbours (above). Before, such a quad took the cell above's light and AO, or the
  flat inner light.
- **Generator** (`SurfaceRules.SnowLayers`, `SurfaceAction.CoverWith`). The snow cover depth is
  `1 + ⌊margin / snowLayerStep⌋` layers, where the margin is how far the column's temperature lies below the snow
  limit; rules can add (`cover_add`, drifts at a slope's foot) and cap it (`cover_max`, ledges and steps). Ice gets
  more snow the colder it is (`iceSnow`, capped by `iceSnowMaxLayers`). Snow on leaves stays one layer.
- **Tests.** `PointBuildTests.BuildPoints_SnowLayers_OcclusionLightAndHiddenFaces` (no AO from a layer, the
  half-block rule on its top, smooth light from the own cell, hidden faces between heights),
  `PointBuildTests.BuildPoints_FullBlocks_KeepTheClassicOcclusion` (random stone clusters keep their neighbour bits), `VoxelModelTests` (inset flag, floor height,
  stretch), `VoxelVariantTests` (seven heights + Snow, stacking, floor heights), `RenderDataTests` (112 B,
  offsets), `SurfaceRuleTests` (depth, drifts, caps, ice).

# Version 1.19 (The View From Under Water)

## Description

Under water did not feel like water (owner, 2026-12-09, after the S3a oceans): looking up, the sky, the blocky clouds
and the shore were seen crisp through the surface, and near blocks looked as in air, only dimmer. Two causes:

- The underwater fog measures the distance to the nearest face in the depth attachment, which holds the liquid's own
  faces. Looking up, it fogged only the few blocks to the surface, and the 60 % surface let the sky through.
- The clouds (`VoxelClouds.shader`) are drawn after the transparents with `ZTest Always` and test only the opaque
  depth texture, so they were drawn over the water surface.

The owner picked from in-game variants.

- **Snell's window and the mirror** (`TransparentVoxel.shader`, liquid forward pass, `!front` = seen from inside
  the liquid; `VoxelShaderCommon.hlsl`, `liquid_mirror_amount`). Seen from inside, a liquid boundary shows what lies
  beyond only within 48.6° of its outward normal (sin θ = 1 / 1.333, `SnellWindowCos` 0.661). Outside the window the
  face is opaque and shows the deep liquid: the fog colour, lit like the fog and darkened like the fog one fog
  length (1 / density) below the camera, as the fog pass darkens a ray looking down, at
  `underwaterMirrorBrightness` (1.0). Inside it, the face stays the see-through surface. Both keep half of the
  pattern's light and dark. The face's own normal is used, so a side face into an air pocket seen head-on is also a
  window.
- **The window's edge** is soft (`underwaterWindowEdge`, 0.12 in cosine) and bent by the surface's wave pattern
  (`underwaterWindowRipple`, 0.08): the pattern's brightness around its mean moves the cosine the mirror is judged
  at, so the edge breaks up in texel steps and moves with the waves.
- **The window fades with depth** into a glow (`liquid_glow_color`: the fog colour drawn 15 % of the way to the
  sky's light, times `underwaterWindowGlow` 1.6, so it can get brighter where the fog's blue is already full), fully
  at `underwaterWindowFadeDepth` (24 blocks), with a smoothstep. Its edge softens to at least 0.12 on the way.
- **Clouds under water** (`VoxelClouds.shader`, `liquid_window_clear`): their alpha is multiplied by how clearly the
  window shows the sky at their direction, so they appear only in the window and fade with it.
- **Colour shift** (`UnderwaterFog.shader`, `_UnderwaterAbsorb`; `VoxelPostProcessData.absorption`). The scene seen
  through the liquid loses light per block of path, per channel. The path runs from the surface down to the point
  and on to the eye. Water: (0.15, 0.04, 0.015), so red goes first, then green. The result is normalised by its
  largest channel, so only the hue shifts: the brightness is the voxel light's, which already falls with depth (sky
  light −1 per 3 water blocks, #144). Water's `sceneTint` 0.8 → 0.5 (the constant part) and `fogDensity`
  0.02 → 0.025, then 0.011 (owner 2026-12-10/11: see further; exp² fog reaches 1 / density, and the owner
  went from 0.018 (+40 %) over 0.014 (+80 %) to 0.011, about 2.3 times as far as 0.025).
- **Water colour.** The fog colour was the most saturated blue there is (0.02, 0.30, 1.0), so the mirror read as a
  neon plate. It is now (0.03, 0.30, 0.80) in Water.asset and `Biome.DefaultWaterFogColor`, and every biome's
  `WaterFogColor` but the Swamp's moved the same way (red +0.01, blue ×0.8), keeping their differences. A greener
  (0.04, 0.42, 0.85) was tried first and read too white.
- **No light shafts.** Three versions were tried and dropped on the owner's word (2026-12-10, "take them out"): an
  8-step march through drifting lit cells (read as glass slabs), streaks around the light at infinite distance like
  the sky (stood still on the screen while swimming), and soft world columns along the bent light sampled at 6
  distances (parallax right, still looked wrong in motion and was invisible at a strength that did not glare).
- **Vignette and wobble** (`underwaterVignette` 0.25, `underwaterWobble` 0.0006 uv). The fog pass samples the
  colour and the depth at a gently swaying uv and darkens the corners. The sway is weighted by the distance at the
  unshifted uv (none under 4 blocks, full from 16, full for the sky), so near blocks and the block at the crosshair
  stay still and stay sharp.
- **Eyes adjust** (`VoxelPostProcessHandler.Update`). Right after diving in, the fog is `underwaterAdjustDensity`
  (2.5) times as dense and thins to the liquid's own over `underwaterAdjustSeconds` (5 s, smoothstep). Out of the
  liquid it comes back at the same pace, so a short breath at the surface keeps most of it. Inspired by Minecraft's
  water vision.
- **Globals** (set by `VoxelPostProcessHandler.SetLiquidGlobals` every frame while the camera is in a liquid with
  fog, zero otherwise, also the value of an unset global):
  - `_VoxelLiquidView`: on, window cosine, edge, mirror brightness;
  - `_VoxelLiquidWindow`: fade, glow;
  - `_VoxelLiquidFogColor`: linear fog colour, a = the liquid's own light.
  Above water nothing changes: the DEC-119 surface and the horizon fog that meets the sky are untouched.
- **Settings** (`RendererSettings`, header "Under water", read every frame through
  `VoxelPostProcessHandler.ApplySettings` from `VoxelWorldRenderer`, like the caustics): `underwaterSurfaceMirror`,
  `underwaterMirrorBrightness`, `underwaterWindowFadeDepth`, `underwaterWindowGlow`, `underwaterWindowEdge`,
  `underwaterWindowRipple`,
  `underwaterVignette`, `underwaterWobble`, `underwaterAdjustSeconds`, `underwaterAdjustDensity`.
- **Owner picks (DEC-665, 2026-12-09).** Snell's window with the mirror (B, over the mirror everywhere, which is
  what Minecraft does), the colour shift with fog 0.025 (C), the window fading with depth, softer and narrower
  shafts than the prototype's (which read as glass slabs), vignette with a slight wobble, and the eyes adjusting.
  The shafts' strength was tuned afterwards: after in-game shots at 0, 1 and 2 the owner picked 0.5.
  Not picked: floating particles and a split waterline.
- **Owner picks after the review (DEC-665, 2026-12-10).** The first build's hard ring "looked weird" and the wobble
  seemed too strong. After an independent review
  and shots of four edges, the owner picked: edge C (soft 0.12, wave bend 0.08, mirror 1.0), the less neon water
  colour with the mirror as dark as the deep water, the glow toward the sky's light with the fade at 24, red absorbed
  at 0.15, vignette 0.25, and the wobble at 0.0006 only in the distance. After the confirm shots the owner found the
  shafts wrong in motion (fixed to the screen) and too strong, and the water too white: shafts as world columns at
  0.3, water colour K (0.03, 0.30, 0.80) and the glow only 15 % towards the sky's light. The columns still looked
  wrong in motion, so the owner had the shafts removed altogether. Last, the owner asked to see further:
  `fogDensity` 0.025 → 0.011, picked from in-game shots at 0.018, 0.014 and 0.011. Seen from above, the surface
  now hides what the fog would (Fresnel and sight), and water tops get anti-tiling and gentle shading waves (owner
  2026-12-11).
- **Cost.** No new pass and no per-frame allocation:
  - the mirror is a few ALU ops in the liquid's forward pass, on faces seen from inside only;
  - the clouds take one more multiply;
  - the colour shift, vignette and wobble are a few ops in the existing full-screen fog pass, which runs only under
    water;
  - the distance-weighted wobble reads one more depth sample;
  - seen from above, a water top adds the Fresnel term, the sight fade (the scene-depth read was already there),
    four sine swells and one value noise; the turned second pattern sample replaces the old one.
  `UnderwaterCostReport` (PlayMode, Report tier, explicit) measures the look against the plain one
  (`VoxelPostProcessHandler.PlainLook`, which also turns off the look from above) in 12 interleaved rounds, four
  1920 × 1080 views per frame, one focused Editor. Measured 2026-12-11 on 24c8ae78 (DEC-666), GPU median on /
  plain for four views, cost per view: 3 above the sea at the horizon 5.544 / 5.429 ms, **+0.029 ms**; 2 deep along
  the floor 8.371 / 8.331 ms, +0.010 ms (only 67 + 46 frames gave GPU times there); 2 deep looking up 5.006 /
  5.020 ms, −0.003 ms; 20 deep ahead 5.463 / 5.441 ms, +0.006 ms.
- **Tests.**
  - `WaterRenderingTests`: `WaterAsset_LosesRedFirstUnderWater`, `SnellWindow_MatchesWatersCriticalAngle`,
    `LiquidView_EdgeSoftensAndMirrorDarkensWithDepth`, `WindowFade_RunsFromClearToGlow`,
    `AdjustedDensity_StartsDenseAndEasesToTheLiquids`;
  - `RenderDataTests.VoxelShader_CompilesWithoutErrors` now also covers `Engine/VoxelClouds` and
    `Hidden/Engine/UnderwaterFog`.

# Version 1.20 (Collision at Partial Height, Targeting Every Voxel)

## Description

Snow layers had no collision (the player sank through them), a slab collided as a full block, and the player's ray
was a physics raycast against the chunk colliders, so voxels without collision (plants, corals, kelp, snow layers)
could not be broken, placed against or picked. Version 1.20 (DEC-690…694, 2026-12-10) fixes both.

- **Collision height** (DEC-691, `CMeshBuildJob`). The collision mask holds one byte per voxel: the height of its
  collision box in texels (0 = none, 16 = a full block; a voxel with a floor height below 16, such as a snow layer
  or a slab, collides up to that height). Along y a voxel gets a top face at its height unless it is a full block under
  another collision box, and a bottom face unless a full block lies under it. Along x and z it gets a side face where
  its neighbour is lower, from the neighbour's height up to its own. Greedy merging joins only faces with the same
  height range, and a side face that covers part of its cell does not merge upward (it would bridge the gap to the
  cell above). Full blocks mesh exactly as before. SnowLayer has collision now; a turned slab (floor height 0)
  still collides as a full block.
  A voxel that is not solid takes its collision box from `Voxel.collisionHeight` (texels, 0 = a full block; DEC-753,
  2026-12-12): the registry writes it into `VoxelDef.FloorHeight`, which the shader reads only for solid blocks. The
  lily pad collides on a box 1 texel high, so the player stands on it.
- **Step offset 0.55** (DEC-692; since 1.33 the box of `PlayerMovement.md`, from the ground only). The player walks up a slab and up
  to four snow layers without jumping.
- **Voxel ray** (DEC-690, `VoxelRaycast`, `VoxelRegistry.TargetOf`). Breaking, placing, picking and the looked-at panel
  walk the grid cells along the camera ray (a DDA, reach 5 m) and test the ray against each voxel's target box: the
  bounds of every quad the voxel can draw (all quarter turns of a randomly turned shape), shifted like the drawn
  quads for a randomly offset plant (`VoxelRaycast.PlantOffset` mirrors `column_hash` and `plant_offset`). Air and
  liquids have no target box, so the ray passes them; an in-liquid variant draws its dry voxel's quads and gets its
  box. A box the ray starts inside is not hit. The physics colliders are no longer used for targeting.
- **Placing** (`VoxelPlacement.PlaceCell`). A click on a voxel without collision (grass, a flower, a coral) places into
  its cell; a layer clicked from above with the same layered voxel stacks in its cell; any other click places in
  front of the hit face. With the box the check that keeps a block out of the player asks the mover (`VoxelBoxMover.CanPlace`,
  `PlayerMovement.md`). A cell
  that holds a voxel with collision is never replaced unless the placed voxel stacks onto it
  (`VoxelPlacement.CanReplace`): the top of a snow layer seen at a slant can name a cell the ray never crossed.
- **Selection outline** (DEC-693, `VoxelEditor`, `TargetOutline.shader`). The hit box gets a thin dark frame: a
  twelve-edge line mesh drawn each frame after the opaque voxels, depth tested and pulled 0.01 towards the camera so
  the edges show on the box's own faces.
- **Tests.** `ColliderMesherTests` (a partial voxel up to its height, merges, the step between two heights, a layer
  on a block, stacked layers, a block beside a layer), `VoxelRaycastTests` (faces, a layer's height, plants and
  liquids, the start inside a box, the reach, shifted plants), `VoxelVariantTests` (target boxes of the shipped
  voxels, snow layers collide), `HudTests` (placing through the new ray).

# Version 1.21 (Light Lost per Water Block)

## Description

The owner's goal (2026-12-11): bright, vibrant shallows and dark deeps. Under 1.19, pink and yellow coral on the
Coral Reef shelf (9–11 deep) read dark purple and olive. A flat tint (`sceneTint` 0.5) halved red at every depth,
even 1 block below the surface, and the colour shift moved only the hue, normalised by its largest channel. A
first fix with less red loss (#170) brought some colour back but was "still way off", and it was closed. A live
sketch of real light loss per block had "the right direction"; its values were picked live (DEC-695…698, which
also close DEC-643).

- **Light loss** (`UnderwaterFog.shader`, `_UnderwaterLightLoss`). What is seen through the liquid loses light per
  block of path, per channel, as real brightness: `seen = scene × exp(−k × path)`. The path runs from the surface
  down to the point and on to the eye, as in 1.19. The hue-only shift and `VoxelPostProcessData.absorption` are
  removed.
- **Loss from the water colour** (`UnderwaterFogFeature.LossPerChannel`). A channel at a fraction f of the fog
  colour's brightest channel loses `base + strength × −ln f` per block (−ln f capped at 4). The fog colour is the
  biome-averaged one, so ocean blue loses red first, then green, and a green swamp keeps its green. Water:
  `lightLossBase` 0.005, `lightLossStrength` 0.0065. Ocean blue (0.03, 0.30, 0.80) loses about R 0.026, G 0.011
  and B 0.005 per block.
- **No flat tint.** Water's `sceneTint` 0.5 → 0; blue comes only with the path. The field stays for other liquids.
- **Fog** 0.011 → 0.008 (see further). Its darkening with depth (0.03) and the voxel sky light in water (−1 level per 3
  blocks) stay. From above, the surface's sight (1 / fog density) grows from 91 to 125 blocks.
- **Model** (a block 6 blocks away, R / G / B, voxel light included): 1 deep about 0.83 / 0.92 / 0.97, 10 deep about
  0.40 / 0.51 / 0.57 and 40 deep about 0.04 / 0.07 / 0.10. Under 1.19 the same block read 0.20 / 0.57 / 0.99,
  0.03 / 0.25 / 0.53 and 0.00 / 0.02 / 0.08.
- **Cost** (DEC-699, `UnderwaterCostReport`, look vs plain, one focused Editor): per 1920 × 1080 view +0.014 ms
  above the sea, +0.028 ms 2 deep along the floor, −0.073 ms 2 deep looking up, −0.003 ms 20 deep: within noise, as for
  1.19 (DEC-666).
- **Tests.** `WaterRenderingTests`: `LossPerChannel_FollowsTheLiquidsColour` (ocean and swamp, cap, off), and
  `WaterAsset_LosesRedFirstUnderWater` (red before green before blue, the picked values, no flat tint).

# Version 1.22 (Seeing Out of the Water)

## Description

Under 1.19 the surface seen from below hid much of the world above it (owner, 2026-12-12: the view out was far less
clear than the view in). The mirror around Snell's window was opaque everywhere, and the clouds were painted over the
water surface instead of behind it. The owner wanted to see much more out of the water, with the view from above as
it is. Real water and Minecraft were compared: real water is clear inside the window and a full mirror outside it;
Minecraft has neither and draws the surface from below as from above. The owner picked a mix, tuned over several
rounds of in-game sheets (S3a3 notes, `s3a3-water-transparency/`).

- **The window as from above** (`TransparentVoxel.shader`, liquid forward pass, `!front`; `underwaterSurfaceAlpha`, a
  factor on the surface's own alpha, 1). Inside Snell's window the surface is as opaque as from above (0.8 tile × 0.6
  Water `surfaceAlpha` = 0.48), its tint and pattern included, so water is equally transparent from both sides and
  reads as water, not glass. On the way there a build clear but for Fresnel's reflection read as glass, and 0.6 and 0.7
  of the alpha were "still too transparent". The factor goes from 0.05 to 1.5 for live tuning. Without the mirror
  (`underwaterSurfaceMirror` off) only the factor applies, in every direction. As under 1.19 the window fades into its
  glow with depth, fully at `underwaterWindowFadeDepth` (24); the owner missed that glow when a build kept the window
  clear.
- **Window and mirror are one curve** (`liquid_mirror_opacity`, `VoxelPostProcessHandler.MirrorOpacity`). The soft,
  wave-bent edge of 1.19 at 48.6° switches only the colour, from the surface's to the mirror's (the deep liquid, as
  dark as the fog). The opacity runs on from the surface's own at the edge, so there is no jump, and grows towards
  `underwaterMirrorOpacityFar` (1) by two terms, either of which can close the mirror: the distance d from the eye to
  the point of the surface looked at, exponentially as light is lost along a path through water, 95 % of the way at
  `underwaterMirrorDistance` (D, 24 blocks), and the angle past the edge, 0 at the edge and `underwaterMirrorAngle` (1)
  at grazing: `grown = 1 − e^(−3 d / D) · (1 − angle · (1 − cos / cos_window))`, `opacity = lerp(start, max(start, far), grown)`, never below the surface's own opacity, with the angle term
  clamped, `saturate(1 − cos / cos_window)`.
  Close to the surface and just past the edge the shore and sky show through the mirror, dimmed and blue; towards the
  horizon, far off and from deep down it is a mirror. Earlier builds had a floor of 0.65 near the eye and a smoothstep
  over 48 blocks; the owner asked for the exponential and for the angle, and then for one curve instead of the edge and
  a separate mirror opacity.
- **Clouds after the skybox, with depth** (`VoxelClouds.shader`, LightMode `VoxelClouds`; `VoxelGlassFeature`, pass
  "Voxel Clouds" at `AfterRenderingSkybox`, before the glass). Under 1.16 the clouds were a full-screen pass after the
  transparents that wrote no depth, so they were painted over every water surface and glass in front of them; under
  1.19 only the window faded them (`liquid_window_clear`, removed). Seen through the window they stayed crisp white and
  made it read as glass. Now they are drawn right after the skybox, still testing the opaque depth copy for terrain in
  front, and where a cloud is at least half opaque (`DEPTH_ALPHA` 0.5) and in front of the terrain it writes its own
  depth (`SV_Depth`, elsewhere the terrain's depth unchanged). Every transparent drawn later sorts against it: from
  below, the water surface and its mirror cover the clouds as they cover the world above; seen from above the cloud
  layer, water and glass behind a cloud are hidden. A transparent behind a cloud thinner than 0.5 still blends over it
  (the clouds fade between 600 and 1200 blocks). The owner asked for this general fix over a first one that moved the
  clouds before the transparents only while the camera was in a liquid.
- **A near veil** (`UnderwaterFog.shader`; `underwaterNearHaze`, 0.15; `_UnderwaterExtras.w`). In a shallow river the
  water's light loss per block (1.21) and its exp² fog barely act within a few blocks, so a dive looked as in air. A
  veil of the fog's colour now builds up over the first blocks, `fog = 1 − (1 − h (1 − e^(−dist/2))) e^(−d²)`, 95 %
  at 6, and then stays, so the far fog keeps its curve. It also lies over the window a few blocks up. The owner
  picked 0.15 of 0.15 / 0.25 / 0.35; counting at least 24 blocks of water for the light loss hardly showed, and haze
  growing with distance washed out the open sea. `PlainLook` turns it off.
- **Only clear liquids show the window and mirror** (`VoxelPostProcessData.surfaceWindow`, on by default, off for
  lava; `VoxelPostProcessHandler.MirrorOn`). Lava is opaque from above, and the mirror turned its surface seen from
  below into a flat orange band. Without it, lava's surface from below keeps its own texture, as from above, so
  the view from inside matches the view from outside, which is what the owner asked for. The near veil stays on but
  does not show in lava, whose own fog covers it.
- **Nothing is seen in lava** (`Lava.asset`: fog density 0.2 → 1.5, colour (1, 0.39, 0.12) → (1, 0.13, 0.015)). The
  owner wants only a hot red-orange inside lava, with no sight at all. At 0.2 the exp² fog stayed thin for the first
  blocks (30 % at 3), and the liquid's own faces write depth, so the lit walls and the glowing surface overhead showed
  through. At 1.5 the fog is 89 % one block away and solid from two; the glowing surface and a wall right by the eye
  still show faintly, which the owner picked over a flat 3. The colour read as a pale tan because the fog pass takes
  `fogColor`'s numbers as linear (`Material.SetColor` converts only properties the shader declares, and the fog shader
  declares none), while the mirror and glow get `.linear`. Lava has no mirror, so its asset now holds the red-orange as
  drawn; water keeps its tuned look, and the mismatch is a follow-up (a before/after of every water look first).
  When the fog pass takes `FogColor.linear`, lava's colour goes back to (1, 0.39, 0.12) in the same change, or it
  turns crimson. Done in 1.28.
  `LavaAsset_HidesEverythingFromInside` holds the density and the colour.
- **Globals.** `_VoxelLiquidWindow.w` = the factor on the surface's alpha (0 = not in a liquid); new
  `_VoxelLiquidMirror`: far opacity, the 95 % distance, the angle's strength, w spare. `PlainLook` turns the mirror off
  and keeps the full alpha, so the cost report's baseline keeps the plain look.
- **Owner picks** (DEC-757…759, 2026-12-12): only the view from below changes (757); the mirror grows exponentially
  with the distance to the surface point, 95 % at 24 blocks, and with the angle past the edge, strength 1, as one curve
  with the window (758); the window as opaque as from above, the soft edge and the glow with depth of 1.19, and the near veil 0.15 (759). The
  cost (DEC-760, 2026-12-12) is within noise for the look (−0.028…0.000 ms per 1920 × 1080 view under water,
  −0.007 above) and +0.030…0.056 ms per view for the whole cloud pass after the skybox.
- **Above water** the surface is unchanged; the clouds' new place in the order changes only what lies behind them.
- **Tests.** `WaterRenderingTests`: `MirrorOpacity_GrowsWithDistanceToTheSurfacePoint`,
  `MirrorOpacity_GrowsWithTheAnglePastTheWindowsEdge`, `LiquidWindow_FadesIntoTheGlowAndCarriesTheSurfacesAlpha`,
  `OnlyClearLiquids_ShowTheWindowAndMirrorFromInside`;
  `RenderDataTests.CloudShader_IsDrawnByTheFeaturesCloudPass`.

# Version 1.23 (Biome Air Fog)

## Description

The cloud forest has a light mist of its own (WorldGen v2 DEC-726, DEC-792, AD-186, AD-204). It reuses the horizon-fog
path of every voxel shader, so there is no new pass.

- **Data.** `Biome.FogColor` (sRGB) and `Biome.FogDensity` (per block, 0 = none). `VoxelWorld` keeps them per biome id
  as linear colour and density (`BiomeAirFog`), next to the tint and water-fog palettes. Only the cloud forest has one:
  (0.82, 0.86, 0.84), 0.004.
- **Camera side** (`VoxelPostProcessHandler`). When the camera enters a new column (or the biome palettes change), the
  target is the density mean over the 16-block square around it, the colour weighted by density
  (`AverageBiomeFog`); a column whose biome is not known yet keeps the last target, and while any of the 16 sampled
  columns is not loaded the square is sampled again each tick (so a still camera after a teleport or spawn gets its
  fog once the chunks arrive). The target is scaled by the camera's sky exposure, the sky light at its voxel from 2
  (none) to 8 (all; `SkyExposure`), so a cave under the cloud forest has no mist, and by the camera's height over the
  first voxel below it that is not air: all up to 30 blocks, none from 60, linear between (`HeightFade`, DEC-797), so
  the fog lies on the land and a flight high over the forest leaves it. The shown fog settles toward the
  target with 63 % in `RendererSettings.biomeFogSeconds` (1.5 s, `SettleAirFog`), so a border fades instead of popping;
  entering from clear air it takes the mist's own colour at once and only the density grows.
- **Globals.** `_VoxelBiomeFog` = linear colour and density; `_VoxelBiomeFogParams` = `biomeFogMax` (0.8, the most of a
  view the mist takes), `biomeFogSkyVeil` (0.3, how much of the low sky and the clouds it veils), `biomeFogIntoSky`
  (off: lerp to the mist's own colour; on: to the sky colour), w = the veil's strength, the shown density against the
  densest biome fog (`SkyVeilStrength`), so the low sky and the clouds mist over with the terrain mist and clear with it
  instead of jumping at the first trace of fog. The density is 0 while the camera is in a
  liquid (the underwater look applies there) and when `RendererSettings.biomeFog` is off.
- **Shaders** (`VoxelShaderCommon.hlsl`). `apply_horizon_fog` first lerps to the mist by
  `max · (1 − e^(−density · distance))`, its colour lit by `max(sky brightness · tint, ambient)` so it darkens at night,
  then applies the horizon fog as before; the horizon fog's colour is the veiled sky (`veiled_sky_color`). A
  surface without sky light (`face_sky_light`, the corners over the face, as for the light; `biome_fog_exposure`, the
  camera's ramp 2–8 as `BIOME_FOG_SKY_MIN`/`_FULL`) gets the mist without the first 24 blocks of the way
  (`BIOME_FOG_CLEAR`, DEC-1225): a cave wall near the camera is neither veiled nor lit up, and a cave mouth further away
  lies behind the mist as the rock around it does, not as a black hole in it. The horizon fog and the liquid fog stay as
  they were. It is a few additions on values the light already reads, inside the fog branch.
  `VoxelSky.shader` draws the veiled sky and `VoxelClouds.shader` lerps the clouds toward the mist by the same veil, more
  toward the horizon.
- **Owner pick** (DEC-792, 2026-12-13, an A/B of off / 0.004 / 0.008 / 0.012 / into the sky in the cloud forest):
  0.004 in its own colour, a light haze with the near trees clear.
- **Cost** (DEC-796, `BiomeFogCostReport`: fog on vs off in 12 interleaved rounds, four 1920 × 1080 views per frame,
  one focused Editor): +0.176 and +0.188 ms per view in two runs, in the cloud forest at eye height with every pixel
  covered; the views from 16 and 46 above the ground gave no GPU times. Outside a fog biome the shaders skip the mist
  on a uniform branch. Accepted by the owner.
- **Tests.** `BiomeAirFogTests`: `AirFog_AveragesTheDensity_AndWeighsTheColourByIt`,
  `AirFog_SettlesOverItsSeconds_AndFadesInWithItsOwnColour`, `AirFog_CountsTheLoadedColumns_SoAPartlyLoadedSquareIsSampledAgain`,
  `SkyVeil_GrowsWithTheDensity_AndCavesGetNoMist`, `AirFog_FadesOutAboveTheGround`, `Shaders_KeepTheMistOffNearCaveWalls_AndDrawItInFrontOfFarCaveMouths`, `ShippedBiomes_OnlyTheCloudForestHasAFog`.

# Version 1.24 (Cut-Out Points in Their Own Layer)

## Description

With the flora, draw 12 missed 120 fps while standing over a forest: p95 9.7 ms, every frame over 8.33 ms, 2.9 ms
without the flora. A render probe in the player (below) found the GPU the limit and the work vertex-bound: the
transparent buffer held the leaves and was drawn by the cut-out material and by every pass of the transparent
material (liquids, liquid depth, glass, glass over liquids), so each leaf point went through the vertex shader about
five times and was collapsed to nothing in four of them (the Version 1.11 scheme). Version 1.24 (DEC-807 in
`Docs/Decisions.html`) gives the cut-out points a buffer of their own.

- **Layers.** `VoxelRenderConstants.RenderLayerCount` is 4: solid 0, transparent 1, foliage 2, cut-out 3
  (`RenderLayerCutout`). `PointBuilder.compute` writes a transparent-layer point whose voxel has `AlphaCutout` to
  `_CutoutPointsOut` and every other one to `_TransparentPointsOut`; a build slot's point counts and their readback
  have four entries. `CopyPoints.compute` copies the fourth list into the cut-out pages (`_CutoutPages`);
  `CopyPointsHandler` keeps its managers, page buffers and shader ids per layer.
- **Draws.** `VoxelWorldRenderer` has a fourth `RenderBufferManager`, drawn by `RendererSettings.cutoutMaterial`
  only. The transparent manager has only the transparent material. `RenderBufferManager.WithCutoutPass` is gone;
  `VoxelWorldRenderer.WarnIfNoCutoutMaterial` warns when the cut-out material is missing (leaves would not be drawn).

  | Layer | Material (shader) | Queue | What it draws |
  | --- | --- | --- | --- |
  | Solid | `VoxelSolidMat` (`Custom/VoxelShader`) | Geometry | everything |
  | Transparent | `VoxelTransparent` (`Custom/TransparentVoxel`), its passes as in 1.11 | Transparent and the glass feature | liquids and glass |
  | Foliage | `VoxelFoliage` (`Custom/CutoutVoxel`, `_VoxelPass` 0) | AlphaTest | everything |
  | Cut-out | `VoxelCutout` (`Custom/CutoutVoxel`, `_VoxelPass` 3) | AlphaTest | the leaves |

- **Look.** No change: the points are the same, only their buffer is (the recorded point hashes of
  `PointBuildTests` did not move). The face rules of 1.11 stay; two cut-out blocks still share one face.
- **Memory.** The cut-out layer starts with two render buffers (`CutoutInitialBuffers`, as `SolidInitialBuffers`: a
  buffer made mid-flight allocates), each 1024 pages × 256 points × 28 B ≈ 7 MiB plus its page tables; it then
  grows like every layer. The transparent layer, which held the leaves before, now needs fewer buffers. Each build
  slot has a fourth point output of `MaxPointsPerPartition` (98304) × 28 B ≈ 2.6 MiB, so a slot's point outputs
  grow by a third (about 8 → 11 MB per slot, 66 → 88 MB for the 8 slots of draw 12). `GpuMemory` counts the
  cut-out buffers with the transparent ones (`TransparentBuffers`, their bytes in `RenderBufferBytes`) and the
  fourth output in `BuildSlotBytes`. Not timed again: the extra buffers are made at start and do not change the draws.
- **No cut-out material.** A layer without a material draws nothing (`RenderBufferManager.Draw` returns), so a
  missing cut-out material leaves the leaves out after one warning instead of failing every frame.
- **Probe switches** (off in the game). `RenderBuffer.Draw` takes a mask of materials to skip and a distance:
  `PageCulling.compute` skips a page whose box is wholly farther away (`_CameraPosition`, `_MaxDistanceSq`, 0 = no
  limit). `VoxelWorldRenderer.DiagnosticSkipMaterials` and `DiagnosticMaxDistance` set them per layer.
  `PointBuilderHandler.DiagnosticHideCutoutPairFaces` (`_HideCutoutPairFaces`) hides the face between two cut-out
  blocks at the next build; that was lever B, not taken (DEC-808).
- **Render probe** (`RenderProbe`, player flag `-renderprobe`, with `-renderprobe-out <file>`, `-renderprobe-draw`,
  `-renderprobe-label`, `-renderprobe-seconds`). It loads the world at the goal run's stand pose (`GoalRunRig`), waits
  until the world is built, then measures each variant for 4 s after 1.5 s of warm-up: a layer or material off, half
  render scale, a distance cull, and in a second world the hidden pair faces. Per variant it writes frame and GPU p50
  and p95, CPU main and render thread, draw calls, SetPass calls, visible points per layer and frames without focus,
  and takes a few screenshots. GPU times need `PlayerSettings.enableFrameTimingStats`: the goal-run build turns it on
  for one build with `-goalrunFrameTiming`, and `build-info.txt` says "frame timing stats: on/off". Measure without
  it for the goal run. Given places and the reach count: 1.32.
- **Measured** (draw 12, stand pose, release Mono player, focused). Before: GPU p50 9.48 ms; transparent material off
  4.52, the whole transparent layer off 2.59, half render scale 9.26 (not pixel-bound). With 1.24: GPU p50 4.66 ms,
  frame p95 9.75 → 4.91. Goal run: draw 12 stand p95 9.72…9.78 → 4.94 / 4.96 ms, flight 80 8.11…8.15 → 4.55,
  draw 6 stand 2.80 → 1.44 / 1.45; no frame over 16.67 ms in a judged phase.
- **Tests.** `PointBuildTests` merge the transparent and cut-out outputs (`MeshLayerPoints`), so the recorded counts
  and hashes still hold for three mesh layers; `CopyPointsTests` copies four layers;
  `RenderDataTests.TransparentLayer_WithoutCutoutMaterial_Warns` calls `WarnIfNoCutoutMaterial`.

# Version 1.25 (Indexed Quads)

## Description

After 1.24 the GPU was still the limit at draw 12, and the work was vertex-bound: half the render scale saved only
0.16 ms. Each quad went through the vertex shader six times, once per vertex of its two triangles (`vertexID / 6`,
the scheme of 1.3), so the two shared corners were computed and exported twice. Version 1.25 (DEC-809 in
`Docs/Decisions.html`) draws every voxel layer indexed, so the GPU reuses the shared corners and the vertex shader
runs four times per quad.

- **Index buffer.** `GpuCuller.QuadIndices` is one static 32-bit `GraphicsBuffer` (`Target.Index`) made with the
  culler: quad q is the triangles 4q, 4q+1, 4q+2 and 4q+2, 4q+1, 4q+3, for every point of a full render buffer
  (`QuadIndexCount` = 1024 pages × 256 points × 6 = 1,572,864 indices, 6.3 MB). Every buffer, camera and layer
  shares it; `GpuCuller.GpuBytes` counts it.
- **Draw.** `RenderBuffer.Draw` calls the index-buffer overload of `Graphics.DrawProceduralIndirect` (main and
  shadow pass).
- **Args.** The indexed layout has five words: index count, instance count, start index, base vertex, start
  instance. The visible page count moves from [4] to [5] (`CullList.ArgsCount` 6, `VisibleCountIndex` 5;
  `GraphicsBuffer.CopyCount` writes there), and `WriteArgs` writes the index count, visible pages × 256 ×
  `INDICES_PER_QUAD`.
- **Vertex pulling.** `fetch_vertex_data` takes `slot = vertexID / VERTICES_PER_QUAD` and
  `corner = vertexID % VERTICES_PER_QUAD`; corner c is the quad's `position0c` and `uv0c`, the same triangles
  00-01-02 and 02-01-03 as before. Unused slots of a page still put all corners on one point.
  `VERTICES_PER_QUAD` (4) and `INDICES_PER_QUAD` (6) are in `VoxelGpuConstants.hlsl`, mirrored by
  `VoxelRenderConstants.VerticesPerQuad` and `IndicesPerQuad` (`GpuConstantsTests`).
- **Look.** No change. A screenshot diff against the 1.24 build at eight poses (leaves, river, sea, glass in the sea,
  underwater) differs on land only as much as two sessions of the same code do; the remaining differences are
  the water, caustics and clouds, which move with time. The point hashes of `PointBuildTests` did not move.
- **Measured** (goal run of the release Mono player, two focused runs, against the 1.24 gate): draw 12 stand p95
  4.94 / 4.96 → 3.75 / 3.73 ms, flight 80 4.55 → 3.56 / 3.54, flight 40 3.13 / 3.19 → 2.71 / 2.70; draw 6 stand
  1.44 / 1.45 → 1.24 / 1.23. No frame over 16.67 ms in a judged phase.
- **Tests.** `GpuCullingTests` reads the index count at [0] (visible pages × points × `IndicesPerQuad`) and checks
  that start index, base vertex and start instance are 0.

# Version 1.26 (Back-Face Pages)

## Description

After 1.25 the frame at draw 12 was still vertex-bound, and about half of the solid points in view faced away from
the camera: the rasteriser dropped them (Cull Back), but only after the vertex shader had run for them. Probe P4 of
the render survey dropped those quads in the point builder and saved 1.01 ms GPU at the goal run's stand pose,
pixel-identical. The points were appended in thread order, so a page held every direction and no page could be
skipped as a whole. Version 1.26 (DEC-810 in `Docs/Decisions.html`) groups the solid points of a partition by face
direction, so most pages hold one direction, and skips the pages that face away.

- **Face direction.** `face_direction` (`VoxelCommon.hlsl`, mirrored by `FaceDirections.Of`) gives a quad
  direction 0…5 (+x, −x, +y, −y, +z, −z) when its four corners lie on one plane of that axis, taken from the
  normal, which follows the winding of the triangle 00-01-02. Every other quad (diagonal plants, models off the
  axis planes) is direction 6, "other". `FACE_DIRECTION_COUNT` 7 and `FACE_DIRECTION_OTHER` 6 are in
  `VoxelGpuConstants.hlsl` (`GpuConstantsTests`).
- **Counts.** `PointBuilder.compute` counts each written solid point per direction into the read-back buffer, after
  the four point counters (`_SolidFaceCountsOut`, zeroed before each build). `PointBuilderHandler.SolidFaceCounts`
  hands them to the copy when they add up to the solid count; otherwise (never seen) the points keep their build
  order and the pages get no mask.
- **Copy.** `CopyPoints.compute` sorts the solid points by direction on the way: each thread group counts its
  points per direction in group-shared memory, claims a run of slots per direction from `_SolidFaceCursors` (the
  partition's per-direction starts, set by `CopyPointsHandler`) and writes each point to its slot. The order inside
  a direction is not kept (it can change from one rebuild to the next; only two solid quads on the same spot and
  plane would show it), and the build output and its hashes do not change.
- **Masks.** `PageAllocator.TryAllocPages` gives each solid page the mask of the directions whose runs overlap it
  (`FaceDirections.PageMask`), stored in `PageBounds.FaceMask` (28 bytes now). A page holds one direction except
  where a run ends inside it, so at most six pages per partition mix directions, and no page is added. The other
  layers' pages have mask 0.
- **Cull.** In the main list, `CullPages` skips a page whose mask has only axis directions and whose AABB the camera
  lies behind for every one of them (for +x: camera x below the AABB's minimum x, less `BACK_FACE_MARGIN`,
  1/16 block). Every +x quad of the page lies on a plane inside the AABB, so the camera sees all of them from
  behind. Pages with mask 0 or with "other" quads are always drawn, and so are the shadow list (the light sees the
  back faces) and orthographic cameras. `VoxelWorldRenderer.CullBackFacePages` (default on, Inspector "Cull Back Face Pages") switches it off
  for comparisons.
- **Look.** No change by construction: only quads that Cull Back would drop are skipped. A screenshot diff with
  the switch on, off and on again at eight poses (forest, canopy, far land, river from above, sea, underwater)
  differs only on the water and clouds, which move with time; terrain, leaves, trunks and grass are identical.
- **Measured** (goal run of the release Mono player, two focused runs, against the 1.25 gate): draw 12 stand p95
  3.75 / 3.73 → 3.28 / 3.26 ms (−0.47 ms, −13 %), flight 80 3.56 / 3.54 → 3.20 / 3.19, flight 40 2.71 / 2.70 →
  2.36 / 2.23; draw 6 stand 1.24 / 1.23 → 1.17 / 1.17. No frame over 16.67 ms in a judged phase. In the copy test
  a surface partition fills 12 solid pages, 7 of them with one direction; a deeper one 48 pages, 43 with one.
- **Tests.** `FaceDirectionTests` (directions of axis and other quads, the winding of every shipped axis quad,
  page masks, `ToFaceCounts`, `FacesAway` and its margin against the kernel); `PointBuildTests`
  `CopyPoints_GroupsSolidPagesByFaceDirection_AndKeepsEveryPoint` (each solid page's mask matches its points, the
  point set is unchanged); `GpuCullingTests.BackFacingPages_MatchTheFacingReference` (the kernel against the CPU
  rule over 50 poses); `GpuCullingTests.Draw_SkipsBackFacingPagesInTheMainList_ButNotInTheShadowList` and
  `Draw_WithAnOrthographicCamera_DoesNotJudgeTheFacing` (the draw path's off-switches); the shipped axis quads stay
  inside the padded page bounds (`FaceDirectionTests`); `RenderDataTests.PageBounds_Is28Bytes`.

# Version 1.27 (Pick Shapes and a Wider Outline)

## Description

1.20 targeted each voxel at one box around everything it draws, and the ray tested only the voxel in each cell it
walked. So the upper half of tall grass (one cell drawing two blocks high) could not be picked through the air cell
above it, a stair was hit in its empty corner and outlined as a full cube, and the frame was a 1-pixel line. Version
1.27 (DEC-880…883 in `Docs/Decisions.html`) gives models with real parts a pick shape of several boxes, lets the ray
reach voxels whose shape leans into the walked cell, and draws the frame as screen-space quads of a set width.

- **Pick shapes** (`VoxelTargetShapes`, `VoxelModel.TryGetElementBounds`). The registry records each id's element
  boxes (the bounds of every drawn element after its own rotation), turned with the id's orientation about the
  voxel centre; an in-liquid variant takes its dry id's boxes, a layer variant those of its stretched model.
  A model with a plane or a tilted element (a coral fan) records none, since such bounds are not its shape.
  `VoxelTargetShapes.KeepsElementBoxes` keeps them only when they make a real shape: 2…8 boxes, none thinner than a
  texel, no two overlapping in volume, together at least half of the box around them (`MinFill`), no random
  rotation. Otherwise the shape stays the one box of 1.20. In the shipped set the stairs keep their parts (two
  boxes, all eight orientations); sea pickles and the tube sponge (small parts far apart, a fifth of their box),
  crossed planes, fans, flat plants, cubes, slabs and layers stay one box, so small things stay easy to hit. `VoxelTarget.Min`/`Max` stay the whole
  box (placing, the looked-at panel, `VoxelHit.BoxMin`/`BoxMax`). Nothing is hard-coded: a mod's model gets its
  parts by the same rule.
- **The ray** (`VoxelRaycast.Cast`). `VoxelTargetShapes.ReachMin`/`ReachMax` are the bounds any pick shape reaches
  from its voxel's corner, random offsets included (in the shipped set about −0.42…1.42 sideways, set by the coral
  fans, and −0.2…2 up, set by tall grass). For each walked cell the ray tests every voxel whose shape could reach
  the ray's piece in that cell (the piece's bounds against those reaches), so a shifted plant and the upper half of
  tall grass are hit where they are drawn. The nearest box wins; the walk stops once a cell starts behind the best
  hit, since every hit point lies in a walked cell. The reach is global, so bare stone costs as many lookups as a
  grass field: up to 27 per walked cell, a voxel often looked up again from the next cell
  (`VoxelRaycastTests.RayCost_Report` measures it). On an exact seam between two boxes the first voxel tested
  wins. `VoxelHit.Origin` is the hit voxel's
  corner as drawn (cell plus offset), where its boxes start. A box sunk below its cell's floor (short grass and ferns
  moved down by their offset, loose stones with their feet in the ground) is cut at the floor, for the ray as for the
  outline, so grass leaning over a cliff edge never covers the top of the face below it. Only a shape that lies below the
  floor as a whole (a lily pad) is hit there. A ray that starts inside one part of a voxel passes the whole voxel, as it
  passes a one-box voxel it starts in.
- **Outline** (`VoxelEditor`, `TargetOutline.shader`). One mesh of the unit cube's twelve edges, each a quad whose
  corners carry the other end and a side; the vertex shader widens it on screen to `VoxelEditor.outlineWidth`
  pixels at 1080 lines (scaled with the screen height), lengthens it by half a width at both ends so the corners
  close, and moves an end behind the near plane along the edge onto it. It is drawn once per box of the hit shape,
  colour `VoxelEditor.outlineColor`, so a stair shows the joint of its two boxes as a line. A box sunk below its
  cell's floor (short grass and ferns are moved down by their random offset, loose stones stand with their feet in the
  ground) is framed from that floor up, so its
  bottom edges stay on the ground. The default is black at 70 % and 3 pixels (DEC-882, look B of three; white reads
  better at night, black on daylit grass, stone and sky). No per-frame allocations.
- **Cost** (DEC-883). `RayCost_Report`, 10 000 rays in a grass field in the Editor: the old one-cell ray 5.1 lookups
  and about 8 µs per ray, the new ray 35.7 lookups and about 24 µs. One ray a frame (two with the F3 panel open)
  is about 0.3 to 0.6 % of an 8.33 ms frame.
- **Tests.** `VoxelRaycastTests` (tall plant through the cell above and from above, a block in front of it, the
  stair's boxes and its empty corner, a plant leaning into the next column, the reach bounds, the
  `KeepsElementBoxes` rules, `RayCost_Report`); `VoxelVariantTests.StandardPackage_PickShapesFollowTheModelParts`
  (stairs two boxes of three quarters of the block in all orientations, one box for sea pickles dry and in water,
  the coral wall fan and the rest).

# Version 1.28 (Fog Colour in Linear Light)

## Description

The fog pass read the fog colour's sRGB numbers as linear light: `UnderwaterFogFeature` handed `FogColor` to the
shader with `Material.SetColor`, which converts only a colour property the shader declares, and
`Hidden/Engine/UnderwaterFog` declares none. The surface seen from inside (the mirror, the window's glow) got
`FogColor.linear`. So every water fog was drawn lighter and less saturated than its mirror, and lava's asset held a
compensated colour (1.22). Version 1.28 (DEC-884 in `Docs/Decisions.html`) passes the fog in linear light everywhere.

- **One colour.** `UnderwaterFogFeature.FogColorLinear` (the authored sRGB `FogColor` in linear light) goes to the
  fog pass as a vector (`_UnderwaterFogColor`) and to the surface (`_VoxelLiquidFogColor`, its alpha the liquid's
  own light). `FogColor` itself stays sRGB, like the assets' `fogColor` and the biome water-fog palette
  (`AverageBiomeColor` averages in linear light and returns sRGB). The light loss per channel
  (`LossPerChannel`) still reads the sRGB colour, so the 1.21 loss values do not change.
- **Look.** Read correctly, the water fog colours (tuned while they were read as linear) turn darker and more
  saturated: open water became an indigo navy, river banks grey-lilac. Lava's `fogColor` goes back to
  (1, 0.39, 0.12), drawn as the red-orange the owner picked in 1.22.
- **Water fog colours re-tuned halfway** (DEC-885). Every biome's `WaterFogColor`, `Biome.DefaultWaterFogColor`
  and `Water.asset`'s `fogColor` move halfway, per sRGB channel, from their value towards the value that draws the
  old look (the old value taken as linear and written as sRGB): open water (0.03, 0.29, 0.78) → (0.11, 0.43, 0.84),
  the default (0.03, 0.3, 0.8) → (0.11, 0.44, 0.85), the swamp (0.18, 0.3, 0.16) → (0.32, 0.44, 0.3). The water
  surface seen from above keeps its own `WaterColor`; seen from below, its mirror and the window's glow take the fog
  colour (`_VoxelLiquidFogColor`) and change with it. The light loss per channel follows the new
  colours, so red and green fade a little later in the deeps.
- **Tests.** `WaterRenderingTests.FogPassAndSurface_GetTheSameLinearFogColour`;
  `LavaAsset_HidesEverythingFromInside` checks the asset's (1, 0.39, 0.12) and its linear red-orange.

# Version 1.29 (Cloud Depth from Inside)

## Description

With the camera inside a cloud, lava lakes, rivers and cave water from under the ground sometimes showed in full
colour over the cloud's white, in about one of seven poses (8 of 60 in the test, 3 of 20 in game).

- **Cause.** Nothing culls what lies under the ground (the culling tests the frustum and the face directions), so the
  terrain's depth is what hides an underground liquid. The cloud pass (1.22) replaces that depth by the cloud's own.
  From inside a cloud the ray hits at distance 0: the clip position of the camera itself, whose w is zero but for the
  rounding of the world position. `z / w` was then plus or minus infinity by the pose, clamped to the near or to the
  far plane, and at the far plane every transparent drawn later passed the depth test on the whole screen.
- **Fix** (AD-352, `cloud_depth` in `VoxelClouds.shader`). The depth comes from the hit's offset to the camera, not
  from its world position, and is at the nearest the near plane. From inside a cloud every transparent is hidden, the
  same rule as for one behind a cloud seen from outside. The opaque terrain still shows faintly through the cloud.
- **Tests.** `CloudDepthTests` renders the pass with a quad in the transparent queue: hidden in 60 poses inside a cloud
  (8 of them showed it before the fix), and drawn in front of, hidden behind a cloud from below and from above.

# Version 1.30 (Heap Clouds with Domes, and a Veil)

## Description

The clouds of 1.16 were flat plates, four blocks thick. Now heap clouds with a flat underside rise in steps to a dome,
and a thin veil lies far above them (DEC-1058, AD-353). Both still come from one tiling map and one full-screen pass
right after the skybox; the place in the frame and the depth rules (1.22, 1.29) are unchanged.

- **Map** (`VoxelClouds.CreateMap`, 256 × 256, RG16, made once). Red holds the steps of the heap cloud over the cell,
  1 to 7 (`MaxLevel`), green the veil. A cloud is a connected group of 12 to 140 cells of two octaves of value noise; a
  larger one is thinned from its rim until it falls apart or fits. The steps grow with the square root of the distance
  to the rim, varied by a wide noise. The shipped map has 204 clouds of 68 cells on average over 21 % of the sky,
  and the veil covers 22 %.
- **Heap clouds.** Underside at y 300, 6 blocks a step, so at most 42 blocks high; cells of 12 blocks; drift 0.6 blocks
  per second; fade from 600 to 1200 blocks. The ray walks the cells (2D DDA) and hits a side, the top or the underside.
- **Shading** (DEC-1060, `cloud_shade`). Top 1, x sides 0.87, z sides 0.71, sides a little darker at the foot. Tops and
  sides of low steps are darker than those of high ones (down to 0.77), and the corners between two steps darken by up
  to 0.4 over half a cell or one step. The underside has one shade (0.47), so no pattern of the cells shows on it. The
  shaded parts are slightly blue, and the heap clouds are 1.12 times as bright as the sky material's cloud colour; the
  veil keeps that colour. The corners cost up to three reads of the map per cloud pixel, once per ray.
- **Veil.** A sheet without height at y 460, cells of 16 blocks, drift 0.3, opacity 0.17, fade from 900 to 2200 blocks.
  It writes no depth, and a cloud in front hides it.
- **Opacity** (DEC-1059). 0.95 from outside (`_Alpha`), 0.8 with the camera inside a cloud (`_InsideAlpha`). From inside
  the picture has one shade, which follows the camera's height in the layer and not the steps of its cell, so it does
  not jump from cell to cell.
- **Jumping over clear sky** (AD-354). Four fifths of the cells are clear. In red a clear cell holds 7 plus its
  distance to the nearest cloud, diagonal steps counting as one (`WithClearDistance`), and the ray leaves the clear
  square around it in one step. The walk ends after 144 cells
  (`MAX_CELLS`), just enough for the diagonal up to the fade end: sqrt(2) · 1200 / 12 + 2. Smaller cells or a farther
  fade end need a higher limit, or the faint far clouds on the diagonal are cut off.
- **Cost** (DEC-1061, accepted). GPU time of the pass per 1920 × 1080 view, `SkyCostReport` in one focused Editor, clouds
  standing still, the flat clouds of 1.16 against these: overhead 0.124 → 0.426 ms, horizon 0.129 → 0.557, at cloud
  height 0.117 → 0.428, from above 0.149 → 0.462. Equal runs of the new clouds spread by up to 0.1 ms. The corner
  shading has no cost that shows in that spread. No player build measured.
- **Tests.** `SkyTests`: the share of the sky, the size and the domes of the clouds, the fields of the veil, tiling, the
  clear distance checked against every cell around. `CloudDepthTests`: a cloud is as high as its steps on a flat
  underside, the veil hides no surface and is hidden by a cloud, a cloud is thinner from inside, a high top is lighter than a low
  one and the underside has one shade, the shade inside a cloud does not depend on the cell, and 24 views with and
  without the jumps are the same picture.

# Version 1.31 (Clouds End at the Terrain)

## Description

Every pixel walked the clouds' cells up to the fade end, also where a hill or a cave wall stood right in front of the
camera, and only then read the terrain's depth and threw the cloud away. Now the depth comes first (AD-384,
`frag` in `VoxelClouds.shader`):

- **The end of the walk.** Without horizon fog on the pixel the ray walks to the terrain and no farther; a pixel whose
  terrain lies before the cloud layer walks no cell. With any fog, terrain lets the cloud behind it through, so the ray
  walks the whole way as before.
- **The picture is the same.** Up to the terrain the ray takes the same steps, and a cloud behind it had no opacity.
- **Tests.** `CloudDepthTests`: 24 views with boxes in front of and between the clouds are the same picture with the
  walk ended and with a fog too thin to see, which walks the whole way.
- **Cost.** GPU time of the pass per 1920 × 1080 view, old and new shader in one focused Editor session, order old, new,
  new, old, medians of 600 frames: open sky 0.392 / 0.390 / 0.394 / 0.399 ms (no change), looking up under a roof 0.353 /
  0.140 / 0.144 / 0.376, a mountain valley 0.146 / 0.129 / 0.121 / 0.139. Not explained: in the open sky the whole GPU
  frame read about 0.025 ms more per view with the new shader. No player build measured.

# Version 1.32 (Measuring Tools: Places for the Render Probe, Reach Count, One Build's GPU Time)

## Description

Nothing of this runs in the game; the tools start with a command-line flag or as a benchmark. The trace of every frame
in the goal run is in `ChunkPipeline.md`, "Measuring" (AD-385).

- **Places for the render probe** (`ProbePose`, AD-386). `-renderprobe-at x,y,z,yaw,pitch` (several separated by
  semicolons) or `-renderprobe-list <file>` (a shot list, as the shot runner takes; `Docs/Tools/shots/render-poses.json`
  holds six places) measures there instead of at the stand pose. One world; the player stands in spectator mode with
  the HUD hidden and the clock standing, so the liquid the camera is in, the fog and the clouds are the game's. Each
  place waits until the world round it is built. The variants: each layer off, the clouds off, everything of the
  voxels off, half render scale, the base twice, and what no view can come to drawn, left out, left out and drawn (AD-402), once with a
  still view and once while the view turns round once in the measured time. A still view does not walk again, so only the turning rows hold the
  walk's cost; their mean frame time is the measured seconds by the frames. `-renderprobe-only <text>` measures only the variants with that
  text in their name. The view is set again in every frame, so the mouse cannot turn it. A list with a field of view of its own is refused. The probe ends with the reason in its file when something
  throws or when the run takes longer than all its waits together.
- **Reach count** (`ReachCount`, `-renderprobe-reach`, or `-renderprobe-reach-only` to count without measuring). How full
  the pages are per layer, and how many of the points that the culling lets through lie in partitions no view from the
  camera can come to. Per partition a flood fill finds which of its six sides are joined by cells that do not block the
  view (`PartitionLinksJob`); from the camera's partition a walk goes through joined sides (`PartitionWalk`). The plain
  walk takes every way, the straight one never turns back along an axis and stays in the frustum. Only a solid full cube
  blocks. A partition behind an open side counts even when its own border is rock, for its faces show there. A camera in
  rock or below the world reaches everything. The tips of plants that reach into the partition above are not looked at. Two more
  straight walks start from any cell of the camera's partition, one in a frustum 15° wider above and below and one in all
  directions: they would have to run less often in the game. The count stops the main thread for a moment, so it says nothing about time.
- **One build's GPU time** (`PointBuild_Game_GpuAlone_MsPerBuild`, AD-387, category `PerfDetail`). The other point build rows wait for a
  read-back per build, which hides the GPU's share. This one repeats the dispatches of one build
  (`PointBuilderHandler.RepeatBuild`) and takes the difference of a long and a short series: lowland, high massif and
  coral reef chunks, builds with and without a point apart. It is an upper bound. A second row holds the time the CPU
  needs to hand one repeat over; in an Editor started with `-force-gfx-direct` (no render thread) and where that row is
  clearly smaller, the first one is the GPU's own time. The benchmark prints whether there is a render thread.
- **Tests.** `FrameTraceTests`, `ReachCountTests` (joined sides of hand-made partitions, the walks, 20,000 rays through
  random rock) and `FrameTraceWorldTests` (a traced flight in the game's world, and rays against the count there).

# Version 1.33 (No Collider Meshes, No Chunk Objects)

## Description

The player moves on the voxel data (`PlayerMovement.md`, DEC-1150), and it was the only thing that used the chunks'
colliders. So the CPU half of a meshed partition is gone.

- **Removed.** The collider mesh job (`CMeshBuildJob`, Versions 1.8, 1.9 and the collision height of 1.20), the collider
  bake with its queue and its stage, `colliderBatchSize`, `UpdateDistance`, `VoxelWorld.IsCollidable`, the pooled chunk
  and partition objects with their prefabs, `ChunkAccessor`, and the raycast check of `VoxelEditor`. The heights of
  snow layers, slabs and the lily pad live on in `CollisionShapes`.
- **The mesh stage** claims a partition in the pool and requests its GPU build (`PartitionBuilder`). It has no job, so its
  batch is done in the turn that takes it, or over a few frames when the budget cuts it. The pacing of Version 1.8 and
  the sizes of Version 1.9 are the same.
- **`ChunkPool`** holds one bit per partition and the two eviction queues. `VoxelWorld.IsBuilt` reads that bit.
- **"World built"** in the measuring tools now means that every build was requested; before, the bake was the last step.
  The picture is complete when the GPU builds are done (`GpuDoneSeconds`), which is the number to compare across this
  version.
- **Physics steps are off** in the project settings (`Physics.simulationMode` = Script): no body and no collider is left
  in the scene. The physics module stays, because URP needs it.

# Version 1.34 (What Is Joined for the View)

## Description

Every partition knows which of its six sides are joined by cells a view passes. Nothing uses it for drawing yet; it is the
base for leaving out what the camera cannot reach, and it changes no picture.

- **The links** (`PartitionLinks`, AD-400). 36 bits, side a joined with side b, and 6 bits "something this partition draws
  reaches out over side a" (a tall plant in the top layer, a plant shifted over the border, the side of a step in a liquid). Only a solid full cube blocks a
  view; leaves, glass, liquids and models let it pass. `VoxelViewTable` holds both per voxel id, from the quads the voxel
  draws and its random offset. The runs of the chunk become one 32 bit word per column and partition, and the fill joins
  whole words. A partition of air or of rock needs no fill, and a fill ends when it touches every side that has an open cell.
- **Where they are made.** At the end of the density chunk job, into `ChunkVoxelData.Links` (16 numbers per chunk). After an
  edit they are made again on the main thread when the new mesh of an edited partition is drawn, for all partitions of the
  chunk that still have old ones, in one walk over its runs. The old height field generator makes none; such a chunk stays open.
- **What it costs.** 0.06 to 0.10 ms per chunk in the job, 0.03 to 0.05 ms on the main thread after a single edit, up to 0.10 ms
  per chunk after a big fill (`PartitionLinks_Game_MsPerChunk`; `PartitionLinks_Game_Redrawn_MsPerChunk` and
  `DensityChunkJob_Run_Game_Links_MsPerChunk` in `PerfDetail`).
- **When they count** (`ChunkViewLinks`, AD-401). Open at once, closed only together with the new mesh. Every write to a
  voxel gets a number that grows. A write opens its partition and each neighbour whose faces it may change; a build notes
  the last write it has seen, and only a drawn mesh that has seen the partition's last change lets the links count. The
  partitions beside it must show such a write too: a block placed against a rock face takes that face away, and while the
  block itself is not drawn, a view passes there. A build
  that starts while a big fill has not reached the renderer notes that it may have missed something. A released mesh, a chunk
  that is not loaded and the chunks beside an unloaded one are open. `ChunkManager.ViewLinksOf` gives the links as they count now.
- **Tests.** `PartitionLinksTests`: the word fill against the cell by cell fill of the reach count over hand-made and random
  chunks, the bits for shapes that reach out, the order of writes, builds and meshes, also with
  the mesh of a neighbour late, during a big fill and after a reload. `FrameTraceWorldTests`: the same
  comparison for every chunk of the game's world, the bits of shipped voxels, and a block broken and placed at a partition border.
  `ReachCount_AtTheRenderPoses_Report` (explicit) counts what the walks leave out at the six places.

# Version 1.35 (Leaving Out What the View Cannot Reach)

## Description

A walk from the camera through the joined sides of the partitions (1.34) finds those a view can come to, and the page
culling leaves out the rest: caves under the feet, the land behind a cave wall. The picture stays the same to the pixel.
It ships **on** since 2026-12-28 (`RendererSettings.cullUnreachable`, DEC-1187); at run time `VoxelWorldRenderer.CullUnreachable` switches it.

- **The walk** (`ViewWalkKernel`, AD-402). A straight view never turns back along an axis, so there is one walk for each of
  the eight octants of directions. Each goes over the chunk columns away from the camera once; everything that can lead into
  a column is known when it comes up. The 16 partitions of a column are done together, a bit each, so the work is
  bounded and there is no queue. It stays inside the pyramid of the view and starts with the sides the camera's own cell
  reaches. From above the world it comes in through the top.
- **What it goes through** (`ViewWalk`). A square of chunk columns around the camera, as wide as the loaded area.
  `ChunkManager.ViewLinksChanged` names every chunk whose links, or whether they count, may have changed; it and the four
  beside it are read again before the next walk. The walk runs again only when the view or a link has changed.
- **Not known carries on.** A partition whose links do not count yet (a late mesh, an edit, a chunk that is not loaded) may
  lack a face, and one sees through the rock there. So everything behind it in the view counts as reached too. While much of the
  view is loading, little is left out. A partition that never held a voxel is plainly open.
- **What reaches out.** A partition that was not reached is still drawn when something in it reaches over a side, an edge
  or a corner into one that was. The air above the world counts as reached.
- **When nothing is left out.** The eye or the near plane is in rock (its near faces are cut away), the eye is below the
  world, or the camera is orthographic. Only the camera tagged MainCamera leaves anything out; the Scene view, other
  cameras and the shadow list draw everything.
- **The culling.** The result is one `uint` per chunk column, a bit per partition (`_ReachedPartitions`); `CullPages` finds
  the partition from the middle of the page's box. Pages outside the square are drawn.
- **Looking at it.** The culling panel of F3 has a row "in reach" while it is on. The render probe measures four more variants
  per place: partitions out of reach drawn, left out, left out, drawn. The profiler marker is `Voxel.Render.Walk`. A switch
  set at run time stays when the draw distance changes.
- **Tests.** `ViewWalkTests`: the walk against a plain search over random links, straight views through
  random rock cell by cell (every partition one passes must be drawn), the kept links against links read anew while
  chunks, blocks and meshes change, the near plane in rock. `ViewWalkWorldTests`: the same frame drawn with and without the
  walk and compared pixel by pixel, in a cave while it loads, all round, while digging and filling, and on a flight through rock.
  `AtManyPlaces_ThePictureIsTheSame` (slow, about 6 min, in the daily run) does so at draw distance 12 at the six places, on a dive
  through the surface of the sea, and at the top and the bottom of the world with blocks built and dug there.
- **What "the same" means there.** The distance of every pixel must be equal to the bit. The colours cannot be asked for that:
  where two faces at the same distance meet at an edge, the one drawn last wins, and the culling lists the pages in no fixed
  order. Two drawings of the same frame differ in up to some dozens of pixels without the walk too. The test draws such a frame eight times
  each way and lets a pixel pass when any of them agree, and at most eight others per frame.
- **Water and glass.** Liquids write their depth, so the distances see a hole in the water; the big test checks that at the dive.
  Glass writes none, only the colours see it.
- **Page tables at the draw.** New points go to the GPU in `Update`, the counts and boxes of their pages in `LateUpdate`. A
  camera drawn by a script in between (the console's `shot`) showed new points by old counts, with holes. `Draw` now hands the tables over first.

# Version 1.36 (Both Sides of a Border Change in One Frame)

## Description

An edit in the outermost layer of a partition changes two meshes: the edited one loses or gets a block, and the one beside it
gets or loses the face behind that block. A block in an edge changes three, one in a corner four. Until now each was built when a build slot was
free and drawn when its own read-back came, so with busy slots the edited partition could be drawn some frames before the other.
The face between them was missing for that time, and one looked through the ground into the caves (DEC-1249). A placed block had the
same gap when the partition beside it came first.

- **Who belongs together.** `ChunkManager.ReMeshPartitions` notes for both partitions the side they share (`Chunk.SwapSides`, a bit
  per side), unless the one beside holds no voxel. The note stays until one of the two is built from the new voxels, and it does not
  matter who asked for that build: a build that was waiting for another reason, such as light, sees the edit too and takes its
  partner along.
- **Start.** `VoxelWorldRenderer` takes the next partition of its list with its partners and their partners, and starts them all in
  the same frame, from the same voxels. A partner that the mesh stage has not asked for yet joins, and its remesh flag is
  consumed. While too few slots are free, or an older build of one of them still runs, nothing else starts, so the group cannot starve.
- **End.** Their results are copied in the frame in which the last read-back is there. One result is not dropped because
  a newer build of its partition waits already, as it is for a single build: the others need it.
- **A read-back is never asked whether it is done.** Unity gives a finished request up after a frame, and from then on it says it has
  failed (`hasError`), although the numbers are there (seen in the Editor after a switch of windows, for all builds under way).
  So `PointBuilderHandler` takes the answer in the request's callback, which comes in the frame it is done, whoever asks or not
  (`ReadBackTests`). The counts can wait for the group then. One delegate per handler, so a build allocates nothing.
- **Nothing waits for ever.** A build waits only for builds that run, never for one that is still to be started. One whose read-back
  fails counts as ended: the others are drawn, and it is built again at once. One whose partition is released leaves its group.
- **Edits that overlap.** A second edit at the same partitions waits until the first group is drawn and starts in that frame. The results
  of the first are drawn too, so a held button cannot push the picture back again and again.
- **More than the build slots** (AD-433). A mesh shows every edit made so far, so edits whose builds still wait tie more and more
  partitions together, and all of them can be more than there are slots (3 at draw distance 4, 4 at 6, 5 at 8, 8 at 12). They then follow each
  other in an order in which no face is ever missing. `Chunk.SwapAfter` notes for each side whether the partition there may be drawn later:
  the wall behind a broken block comes before the block goes, and a placed block comes before the wall behind it goes. For that moment
  there is one face too many, and the block of the old mesh hides it. `VoxelWorldRenderer.CollectSwapGroup` takes partitions that need none
  outside their own number, and a later group is never drawn before an earlier one.
- **What is left.** Only partitions that all need each other have to change in one frame. Two of them do when blocks were edited on
  both sides of their border before either was built, or when a block that is not air took the place of another that is not air. One
  sees through for some frames only when more partitions than there are slots are tied like that: one block that replaces
  another (such as water or a plant) in the very corner of a partition, at draw distance 4; edits in 4 partitions (at draw distance 4, in 5 at 6, in 6 at 8)
  on both sides of each border between them or round in a ring, all made before the first is drawn; and a fill over that many partitions.
  Breaking a block, or placing one in the air, never shows a hole by itself, at any draw distance. A fill of more than some frames'
  work (`ChunkManager.RefreshVoxels`) notes nothing, and its partitions are drawn one after the other.
- **Light is not part of it.** Partitions whose light alone changed (up to 27 for one block) are still drawn one after the other. No
  face is missing then; for some frames the shade differs a little along the border.
- **The view walk** (1.35) was not the cause: it was off then, and it holds a partition open until both sides are drawn
  (`ChunkViewLinks.Settled`). The page culling works on the box of the partition, which no edit changes.
- **Cost.** No more builds than before, mostly fewer: a partner is not built twice. The edit itself sets two bits. A list with room for the group is kept and used again.
- **Tests.** `BorderSwapTests` (PlayMode): break and place at all six sides, in a corner, and the first block of a partition of air,
  with one free build slot and with all; every frame it asks which mesh shows the edit, and measures in a picture how far one sees. The
  same with three build slots, with an edge and a corner. Six partitions tied together by five edits, 40 edits at the borders of
  the same partitions, one every 1, 3 or 9 frames, a build of a group that fails, a chunk unloaded under one, and no managed memory for the
  start and the end of a group.

# Version 1.37 (Plants in the Wind)

## Description

Flat plants sway in the wind and, under water, in a slow swell. Drawing only: the vertex stage of the cut-out shader moves the
corners of a plant sideways. Collision, picking and the outline of the targeted voxel stay at the resting shape.

- **One rule** (`VoxelWind`, `VoxelWind.hlsl`, DEC-1210). How far the free end goes follows from the plant's height h alone:
  `way / (1 + fall * (min(h, 8) - 1))`, 0.25 and 0.15 in air, 0.2 and 0.07 under water, at most 0.14 for a hanging plant. A place in between goes
  that times s^1.5 on a standing plant and sqrt(s) on one under water or hanging, s being its distance to the hold over the height.
  No plant has numbers of its own; a new one only gets a mark.
- **The mark.** `VoxelPlant.sway`: `None`, `Yes`, or `Stiff` for wood (the dead bush moves like the lower half of a plant twice as high). The rest is
  read from the asset: `support` says standing or hanging, the water variant says swell. Models, vines, moss on walls, lily pads,
  petals, cactus and the torch have no mark and stand still; so do the hanging roots, which are wood (DEC-1212).
- **Pieces of a stacked plant** (AD-419). Two neighbouring pieces must work out the same place for the corners they share, so every
  piece needs its distance to the hold and to the free end. `PointBuilder.compute` counts them (`plant_pieces`), 7 at most each way; beyond the
  prepared box it reads on in the chunk's own interval list. Both distances stop at 7 in the shader too, on both sides of a joint alike.
- **Where it is kept.** In bits of the point that a plant does not use: `packed.z` bits 8-10 pieces to the hold, 11-13 to the free end
  (the fog slot of a liquid), the kind in `packed.z` bit 15 and `packed.x` bit 30 (liquid top and step). A point stays at 28 bytes. The voxel definition
  on the GPU got one more word, `Wind`: the kind, the extra blocks of a plant drawn higher than its cell, and a number shared by the pieces of one plant.
- **Waves.** Sines of the plant's column and the time: a gust that runs with the wind, its strength over the land, two small swings; two long waves under
  water, which also run up the stem. The phases come from the game's clock once per frame (`VoxelWind.Apply`), so a standing game holds the
  plants, and hours of play cost no smoothness. In air the sky light of the piece's own cell scales the sway: none in caves.
  It fades out between 77 and 128 blocks from the camera (DEC-1216; 48 and 80 before 1.40). The fade takes the last 40 % (`DetailLimits`, 1.41).
- **What is left.** Where the sky light falls by a level from one piece of a stacked plant to the next (under a crown, at the edge of a cave), their
  joint is off by up to 0.017 blocks. At one light, all joints fit.
- **Bounds.** `PlantSwayMax` (0.26 blocks) is added sideways to the page boxes of the foliage layer only, so the boxes of the solid pages and their back-face test stay
  exact. `VoxelViewTable` counts a swaying voxel as reaching out of its cell on all four sides, and `ViewWalkKernel.FrustumMargin` covers the
  random offset and the sway together.
- **Edits.** A break changes the counts of pieces up to 7 blocks away, also over the border of a partition. `ChunkManager` then flags the partition above or
  below as well, but only when the same plant goes on into it (AD-420). The two change in one frame, as at a border (1.36), but in no order
  (`SwapAfter` stays empty): whichever comes first, no face is missing, only the joint is off by up to some hundredths of a block.
- **The switch.** Settings, Video, "Wind" (`settings.wind`, on as shipped, DEC-1211). Off, `_VoxelWind.x` is 0 and the shader leaves out the waves.
  Nothing is rebuilt when it changes.
- **Cost.** None that shows: on against off in one player build at six places (view from above, meadow, savanna, reeds, reef, kelp; draw distance 12,
  RX 6900 XT, 2026-12-28), at most 0.01 ms of GPU time per frame, median and p95, with up to 0.02 ms between two rows of the same kind.
- **Tests.** `PlantWindTests` (EditMode): which voxels sway, the rule in numbers, the shader's own functions run by a small compute shader (joints of plants of 1 to 24
  pieces, the largest shift against the bounds, off, far away, in the dark), the counted pieces over a partition border, and every edit of a stem
  against what the points say, and that both partitions change in one frame. `PlantWindWorldTests` (PlayMode): the switch in the menu by pictures, the standing game, the page boxes.

# Version 1.38 (Crumbs of Broken Blocks)

## Description

When the player breaks a block, small cubes in its colours fly out, fall, lie on the ground for a moment and shrink away
(`BreakCrumbs`, owned by `VoxelWorldRenderer.Crumbs`; shaders in `RendererSettings.crumbShader` and `crumbColours`, without
them blocks break as before).

- **A break.** `VoxelEditor` calls `Note` with the edit's writes while the world still holds the old voxels, writes them, and
  calls `Throw`. The broken block gives 24 crumbs (14 from the second block of a held press on), a smaller voxel fewer, a plant at most 12; plants that lost their hold share
  72, spread evenly over them. Each crumb is one 72-byte entry of a ring buffer for 1024. Above 640 the oldest begin to shrink
  away early, so none vanishes at once when places run out; digging with the button held keeps fewer than 250, a meadow
  fewer than 400.
- **The first one.** Code, colour pass and shader are made ready while the world loads, by a throw that is forgotten and a
  draw that shows nothing: in the Editor the player's first break would otherwise take 14 ms instead of about 1.
- **Life.** About two seconds, a quarter more or less by chance, a quarter longer in a liquid; the last third of a second it shrinks.
  A crumb without ground within 12 blocks is gone before it has fallen further than that.
- **Limits.** `Note` is the only way in. An edit of more than 128 broken voxels throws nothing, nor do voxels more than 32
  blocks from the camera; the console's edits never call it. A teleport and `VoxelWorld.Regenerate` clear the crumbs, another
  draw distance builds the renderer's resources anew.
- **Ground.** Where a crumb lands is worked out once: the time of the throw's fall to the highest solid box of
  `CollisionShapes` under the landing point. Throws towards a closed side, or a block that stands higher, are shortened to
  stay in the broken cell and come down a little off the wall, as if they had bounced. A break also looks for crumbs on the broken block: those that lie there start a new fall, those
  in the air keep their curve and slow down sideways, so that they come down inside the hole.
- **Colour.** `BreakCrumbs.compute` runs once per break for each kind of voxel in it: each crumb takes a spot of one of the voxel's own
  quads (the quad and texture pairs of the mesh) where the tile covers it, and of the colours there the one most of its
  neighbours share, so each colour of a tile comes as often as it covers it, and none is a blend of two. Biome tint,
  glow and the shade the voxel material gives an open face go into the stored colour, so the draw reads no texture and
  is the same for solid, transparent and foliage voxels.
- **The draw.** `BreakCrumbs.shader` works out the place from the time since the break: a throw with gravity on land, a throw
  that dies down and a slow sinking in a liquid. The crumb turns over by whole quarter turns while it falls, so it lies flat.
  Its light is the brightest of the six cells around the block before the break, raised by the least block
  light of the face its colour comes from (magma); the day's brightness, the fogs and a shade by
  face direction are per vertex. The crumbs are opaque and write depth, so the underwater fog treats them like blocks. The
  time is counted from the first crumb after a pause, to stay exact in long sessions.
- **Cost.** One `RenderPrimitives` of 36 vertices per crumb and camera while crumbs fly, nothing otherwise.

`BreakCrumbsTests` (PlayMode) covers the counts and limits, the ground, water, the shore, mining down with the button held, console edits,
the pause, teleport and regenerating, the draws and allocations.

# Version 1.39 (Smoke of the Deep Sea's Chimneys)

## Description

Dark smoke out of coarse squares rises over the chimneys of the vent fields (`ChimneySmoke`, owned by `VoxelWorldRenderer.Smoke`;
shader in `RendererSettings.smokeShader`, without it nothing smokes).

- **Finding them.** The generator hands over nothing: a chunk is searched when its voxels arrive and after every edit, two chunks
  per frame, each waiting once however often it changed. `FindTips` (Burst, on the main thread) goes through the interval list
  once: a stack of three or more blocks of the chimney rock with water on top is a chimney's tip when none within two blocks at
  overlapping heights is higher. So a broken tip smokes from the block below, and a pillar a player builds smokes too. The search
  takes about 0.06 ms per chunk (in the Editor).
- **Limits.** The 12 nearest chimneys within 192 blocks smoke; from 144 blocks on the puffs get smaller. A plume ends two blocks
  under the water's surface. The taller the chimney, the higher and wider the plume.
- **The draw.** Nothing is simulated: each plume is 36 puffs whose place, size and shade `ChimneySmoke.shader` works out from the
  time, a seed and the puff's number. A puff is a flat square cut out in squares of a sixth of a block, in three plain tones. The
  squares keep their size and place on the puff while it grows, so its outline gains one after the other. It faces the eye's
  place, not the view's direction, upright until seen from more than 45 degrees above or below; from straight there all lie flat
  and turned alike, so none spins as the eye passes over it. From above they are darker, for the dark ground lies behind them.
  The glow of the mouth fades with the height above it, square by square, whatever puff a square is on. The puffs are opaque and write depth, so the underwater fog covers
  them right.
- **Cost.** One `RenderPrimitives` of six vertices per puff and camera while a chimney is near, nothing otherwise; no allocation. The marker `Voxel.Render.SmokeSearch`
  times the search, only in frames that search; the render probe draws every place with and without the smoke (`smoke off`, `smoke on`).
  Measured in a player: at most 0.01 ms on the graphics card beside and above a vent field; the search 0.092 ms at p95 of the
  frames that search while the world loads (0.93 ms the longest single one), none once the player stands and the world is built.

`ChimneySmokeTests` (EditMode) covers the search, `VentTests` that every chimney of a field smokes, `ChimneySmokeTests` (PlayMode)
edits, the limits, regenerating, the picture and allocations.

# Version 1.40 (Leaves in the Wind)

## Description

Leaf blocks move a little in the wind: every cut-out block (`Voxel.alphaCutout`, 13 kinds), without a mark or a number on the asset. Drawing only, as
with the plants (1.37); collision and picking stay at the resting shape. Decisions DEC-1213 to DEC-1215, rules AD-421.

- **Movement** (`leaf_sway`, `wind_leaves` in `VoxelWind.hlsl`). Two small swings and the gust of the plants, sideways only, 0.03 blocks at a push of 1, at most
  0.035. It is worked out from the corner's resting place and the time alone. Faces that meet in a corner rest in the same place, so they go the
  same way and no slit opens, over partitions and chunks too. Light must not scale it, as it does for the plants: the faces of one corner have different light. So leaves
  in a dark place move as well. It fades out between 48 and 64 blocks (two chunks) from the camera (DEC-1214);
  corners at rest skip the waves in a real branch. The point build costs the same near and far: what a chunk's points say holds until its next build.
- **Far leaves** (`FarLeaves`, `is_far_leaf` in `VoxelWind.hlsl`; DEC-1215). A partition whose whole box lies beyond the limit, 64 blocks, draws its leaves closed (a
  hole takes the leaf's colour at 0.9 of its brightness), without the faces between leaf blocks, and still. The vertex stage decides, in the forward and the depth pass
  alike, and nothing is built anew. The wind fades out against the same limit, so nothing moves on the border of a far partition. A point carries in `packed.x` bit 30, the
  liquid step's, whether its face lies between two leaf blocks of its partition (`is_leaf_inner`); a face between two partitions stays, since the other side may be near.
  The "Wind" switch has no say in it. `DetailLimits` (1.41) and `FarLeaves.Closed` change it while the game runs; the render probe compares them (`leaf far`).
- **Corners that stand still.** A corner with anything but air and leaves in one of the eight cells round it (wood, ground, water, snow, moss that hangs from the leaves)
  stays where it is, since the face or the plant there does. `PointBuilder.compute` finds them (`still_corners`: 18 cells per leaf face, all in the prepared box) and
  writes a bit per corner into `packed.z` bits 8-11, the fog slot, which leaves have no use for. A point stays at 28 bytes.
- **Edits.** An edit changes the still corners of leaves that touch it only at an edge or a corner. The light rebuilds their partition only if it changes, and a flower
  changes none, so `ChunkManager.ReMeshLeaves` flags those partitions, only where there are leaves. They may follow some frames later; until then a leaf there is
  open by at most 0.035 blocks.
- **Bounds.** Nothing grows: every page box has `PlantOffsetMax` (0.167) at its sides, and the walk through the view has `FrustumMargin`. A corner moves only where
  all eight cells are see-through, so what it leans over is never behind a wall.
- **The outline** of a targeted leaf block goes with it (`outline_sway` in `TargetOutline.hlsl`, which calls `leaf_sway` itself). It lies on the
  block's faces, so a frame at rest would vanish behind them, edge by edge. `VoxelEditor` asks `VoxelWorld.StillCorners` each frame which of the
  eight corners stand still. The frame round a plant is the box one clicks at, not its faces, and stays at rest.
- **The switch** is the same "Wind" as for the plants. Off, the leaves are drawn at rest; the bits stay in the points and nothing is rebuilt.
- **Cost** (2026-12-29, one player build at draw distance 12, five places: forest, crowns, autumn and jungle from above, high in the sky). The
  wind, on against off: at most +0.01 ms of GPU time. Far leaves, closed from 64 blocks on against open everywhere: 0.06, 0.32, 0.23, 0.22 and
  0.41 ms saved; from 96 on 0.03, 0.22, 0.22, 0.14 and 0.41 ms. The point build of a closed forest takes 0.13 ms longer per chunk (4.63 to 4.76 ms,
  eight starts of the Editor), the benchmark's chunk with every kind of block scattered 0.16 ms; a mountain chunk nothing that shows in the
  spread of 0.09 ms.
- **Tests.** `LeafWindTests` (EditMode): the still corners against the eight cells in a random crown of all kinds with wood, ground, water, snow and plants where eight
  partitions meet, all faces that meet in a corner through the shader's own function, the largest shift, off, far away, in every light, every edit at a corner, an edge
  and a side against what the points say, and that the outline of a leaf block takes the way of its corners. Far leaves: which faces are marked as inner, that a partition turns far
  as a whole and nothing on its border moves by then, and the fade without a step. `PointBuildBenchmark.PointBuild_Forest_MsPerChunk` times the build of a closed forest.

# Version 1.41 (One Place for the Distances)

## Description

`DetailLimits` holds every distance from the camera from which on something stands still or is drawn more simply. Decisions DEC-1216 to DEC-1218.

| What | From, in blocks | Changes over | How it is decided |
|---|---|---|---|
| Leaves: still, closed, no inner faces | 64 | 48 to 64 (the wind) | wind per corner, the closed shape per partition (1.40) |
| Plants, also under water: still | 128 | 77 to 128 | per corner (1.37) |
| Water and lava: no drifting pattern, no waves | 64 | 32 to 64 | per pixel |
| Caustics: their mean brightness | 128 | 96 to 128 | per pixel |
| Smoke of the chimneys: none | 192 | 144 to 192 | per chimney (1.39) |

- **Multiples of 32**, the side of a partition, so a limit that is asked of whole partitions and one that is asked of corners or pixels fit together.
- **No edge.** Every change ends at its limit. What is left there is the mean of what was there before: the texture's last mip in colour and alpha for
  liquids, a flat normal for the waves, 0.081 of the full strength for the caustics (the pattern's mean, worked out over the tile and the time), so no
  surface gets lighter or darker on the way. The liquids take the last half and not a quarter: from a beach, 16 blocks at that distance are only a few pixels high.
- **In the shader** (`VoxelDetail.hlsl`): `_VoxelDetail` holds the limits, `_VoxelDetailFade` one over the length of each change, `detail_fade` gives 1 to 0. The samples of
  the liquids and of the caustics lie in real branches with every gradient taken before them, the footprint of the sharp texels too (`voxel_tex_uv_wrap`), so beyond
  the limit they are not read.
- **The console command `detail`** shows and sets them: `detail leaves 96`, `detail all none`, `detail reset`. `detail mark on` colours what lies beyond its limit: leaves
  red, plants blue, liquids orange, caustics magenta, and leaves that lose their wind but are not far yet yellow. The colours are behind the keyword
  `VOXEL_DETAIL_MARK`: off, the shaders in use have no instruction of it. It doubles the fragment variants of the three voxel shaders' forward passes.
- **Render probe:** `plants moving to 96` and `128`, `liquids and caustics without limit`, `liquids to 64`, `caustics to 128`, both. Not measured: plants to 128 are estimated at about 0.03 ms of GPU time (to 80 the wind measured at most 0.01 ms), and the limits
  of liquids and caustics only leave out samples, all under the 0.2 ms from which on a timing is worth it (DEC-1163). The rows ride along with the next build.
- **Tests.** `DetailCommandTests`, and `LeafWindTests` and `PlantWindTests` for what the shader makes of the limits.

# Version 1.42 (Every Camera Culls for Itself)

## Description

Before, a switch could hold the game camera's frustum and make every camera cull with it, to look at what was culled from outside. It had
keys in the Scene view, a check-box and a gizmo, and is gone with all three (DEC-1188). `GpuCuller.BeginCamera` now always takes the camera's
own planes and viewpoint. `GpuCulling` stays as a check-box and for the measurements. What the culling leaves out is checked by tests, not by eye:
`GpuCullingTests` against the C# reference, `ViewWalkWorldTests` by drawing alone what the walk leaves out.

# Version 1.43 (Pages for the Faces between Leaf Blocks)

## Description

From 64 blocks on, leaves are drawn closed: the vertex shader folds every face between two leaf blocks of a partition to nothing (1.40). It still worked on
each of them, four times. In the open sky and over a jungle these were 28 and 37 % of all points that were drawn. Now they lie in pages of their own, and the culling
leaves those pages out. The picture is the same. Decision DEC-1289.

- **Point groups.** `CopyPoints.compute` sorts the cut-out points as it sorts the solid ones (1.26): first all other faces, then those with the
  mark of 1.40 (`leaf_group`). The groups have one numbering, 0 to 6 the face directions, 7 and 8 the leaves (`PointGroupLeaf`, `PointGroupLeafInner`), and a
  page's mask has a bit for each. There is not a page more than before: where the first group ends inside a page, that page holds both and is always drawn.
- **The counts** come with the build's read-back, as for the directions (`LeafGroupCounts`). Both groups are counted, so the sum is a check: when it is not the number
  of cut-out points, the partition keeps its order and its pages have no mask, and the log says so.
- **The culling.** `PageCulling.compute` leaves out a page whose mask is the inner group alone when its partition lies beyond the limit. The vertex shader asks the same function
  (`is_partition_beyond` in `VoxelDetail.hlsl`), with the limit the shaders have at that moment (`FarLeaves.FoldedBeyond`); the culling's limit is 0.01 % larger (squared),
  so that rounding can only draw a page too many. Where the two differ the other way, leaves that are near get holes. The shadow list keeps every page.
- **No setting.** `FarLeaves.Closed` and `detail leaves` go for both. `FarLeaves.DiagnosticDrawFolded` draws the pages all the same, for the render probe (`folded leaf
  pages`) and the tests. `CullingLayerStats.InnerLeafPages` counts the pages that can be left out.
- **Gain** (2027-01-01, one player build at draw distance 12 and 1080p, two starts, a view that stands still; these pages drawn against left out). The frame got shorter by 0.61 ms in the
  open sky (of 2.98) and by 1.07 over the jungle (of 3.83). An earlier trial build had shown 0.34 and 0.53, and 0.10 over
  the reef, 0.07 in a forest and nothing in a cave, which were not timed again.
- **Cost:** none that can be measured. The build of a closed forest chunk with the copy took 5.72 ms, before 5.77; without the copy 5.53, before 5.50 (twelve starts of the
  Editor in turns; at most 0.20 more were allowed).
- **Tests.** `LeafWindTests`: after the copy every built point is there once and a page holds what its mask says; a page that is left out holds only faces for which the vertex shader's `is_far_leaf` is true,
  for 64 and 96 blocks, right at the limit and up to a million blocks from the origin. `GpuCullingTests`: both lists of the running world against the C# twin
  (`FrustumCulling.LeavesFolded`), and the distances of 24 pictures of the game with and without these pages. `FaceDirectionTests`: the masks, the sums and the count of pages.
  `PointBuildBenchmark.PointBuildAndCopy_Forest_MsPerChunk` times the build of a closed forest with the copy, where the sorting is; `PointBuild_Forest_MsPerChunk` ends before it.
