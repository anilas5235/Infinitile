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

Marks: **[code]** read in the code, **[seen]** seen in films or by a test, **[one]** one session's experience, **[open]** not merged or not
measured yet: the leaves in the wind (PR #304). Look at the PR before you rely on such a line.

## 1. Is this the right tool?

| What should happen | Use |
|---|---|
| a block, plant, liquid or light on it moves or flows for ever, and comes back to where it was | **this skill** |
| small things leave their place: fly, fall, rise, vanish | `new-particles` |
| the thing really becomes another one (a plant grows, a door opens, ice melts) | a voxel state: another voxel and an edit |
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
| shipped | water, lava, caustics, clouds | plants; leaves [open] |

Water was tried first with much more (grading of the scene behind, refraction). The owner had it replaced by a simple scrolling
pattern: „I don't want complex vertex shader for now" (DEC-119). Keep liquids flat, and tilt only the normal if waves are wanted.

## 2. Moving a pattern

- **World space, not the tile's own uv**, or every block shows a seam. Tops take x and z, sides their horizontal axis and y [code:
  `TransparentVoxel.shader`].
- **Take the gradients before the scroll** and before any branch, and pass them on (`SAMPLE_..._GRAD`). Else the mip level flickers.
- **Two samples of one tile, turned and scaled against each other** (water: 37° and 0.77; caustics: turned, 1.27 times smaller, drifting the
  other way). With both along the axes the water beat visibly every 4 blocks [seen].
- **Calm it in the distance.** Contrast down with the distance (water: 40 % at 80 blocks), or far water shimmers.
- **Hard steps, not gradients** fit the tiles: the caustics are cut into two flat steps.
- A thing that glows ignores the day; what lights it otherwise is `calc_voxel_light`. Caustics multiply the **sky** part only, so a torch
  does not flicker with them.
- **Lava** has the scroll already: `Voxel.liquidSurface.flowSpeed` (0.05), `patternStrength`, in the asset. Change these values before
  you write shader code. Its pattern is the tile's own, so a new look may be a new tile (`new-voxel`).

## 3. Moving corners

The vertex stage gets one point and one quad per corner (`fetch_vertex_data` in `VoxelShaderCommon.hlsl`), and adds the shift there. Every
pass that draws the thing must go through the same function (colour, depth), or the picture and the depth buffer part [code].

### Everything that meets must move alike

This is most of the work. A corner is drawn by several quads, blocks and partitions, and each works out its shift alone. They agree only
when the shift is made of things **all of them know**:

- **From the corner's resting place and the time** (leaves [open]): faces that meet in a corner rest in the same place, so they agree
  for free. Nothing else may come in: light differs from face to face at the same corner, and scaling by it opened slits [one].
- **From the plant's column and the corner's place in the plant** (plants): x and z are the point's own, which all pieces of a column
  share, random offset included. How far along the plant a corner lies has to be counted (below).
- **What stands still beside it.** Where the moving thing touches one that does not move (wood, ground, water, snow), the corner must
  stand still too. Leaves check the eight cells round a corner [open]. A plant's foot has the weight 0.
- **Only sideways.** No gap to the ground, no change at the water line, and gravity is not asked.

What is left over must be known and small: where the sky light falls by one level between two pieces of a tall plant, their joint is
off by up to 0.017 blocks. That was accepted and is in the docs. Work out such a number, do not guess it.

### How far

- One rule for all, by size, with a few numbers for the whole world. For plants (DEC-1210): the free end goes
  `way / (1 + fall * (min(height, 8) - 1))`, with way 0.25 and fall 0.15 in air, 0.2 and 0.07 under water, at most 0.14 when hanging. A
  place in between goes that times s^1.5 when standing (stiff at the foot), sqrt(s) under water or hanging, s = distance to the hold / height.
- A weight that grows in line with the height is **wrong**: a plant twice as high then goes twice as far. The first films had tall grass at 0.44
  blocks, and the owner wanted it "clearly less" [seen].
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

- The free bits of a point depend on its layer: plants and leaves use the fog slot of the liquids. Look at the head of `VoxelCommon.hlsl`,
  write there what you take, and check that no pass reads the old meaning for your points.
- **The point builder sees a prepared box**: the partition and one row more on each side. For anything further away (a kelp stem) it reads on in
  the chunk's interval list.
- A count that stops (7 pieces, 3 bits) must stop alike on both sides of a joint, in C# and in HLSL.

### Edits

If a corner's bits depend on neighbours, an edit changes points that it did not touch before:

- Find how far it reaches: up to 7 blocks along a stem, over an edge or a corner of the partition for leaves.
- `ChunkManager` must flag those partitions too, and only when there is something of the kind (`ReMeshPlant`), or every edit gets dearer.
- Two partitions whose joint changes should change in one frame (`ReMeshTogether`), or the joint jumps.
- The test: make every edit near a border, compare the points before and after, and demand that each partition that changed was flagged
  (`PlantWindTests.Edits_RebuildEveryPartitionTheyChange`).

## 4. The rest that hangs on it

- **Bounds.** A corner that leaves its block can leave its page's box, and the page is culled while a tip is in view. Grow the box of that
  layer only (`PlantSwayMax`); a larger box on solid blocks breaks their back-face test. The view walk asks too: `VoxelViewTable`
  (which voxels reach out of their cell) and `ViewWalkKernel.FrustumMargin`.
- **Time** comes from `Time.timeAsDouble` once per frame, turned into phases of 0 to 2π in C#, in double (`VoxelWind.Apply`). A float of
  seconds loses steps after hours, and one place for the time means that a standing game (`timeScale` 0, a frozen picture) holds
  everything. The Esc menu does not stop the clock. The older effects (water, caustics, clouds) use `_Time.y`; do not copy that.
- **Distance.** Full to 48 blocks, none from 80: there a tip moves less than two pixels, and a cut-out edge that moves by parts of a pixel
  shimmers. A branch skips the waves behind it.
- **Light.** The light stays the block's own at rest. In air the sky light scales the plants' wind: none in caves. Not for leaves (above).
- **Collision, picking, support, saves** stay at rest. **The outline** of the targeted voxel does too: on grass nobody minds, on a leaf block
  the moving block covers parts of the line close up. What to do there is being settled with PR #304 [open].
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
| off, far away, in the dark, standing game | nothing moves |
| edits | section 3 |
| the player's switch | PlayMode: two pictures half a second apart differ when on, are equal to the byte when off (`PlantWindWorldTests`). A standing clock and no water or clouds in the picture |
| the shader compiles | a case with its name in `RenderDataTests.VoxelShader_CompilesWithoutErrors`: a broken shader fails no other test |

- **A point's new bits change the recorded hashes** of `PointBuildTests`. Prove first that only your bits changed (mask them out, the old
  hash must come back), then record anew.
- A new file needs a rule in `Docs/Tools/test_areas.json`, above the general one of its folder. The wind has an area of its own, `Wind`,
  in `only_named`: its tests run when something of the wind changes. A second kind of movement in plants belongs there too; something else gets its own
  area only when it has more than a few seconds of tests.

## 6. What the reviewer checks first

1. Do all corners that meet get the same inputs? Name every input of the shift and ask whether each neighbour has the same value.
2. Every edit that changes an input: is each partition flagged?
3. The largest shift against the bounds, in all layers that use it.
4. All passes and cameras through one function; nothing taken from the frame before.
5. The cost while it is switched off, and in a world without any of it.
6. Films of the real build, not of the prototype, with the commit on them.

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
