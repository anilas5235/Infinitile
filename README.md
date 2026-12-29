# Infinitile

Infinitile is a voxel game and engine built in Unity. It generates a Minecraft-scale world around the player as they move, lets them build and dig in it, and draws it from GPU buffers without Unity meshes.

## Download

You can download Windows x64 and Linux x64 builds from the
[Releases](https://github.com/anilas5235/Infinitile/releases) page. [Docs/Releases.md](Docs/Releases.md) describes how
releases are made.

The game has a creative mode only. Worlds are not saved yet: changes to blocks are lost when their area unloads or the game closes. Your settings, key bindings and inventory are kept.

## Features

### World

- **Terrain**: a 3D density generator driven by a data-defined noise graph, in a world 512 blocks high, with mountains, overhangs, rivers, canyons, ponds, snow and sea ice.
- **Biomes**: 13 on land and 11 in the sea, from desert and jungle to swamp, cloud forest, cherry grove, coral reef and frozen ocean. Shores depend on the climate, and red, dark and grey soils replace the brown earth where they fit.
- **Caves**: connected cave systems with giant halls, ravines and still lakes, and mossy, karst, ice and volcanic cave biomes. There are also crystal geodes, lava tubes, and sea caves with surf caves, blue holes and grottos.
- **Geology**: tilted rock layers, deep slate, ore veins, and ores that match the rock around them.
- **Volcanoes**: large volcanoes with craters and lava, cinder cones, volcanic islands, coloured hot springs, and smoking vent fields in the deep sea.
- **Plants**: trees, bushes, cacti and coral reefs built from templates, and mushrooms, corals and other plants with real 3D shapes.

### Look

- Sun, moon and stars over a day and night cycle, clouds with height, and mist in the cloud forest
- Block light and sky light with soft corners; water swallows light with depth and by colour, with moving light patterns on shallow floors
- Grass, flowers and leaves that move in the wind, crumbs from broken blocks, and smoke over the deep-sea vents
- Grass, leaves and water tinted by biome

### Play

- Walking, sprinting, sneaking (you do not fall off edges), swimming and diving, flying, and a spectator mode
- Movement and collision run directly on the voxel data, without Unity physics
- Placing and breaking blocks one by one or with the button held, including slabs, stairs and turned blocks
- An inventory with categories and search, a hotbar and a backpack
- A console with commands for teleporting, finding biomes and landmarks, filling and copying areas, undo, templates, time and more (`help` lists them)
- Settings for graphics, draw distance and controls; the keys can be changed

| Key | Action |
|---|---|
| W A S D, mouse | Move, look |
| Space | Jump; twice to start or stop flying; up in water and in flight |
| Left Shift / Left Ctrl | Sprint / sneak, or down in water and in flight |
| Left / right / middle mouse button | Break / place / pick a block |
| 1–9, mouse wheel | Hotbar |
| E, T, Esc | Inventory, console, menu |
| G, F3 | Switch between walking, flying and spectator; information panels |

## Performance

The goal is 120 frames per second for at least 95 % of all frames (8.33 ms per frame at p95).

The last full run, on 2026-12-29, visited 61 places in a player build, covering every biome and the special features. It ran at 1920 × 1080 with a draw distance of 12 chunks (384 blocks):

| What | Frame time at p95 |
|---|---|
| Slowest of the 61 places (over the cloud forest) | 4.3 ms |
| Fast flight, 80 blocks per second | 3.4 ms |
| Standing still | 3.6 ms |

The machine had an AMD Ryzen 7 5800X, a Radeon RX 6900 XT and 32 GB of memory, with Windows 11 and Direct3D 11. The numbers are in [Docs/Performance](Docs/Performance/README.md), with a guide to running the suite.

## Technology

- **Engine**: Unity 6000.3 with the Universal Render Pipeline (URP)
- **Computation**: Burst-compiled jobs on native memory, within a main-thread time budget per frame
- **Rendering**: compute shaders, vertex pulling, paged global buffers, indirect draws
- **UI and input**: UI Toolkit and the Input System

## Architecture

The engine has three layers. The game code (player and UI) sits on top of them.

### World

Owns the loaded chunks and offers voxel queries, edits and world events. A chunk is a column of 32 × 512 × 32 voxels, split into 16 partitions of 32³.

**Key classes**: `VoxelWorld`, `ChunkManager`, `ChunkPool`, `VoxelBoxMover` (collision)

### Jobs

Turns the area around the player into background work in three stages: voxel data, light, and the geometry requests.

**Key classes**: `VoxelEngineScheduler`, `ChunkScheduler`, `DensityChunkJob`, `LightScheduler`, `PartitionBuilder`

### Render

Builds the geometry on the GPU, keeps it in global buffers and draws only what can be seen. It skips geometry outside the view, faces that point away from the camera, and partitions that no line of sight can reach, such as closed caves.

**Key classes**: `VoxelWorldRenderer`, `ChunkIntervalStore`, `PointBuilderHandler`, `RenderBufferManager`, `GpuCuller`, `ViewWalk`

## Data Flow

1. **Generate**: a job per chunk computes terrain, caves, rock, surface and plants. Each chunk depends only on the seed, its position and the settings, so neighbours fit together without reading each other.
2. **Light**: once the 3 × 3 chunks around a chunk have their voxels, a job spreads sky light and block light. Edits update the light in place.
3. **Upload**: voxels and light go to the GPU as compressed runs in one paged buffer.
4. **Build**: a compute shader writes one point per visible face of a partition. Partitions without voxels are skipped.
5. **Copy**: the points move into the pages of four global buffers: solid, transparent, foliage and leaves.
6. **Cull and draw**: each camera's visible pages feed indirect draws, and the vertex shader expands every point into a quad.

An edit goes through the same path for the partitions it touches.

## Project Structure

```
Assets/
├── Engine/                    # The engine
│   ├── Docs/                  # How the engine works (see below)
│   ├── Editor/                # Inspectors, world generation preview, performance suite, player builds
│   ├── Resources/             # Voxels, biomes, models, templates, noise graph, surface rules
│   ├── Scripts/
│   │   ├── Commands/          # The console and its commands
│   │   ├── Controls/          # Key table and key names
│   │   ├── Data/              # Voxel and light data of a chunk
│   │   ├── Diagnostics/       # Measuring runs and frame times
│   │   ├── Inventory/         # Block inventory
│   │   ├── Jobs/              # Schedulers and jobs: chunk data, light, geometry requests
│   │   ├── Render/            # GPU buffers, culling, sky, clouds, wind, particles (Post/: water fog, glass)
│   │   ├── Settings/          # Engine settings
│   │   ├── Shots/             # Screenshot lists
│   │   ├── ThirdParty/        # Priority queue
│   │   ├── Utils/             # Constants, collections, logging
│   │   ├── VoxelConfig/       # Voxel, biome and model definitions, registries
│   │   ├── World/             # VoxelWorld, chunk store, voxel ray, collision
│   │   └── WorldGen/          # Noise graph, density, biomes, surface, caves, geology, flora
│   ├── Shaders/               # Compute and render shaders
│   └── Tests/                 # EditMode, PlayMode and performance tests
├── EngineSettings/            # Settings assets: engine, world generation, biome set
├── Scenes/                    # The game scene
├── Scripts/                   # Game code outside the engine
│   ├── Player/                # Player, movement, camera, block editing
│   └── UI/                    # HUD, menu, inventory, console, controls page
└── InputSystem_Actions.inputactions  # Input bindings

Docs/                          # Specifications, decisions, measurements, tools
```

## Documentation

How the engine works today:

1. **[System Overview](Assets/Engine/Docs/SystemOverview.md)**: folders and core systems
2. **[Chunk Pipeline](Assets/Engine/Docs/ChunkPipeline.md)**: the life of a chunk, scheduling, light and edits
3. **[World Generation Pipeline](Assets/Engine/Docs/WorldGenerationPipeline.md)**: the generator, pass by pass
4. **[Mesh & Render Pipeline](Assets/Engine/Docs/MeshAndRenderPipeline.md)**: geometry and rendering on the GPU (read "Current state" first)
5. **[Player Movement](Assets/Engine/Docs/PlayerMovement.md)**: walking, sneaking, swimming and collision

[Docs/README.md](Docs/README.md) is the index of everything else: the [world generation spec](Docs/WorldGenV2/index.html), the [engine spec](Docs/EngineSpec.html), the [plans for the game](Docs/GameSpec.html) and the [register of decisions](Docs/Decisions.html).

## License

MIT License. See the [LICENSE](LICENSE) file for details.

**Provided as-is with no support.** Do what you want with it, but please provide attribution.
