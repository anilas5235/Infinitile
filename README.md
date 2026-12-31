# Infinitile

Infinitile is a voxel game with its own engine, built in Unity. It generates a large, varied world around the player,
who can explore it, dig in it and build in it.

![A river winding through a colourful forest at sunset, with a mountain on the right](Docs/Images/evening-river.jpg)

## Download

Windows x64 and Linux x64 builds are on the [Releases](https://github.com/anilas5235/Infinitile/releases) page. There
is only a creative mode so far, and worlds are not saved yet.

## Features

- **World**: 13 land and 11 ocean biomes in a world 512 blocks high, with mountains, rivers, canyons and changing shores
- **Caves**: connected systems with giant halls, lakes and ravines, mossy, karst, ice and volcanic caves, geodes and sea caves
- **Volcanoes**: craters with lava, cinder cones, volcanic islands, hot springs and smoking vents in the deep sea
- **Plants**: many kinds of trees, coral reefs, and mushrooms and corals in 3D; grass and leaves move in the wind
- **Look**: day and night, soft block and sky light, clouds, and water that gets darker and bluer with depth
- **Play**: walk, sneak, swim and fly, build with slabs and stairs, and use an inventory with search and a command console
- **Engine**: world generation in parallel Burst jobs, geometry built and culled on the GPU, and collision without Unity physics

## Controls

Move with **W A S D** and the mouse, jump with **Space** (twice to fly), break with the left mouse button and place
with the right one. **E** opens the inventory, **T** the console and **Esc** the menu, where the Controls page lists
all keys and lets you change them.

## Performance

The goal is 120 frames per second for at least 95 % of all frames (8.33 ms each). On a Radeon RX 6900 XT, at the default
draw distance, the slowest of 61 measured places stays within 4.3 ms in Full HD and 6.4 ms in 4K for 95 % of its frames.
The [performance page](Docs/Performance/README.md) has the results and how they are measured.

## How it works

The engine has three layers. The world layer holds the loaded chunks and takes queries and edits. The job layer
generates voxels and light around the player in the background. The render layer builds the geometry from them with
compute shaders and draws only what can be seen. The [System Overview](Assets/Engine/Docs/SystemOverview.md) explains
the parts, the data flow and the folders.

## Documentation

| Document | What it covers |
|---|---|
| [System Overview](Assets/Engine/Docs/SystemOverview.md) | The engine's parts and folders; the best place to start |
| [Chunk Pipeline](Assets/Engine/Docs/ChunkPipeline.md) | Loading, scheduling, light and edits |
| [World Generation Pipeline](Assets/Engine/Docs/WorldGenerationPipeline.md) | The world generator, pass by pass |
| [Mesh & Render Pipeline](Assets/Engine/Docs/MeshAndRenderPipeline.md) | Geometry and drawing on the GPU |
| [Player Movement](Assets/Engine/Docs/PlayerMovement.md) | Walking, sneaking, swimming and collision |
| [Docs index](Docs/README.md) | Specifications, decisions, plans, tools and releases |

## License

MIT License, see [LICENSE](LICENSE). **Provided as-is with no support.** Do what you want with it, but please provide
attribution.

The fonts and libraries in the game have their own licenses: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt), also in every download.
