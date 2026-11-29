# new-voxel reference

Details for [SKILL.md](SKILL.md). Paths are relative to the repo root.

## Voxel asset fields (`Assets/Engine/Scripts/VoxelConfig/Data/Voxel/Voxel.cs`)

The YAML stores the enums as numbers.

| Field | Values | Notes |
|---|---|---|
| `textureMode` | 0 AllSame (`all`), 1 TopBottomSides (`top`, `bottom`, `side`), 2 SixSidesUnique, 3 AllUnique | rocks 0; logs, sandstone-like and fossil-on-side blocks 1 |
| `meshLayer` | 0 Solid, 1 Transparent, 2 Foliage | leaves are Transparent with `alphaCutout: 1`; plants are Foliage |
| `category` | 1 Terrain, 2 Stone, 3 Wood, 4 Plants, 5 Liquids, 6 Light, 7 Building (0 None fails a test) | rocks, ores, fossils, petrified wood: 2; clays/soils: 1 |
| `facing` | 0 None, 1 Axis (log-like), 2 Horizontal, 3 Full | the asset is authored axis Y, front +Z |
| `topBottom` | 0 / 1 | adds an upper (upside-down) orientation like a slab. **Not** a top/bottom texture flag; textures follow `textureMode` |
| `collision` | 1 | 0 for walk-through blocks (every Foliage voxel) |
| `alwaysRenderAllFaces` | 0 | 1 only for a few special shapes (MushroomBrown) |
| `shape` | Cube: `{fileID: 11400000, guid: 4f233acb5e735874f81d54b07e03336a, type: 2}` | data-only shapes in `Standard/Shapes/` |
| `all` / `top` / `bottom` / `side` … | `{fileID: 2800000, guid: <tile .png.meta guid>, type: 3}`, unused `{fileID: 0}` | |
| `lightEmission`, `glow`, `lightAttenuation` | emitters (torch 14,10,5; lava 15,9,3), opaque = 15 | category Light for blocks made to give light |
| `biomeTint`, `biomeTintMask` | grass/plant tint (DEC-122) | tiles from `Docs/Tools/make_tint_tiles.py` |

`m_Script` must stay `{fileID: 11500000, guid: 7f45a94d2e634c16a6e55fc59e032951, type: 3}` (Voxel.cs). The package
reference is `package: {fileID: 0}`; the importer sets it.

## GUIDs and .meta files

- New GUIDs: 32 lowercase hex characters, random (`python -c "import uuid; print(uuid.uuid4().hex)"`). Never reuse
  one. Write the .meta by hand so the GUID is fixed before Unity sees the file. Then the asset references in the
  voxel YAML and the `Standard.asset` line are right before the first import.
- Voxel `.asset.meta`:
  ```yaml
  fileFormatVersion: 2
  guid: <new guid>
  NativeFormatImporter:
    externalObjects: {}
    mainObjectFileID: 11400000
    userData: 
    assetBundleName: 
    assetBundleVariant: 
  ```
- Tile `.png.meta`: copy a sibling's (solid: `KenneyDerived/calcite.png.meta`; cut-out:
  `KenneyDerived/leaves_jungle_transparent.png.meta`) and change only the `guid:` line. The cut-out meta differs in
  `alphaIsTransparency: 1` and `mipMapsPreserveCoverage: 1`. Keep `enableMipMap: 1` and `isReadable: 1`.
- `Standard.asset` line (append at the end of `voxel:`, before `biomes:`):
  `  - {fileID: 11400000, guid: <voxel asset guid>, type: 2}`
- Line endings: the repo stores LF through `core.autocrlf`, and the Windows checkout shows CRLF. Before you commit,
  check that `git ls-files --eol <files>` shows `i/lf` for each new text file.

## In-game test wall

Needs an Editor slot (Editor queue skill) and Play mode (`playtest-screenshots` skill: spectator mode, HUD off,
daylight frozen, `runInBackground`). Run from the Bash tool. This example builds a 6×4 host wall with the new block at
three spots, at (x0, y0, z0), facing −z:

```bash
unity cmd eval -- '
var reg = Engine.Scripts.VoxelConfig.DataImporter.Instance.VoxelRegistry;
var w = Engine.Scripts.World.VoxelWorld.Instance;
ushort host = reg.GetIdOrThrow("std:Stone"), nu = reg.GetIdOrThrow("std:Limestone");
int x0 = 0, y0 = 140, z0 = 0;
for (int x = 0; x < 6; x++) for (int y = 0; y < 4; y++)
  w.SetVoxel((x == 1 && y == 1) || (x == 2 && y == 1) || (x == 4 && y == 2) ? nu : host, new UnityEngine.Vector3Int(x0 + x, y0 + y, z0), true);
return "ok";'
```

- Build one wall per new voxel, side by side, plus a plain 3×3 of each new block (repeats). For strata, also build a
  2-block layer through the host.
- Keep each eval small (5 s main-thread limit): one or two walls per call.
- Light: look by day, then at night or in a cave with a torch (`std:Torch`) a few blocks away. Torch light is warm
  orange, so cool tiles shift.
- The owner can also build walls from the in-game console (T or /): `setvoxel x y z std:Name`.
- Shots: `unity cmd screenshot` writes to `Temp/pipeline-screenshots/`. Copy them to the notes folder at once.

## PR body template

```markdown
<Batch> voxels in their own PR before <phase step>. The owner picked every look from the review sheets.

## Voxels (appended to `Standard.asset`, existing ids unchanged)
| std id | Look (owner pick) | Faces |
|---|---|---|
| `std:Name` | X1 short description | all / top+side / facing Axis, category … |

Rejected options and why (so nobody retries them): …

## Placement (the phase session's job)
- Name: where it goes (biome, depth, host class).

## Tools
- `Docs/Tools/make_tiles.py`: draws the N new tiles; reproduces the picked candidates pixel for pixel and leaves
  every existing tile unchanged (`compare_tiles.py`).
- `Docs/Tools/voxel_review_sheet.py --batch <name>`: the sheets the owner picked from.

## Checks
- [ ] In-game test wall in Play mode (owner checks the look)
- [ ] `PointBuildTests` hash: unchanged / re-recorded because …
- [ ] EditMode + PlayMode green

🤖 Generated with [Claude Code](https://claude.com/claude-code)
```

## Where the history is

- Memories: `feedback-kenney-tile-style`, `voxel-review-workflow`, `feedback-voxels-in-sub-session`,
  `strata-voxels-2026-11-29`, `palette-world-tour-2026-11-10`, `library-copy-null-assets`.
- PRs: #88 (tile style, 9 rounds), #96 (V6a: 26 voxels, ores, deep slate, crystals), #102 (strata + fossils),
  #103 (tile fixes, edge seam).
- Notes: `strata-voxels-2026-11-29/` (candidates.py, sheets), `overnight-2026-11-29/reviews/` (tile-fix
  candidates, in-game shots).
