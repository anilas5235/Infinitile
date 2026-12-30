# new-voxel-model reference

Details for [SKILL.md](SKILL.md). Paths are relative to the repo root.

## Where the truth is

| What | Where |
|---|---|
| Every key of the format, how a model is baked, most shipped models | `Assets/Engine/Docs/MeshAndRenderPipeline.md`, "Version 1.15 (Voxel Models)" |
| Parser and bake | `Assets/Engine/Scripts/VoxelConfig/Data/Mesh/VoxelModel.cs` (`Parse`, `Bake`) |
| Light, ambient occlusion, random turn and offset per quad | `add_quads` and `BuildPoints` in `PointBuilder.compute` |
| Texture lookup and face shade | `voxel_tex_uv`, `sharp_texel_uv`, `face_shade` in `VoxelShaderCommon.hlsl`; the cut-off is in `CutoutVoxel.shader` |
| Bounds a model must stay in | `PageBounds.FromPartition`, `VoxelRenderConstants.PlantOffsetMax` and `PlantOffsetDownMax` |
| How a model is aimed at | `VoxelTargetShapes.cs` |
| Owner's picks and rejected looks | `Docs/Decisions.html`, area "Voxels" (crystals DEC-1012…1018, stones 1095…1097, mushrooms to rock columns 1098…1104 and 1115…1118, coral fans 1119…1121, tall reeds 1108) |
| Why the most quads in one voxel set the build time | "Cost of a quad" in `MeshAndRenderPipeline.md`, DEC-1123 |

## Building blocks in the shape tools

A new shape in `solid_shapes.py` needs all of these; the second and third are missed in silence:
1. the layout in `LAYOUTS`,
2. its tile name in `TILES`, or no tile is drawn,
3. its name in `TURNED`, if it turns per column,
4. a branch for its kind in `colour()`: an unknown kind is painted as a mushroom cap and stops with a `KeyError`,
5. where some of its faces are plain, a line in `scale_of()`.

`CORALS`, `FANS` and `COLUMNS` are only for new members of those families: their colours come from the name.

| Block | Makes |
|---|---|
| `Solid`, `box` | a stack of rectangular levels joined by leaning sides, standing or out of the wall (`axis='z'`); `first`, `last`: its end faces |
| `_stem`, `_cap`, `_shelf` | mushrooms, bracket fungus |
| `_fork`, `_branch` | a leaning branch with twigs |
| `_Plane.part`, `_sea`, `_ribs`, `_lobe`, `_cup` | flat parts on a leaning plane: a forked sea fan, a ribbed fan, a leaf, a part of a funnel |
| `_ring` | a ring of 4 or 6 sides whose size and middle change with the height (rock columns) |
| `_rooted` | moves the start of every branch to where its neighbour (a kind in `STEMS`), the floor or the wall hides it best; stops on an open far end, not on a start that still pokes out. Solids of two levels only |
| `_walled` | moves the feet of a wall shape behind the wall, for `cut_at_wall` |
| `scale_of` | which plain faces get less room in the tile |

`box_shapes.py`: `Box`, `Point` and `Stone`, in `LAYOUTS` and `STONES`.

## Wiring a model to a voxel

1. `Standard/Models/<Name>.json` plus a `.json.meta` with a `TextScriptImporter` and a fixed GUID. The tools write both.
2. In the voxel's `.asset`, only these lines change when a cross becomes a body. Ids, names, light, collision and placement
   stay:

```yaml
  model: {fileID: 4900000, guid: <guid in the .json.meta>, type: 3}
  textureSlots:
  - name: body
    texture: {fileID: 2800000, guid: <guid in the tile's .png.meta>, type: 3}
  all: {fileID: 2800000, guid: <the flat sprite, still the inventory icon>, type: 3}
```

3. The tile: 128 × 128, copied `.png.meta` of a cut-out sibling (`alphaIsTransparency: 1`, `mipMapsPreserveCoverage: 1`,
   mipmaps on). Alpha only 0 or 255. The array of the foliage layer throws when one tile has another format, and an image without
   any clear pixel is imported in another one.
4. `meshLayer` 2 (Foliage), `collision` 0, `lightAttenuation` 0 for a body inside a block. The foliage layer is drawn from both
   sides and cuts at alpha 0.5.
5. For a layout in `box_shapes.py`: add it to `LAYOUTS` (upright `Box`es: square footprints, no two sharing an x range in the
   tile), run the tool, and draw the tile in `make_tiles.py`. The tile of upright boxes is their front view, so it can also be the icon.
6. A line in the table of shipped models in `MeshAndRenderPipeline.md`, and DEC rows for the owner's picks. The numbers come
   from the coordinator.

**Facings.** A model that grows out of a wall is written with its back at z = 0 and grows towards +Z. `facing: 3` (Full)
and `topBottom: 1` make twelve forms of it. The front is the direction it grows in. Code:
`registry.VariantOf(baseId, VoxelOrientation.Make(front, upsideDown))`.

| Holds on to | Rock at | Front |
|---|---|---|
| floor | y − 1 | `FrontPosY` |
| ceiling | y + 1 | `FrontNegY` |
| wall | x − 1, x + 1 | `FrontPosX`, `FrontNegX` |
| wall | z − 1, z + 1 | `FrontPosZ` (the base id), `FrontNegZ` |

The base id alone sits on a wall, not on the floor. `upsideDown` rolls the body half a turn about its growth axis: a second
look for free.

## How far colours travel

With the sharp texel filter (the shipped setting) a lookup close up stays in the middle of a tile pixel and blends two pixels
only over the one screen pixel that crosses their border. Further away, the mipmaps take over: mip *m* averages
2^m × 2^m tile pixels and blends two of those, so it reaches up to 1.5 × 2^m px past an edge.

A tile pixel is as big as a screen pixel at about 7.3 blocks (1080p, 60 degrees, 128 px per block); each mip doubles that.
A face with half the density reaches the same mip at twice the distance.

| Gap between two colours | Clean to about |
|---|---|
| 1 px | 7 blocks |
| 3 px (0.4 texel) | 15 blocks |
| 6 px (0.75 texel) | 30 blocks |

A small body is a few pixels big at 30 blocks, so 0.4 to 0.6 texel has been enough for every voxel so far.

## check_model_uvs.py

```bash
python .claude/skills/new-voxel-model/check_model_uvs.py .                       # all models, under half a minute
python .claude/skills/new-voxel-model/check_model_uvs.py . Torch --tiles "$SCRATCH/tiles"    # tiles of the committed names
python .claude/skills/new-voxel-model/check_model_uvs.py . --model a.json --tile body=a.png --tile tip=b.png
```

It knows only the keys that the checkout's `VoxelModel.cs` reads. Its bake gives the same corners and UVs as `quads()` of the two
shape tools for all 25 models of `solid_shapes.py`, the sea pickles, the sponge, the tube worm and the stones. Two known
differences: `quads()` does not cut at the wall, and `stone_quads()` ends the feet at the floor.

What shipped models print, so that you can tell news from old news. It is known and not fixed: the tops of sea pickles and the torch
mix colours from about 15 blocks on, crystal clusters have small bands of colour at the wall.
- `on the pixel`: sea pickles, tube worms, torch, sponge, gypsum cluster.
- `bleed` from mip 1 on: tube worms, sea pickle tops and the torch's top, whose tips start right on the body.
- `bleed` on single faces at the wall: amethyst, celestine and citrine clusters; celestine also at its tips (mip 3).
- `bleed` at mip 3 alone: single faces of the mushrooms, bracket fungus, mossy stones, living pink and blue fans and the living yellow branch
  coral.
- `out`: two-block crosses and the reeds' straps reach past the page bounds (known; a tip can vanish at the screen's edge), feet of
  stones, corals and fans in the floor, the tube worm all round, the lily pad a texel under its block.
- `unused`: `Fan`, `WallFan`, `CrossTurned` have no voxel any more.

## Compare the bake without an Editor

Seen in one session, for a change to `VoxelModel.cs`: a small console program with `VoxelModel.cs`, `QuadDef.cs`,
`QuadDrawCondition.cs`, `JsonReader.cs` and `Unity.Mathematics.dll`, built once from master and once from the branch, prints
the quads of every model; the two outputs must be equal bit for bit. It takes seconds and finds mistakes long before an
Editor slot is free. It does not replace the test run.

## Look at a model in the game

Use the test wall of `new-voxel` with these spots, and a shot list of your own:

- a floor of the biome's real ground with a 4 × 4 field of the voxel (shows the quarter turns and the random offset),
- one body alone against a ground of another tone, 2 to 3 blocks from the camera, looking along a diagonal edge,
- stacked pieces as columns of 1, 2, 3 and 5, hanging and standing,
- every facing, with the wall it grows from,
- in water at the depth it lives at (`InLiquidOf`).

The random offset moves small plants by up to 1/6 block, so a body near its block's edge hangs over it. Sheets do not show
that.

## Evidence

- The DEC rows above name the picks and the numbers. What a session learns beyond them goes into this skill.
- The marks **[one]** stand for the answers of single sessions: loose stones (blind look, console bake), reeds
  (plane distance), hanging roots (mirror effect, remap proof). When a second voxel confirms or
  refutes one, change the mark.
