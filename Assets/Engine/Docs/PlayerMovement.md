# Player Movement

The player is a box that moves on the voxel data itself (DEC-1150). Unity's physics takes no part: chunks have no
colliders and no physics step runs.

## Parts

| Part | What it does |
|---|---|
| `CollisionShapes` | The boxes that stop a body, up to two per voxel id, in native memory. `VoxelRegistry.CollisionShapes` builds them once from the voxel assets |
| `IVoxelSource` | Where the mover reads voxels from: `WorldVoxelSource` in the game, a hand-made grid in the tests |
| `VoxelBoxMover` | Moves a box by a way and says what it met (`BodyMoveResult`). Also finds the ground under a place, tests whether a place is free, and whether voxels may be placed |
| `BodyWalk` | Gravity, jump and walking speed for a frame, on top of the mover; in a liquid wading, swimming and climbing out |
| `BodyStance`, `BodySizes`, `SwimSpeeds` | Standing, sneaking or lying: which one the body wants, whether there is room, and how fast it swims |
| `EyeGlide` | The way of the eye from one stance to another |
| `SurfaceBob` | The slow swing of the eye at the surface of a liquid |
| `PlayerBody` | The player's body in the scene: walking and flying controllers, teleports and the block editor go through it. It also lets the eye follow a step and a change of stance |

The shapes, the mover and the walk are plain structs and static methods without managed memory; with a source of native
memory they also run in a Burst job. `WorldVoxelSource` reads the world and belongs to the main thread.

## What stops the player

- A whole block, and a voxel up to its height (snow layers, slabs, the lily pad).
- Upper slabs and stairs in their real shape, in every turn (DEC-1152).
- Rock columns, icicles and crystal clusters with one box each (DEC-1155, DEC-1156): `bodyFrom` and `bodyTo` on the voxel asset, in
  texels, as authored; the registry turns it with the voxel. It is never larger than what is drawn. A cluster stands
  out at most half a block, so on a floor one steps over it.
- Nothing else: plants, corals, mushrooms, loose stones, torches. Water and lava are swum in.
- A voxel that is not loaded and everything below the world are solid; above the world is air (AD-395).

## A move

The box is 0.6 wide and 1.8 high, the eye 1.7 over the feet (DEC-1151).

1. A way is cut into parts of at most half the box's width (AD-396).
2. A body that is in a box is first set free: a little deep in the ground it is lifted by up to a step, a shoulder in a wall goes
   back into its cell, a body in a rock column goes into the nearest free cell beside it, and one that is buried comes
   out in the first room above that is high enough.
3. Each part goes along x and z (the longer one first), then along y, and stops at the first box on its way.
4. When a wall stops it and the body is on the ground, it tries again half a block (0.55) higher and comes down on the step
   (DEC-1153); where something hangs too low for that, only as high as what is in the way. In a jump there is no step up. The way over the edge is at least 0.02 long, or a step would not hold
   the body at frame rates where a single way is shorter than that.
5. A body on the ground follows the ground down by as much, so stairs down are walked, not fallen.

A box closer than 0.01 does not count as met. From 131,072 blocks out a float's step is larger than that, and the
tolerance is that step, up to 0.12. From about a million blocks on the player only gets forward in jerks, because the
position is a float, but the ground holds. Sneaking is slower, so its ways get too short for a float earlier: at 120 frames a
second from about half a million blocks on, at 240 from about 260,000.

`BodyWalk` splits a frame into parts of at most 0.02 s and uses the exact parabola, so a jump is 1.25 high at every frame
rate. A jump starts only on the ground, and a ceiling ends it.

## Sneaking

While left Ctrl (gamepad: east button, the action `Crouch`) is held, a walking player sneaks (DEC-1157…1159). In flight the
same button goes down. The player can change the key and choose to toggle sneaking instead (DEC-1178); taking off ends it.

- **Speed** 2 blocks/s, a third of walking, also with the sprint key held. A jump is as high as always.
- **Height** 1.5 instead of 1.8, the eye 1.4 instead of 1.7; the eye glides there in 0.12 s. So a sneaking player fits
  through a gap of a block and a half.
- **Standing up** waits until there is room for 1.8. Until then the player stays low and slow without the key; in
  flight it stays low, but flies as fast as ever. A spectator always stands.
- **Edges.** On the ground each axis of a move ends where the body would lose the last box it could stand on (`ToEdge`): 0.02 of
  it stay on the block, so the eye is 0.28 past the edge and sees the block's side. The way along the edge stays free. What the
  body can step down (0.55) is no edge. Only the key holds the body back: without it, or in a jump, it goes over.

## Swimming

As in Minecraft (DEC-1180…1186). Water and lava count in the column under the body's middle, up to the drawn surface; a plant or
a slab that stands in water counts as water (AD-411).

- **Upright**, from 1 block of the body in the water: 3 blocks/s on the level, the jump key goes up and `Crouch` down at 3.
  Without a key one sinks at 0.5. With the jump key one rests at the surface, 1.4 deep, the eye 0.3 above it. A shelf 1 block
  deep is then a step, so one walks out at a beach.
- **At rest at the surface** the eye swings slowly, 0.12 down and back in 2.5 s, and never comes closer to the water than 0.18. It
  begins and ends softly. Only the eye moves, not the body (`SurfaceBob`), so climbing out and building are as without it.
- **Lying** begins with sprint and forward while the eye is under water: 5.5 along the view, 0.6 high, the eye 0.4 over the feet,
  through gaps 1 high. At the surface one lies 0.3 deep until one looks more than 20 degrees down. It goes on at
  that speed as long as forward is held, also when sprint is let go, and ends without forward, once there is room to stand. Forward
  alone does not begin it again. Where a press switches sprinting (DEC-1178), a second press ends it. The rule is
  `BodySizes.Ahead`; on a stick forward begins half way and ends at a quarter. On land running ends with the sprint key.
- **From one to the other** (DEC-1186) the feet stay where they are. The eye goes 1.3 down to lie and 1.3 up to stand, in 0.25 s, with a
  soft start and a soft end; changed on the way, it turns round softly. Getting up needs the room above the feet. Under a
  ceiling one lies on, also with free water below, and gets up by itself once there is room. One who lies at the surface and gets
  up has the head in the air already: there the legs go down into the water, and the eye rises only from 0.1 to 0.3 above it.
- **Crawling**: out of the water where there is no room to stand one stays lying, at 2 blocks/s and without a jump, and gets
  up by itself: to 1.5 where 1.8 does not fit. On land nobody lies down.
- **Out at a bank**: jump held and moving against it. The body rises at 5 blocks/s until the edge is a step away. Only onto
  ground level with the water, with no more on it than a step on land (0.55): a slab or up to four snow layers. A block higher is too
  high (`BodyWalk.BankHeight`, 0.65 above the drawn surface), from lava too. The bank needs room for the body. The next jump needs the key pressed again.
- **Shallow water**, more than 0.3 and less than 1 block: at most 3 blocks/s; jumps and sneaking at edges as on land. The limit
  holds until the body stands where it is shallower, so hopping through is no faster than wading.
- **Lava** halves the speeds (`swimSpeed` on the voxel asset), and nobody lies down in it.
- In water `Crouch` counts only while it is held, also when sneaking is toggled, and getting into the water ends toggled sneaking.
- Jump pressed twice starts flying in water too; flying is not slowed there.

**Flying on and off** (DEC-1248): two taps of jump start it and two more end it, in the air, in water and in a low gap. The player
then falls, swims or stays low, as after `G`. To end it the presses must be at most 0.35 s apart and each at most 0.2 s long
(`DoubleTap`), so holding jump or tapping it now and then to rise goes on flying. To start it, pauses up to 0.75 s are enough. A
spectator is not affected.

The speed nears the wanted one along an exact exponential (AD-412), so one swims equally far at every frame rate, and it goes on
without a jump when the stance changes. At the start of the world over water the player begins at the surface.

## In the game

- The body moves in `Update`, so it is at its place in every frame, and an edit counts at once.
- A step moves the body at once; the eye catches up in about 0.1 s (AD-397). A teleport or a `pose` skips that.
- The box takes the size of a new stance at once and the eye glides after it (`EyeGlide`), the same at every frame rate. On its way
  down it is never in what hangs above the low box: where a passage is close ahead it hurries, and a ceiling pushes it down.
- A teleport and the start of the world look for the ground under the whole box, on the voxel data. The player is held until
  that ground is built. Ground further below than the draw distance is not built from up there, so the player is not held for
  it (`VoxelWorld.IsInDrawWindow`): it falls onto the voxels. At the start of the world it is set onto the ground first, or
  to the surface where a liquid over it is deep enough to swim, and then held until the ground is built.
- A body that was set somewhere, or was a spectator, takes the highest stance it has room for at its feet before its first move
  (`PlayerBody.Fit`): in a passage 1 high it crawls on and is not moved out above the rock.
- A block is not placed into the player. One that reaches at most 0.15 over the feet is, and lifts the player: a snow layer,
  or a block under the feet in a jump that is almost high enough.
- `Physics.simulationMode` is `Script` in the project settings (AD-398), so no physics step runs.

## Tests

`VoxelBoxMoverTests` (every shape from every side, steps, ceilings, buried, the edges of the world, far out, no
allocation, in a Burst job), `VoxelBoxMoverRandomTests` (random moves in random worlds against a slow reference; the long
run is in the Slow tier), `BodyWalkTests` (the same jump and the same swimming at every frame rate), `EyeGlideTests` and `SurfaceBobTests` (the eye between two stances
and at the surface: soft, no jerk, the same at every frame rate), `CollisionShapeTests` (the boxes and the liquid of every
shipped voxel; nobody gets stuck in two geodes of the shipped world) and `PlayerBodyTests` (PlayMode: standing, edits,
steps, teleports, placing, no collider in the scene).

The awkward cases are in `BodyEdgeCaseTests` (EditMode: doorways, gaps, ceilings, slopes of blocks and blocks that change
around the body, sneaking at edges and through gaps, and in `BodyEdgeCaseTests.Water` swimming, banks, ice, lava and crawling, at 240 to 2 frames a second) and `PlayerEdgeCaseTests` (PlayMode: edits around 81 bodies in one world,
worlds that are not loaded yet or built anew, the camera in a hole; long walks and flights once a day). `BodyWatch` checks
every body after every frame: never in something solid, never below the world, never held for long. They run for changes
to the mover, the shapes, the voxel queries and edits, and the player (area `Body`, skill `unity-tests`).
