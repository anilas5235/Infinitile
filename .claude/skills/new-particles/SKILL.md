---
name: new-particles
description: "Recipe for small things that fly, fall or rise on their own in Infinitile and are no voxels: crumbs of broken blocks, smoke over chimneys, and later rain, snow, sparks, spray, dust, torch flames or falling leaves. Covers why it is an own instanced draw and not Unity's particle system, the three ways to build one (burst after an event, plume from a fixed source, all around the eye), movement worked out in the vertex shader from the time, finding sources in the voxels, fog under water and drawing order, light, limits, pause, teleport, allocations, the first-use hitch, the tests, and looks the owner turned down. Load it whenever a session plans, builds, films, reviews or measures particles, sprays, smoke or weather that falls. The way from idea to PR, films and cost are in new-animation/process.md. For blocks, plants or liquids that move in place load new-animation; for a thing that lies still in the world new-voxel or new-voxel-model."
---

# New particles

- **[process.md](../new-animation/process.md) first**: order of work, the owner's rules for movement, prototype, films, judging, cost, PR.
  The film tools are in `.claude/skills/new-animation/` too.
- [reference.md](reference.md): the two effects piece by piece, with their numbers, call sites and tests.

Marks: **[code]** read in the code, **[seen]** seen in films or by a test, **[idea]** nobody has built it here yet, **[open]** the smoke of PR #302: not
merged, its cost not measured. Look at the PR before you rely on such a line.

## 1. Is this the right tool?

| What should happen | Use |
|---|---|
| many small things leave a place, live for a moment, and nobody can touch them | **this skill** |
| a block, plant, liquid or light moves in place, for ever | `new-animation` |
| something falls and then stays (a layer of snow, a dropped item) | a voxel edit or an object of the game; the falling may be particles |
| fog, haze, a tint of the whole view | the fog and post passes (`Docs/MeshAndRenderPipeline.md`) |
| few things that react to the player (a fish, a mob) | a body of its own |

**Not Unity's particle system** (AD-416). It works out every particle on the CPU every frame, needs a material per texture array of the blocks,
and knows neither the voxel light nor the fog. The draw of our own is one instanced call per camera: a frame costs nothing on the main thread but
that call. Do not bring the particle system back for "just a small one".

## 2. The three families

Pick the family first; it decides nearly everything after it.

| | A burst after an event | A plume from a fixed source | All around the eye |
|---|---|---|---|
| for | crumbs, sparks of a hit, spray of a jump | smoke, torch flames, drips, spray at a fall | rain, snow, dust, leaves in a forest |
| state | one entry per particle, written **once** at the event | one entry per **source**; the particles are numbers | none, or what little says where it may fall |
| place | start + speed + time, in the shader | source + number + seed + time | a grid cell of the world + number + time |
| ends | its life is over | the source is gone | outside the box round the eye |
| shipped | `BreakCrumbs` | `ChimneySmoke` [open] | nothing yet [idea] |

All three: **the vertex shader works out where a particle is from the time alone.** No buffer is updated per frame, no compute pass runs per
frame, and nothing is read back. A particle whose time is over puts all its corners in one point.

For the third family, from what the other two taught, not tried [idea]:

- Particles belong to **cells of the world**, not to the camera: cell = floor of the place, seed from the cell. Moving or turning the head must not
  carry them along (light shafts that did were removed).
- Wrap the time per particle with `frac`, as the smoke does, and take a new random number for each round.
- Where may it fall? The answer has to come from the voxels: rain needs the highest solid block of a column, leaves need the leaf blocks.
  Search per chunk when it arrives and after edits (section 5), not per frame.
- It covers the whole screen and never stops, so its cost and its calm matter more than for the others.

## 3. The look

Beside the rules in process.md:

- **Particles are small and few.** Crumbs: 24 per block, 14 while the button stays down, 0.06 to 0.11 blocks (plants 0.04 to 0.09). The
  first ones were larger; after a try in the game the owner wanted them 30 % smaller (DEC-1201).
- **One plain colour each**, taken from the thing's own tiles, tint and glow, so that they belong to it (DEC-1200). Cubes
  with a piece of the tile looked good too; the owner took the cheaper ones.
- **Forms:** cubes for solid matter. For smoke, flat puffs of coarse squares (1/6 block) in three plain tones, hard cut (DEC-1206 [open]).
- **They leave by shrinking**, not by fading. Crumbs lie for a moment first („etwas länger liegen", about 2 s in all, DEC-1202).
- **Only what the player did**: none for placing, none for fills or the console (DEC-1203, DEC-1204).

**Films** (process.md, section 4) of an event need its worst cases: once on open ground, against a wall, digging straight down with the button held, in a
meadow with tall plants, in a cave by torch light, at night, and under water. The picture just before the event belongs to them. Of a source: right beside it, from far,
from above, once round it, at night. In a recording, an event is thrown the way `VoxelEditor` does it: `Note`, `SetVoxels`, `Throw`.

## 4. Building it

### The draw

`Graphics.RenderPrimitives` once per camera, from `VoxelWorldRenderer.Draw(context, cam)`, with a material made from a shader in
`RendererSettings` (assigned in `Assets/EngineSettings/VoxelEngineSettings.asset`: without that a player does not contain the shader), `worldBounds` round
everything that flies, shadows off. Nothing flying means no draw at all. Corners come from `SV_VertexID`: 36 for a cube, 6 for a flat puff.

- **Limit everything**: particles or sources in total, per event, distance, and cells per edit. When the buffer runs full, the oldest shrink away
  early; none may vanish in view. Take the nearest sources and thin out before the farthest distance, so none pops.
- **Bounds** must hold the whole flight, sideways drift included. Too small: the effect vanishes when its source leaves the view.
- **Flat puffs face the place of the eye, not the view direction**, or all of them turn when the head turns [seen]. Seen from straight above and
  below they need a rule of their own. Where two puffs change their order, one frame jumps: `film.py still` finds it.

### Opaque or blended: decide early

**Opaque (or cut out) and written to the depth buffer** is the way both effects took. Under water the fog is worked out from the depth
buffer: a blended particle writes no depth, gets the fog of the ground behind it, and vanishes in open water [seen]. Hard edges are also what
the look wants.

If something really must be blended, it goes into queue Transparent+2 (3002), the table "Drawing order" in `MeshAndRenderPipeline.md`. URP's
sorting by distance does not help: the voxel draws have bounds round the camera. Nothing uses that queue yet: expect the fog, the glass and
the water surface to need work of their own.

### Light and fog

- A burst keeps the light it had at the event: ask the six neighbours of the cell **before** the edit (a big edit clears the light for a moment). The
  day's brightness goes on, since `calc_voxel_light` puts it in later.
- Fog above water: `apply_horizon_fog` in the shader. Under water: nothing to do when depth is written.
- Small cubes need a fixed shade per side, on torch light too, or they are flat blots at night.

### Ground and walls

Ask the **voxels**, once, at the event: `World/Collision` (`CollisionShapes`, boxes per voxel) and `VoxelWorld.TryGetVoxel`. There is no Unity
physics in the game any more. `BreakCrumbs.Aim` finds the place where a crumb lands, turns it back at walls and stores the time of landing; the
shader only stops there. If the ground is broken later, only the crumbs that lie on it are aimed again (`DropRested`). Ask per frame and per
particle for nothing.

This was the long part of the crumbs: half blocks, edges of holes, walls of dry tunnels under water, pits deeper than the search. Read the names
of `BreakCrumbsTests` before you write a landing of your own, or reuse `Aim`.

### Time, pause, world changes

- `Time.timeAsDouble` minus an epoch that starts with the first particle after a pause, passed as a float: exact after days, and `timeScale` 0 holds
  everything. Not `_Time.y`.
- Numbers of steps that go into a hash: keep them small (`fmod`), or the noise breaks up after hours.
- **Teleport** (`PlayerCommands.MoveTo`): a burst is cleared, a turn of the view alone is not. **Regenerating** the world clears it too.
  **A new draw distance** releases and creates all render resources, yours as well.
- An effect is an ornament: if its shader is missing or its start fails, log it and let the world run without. Dispose what was half made.
- C# and HLSL hold the same struct and constants. Name the partner in a comment on both sides. Both
  effects have only that; `GpuConstantsTests` compares constants of the voxel shaders and is the place for yours.

## 5. Finding the sources in the voxels [open]

A source is found in the **voxels**, not in the generator: then a chimney the player built smokes, and a broken one stops.

- `VoxelWorldRenderer` tells the effect about a chunk that arrived or changed (`Look`) and one that left (`Forget`).
- Changed chunks wait in a queue without doubles, and **two per frame** are searched, in Burst, over the chunk's interval list: runs of equal
  voxels, so most of a chunk is skipped.
- After an edit, a source that was there before keeps its start and its seed, or its plume would jump.
- Then the nearest sources are chosen each frame from the list, without an allocation.

A voxel that is common (leaves, grass) gives thousands of sources per chunk. Then store something coarse per chunk (one height and one share per
cell of 4 or 8 blocks) instead of a list [idea].

## 6. The first time

The first use of a compute pass, a shader and Burst code all at once took 14 ms in the Editor, in the middle of the player's first break. With both warm-ups
it is 1.2 ms:

- `WarmUp()` at the start of the world runs the whole path once, twice where the second run differs, and clears it.
- The first `Draw` for a game camera draws one invisible instance in front of the eye, so that the shader is compiled for the graphics card.

Test it as `FirstBreak_FindsEverythingReady` does, and time the first use apart from the rest. An effect that starts by itself has the same hitch: warm it
up too. The smoke has no warm-up; whether it needs one is not measured [open].

## 7. Tests and cost

| Proof | Example |
|---|---|
| counts and limits: per event, held button, far away, full ring, big edit, fill | `BreakCrumbsTests`: `BigEdits_FarOnes_AndFullRings_StayInTheirLimits`, `ConsoleEdits_ThrowNothing` |
| nothing there: no draw, no work | `NothingFlying_DrawsNothing_AndPlacingThrowsNothing` |
| no garbage per frame and per event | `FlyingCrumbs_AllocateNothing` (`Is.Not.AllocatingGCMemory`, after a warm run) |
| stands still with the time | `Crumbs_StandStillWhileTheTimeDoes` |
| world change, teleport, failed start | `Crumbs_DoNotOutliveTheirWorld`, `Teleport_ClearsTheCrumbs_…`, `FailedStart_LeavesNothingBehind` |
| the search: found, broken, covered, too many | EditMode, `ChimneySmokeTests` on small made-up chunks [open] |
| it is in the picture at all | two pictures with the effect on and off differ. Without a window no camera renders by itself: `ShotRunner.Render` |
| the shader compiles | a case in `RenderDataTests.VoxelShader_CompilesWithoutErrors` |

Files in `Scripts/Render/**` and `Shaders/**` already run the areas Engine and PlayMode, so a new effect needs no new rule for them. New tests take one of these
areas and stay short; what builds a world again is `[SlowTest]` (`unity-tests`).

**Cost** (how to measure: process.md, section 6):

- An event: an explicit report test. Limit 0.5 ms of the main thread at p95. Stone 0.41 ms; grass with a tall plant on it 0.54 ms, which the owner accepted
  (DEC-1207).
- Drawing: a switch (`DrawSmoke`) and four rows in `RenderProbe`. The worst place is right beside the source, where few puffs fill the screen. Limit of the smoke 0.3 ms
  on the graphics card; not measured yet [open].
- Searching while chunks load: a marker (`Voxel.Render.SmokeSearch`), limit 0.2 ms per frame at p95; nothing once the world stands.

## 8. What the reviewer checks first

1. What happens at the hundredth event in ten seconds, and at one edit of 10,000 cells?
2. What is asked or written **per frame**? It should be the time and the draw.
3. Teleport, regenerate, draw distance, end of the world, missing shader.
4. Struct and constants in C# and HLSL, field by field.
5. Beside a wall, in a corner, under water, in a hole, on half blocks, 100,000 blocks from the origin (places are floats: steps of 1/128 block there).
6. Under water, in front of glass and behind it, in front of the water surface: is it hidden by what it should be hidden by?
7. The head turned while it flies: does anything turn along?

## 9. Tried and turned down

| Idea | Why not |
|---|---|
| Unity's particle system | CPU per particle, a material per texture array, no voxel light (AD-416) |
| crumbs with a piece of the tile on them | liked as well; one plain colour is cheaper (DEC-1200) |
| larger and more crumbs | too much, above all with the button held (DEC-1201) |
| smoke of cubes, or heaps of cubes | a stack of crates; rubble |
| soft, blended smoke | nothing else in the game is soft, and the fog comes out wrong under water |
| smoke of round lumps | rocks |
| giving the flat puffs a rounded depth | hardly better, and slivers where puffs cut each other |
| floating particles under water | offered with the look of the sea, not picked (DEC-665) |
| crumbs when placing a block | not wanted (DEC-1203) |
