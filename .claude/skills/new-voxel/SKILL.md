---
name: new-voxel
description: "Recipe for adding or redrawing voxels (blocks) in Infinitile, from \"we need a new voxel\" to an owner-approved PR: Kenney-style tile art with Docs/Tools/make_tiles.py, the voxel asset and Standard.asset wiring, review sheets (voxel_review_sheet.py), the in-game test wall, the tests a new voxel touches (PointBuildTests hash, id snapshot, category), and the process rules (own sub-session, own PR, the owner judges every look). Load it whenever a session is asked to make, redraw, review or wire a voxel, block, tile or block texture (ores, strata, rocks, fossils, cave blocks, plants, leaves), or when a phase finds it needs a block that does not exist yet. For something that moves in place (wind, flowing lava) load `new-animation`, for small things that fly (crumbs, smoke, rain) `new-particles`."
---

# New voxel

The path from "we need a new voxel" to an owner-approved PR. The owner judges every tile, and their rules below come
from many review rounds. Follow them before you show anything. Details (asset fields, .meta files, the test wall code,
a PR body) are in [reference.md](reference.md). Three helpers sit next to this file:
- `candidates_template.py`: candidate tiles.
- `compare_tiles.py`: regeneration check and `--similar` look-alikes.
- `test_wall_template.cs`: the in-game wall.

Tool skills cover the rest; this skill doesn't repeat them:
- `new-voxel-model`: the shape of a voxel that is a small solid body (stone, mushroom, crystal, column) instead of a full
  block or a cross: JSON box models, UV layout, texture bleeding. Ask first whether the voxel should be one.
- `unity-cli`: Editor commands and eval.
- `unity-tests`: which tests, and running them.
- `playtest-screenshots`: Play mode, the camera and captures.
- `editor-queue-timing`: Editor slots and lock lines, how many Unitys may run at once.
- `pr-workflow`: commits, files never to commit, updating and reporting a PR.

## 0. Process rules (read first)

- **Own sub-session, own PR.** Every new voxel (tile, asset, registration, review sheet, in-game check) is made and
  reviewed in a voxel session of its own (owner, 2026-11-28: "always do that in the future"). A phase or generator
  session never makes voxels itself. If you are a phase session that needs a block, ask the coordinator for a voxel
  session, or message the one that exists.
- **Decided before the generator uses them.** The voxel PR lands first, or at least its names and looks are picked.
  The generator work waits for that. **No stand-ins**: don't place Calcite, Clay or TerracottaWhite "for now" where a
  new block belongs.
- **The owner picks every look.** Give 2–3 options per voxel, with your recommendation first. Name them
  `<tile>_<code>` (L1, G5, CE …) so the owner can answer with a code. Ask each decision as a choice, not as an
  open question.
- **Two rounds failed? Stop tweaking.** Go back to the base tile, offer about five clearly different directions, and combine what the owner picks.
- **The owner signs off every merge.** Open the PR, say "ready for owner review" with the PR number and sha to the
  coordinator, and stop. Never merge yourself. To update the branch, merge origin/master into it; don't rebase or
  force-push.
- **Hand the names over.** Once the names are fixed, write them into the PR text and your report so the
  phase session can wire placement. Placement (biomes, host classes, densities) is the phase session's job, not yours.
- **Keep the spec in step.** If the picks change the spec's voxel list (other names, more voxels than planned, a new
  voxel instead of reusing one), add DEC rows to `Docs/Decisions.html` in the voxel PR, or name each change in the
  hand-over note for the phase session. PR #102 turned one FossilLimestone into 12 fossils and gave Chalk and Kaolin
  voxels of their own, and the WorldGen v2 spec was left saying otherwise. `Docs/README.md` says which part file
  holds which section.
- **Editor time is shared.** Do all file-level work (tiles, sheets, assets, YAML) without an Editor, then ask for a
  slot (`editor-queue-timing`) for the test wall and the tests. Hand the Editor back closed. Slot waits cost the
  strata batch more time than the work itself, so do the test wall and the test run in one slot.

## 1. Tile art: the Kenney style

New tiles must look like the Kenney Voxel Pack (CC0), not like generated detail. We extend the Kenney set with tiles
derived from it. Never use Minecraft, Faithful or CC BY-SA packs. The
**shape** of a plant or cave piece does follow Minecraft's silhouette from the first round (owner; smooth slim cones were turned down).

**Rules (owner, 2026-11-25 … 11-29):**
- Start from a **recoloured Kenney tile**: `Assets/Engine/Resources/Artwork/kenney_voxel-pack/PNG/Tiles/*.png`
  (stone, greystone, dirt, sand, trunk_side, leaves …), 128×128. The tiles, items and figures of the pack the game does not use lie in
  `Docs/Art/kenney-voxel-pack/`: copy one into the folder above before a script or a voxel uses it. Then add **at most a few flat shapes**, the size of
  that tile's own big details. Example: coarse dirt is Kenney dirt ×0.97/0.96 plus 5 pebbles.
- **Blend with the neighbour block.** Keep the base colour close to the block it sits next to or inside, and keep
  detail shapes inside the tile edges (`inner_shapes`).
- **Rock types are drawn on the stone tile**, so they go with std:Stone. Granite is faintly warm with pink flecks,
  diorite lighter, andesite darker, each with about 12 evenly spread flecks (`speckle(..., even=True)`).
- **Never:**
  - Voronoi or power-diagram patterns (cobble was rejected 3×; the cobble that passed is rounded stones on the stone tile).
  - Veins ("I hate the veins").
  - Wave bands or stripes ("looks like sand"). Never band a noise.
  - Polygon patches, clumps or lens leaves ("too detailed, not organic"). Too plain fails too.
  - Glassy blades (selenite) and flint nodules ("keep it simple").
- **No combined top/side voxels** (DEC-203): no DirtSandy or StoneGrassy-style "this block with that one's top".
  Single-texture gravels are fine.
- **New whites need structure or a tint.** A plain white is "too close to the other whites". Set it apart by a
  structure (Chalk = the SandStone layering in white) or a tinted base (Kaolin = rose-white), never by dots.
  Always check a new white against every white we have: calcite, gypsum, white terracotta, marble, diorite, chalk,
  kaolin, snow.
- **Measure look-alikes; don't only judge them by eye.** `compare_tiles.py <root> --similar <new tiles>` lists the
  closest existing tiles by mean-colour ΔE. Do it for every family (reds and browns too, not only whites). Under ~5,
  two blocks read as the same at play distance (Chalk/Calcite 2.9, Kaolin/TerracottaWhite 4.5). Laterite at 8.4
  still almost vanished next to TerracottaBrown. Put the closest ones on the review sheet. List every pair under ~5
  in the PR body as a placement note.
- **Start with the simplest candidate.** The owner rejects detail fast (blades, flint, veins). Offer the plain
  version first and add structure only where it is needed.
- **Mottles** are low contrast and evenly spread. **Fossils** are big enough to read: one big or three medium per
  block, never mixed on one voxel; per host an even set (the owner's pick: 2 big + 2 medium voxels).
- **Layered rocks** use `sandstone(col, seed, h)`, which returns `(top, side)` (Chalk is the sandstone layering in
  white).
- **No repeats along visible axes.** A tile that shows a grid or diagonal lines when tiled 3×3 is a defect. Place
  with `spread()` / `even=True`.
- **Detail must not join across block edges.** The first crystals joined into vertical lines. Keep the main shapes
  ≥ 3 px from the edge (assert it in the helper); a few small shapes nearer the edges break up the repeat (crystal
  pick C4: one cluster per block).
- **Lattice tiles.** A tile built on a regular Kenney pattern (the greystone hexagons → basalt columns) reads as a
  lattice when tiled. Give each shape its own tone (±18 % per hexagon) and keep `spread_tones` moderate (1.3×, not
  1.6×; basalt B3).
- **Tone against the neighbours, by number.** Measure the mean brightness against the blocks around it. Gravel read
  too dark at 127 next to cobblestone 149 and stone 157. Fix G2 moved its mean 60 % toward the Kenney stone mean and
  kept the detail.
- **Planks:** four lying boards close together, strong seams, one pale joint per block, long flat marks (`planks()`, DEC-1383). Turned
  down: Kenney's `wood_red` in nine colours ("looks too much like bricks": joints as strong as the seams, rows shifted by half), fine grain
  with pointed marks (finer than the other tiles), boards of nothing but straight lines ("too plain, does not look organic").
- **Ice** looks turned down, do not retry: a glass frame, sand, snow grain or stone as the base, squares without streaks, strong streaks,
  royal blue for blue ice, grey packed ice. **Till:** angular stones, blue-grey, small dots of stone. **Loess:** lime nodules, deeper ochre.
- **Ores** are the Kenney ore shapes cut out and laid on the new rock (`ore_on`). Check visibility as the luminance
  contrast of the ore pixels against the host. On light stone, Kenney's own ores sit at 1.1–2.0 and are told apart
  by hue. On dark deep slate, an ore below ~1.3 vanishes.
- **An ore on a recoloured host gets its own tile on that host** (`ore_on(ore, base, tiles[host], …)`). When a host
  block is recoloured, check every ore voxel on it. Kenney's `redstone_emerald` kept the old red stone and showed as
  a lighter square in the new red sandstone (fixed in PR #103).
- **Edges:** block faces no longer bleed the opposite tile edge (`voxel_tex_uv` in the shader, PR #103), so face tiles
  need no edge rule. A tile sampled in world space (water, `voxel_tex_uv_wrap`) must still tile seamlessly. A new
  shader path that samples block tiles must call `voxel_tex_uv`, not raw uv.
- **The sheet isn't enough.** The crystal lines and the emerald square only showed on the 3×3 tiling and the in-game
  wall, not at 1×. Look at both before you call a tile done.

**The generator:** `Docs/Tools/make_tiles.py` draws every tile in `Assets/Engine/Resources/Artwork/KenneyDerived`
(the grey biome-tinted grass and plant tiles come from `Docs/Tools/make_tint_tiles.py`). Run it to a scratch dir,
never straight into the project:

```bash
python Docs/Tools/make_tiles.py . "$SCRATCH/tiles"      # writes every tile + _sheet.png
python .claude/skills/new-voxel/compare_tiles.py . "$SCRATCH/tiles"   # exit 1 if a committed tile changed
```

It must reproduce every committed tile pixel for pixel. The four opaque `leaves_*` tiles are generated but not
shipped. Useful helpers: `recolour`, `tone`, `spread_tones`, `speckle(even=True)`, `inner_shapes`, `flat_shapes`,
`spread`, `ore_on`, `sandstone`, `cobble`. Read their docstrings before you write new ones. In new helpers, downscale
supersampled layers with `Image.BOX`. `speckle()` uses LANCZOS, which leaves a light ring (~+10 levels) around small
low-contrast specks. Don't change `speckle()` itself: that would change committed tiles.

**Candidates:** copy `candidates_template.py` into your notes folder. It runs make_tiles.py's helpers and writes
`<tile>_<code>.png` options. Only the pick goes into make_tiles.py, drawn with the same calls and seeds so it matches
the candidate exactly. Run `compare_tiles.py` again after that: old tiles unchanged, new ones present.

## 2. Wiring

Copy the nearest existing voxel of the same kind (a rock → `Solid/Limestone.asset`, a log-like block →
`Solid/PetrifiedWood.asset`, a sandstone-like top/side block → a SandStone fossil, a plant → `Foliage/…`, leaves →
`Transparent/Leaves*.asset`) and change only what differs. Field values and GUID rules are in
[reference.md](reference.md).

1. **Tiles:** put the PNGs into `Artwork/KenneyDerived/`, 128×128 (the TexRegistry throws on other sizes).
   - Add a `.png.meta` copied from a sibling tile of the same kind, with a **new random 32-hex GUID**.
   - Solid tiles must be fully opaque (alpha 255 everywhere) so they import as DXT1.
   - Cut-out tiles (leaves, plants) use a cut-out sibling's meta (`alphaIsTransparency: 1`,
     `mipMapsPreserveCoverage: 1`) and import as DXT5.
   - All tiles of one mesh layer must share one format and have mipmaps on. A stray alpha pixel or a missing mip
     breaks the whole texture array.
2. **Voxel asset:** `Assets/Engine/Resources/VoxelDataPackages/Standard/<Solid|Foliage|Transparent>/<Name>.asset`
   plus a `.asset.meta` (NativeFormatImporter) with a new GUID.
   - Set `m_Name` = file name = the id after `std:`. The full name must fit `FixedString32Bytes` (29 bytes), so
     **names are ≤ 25 characters**; `LimestoneBrachiopodFossil` is exactly 25.
   - Set `category` by hand. Every voxel needs one (the inventory chips filter by it). Rocks, ores and fossils are 2
     Stone, soft rocks like Chalk too; loose clays and soils are 1 Terrain (Kaolin, copied from Clay).
   - Top/side blocks (`textureMode: 1`) get the top tile on `bottom` too (the SandStone fossils: sandstone_top on
     top and bottom, the fossil on the sides).
3. **Registry:** append each voxel's GUID line at the **end of the `voxel:` list** in
   `Standard/Standard.asset`, **before `biomes:`**; the file has two GUID lists.
   - Never reorder, rename or delete existing entries: base ids follow the list order, and saves and tests depend
     on them. An owner-approved rename needs a line at the end of `Assets/Engine/Resources/voxel-renames.json`
     (`{ "from": "std:Old", "to": "std:New" }`; older lines stay as they are, a later rename carries them on), or saved worlds show a stand-in block there (DEC-1357).
   - The registry, the texture arrays and the inventory pick the new voxel up from there. The block icons are built
     at runtime, so no atlas or icon files need editing.
4. **Hold (foliage, crystals, wall pieces, stacked plants):** a voxel that needs a block to hold on to gets a plant
   asset, `Standard/Plants/<Name>.asset` (`VoxelPlant`: support, holdsOn, form, pieces or sizes), in the `plants:`
   list of `Standard.asset`, and a row in `PlaceablePlantTests`. One asset per inventory entry; pieces and larger
   sizes go into the asset of their plant. Without one it is a plain block, and `ShippedPlants_SayWhatHoldsThem`
   fails for the foliage layer (engine spec §18.8).
   A new small plant that stands alone gets a `randomOffset` like its neighbours (`MeshAndRenderPipeline.md`).
   A flat plant (crossed planes) that should move in the wind also gets `sway: 1`, wood `sway: 2`, and a line in
   `PlantWindTests.SwayingVoxels_AreTheFlatPlants`; 3D models and pieces on walls stand still.
5. **Biome tint:** grass-like tiles that the biome colours are grey tint tiles (`make_tint_tiles.py`,
   `biomeTint`, `biomeTintMask`). Copy a tinted voxel if you need one.

## 3. Review

- **Sheets:** `Docs/Tools/voxel_review_sheet.py <root> <out> [<candidate dir>] [--batch <name>] [--pick k=tile,…] [--options]`.
  Add your batch's sections as a new `--batch` value.
  Name candidates `<tile>_<code>` so `--pick` needs no code change.
  - Old batches must still print the same sheets: run the old command (with its old flags or default) before and
    after your edit, and diff the PNGs.
  - No row may be wider than the sheet (the V6g family sheet cut off its last three blocks). Size the width to the
    widest row.
  Each sheet shows every new tile as a patch or layer **inside its neighbour/host block** (the Kenney original), at
  1× (128 px), at 32/16/8 px (box-filtered like the mipmaps, ~30/60/120 blocks away), in day light and in cave light
  (×0.45), plus a 3×3 tiling for repeats.
- **A block for large walls is shown on a wall of about 8 × 6 blocks** before the owner picks. A 3 × 3 sheet hid a lattice of dots once,
  and the pick had to be taken back; the test wall of the template is only 4 wide.
- Add a "mixed up with?" column: the existing blocks a new tile could be confused with (for a white, every white).
  Show a new white **from round 1** as a 2-block layer inside every existing white, side by side. Chalk and Kaolin
  each took three rounds without that view.
- Send the sheets to the owner. Put them in your notes folder, show them with SendUserFile or an artifact, and ask
  the pick as a choice. Rejected looks go into this skill or the DEC row ("do not retry").
- **In-game test wall** (after the picks, before the PR):
  - Take an Editor slot and enter Play mode. Build the wall with [test_wall_template.cs](test_wall_template.cs)
    (`unity cmd eval --result-only -- "$(cat test_wall.cs)"`); placement and camera notes are in
    [reference.md](reference.md).
  - Float the wall 30–40 blocks up, and shoot the side the faces show plus one shot from above, with the shot
    runner and the list `Docs/Tools/shots/test-wall.json` (`playtest-screenshots`), then `shot_sheet.py`.
  - Write the shots straight to the notes folder; `Temp/` is wiped when the Editor closes.
  - The owner checks the look in Play mode before the PR is ready.

## 4. Tests that guard voxels

Run them with the `unity-tests` skill. Before "ready for owner review", merge origin/master into the branch first,
then run on the merged head. If another open PR touches make_tiles.py or tiles, run after it lands, or you run
twice (#102 waited for #103).

**Which set:** `python Docs/Tools/select_tests.py` picks it (`unity-tests`, "Which tests for which PR").
- **Asset-only voxel PR** (tiles, metas, voxel assets, `Standard.asset` lines, the Python tools): the fixtures marked
  `[Category("Smoke")]` and the shipped chunk hashes, about 1 min of tests. Smoke covers the registry and ids, categories,
  textures, variants, placement, models, point build, tints, plants that hold and break, held buttons, and that the shipped
  quads stay inside the page bounds. `grep -l TestTiers.Smoke Assets/Engine/Tests/EditMode/*.cs` lists the fixtures. A new
  fixture that guards voxels gets the category too.
- **Any shader, C# or generator change in the same PR** brings that area's tests; the script adds them. Re-recorded pins in
  `PointBuildTests`, `VoxelVariantTests` and `ShippedChunkHashTests` do not.
- Run the whole set; don't pick single tests out of it.

| Test | Breaks when | Fix |
|---|---|---|
| `BlockInventoryTests.ShippedVoxels_AllHaveACategory` | a voxel has `category: 0` | set the category |
| `DataImporterTests.StandardPackage_RegistersEveryVoxelWithUniqueIds` | a duplicate name or id, a null entry | fix the asset or list |
| `VoxelVariantTests.StandardPackage_BaseIdsMatchSnapshot` | an existing voxel was renamed, removed or moved | append only; update `StandardOrder` only for an owner-approved rename |
| `PointBuildTests.BuildPoints_MatchesRecordedPoints` (partition 3 hash) | the texture ids of the first 63 base voxels change | re-record the hash in the same PR, with a comment saying why |
| `ShippedChunkHashTests` | new voxels shift later voxel ids; expected | map the new ids out: the old pins must come back. Then re-record |
| `DataImporterTests.ShippedWorldGenSettings_*` | a voxel is wired into biomes or flora | phase session's job; keep them green if you touch them |

**When the PointBuildTests hash changes:** the test hashes the GPU points of the first 63 base voxels
(`RecordedBaseCount`), texture ids included. Appended voxels with new tiles leave it **unchanged** (PR #102: 20 new
tiles, 7/7 green). A new voxel that reuses an existing tile adds no texture id at all.

The hash sees texture **slots**, not pixels or files. `TexRegistry` hands out ids in first-use order over the package
list, and voxels that use the same texture share one id.
- **Unchanged:** redrawing a tile in place, or pointing a voxel's only texture at a new file. PR #103 gave
  SandStoneRedEmeraldOre a new tile and the hash held: the new file took the old one's slot.
- **May change:** when the slot sequence of the first 63 voxels changes. Examples: an early voxel starts or stops
  sharing a texture with another, it gets more or fewer distinct textures (AllSame → TopBottomSides, a new top
  tile), or an earlier voxel is removed and the base ids shift (PR #96: sandstone tops and new gravel/sand/terracotta
  tiles; DEC-203).

**Run the test before you write "hash re-recorded" in a PR.** PR #102's checklist claimed a re-record that was never
needed. If it fails, find which of these you did, then re-record.

## 5. Gotchas

- **Library copy loads ScriptableObjects as null.** A fresh worktree has no Library. Copying another worktree's
  (2.1 GB, ~30 s, from a 28f1 worktree, not the main checkout) saves a full import, but every project
  ScriptableObject may then load as null: voxels missing, "PC_Renderer is missing RendererFeatures".
  - The check and the fix (the CRLF trick with `crlf_toggle.py`) are in `unity-cli`. Follow that recipe.
  - Needed once per copied Library: on a later reopen of the same worktree the assets loaded fine (check that a
    new voxel asset loads as Voxel).
  - Remove the CRLF lines before you commit. If the NoiseGraphCode `*_IsUpToDate` tests fail, they are still in
    (PR #103 hit this).
- **RGBA `getbbox`.** `ImageChops.difference(a, b).getbbox()` on RGBA images checks alpha only, so opaque tiles always
  compare "equal". Convert to RGB first (`compare_tiles.py` does).
- **Unity rewrites `.mat` files** (line endings) when the worktree switches. Don't commit them; `git checkout -- <mats>`.
- **Older voxel assets lack newer fields.** Assets such as Calcite.asset predate `alphaCutout`, `biomeTint` and
  `biomeTintMask`, and copies inherit that. Unity adds the fields with defaults the next time it saves an asset.
  That's harmless. Commit it for your own new assets, but never commit that re-serialisation for unrelated ones.
- **Line endings:** `.gitattributes` stores every text file with LF. Before you commit, check
  that `git ls-files --eol <new files>` shows `i/lf` for every new text file (.asset, .meta, .py, .md).
- **No Python in Bash heredocs with `"\n"` literals**: they turned into real newlines and broke the strata scripts.
  Write a .py file with the Write/Edit tool instead.
- **Run `unity cmd eval` from Bash**, not PowerShell (PowerShell drops the inner double quotes). Keep evals short
  (5 s limit). Never use file-based evals; they hang the Editor (`unity-cli`).
- `Standard.asset` (older notes say `Standart.asset`) has two lists: `voxel:` and `biomes:`. Voxels go in the first.

## 6. Finish

1. Commit tiles + metas, voxel assets + metas, the `Standard.asset` lines, and the make_tiles.py / review-sheet
   changes on your branch. Leave out churn (`.mat`, ProjectSettings, `Temp/`, screenshots); `pr-workflow` has
   the full list.
2. Open the PR (template in [reference.md](reference.md)): a table of voxels with the owner's pick codes, rejected
   options, ΔE look-alike pairs, the tools, and checks (test wall, hash, the chosen tests).
3. Message the coordinator "ready for owner review" with the PR number, the head sha, and what the owner should look at.
4. The picks stand in the DEC rows. What the owner said about taste beyond them, and looks turned down, goes into section 1 of
   this skill, in the same PR.
