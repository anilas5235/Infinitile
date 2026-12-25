# new-voxel reference

Details for [SKILL.md](SKILL.md). Paths are relative to the repo root.

## Voxel asset fields (`Assets/Engine/Scripts/VoxelConfig/Data/Voxel/Voxel.cs`)

The YAML stores the enums as numbers.

| Field | Values | Notes |
|---|---|---|
| `textureMode` | 0 AllSame (`all`), 1 TopBottomSides (`top`, `bottom`, `side`), 2 SixSidesUnique | rocks 0; logs, sandstone-like and fossil-on-side blocks 1. A model face with `"texture": "#slot"` takes that slot instead |
| `meshLayer` | 0 Solid, 1 Transparent, 2 Foliage | leaves are Transparent with `alphaCutout: 1`; plants are Foliage |
| `category` | 1 Terrain, 2 Stone, 3 Wood, 4 Plants, 5 Liquids, 6 Light, 7 Building (0 None fails a test) | rocks, ores, fossils, petrified wood: 2; clays/soils: 1 |
| `facing` | 0 None, 1 Axis (log-like), 2 Horizontal, 3 Full | the asset is authored axis Y, front +Z |
| `topBottom` | 0 / 1 | adds an upper (upside-down) orientation like a slab. **Not** a top/bottom texture flag; textures follow `textureMode` |
| `collision` | 1 | 0 for walk-through blocks (every Foliage voxel) |
| `alwaysRenderAllFaces` | 0 | 1 only for a few special shapes (MushroomBrown) |
| `model` | Cube: `{fileID: 4900000, guid: 4f233acb5e735874f81d54b07e03336a, type: 3}` | JSON voxel models in `Standard/Models/` (Cube, Half, Layer, Torch, Flat, Cross, CrossTall, Fan, WallFan); format in `Assets/Engine/Docs/MeshAndRenderPipeline.md`, "Voxel Models" |
| `textureSlots` | `[]`, or `- name: tip` / `texture: {fileID: 2800000, guid: …, type: 3}` | extra named textures for model faces (`"#tip"`) |
| `all` / `top` / `bottom` / `side` … | `{fileID: 2800000, guid: <tile .png.meta guid>, type: 3}`, unused `{fileID: 0}` | |
| `lightEmission`, `glow`, `lightAttenuation` | emitters (torch 14,10,5; lava 15,9,3), opaque = 15 | category Light for blocks made to give light |
| `biomeTint`, `biomeTintMask` | grass/plant tint (DEC-122) | tiles from `Docs/Tools/make_tint_tiles.py` |

Box-model voxels (small upright boxes like the sea pickles and the tube sponge) get their shape from
`Docs/Tools/box_shapes.py`: add a layout to `LAYOUTS` (square footprints, no two boxes sharing an x range), run
`python Docs/Tools/box_shapes.py .` to write the JSON box model to `Standard/Models/` (`--check` verifies it), and draw the tile with
`box_shapes.tile()`. The tile is the front view of the boxes and so also the flat inventory icon; `render()` gives a 3D
preview for the sheets. Every quad is always drawn, so keep the box count low (20 quads for four boxes).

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
  `alphaIsTransparency: 1` and `mipMapsPreserveCoverage: 1`. Keep `enableMipMap: 1` and `isReadable: 1`. A copy
  with only the GUID changed imports as it is; Unity doesn't rewrite it (PR #103).
- `Standard.asset` line (append at the end of `voxel:`, before `biomes:`):
  `  - {fileID: 11400000, guid: <voxel asset guid>, type: 2}`
- Line endings: the repo stores LF through `core.autocrlf`, and the Windows checkout shows CRLF. Before you commit,
  check that `git ls-files --eol <files>` shows `i/lf` for each new text file.

## In-game test wall

Needs an Editor slot (`editor-queue-timing`) and Play mode (`playtest-screenshots` skill: spectator mode, HUD off,
daylight frozen at noon). Start from [test_wall_template.cs](test_wall_template.cs): copy it to your notes folder,
fill in its three arrays, and run it from the Bash tool:

```bash
unity cmd eval --result-only -- "$(cat test_wall.cs)"
```

- Names are looked up with `VoxelWorldCommands().Voxels.TryGet`, so a typo comes back as `missing: …` in the result
  instead of an exception. It uses `VoxelWorld.Instance.SetVoxel(id, pos, true)`. Up to ~200 calls per eval stayed
  inside the 5 s limit.
- **Place it in the air**, 30–40 blocks above the ground. The strata batch used x −133…−105, y 155–176, z −100 near
  spawn. Teleport there first and wait ~20 s for the chunks. A wall at ground height got its lowest rows buried.
- **Shoot it with the shot runner** (`playtest-screenshots`): `Docs/Tools/shots/test-wall.json` holds the views of a
  wall at x −133…−105, y 155–176, z −100 (front, front wide, above, left, right). Build the wall, then
  `ShotRunner.Run("test-wall", "<notes>/<batch>/wall")` and `shot_sheet.py` on the folder. For a wall somewhere
  else, copy the list to your notes and move its poses.
- **Shoot the side the faces show.** Stand at z −124 looking +z (yaw 0, pitch 0); the first strata shots were taken
  from behind (mirrored). Add one shot from above (pitch ~35) for top faces: rings, sandstone tops.
- What to build: every new voxel as a 2 host / 3 new / 2 host layer in its host rock; a family row with the new blocks
  next to every block they could be mixed up with (for a white, every white; this was the most useful view); one row
  of every new block. Fossils: a 6×4 panel per host.
- Light: daylight is enough for the owner's check. A torch (`std:Torch`) is warm orange, so add a torch shot only
  for cool tiles or cave blocks.
- If the worktree's isolation guard refuses `unity cmd eval`, PR #103 used a static class instead:
  `unity cmd script run --file Temp/agent/TestWall.cs --entry TestWall.Build --args '[x,y,z]'` (string return). Check
  `unity-cli` first: it warns that file-based evals can hang the Editor at the next domain reload, so close and
  reopen the Editor before any recompile after using it.
- A freshly opened Editor may show an empty scene: open `Assets/Scenes/SampleScene.unity` before Play
  (`playtest-screenshots`).
- The owner can also build walls from the in-game console (T or /): `fill x y z x y z std:Name`
  writes any voxel anywhere. `setvoxel` follows the plant rules: it refuses a plant that nothing holds there.
- Shots: use the `playtest-screenshots` capture command and write them straight to the notes folder, outside
  `Temp/`. Closing Unity wiped `Temp/` and PR #102's first set of shots.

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
- [ ] Voxel smoke set (the Smoke tier, category `Smoke`) green on the merged head (asset-only PR), or
  EditMode + PlayMode tiers (code/shader changes too); spec-only follow-ups need no re-run

Look-alikes (mean-colour ΔE < ~5, `compare_tiles.py --similar`): New/Old 2.9, … (placement note for the phase session)

🤖 Generated with [Claude Code](https://claude.com/claude-code)
```

## Where the history is

- Memories: `feedback-kenney-tile-style`, `voxel-review-workflow`, `feedback-voxels-in-sub-session`,
  `strata-voxels-2026-11-29`, `palette-world-tour-2026-11-10`, `library-copy-null-assets`.
- PRs: #88 (tile style, 9 rounds), #96 (V6a: 26 voxels, ores, deep slate, crystals), #102 (strata + fossils),
  #103 (tile fixes, edge seam).
- Notes: `strata-voxels-2026-11-29/` (candidates.py, sheets), `overnight-2026-11-29/reviews/` (tile-fix
  candidates, in-game shots).
