# Docs/Tools

Python scripts that draw the game's art and the review sheets for the owner, plus the docs split script. They run
outside Unity (no Editor needed) with Python 3 and Pillow; some also need numpy or scipy. Run them from the project root, write to a scratch
folder, and copy only the picked files into `Assets/`. Each script's docstring has the details.

The folder stays where it is: the `new-voxel` skill's `candidates_template.py` reads `Docs/Tools/make_tiles.py` and
runs it with `Docs/Tools` on `sys.path`, so the shape modules import from here.

| Script | What it makes | Run with | Needs | Used by |
|---|---|---|---|---|
| `make_tiles.py` | every tile in `Assets/Engine/Resources/Artwork/KenneyDerived` (Kenney recolours, moss composites, plant, coral and box-model tiles) plus a contact sheet `_sheet.png` | `python Docs/Tools/make_tiles.py <project root> <out dir>` | Pillow, numpy, scipy (through `coral_shapes`); imports `flora_shapes`, `coral_shapes`, `box_shapes` | `new-voxel` |
| `make_tint_tiles.py` | the grey biome-tinted grass and plant tiles (DEC-122) and their side overlays; `--preview` adds a palette sheet | `python Docs/Tools/make_tint_tiles.py <project root> <out dir> [--preview <palette.json>]` | Pillow; imports `flora_shapes` | `new-voxel` |
| `flora_shapes.py` | module: the cross-plant sprites (grass, flowers, mushrooms, rocks, wheat, sea plants) and `CORAL_HSV`; `draw()` returns the tiles | imported, no command line | Pillow | `make_tiles.py`, `make_tint_tiles.py`, `coral_shapes.py`, `new-voxel`, `new-template` |
| `coral_shapes.py` | module: the coral plant and fan sprites and their dead twins; `draw()` returns the tiles | imported, no command line | Pillow, numpy, scipy | `make_tiles.py`, `new-voxel`, `new-template` |
| `box_shapes.py` | the JSON box models of box-model voxels (sea pickles, tube sponges, tube worms, the gypsum crystal cluster, the four pointed geode crystal clusters) in `Assets/Engine/Resources/VoxelDataPackages/Standard/Models`; `--check` fails if a written model differs; also the tiles and a 3D preview for the other scripts | `python Docs/Tools/box_shapes.py <project root> [--check]` | Pillow | `make_tiles.py`, `voxel_review_sheet.py`, `new-voxel`; `VoxelModelTests` checks its output |
| `solid_shapes.py` | the JSON box models of plants and stone pieces with a body (mushrooms, bracket fungus, branch corals, coral fans, pointed rock columns) in `Assets/Engine/Resources/VoxelDataPackages/Standard/Models`; `--check` fails if a written model differs; `draw()` returns their tiles | `python Docs/Tools/solid_shapes.py <project root> [--check]` | Pillow; `draw()` also numpy and scipy (through `coral_shapes`) | `make_tiles.py`, `new-voxel-model` |
| `voxel_review_sheet.py` | review sheets for new or redrawn voxel tiles: each tile in its host block, at 1x and play distance, in day and cave light | `python Docs/Tools/voxel_review_sheet.py <project root> <out dir> [<candidate dir>] [--batch <name>] [--pick k=tile,…] [--options]` | Pillow; imports `box_shapes` | `new-voxel` |
| `template_sheet.py` | review sheets for templates (WorldGen v2 spec §11.5): every template of a folder drawn from its JSON with the voxels' tiles, two isometric views and a side view | `python Docs/Tools/template_sheet.py <project root> <template dir> <out dir> [--cols 6] [--block 12]` | Pillow | `new-template` |
| `shot_sheet.py` | contact sheets of an in-game shot run (DEC-897…899): one labelled sheet per spot and an overview, from the run folder's `manifest.json`; prints wait and render times per spot | `python Docs/Tools/shot_sheet.py <run folder> [--out <dir>] [--cols 4] [--thumb 480]` | Pillow | `playtest-screenshots`, `new-voxel`, `new-template` |
| `goal_trace.py` | reads the per-frame CSV of a goal run with `-goalrun-trace` (AD-385): frame times per phase, what the slow frames have more than the normal ones, where they lie after a focus check, the slowest one by one | `python Docs/Tools/goal_trace.py <run>-trace-draw12.csv [more.csv …] [--phase flight] [--slow 8.33] [--list 25]` | – | `Assets/Engine/Docs/ChunkPipeline.md` |
| `test_goal_trace.py` | checks `goal_trace.py` with made-up frames whose slow ones, causes and focus beat are known; run it after a change to the script or to the CSV's columns | `python Docs/Tools/test_goal_trace.py` | – | – |
| `make_slot_shadow.py` | the inner-shadow 9-slice textures of the HUD's block slots and scrollbar track (DEC-113) | `python Docs/Tools/make_slot_shadow.py <out png> [slot\|track]` | Pillow, numpy | `Assets/Scripts/UI/Hud/Hud.uss` cites it |
| `make_water_pattern.py` | `water_ripples.png`, the tileable liquid pattern of Water (DEC-119) | `python Docs/Tools/make_water_pattern.py <out png>` | Pillow, numpy | `Assets/Engine/Docs/MeshAndRenderPipeline.md` |
| `shots/*.json` | reusable shot lists for the game's shot runner (`shots <name>` in the console, `ShotRunner.Run` from a shell); `ShotListTests` reads every one | in game, not with Python | – | `playtest-screenshots`, `new-voxel` |
| `split_v2_spec.py` | the one-time split of the WorldGen v2 spec into `Docs/WorldGenV2/` and `Docs/Decisions.html` (PR #155, 2026-12-09) with its byte-for-byte purity check; kept as the record of that move, not for new runs (the part files are edited by hand since) | `python Docs/Tools/split_v2_spec.py [--from-git <ref>] [--verify-only]` | standard library, `git` | none |

Install the libraries with `python -m pip install pillow numpy scipy`. A change to `make_tiles.py` or the shape
modules is an asset change: the `unity-tests` skill names the Smoke tier for it.
