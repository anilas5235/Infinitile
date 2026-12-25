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
| Owner's picks and rejected looks | `Docs/Decisions.html`, area "Voxels" (crystals DEC-1012…1018) |

## The parts marked [new]

They come from three branches that were open when this was written (2026-12-25). Look first whether your checkout has them:

```bash
git grep -n 'CheckKeys(' -- '*VoxelModel.cs'     # the keys this checkout reads
ls Docs/Tools/solid_shapes.py; grep -n 'class Stone' Docs/Tools/box_shapes.py
```

If a part is missing, merge origin/master, or see whether its PR is still open. If master differs from this table, master
is right: correct the table.

| Part | What it does | Comes from |
|---|---|---|
| `top` on an element: `[x1, z1, x2, z2]` | the rectangle of the box's upper end; not for planes; the box's own footprint counts as none | PR #249 (DEC-1095, DEC-1096) |
| `Stone` in `box_shapes.py`, model `LooseStones` | stones made of bands with `top` | PR #249 |
| `Docs/Tools/solid_shapes.py`, models of mushrooms, bracket fungus, corals, rock columns | bodies of levels joined by leaning sides | `claude/solid-shapes-a60b33` (DEC-1098…1104, DEC-1115…1117) |
| `pick_in_block` on the model | the player aims at the voxel only up to its block's top | `claude/reeds-above-water-eba14c` (DEC-1108) |
| `Voxel.inLiquidModel` | a model of its own for the voxel's in-water form | same branch |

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
python .claude/skills/new-voxel-model/check_model_uvs.py .                       # all models, about 15 s
python .claude/skills/new-voxel-model/check_model_uvs.py . Torch --tiles "$SCRATCH/tiles"    # tiles of the committed names
python .claude/skills/new-voxel-model/check_model_uvs.py . --model a.json --tile body=a.png --tile tip=b.png
```

It knows only the keys that the checkout's `VoxelModel.cs` reads, so `top` is an error where the engine would reject it. Its
bake gave the same corners and UVs as `quads()` of `box_shapes.py` and `solid_shapes.py` for 26 models.

What shipped models print, so that you can tell news from old news:
- `on the pixel`: sea pickles, tube worms, torch, sponge, gypsum cluster.
- `bleed` from mip 1 on: tube worms, sea pickle tops and the torch's top, whose tips start right on the body.
- `bleed` on single faces at the wall: amethyst, celestine and citrine clusters.
- `out`: fans and two-block crosses reach past the page bounds (known), the lily pad lies a texel under its block.

## Compare the bake without an Editor

Seen in one session, for a change to `VoxelModel.cs`: a small console program with `VoxelModel.cs`, `QuadDef.cs`,
`QuadDrawCondition.cs`, `JsonReader.cs` and `Unity.Mathematics.dll`, built once from master and once from the branch, prints
the quads of every model; the two outputs must be equal bit for bit. It takes seconds and finds mistakes long before an
Editor slot is free. It does not replace the PR tier.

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

- PRs: #147 (format, DEC-650…659), #148 (sea pickles, sponge), #228 (tube worm), #234 (gypsum cluster), #235 (geode clusters,
  `cut_at_wall`), #249 (loose stones, `top`).
- Memories: `voxel-models-2026-12-09`, `geode-crystal-clusters-2026-12-23`, `gypsum-crystal-voxels-2026-12-23`,
  `tube-worm-voxel-2026-12-22`, `coral-redesign-2026-12-07`, `ocean-voxels-2026-12-09`.
- The marks **[one]** stand for the answers of single sessions: loose stones (jagged edges, blind look, console bake), reeds
  (joints, ambient occlusion, plane distance), hanging roots (mirror effect, remap proof). When a second voxel confirms or
  refutes one, change the mark.
