# new-particles reference

Paths from `Assets/Engine/`, S = `Shaders/Urp/Shaders/`. From the root of the repository: the reasons in `Docs/WorldGenV2/defaults-risks.html` (AD-416, AD-417; AD-418
with PR #302), the picks in `Docs/Decisions.html` (DEC-1200…1205; DEC-1206 and 1207 with PR #302), the items in `Docs/GameSpec.html`: GAME-30 crumbs, GAME-33 torches,
GAME-38 effects in the world. The full description: `Docs/MeshAndRenderPipeline.md` here, version 1.38 for the crumbs, 1.39 on the branch for the smoke.

## Crumbs of broken blocks

| Piece | Where |
|---|---|
| owner of the ring, event, landing, draw | `Scripts/Render/BreakCrumbs.cs`; made and drawn by `VoxelWorldRenderer` (`Crumbs`) |
| colour, once per crumb | `Shaders/Urp/ComputeShaders/BreakCrumbs.compute`: a spot on one of the block's own quads, its tint and glow |
| place, turn, light, shade | S`BreakCrumbs.shader`, struct in `BreakCrumbs.hlsl` |
| shaders in the settings | `RendererSettings.crumbShader`, `crumbColours` |
| the event | `VoxelEditor`: `Note(writes, eye)` before `SetVoxels`, `Throw(heldOn)` after it |
| cleared | `PlayerCommands.ClearCrumbs`, `VoxelWorldRenderer.HandleRegenerating` |

| Number | Value |
|---|---|
| ring | 1024 crumbs of 72 bytes; beyond 640 the oldest begin to shrink |
| per block | 24; 14 from the second block of a held button on; plants at most half; at least 6 |
| per break | the block hit and at most 72 for all others it takes along |
| an edit of more than | 128 broken cells throws none |
| distance | 32 blocks |
| life | 2 s ± 25 %, under water 1.25 times as long; the last 0.33 s it shrinks |
| fall | 15 blocks per second squared; ground is looked for 12 blocks down |

How the event goes: `Note` keeps the cells and their light while the world still has them. `Throw` drops the dead from the ring, lets crumbs fall on whose
ground was just broken, hurries the oldest if the ring gets full, makes the new ones, uploads that stretch of the ring once, and runs the colour pass
once per run of equal voxels. The columns of the world it asked about are remembered for the one break: all its crumbs land on the same few.

Ending: one without ground in reach dies before it has fallen as far as was searched. It turns over by whole quarter turns, so it lies flat. It shrinks towards
its lower side, so it does not float.

## Smoke of the deep sea's chimneys (PR #302, not merged)

| Piece | Where, on `claude/chimney-smoke` |
|---|---|
| search, choice, draw | `Scripts/Render/ChimneySmoke.cs`: `Look`, `Forget`, `Update(eye)`, `Draw(cam)`; `FindTips` in Burst |
| form and movement | S`ChimneySmoke.shader` |
| hooks | `VoxelWorldRenderer`: chunk data ready and changed, chunk removed, `Update`, `Draw`; switch `DrawSmoke`; `Ornament(...)` makes effects the world can do without |
| what counts as a chimney | the two voxels from `VoxelWorld.ChimneyVoxels`; the rule in `FindTips`: 3 or more blocks (`LeastHeight`) of the vents' rock on top of each other with water above |

| Number | Value |
|---|---|
| puffs per plume | 36, place = `frac(time * speed / height + number / 36 + seed)`; a new random number per round |
| plumes | the 12 nearest, within 192 blocks, thinner from 144 |
| height, radius | 8 to 15 blocks, 0.62 to 1.05, by the height of the chimney; ends 2 blocks under the surface |
| a new plume | grows in over 3 s |
| search | 2 chunks per frame |

Known and left: now and then the order of two puffs jumps, since each is a flat card; the owner was shown it. From above the smoke is darker (0.4), or it looks like
a pale cloud before the dark ground. The glow at the mouth fades square by square; per puff, whole puffs glowed.

## Later effects, as first thoughts

Nothing here is decided. Each needs its own diagnosis and the owner's pick.

| Effect | Family | Look first at |
|---|---|---|
| torch flames and sparks (GAME-33) | fixed source | the search and the choice of the smoke. Torches can stand by the hundred: limit the emitters |
| spray where the player falls into water, sparks of a tool | burst | `BreakCrumbs`; spray ends at the water's surface; sparks can do without the search for the ground |
| rain, snow | around the eye | no buffer, no search per drop: drops from place and time, and a map of the highest solid block per column for roofs; what happens under a roof and over water; the sound and the light of a wet day are not part of this |
| falling leaves | around the eye | one start and one landing per cell of 4 x 4 columns. The autumn colours are in the tiles (`LeavesAutumn`, `LeavesBirchGold`, `LeavesLarch`), not in the biome tint. `WIND_DIRECTION` in `VoxelWind.hlsl` for the drift; `wind_air` is a push at one moment, not a way. Place: `locate autumnforest` |
| dust, embers | around the eye | the owner did not pick floating particles under water: ask first |
