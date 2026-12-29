---
name: new-animation
description: "Recipe for making things of the world move in Infinitile without changing a voxel: movement in the voxel shaders, as plants and leaves in the wind, the water surface, caustics and clouds have it, and later lava that flows, fire or flags. Covers when a shader animation is the right tool, moving corners against moving a pattern, where the shader gets its numbers, joints and slits, neighbours over partition borders, edits, bounds, light, time and pause, distance, the settings switch, the tests, and looks the owner turned down. Its process.md (diagnosis, prototype, films, agent review, the owner's pick, cost by render probe) and film tools serve new-particles too. Load it whenever a session plans, builds, films, reviews or measures a movement of blocks, plants, liquids or light patterns. For small things that fly on their own (crumbs, smoke, sparks, rain, falling leaves) load new-particles; for the resting shape or tile of a voxel new-voxel and new-voxel-model."
---

# New animation in the shaders

How to make something of the world move while its voxels, its collision and its place in the save stay as they are.

- **[process.md](process.md) first**: order of work, the owner's rules for movement, prototype, films, judging, cost, PR.
- [reference.md](reference.md): where each piece of the shipped animations lives, their numbers, the free bits, the tests.
- [film_scenes_template.cs](film_scenes_template.cs), [film.py](film.py), [probe_cost.py](probe_cost.py): recording, films and test
  pictures, the cost from a probe run.

Marks: **[code]** read in the code, **[seen]** seen in films or by a test, **[one]** one session's experience.

## 1. Is this the right tool?

| What should happen | Use |
|---|---|
| a block, plant, liquid or light on it moves or flows for ever, and comes back to where it was | **this skill** |
| small things leave their place: fly, fall, rise, vanish | `new-particles` |
| the thing really becomes another one or spreads (a plant grows, a door opens, lava runs into a hole) | another voxel and an edit; the game has no block updates yet |
| only the shape or the picture at rest is wrong | `new-voxel-model`, `new-voxel` |
| the whole screen changes (under water, dizziness) | a full-screen pass, as `UnderwaterFog.shader` |
| something the player touches moves (a boat, a mob) | none of these: it needs a body and collision |

Then choose **what** moves. The cheapest that gives the look wins:

| | Move the pattern | Move the corners |
|---|---|---|
| for | liquids, lava, glowing cracks, light on the ground, clouds | plants, leaves, cloth, anything whose outline moves |
| works in | the fragment shader: the lookup goes along with the time | the vertex stage, before the light and the fog |
| can break | the mip level, visible tiling, seams between faces | joints, bounds, neighbours, the outline of the targeted voxel |
| costs | per pixel: worst with the eye close and the screen full of it | per corner: worst from above, with the most quads in view |
| shipped | water, lava, caustics, clouds | plants, leaves |

Water was tried first with much more (grading of the scene behind, refraction). The owner had it replaced by a simple scrolling
pattern: „I don't want complex vertex shader for now" (DEC-119). Keep liquids flat, and tilt only the normal if waves are wanted.

A pattern needs sections 2, 4 (time, switch, cameras), 5 and 6; section 3 is for corners alone.

## 2. Moving a pattern

- **World space, not the tile's own uv**, or every block shows a seam. Tops take x and z, sides their horizontal axis and y [code:
  `TransparentVoxel.shader`].
- **Take the gradients before the scroll** and before any branch, and pass them on (`SAMPLE_..._GRAD`). Else the mip level flickers. The sharp texel lookup needs one too: `voxel_tex_uv_wrap` takes the `fwidth` from outside.
- **Two samples of one tile, turned and scaled against each other**: tops of liquids 37° and 0.77, caustics turned, 1.27 times smaller, drifting the
  other way. With both along the axes the water beat visibly every 4 blocks [seen].
- **How the two are joined decides the look.** The liquids take the mean: soft, and half the contrast. The caustics take the darker of the two and then
  cut it into two flat steps: crisp, and it fits the tiles. A mean blurs hard forms, so do not expect plates or veins from it.
- **Calm it in the distance**, or it shimmers. A new movement gets its distance in `DetailLimits`, a multiple of 32, fades out before it and
  ends in the mean of what it showed, never in a jump; `detail mark on` in the console shows where. Liquids go plain by 64 blocks, caustics by 128. Tops of
  tinted water also calm down on the way there, and only they have the waves and the slow change of contrast; everything else in `TransparentVoxel.shader` runs for lava too.
- **The scroll offset** grows for ever. Wrap it in C#, in double, at the tile's period (1 block for a tile of the voxels; for the turned sample
  the offset is added after the turn, so it wraps there too), and hand over the offsets. The shipped patterns multiply `_Time.y`: fine for hours, not exact for days.
- **Which way?** All tops of a liquid drift the same way in the world, all sides run down. That is calm water. Something that visibly *flows* would then
  run uphill on half of all slopes. Either let the tops churn on the spot without a common direction, or give each cell a direction from its neighbours:
  bits in the point, a rebuild after edits, and a tear at each change of direction unless the samples of neighbouring cells are blended. Try the first way first.
- **Values of the asset are read once** (`VoxelRegistry.CreateVolumeFogDef` fills `_VoxelVolumeFog`), so they cannot be the variants of one film run: put a
  global in front for the prototype. The struct is laid out the same way in the shader, `RenderDataTests` compares size and offsets.
- **Steps:** the top of a liquid lies lower than the block, and a side over a lower liquid reaches down to it (`is_liquid_top`, `is_liquid_step`). Look at the pattern there.

### What glows

Lava is the case. It does scroll today (`flowSpeed` 0.05: 20 s for one block), but the pattern hardly shows. That is worked out from the tile and the
formulas, not looked at in the game; make a picture first. A higher speed alone will not do:

- **The glow burns the pattern out.** `calc_glow` multiplies by 1 + glow / 8, so by 7 for lava; its red is then far above 1, and tone mapping and bloom make one
  bright orange of all of it. The tile itself has little contrast, and `patternStrength` is at its limit of 1. Contrast has to be made **after** the glow: a dark
  part (crust) must glow less, not only be darker. Work out the colour on the screen for the darkest and the brightest part before you film.
- **Its look changes with the hour.** The light is the stronger of day and block light, times glow: yellow by day, orange at night (worked out, not looked at).
  Film both.
- **It may look like a neighbour**: the magma block has dark plates in a glowing field already (DEC-887). And lava must stay „red orange hot, not see thru at all" (DEC-759).
- The liquids are drawn after a depth pass of their own, one liquid face per pixel. So a shader branch for lava costs one face, but a shift of corners would have
  to go into both passes.
- A new tile belongs to `new-voxel`, with a session and a pull request of its own, merged first. Lava that really **spreads** is no animation: it needs block
  updates, which the game does not have. Ask the owner which of the two is meant.

## 3. Moving corners

The vertex stage gets one point and one quad per corner (`fetch_vertex_data` in `VoxelShaderCommon.hlsl`), and adds the shift there. Every
pass that draws the thing must go through the same function (colour, depth), or the picture and the depth buffer part [code].

### Everything that meets must move alike

This is most of the work. A corner is drawn by several quads, blocks and partitions, and each works out its shift alone. They agree only
when the shift is made of things **all of them know**:

- **From the corner's resting place and the time** (leaves): faces that meet in a corner rest in the same place, so they agree
  for free. Nothing else may come in: light differs from face to face at the same corner, and scaling by it would open slits.
- **From the plant's column and the corner's place in the plant** (plants): x and z are the point's own, which all pieces of a column
  share, random offset included. How far along the plant a corner lies has to be counted (below).
- **What stands still beside it.** Where the moving thing touches one that does not move (wood, ground, water, snow), the corner must
  stand still too. Leaves check the eight cells round a corner. A plant's foot has the weight 0.
- **Only sideways.** No gap to the ground, no change at the water line, and gravity is not asked.

What is left over must be known and small: where the sky light falls by one level between two pieces of a tall plant, their joint is
off by up to 0.017 blocks. That was accepted and is in the docs. Work out such a number, do not guess it.

### How far

- One rule for all, by size, with a few numbers for the whole world. For plants (DEC-1210): the free end goes
  `way / (1 + fall * (min(height, 8) - 1))`, with way 0.25 and fall 0.15 in air, 0.2 and 0.07 under water, at most 0.14 when hanging. A
  place in between goes that times s^1.5 when standing (stiff at the foot), sqrt(s) under water or hanging, s = distance to the hold / height.
- A weight that grows in line with the height is **wrong**: a plant twice as high then goes twice as far. The first films had tall grass at 0.44
  blocks: „für tall grass ist es schon fast zu viel … die Bewegung wird schnell zu groß, wenn die Sachen mehrere voxel hoch sind".
- Too little is wrong too: with 0.10 + 0.15 / height, reeds of five blocks looked static in their lower half [seen].
- An asset carries a mark, never a number: `VoxelPlant.sway` = `None`, `Yes`, `Stiff`.

### The wave

- Sum a few sines: one long gust that travels over the land, its strength changing over tens of blocks, and one or two small swings, so that
  nothing stands still between two gusts. Periods that do not fit into each other (6, 13, 3.1, 4.3 s): no visible repetition.
- Under water slower and wider: 10 and 19 s. At 6 to 7 s kelp looked like in the wind [seen].
- Know the largest sum. It goes into the bounds and into a test.

### Where the numbers come from

| From | Good for | Price |
|---|---|---|
| the corner's place and the time | leaves | nothing |
| bits in the quad table (`QuadData.flags`) or a word of the voxel definition | what holds for every voxel of a kind | nothing per point |
| bits in the point (`packed`), written by `PointBuilder.compute` | what depends on neighbours: pieces to the hold, still corners | reads in the point build, a rebuild after edits |
| a wider point | - | do not: 28 bytes times millions of points |

- The free bits of a point depend on its layer: plants and leaves use the fog slot of the liquids and the bits of their top and step. Look at the head of `VoxelCommon.hlsl`,
  write there what you take, and check that no pass reads the old meaning for your points.
- **The point builder sees a prepared box**: the partition and one row more on each side. For anything further away (a kelp stem) it reads on in
  the chunk's interval list.
- A count that stops (7 pieces, 3 bits) must stop alike on both sides of a joint, in C# and in HLSL.

### Edits

If a corner's bits depend on neighbours, an edit changes points that it did not touch before:

- Find how far it reaches: up to 7 blocks along a stem, over an edge or a corner of the partition for leaves.
- `ChunkManager` must flag those partitions too, and only when there is something of the kind (`ReMeshPlant`, `ReMeshLeaves`), or every edit gets dearer.
- Two partitions whose joint changes should change in one frame (`ReMeshTogether`), or the joint jumps. Leaves may follow some frames
  later: their gap is at most 0.035 blocks, too small to see. Work out the gap, then decide.
- The test: make every edit near a border, compare the points before and after, and demand that each partition that changed was flagged
  (`PlantWindTests.Edits_RebuildEveryPartitionTheyChange`).

## 4. The rest that hangs on it

- **Bounds.** A corner that leaves its block can leave its page's box, and the page is culled while a tip is in view. Grow the box of that
  layer only (`PlantSwayMax`); a larger box on solid blocks breaks their back-face test. The view walk asks too: `VoxelViewTable`
  (which voxels reach out of their cell) and `ViewWalkKernel.FrustumMargin`. Leaves needed nothing: 0.035 blocks
  fit into the margin that every page box has (`PlantOffsetMax`, 0.167).
- **Time** comes from `Time.timeAsDouble` once per frame, turned into phases of 0 to 2π in C#, in double (`VoxelWind.Apply`). A float of
  seconds loses steps after hours, and one place for the time means that a standing game (`timeScale` 0, a frozen picture) holds
  everything. The Esc menu does not stop the clock. The older effects (water, caustics, clouds) use `_Time.y`: that stands still with the game too, but loses steps after
  long play.
- **A distance limit from the start**, for every animation in the world, with a fade before it. A subtle movement cannot be seen far away, so it is not
  worked out there (owner: „können wir uns die mühe sparen"), and a cut-out edge that moves by parts of a pixel shimmers. Choose it by where the largest shift
  falls under a pixel or two: the smaller the movement, the nearer.
  - Plants stand still from 128 blocks on (`DetailLimits`), fading from 77. It was 80 as built; in the running game the owner asked for 128, above all
    for the tall grass of the savanna (DEC-1216).
  - Leaves stand still from 64 on, fading from 48 (DEC-1214). Liquids are plain from 64 on, caustics from 128 (DEC-1217). All limits stand in `DetailLimits`, multiples of 32, the side of a partition; `detail` in the console changes them.
  - It saves the waves in the vertex stage, behind a branch, and that is little: the wind measured at most 0.01 ms (plants up to 80 blocks, leaves up to 64). **The gain is in what stillness allows:** far leaves
    are also drawn closed and without the faces between them, 0.06 to 0.41 ms of the graphics card saved (DEC-1215). `is_far_leaf` decides for a whole partition, by the same
    limit, in the forward and the depth pass alike, and nothing is built anew.
  - It does **not** save what is done without knowing the eye: the work in the point build (counted pieces, still corners), the partitions rebuilt after an edit, the
    larger page boxes, and the corners still go through the vertex stage. Measure the point build apart.
- **Light.** The light stays the block's own at rest. In air the sky light scales the plants' wind: none in caves. Not for leaves (above).
- **Collision, picking, support, saves** stay at rest.
- **What is drawn exactly on a moving surface moves with it**, through the same function in its shader and not a copy. On grass nobody minds the outline of the targeted
  voxel standing still; on a leaf block its lines vanished behind the moving faces close up. That counts as a plain bug, no choice for the owner: `TargetOutline.hlsl` calls
  `leaf_sway` for its corners, and `VoxelWorld.StillCorners` tells it which of them stand still.
- **Shadows:** the voxel shaders have no shadow pass. If one comes, it needs the same shift.
- **Liquids** see the moved corner through their depth test only. Keep everything that lies in one plane with a liquid's face still, or the
  two fight.
- **The switch:** a global that makes the shader leave out the waves; nothing is rebuilt when it changes. Saved in `GameSettings`, not applied in
  automated runs (`AutomatedRun.Active`), a button in the settings menu.
- **Several cameras** (Scene view, pictures of tests): take the camera from `_WorldSpaceCameraPos`, keep no state per frame in the shader.

## 5. Tests

`select_tests.py` picks what runs (`unity-tests`). What a new animation owes on top:

| Proof | How, and the example |
|---|---|
| neighbours agree | run the shader's **own** function in a small compute shader over made-up places, many sizes, twenty times: `PlantWindProbe.compute`, `Pieces_StayTogether`. Demand too that something moved, or a wave of 0 passes |
| C# and HLSL say the same | the same probe against the C# rule; constants that both hold go into `GpuConstantsTests` |
| it stays in its bounds | the largest shift of the probe against the constant that grows the box |
| every voxel that should move does, all others do not | by name in a list, so a new asset must be entered; through the point builder and the vertex function |
| off, far away, in the dark, standing game | exactly the resting shape |
| edits | section 3 |
| the player's switch | PlayMode: two pictures half a second apart differ when on, are equal to the byte when off (`PlantWindWorldTests`). A standing clock and no water or clouds in the picture |
| a pattern: it can be seen, it goes the right way | run the pattern function in a small compute shader: neighbours agree at block edges, sides move down, light and dark differ enough after glow and tone mapping. That the other liquids stayed as they were: `WaterRenderingTests`, `RegistryTests` |
| the shader compiles | a case with its name in `RenderDataTests.VoxelShader_CompilesWithoutErrors`: a broken shader fails no other test |

- **A point's new bits change the recorded hashes** of `PointBuildTests`. Prove first that only your bits changed (mask them out, the old
  hash must come back), then record anew.
- `Assert` inside loops over 100,000 corners takes most of a test's time: compare first, `Assert.Fail` only for a difference.
- A new file needs a rule in `Docs/Tools/test_areas.json`, above the general one of its folder. The wind has an area of its own, `Wind`,
  in `only_named`: its tests run when something of the wind changes. A second kind of movement in plants belongs there too; something else gets its own
  area only when it has more than a few seconds of tests.

## 6. What the reviewer checks first

1. Do all corners that meet get the same inputs? Name every input of the shift and ask whether each neighbour has the same value.
2. What lies on or against the moving surface: outline, snow, water line, wood?
3. Every edit that changes an input: is each partition flagged, the diagonal ones too? An edit that changes no light rebuilds no neighbour by itself.
4. The largest shift against the bounds, in all layers that use it.
5. All passes and cameras through one function; nothing taken from the frame before.
6. The cost while it is switched off, and in a world without any of it.
7. Films of the real build, not of the prototype, with the commit on them.

## 7. Tried and turned down

| Idea | Why not |
|---|---|
| a strength per kind of plant | many numbers, and the wrong ones: tall plants went too far (DEC-1210) |
| the shift from the height inside the block alone, without data | stones, crystals and torches sway, plants of two blocks break at the joint |
| a table per texture | one more read per corner, and a texture is not a piece of a plant |
| hanging roots in the wind | wood (DEC-1212) |
| medium and strong leaves | the calm one was picked (DEC-1213) |
| light shafts under water | fixed to the screen, later wrong in motion too; removed (DEC-665) |
| strong wobble under water | too strong; now 0.0006 and only beyond 4 blocks (DEC-665) |
| waves that move the water's geometry | a simple flat surface was wanted (DEC-119); the waves are in the normal |
