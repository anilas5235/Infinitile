# new-animation reference

What the shipped animations are made of. Paths from `Assets/Engine/`, S = `Shaders/Urp/Shaders/`.

## Where things live

| Animation | Shader | C# | Doc (`Docs/MeshAndRenderPipeline.md`) | Decisions |
|---|---|---|---|---|
| plants in the wind, swell under water | S`VoxelWind.hlsl`: `plant_sway`, `wind_air`, `wind_water`, `wind_reach`; counting in `ComputeShaders/PointBuilder.compute`: `plant_pieces` | `Scripts/Render/VoxelWind.cs`; mark `VoxelPlant.sway`; edits `ChunkManager.ReMeshPlant` | 1.37 | DEC-1210…1212, DEC-1216, AD-419, AD-420 |
| leaves in the wind, far leaves closed | same file: `leaf_sway`, `wind_leaves`, `is_far_leaf`; `still_corners` in the point builder; outline: S`TargetOutline.hlsl` | `Scripts/Render/FarLeaves.cs`; every voxel with `alphaCutout`, no mark; edits `ChunkManager.ReMeshLeaves` | 1.40 | DEC-1213…1215, AD-421 |
| water and lava surface | S`TransparentVoxel.shader`: scrolled pattern, `wave_slope` for the normal | `Voxel.liquidSurface` (flowSpeed, patternStrength); `RendererSettings.waterWaveShade`, `waterWaveSpeed`, `waterAntiTiling` | 1.11 (steps), 1.12, 1.19 | DEC-119, DEC-665, DEC-984 |
| caustics | S`VoxelShaderCommon.hlsl`: `caustics_*` | `Scripts/Render/VoxelCaustics.cs` makes the tile; flag per face in the point builder | 1.17 | DEC-663, DEC-664 |
| clouds | S`VoxelClouds.shader` | `Scripts/Render/VoxelClouds.cs`, values in the material | 1.22, 1.29 to 1.31 | search "cloud" |
| wobble under water | `Shaders/Urp/Post/UnderwaterFog.shader` | `VoxelPostProcessHandler` | 1.19 | DEC-665 |

The wind is set once per frame in `VoxelWorldRenderer.UpdateSkyGlobals`, which is also the place for the globals of a new animation. The switch goes
through `Assets/Scripts/UI/GameSettings.cs` (`ChangeWind`, `ApplyWindAtStart`), `Assets/Scripts/UI/Hud/HudController.Menu.cs` and `Hud.uxml` (`menu-wind`).

## Bits of a point that the wind takes

`PointData.packed` is explained at the head of `Shaders/Urp/VoxelCommon.hlsl`. Setters and getters stand there too; never shift by hand elsewhere.

| Points | Bits | Meaning |
|---|---|---|
| a plant that sways | `packed.z` 8-10, 11-13 | pieces to the hold, to the free end (0 to 7) |
| | `packed.z` 15 and `packed.x` 30 | the kind: standing, in water, hanging |
| a leaf block | `packed.z` 8-11 | corner c of the quad (`position00` to `position03`) stands still |
| | `packed.x` 30 | the face lies between two leaf blocks of its partition; left out far away |

For liquids the same bits are the fog slot, the liquid's top and step; bit 31 of `packed.x` marks caustics on solid faces and is not set for a liquid's own. The voxel definition on the GPU has the word `Wind`: kind, extra height of a plant
drawn higher than its cell, and a number that all pieces of one plant share (`WIND_*` in `VoxelGpuConstants.hlsl`).

## Measured cost

RX 6900 XT, 1920 x 1080, GPU time per frame, on against off.

| Effect | Worst place | Cost |
|---|---|---|
| plants in the wind | meadow at eye height, six places in all, draw distance 12, moving up to 80 blocks | +0.01 ms, within what two equal rows differ by; up to 128 blocks estimated at 0.03 ms, not measured |
| caustics | the whole screen a shallow sea floor | +0.23 ms (Editor) |
| look of the water, waves in the normal included | over the sea to the horizon | +0.03 ms (Editor) |
| clouds with height | towards the horizon and from below | 0.43 to 0.56 ms for the pass (Editor), accepted by the owner (DEC-1061): too dear to be a model |
| leaves in the wind | forest, crowns, autumn forest and jungle from above, high in the sky | +0.01 ms at most |
| far leaves closed from 64 blocks on | the same five places | 0.06 to 0.41 ms **saved** |

The patterns were measured in the Editor by report tests, a good model for a first number: `CausticsCostReport`, `UnderwaterCostReport`. Limits for a new pattern:
none were ever set, take those of the wind (0.10 ms fine, up to 0.25 ms the owner decides).

The point build of a closed forest takes 0.13 ms longer per chunk for the leaves' still corners and inner faces (limit 0.20; `PointBuildBenchmark.PointBuild_Forest_MsPerChunk`).

So movement in the vertex stage has been nearly free, and what fills the screen in the fragment stage is what one has to watch. The plants were
estimated at up to 0.035 ms: estimates for vertex work were too high.

## The tests of the wind, as a pattern

- `Tests/EditMode/PlantWindTests.cs` with `PlantWindProbe.compute` (runs the shader's functions) on the fixture `PlantEditFixture`.
- `Tests/PlayMode/PlantWindWorldTests.cs` on the rig `PlayerEdgeCaseRig`: the menu's switch by pictures, the standing game, the bounds per layer.
- `Tests/EditMode/LeafWindTests.cs`: still corners in a random crown where eight partitions meet, edits, the outline, a partition far as a whole.
- `RenderProbe`: the four rows `wind off`, `wind on`, `wind on, again`, `wind off, again`, and `leaf far off`, `64`, `96`, `off, again`.
- Places for a probe run that showed plants: meadow 303.5, 131.6, 1690.5 (yaw 60, pitch 18); savanna -2504.5, 137.6, 4499.5 (30, 18); reeds 2009.5, 128.6,
  1061.5 (210, 10); reef 223, 126.2, -748 (0, 20); kelp -1280, 125, -704 (45, 12); view from above 0.5, 245, 0.5 (90, 20). Seed 1337; a change of the generator moves them.
  Lava: `locate active_volcano`, `shield_island`, `giant_hall`.
  Forests for leaves: -2851.5, 140.5, -2482.5 (180, 0) at eye height, 1856.5, 201, -3807.5 (225, 40) from above; jungle 160.5, 175, -2399.5 (0, 30).
