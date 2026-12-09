"""Template for a voxel batch's candidate tiles. Copy it to your notes folder (not the repo), rename, edit the CANDIDATES
part. It runs make_tiles.py's helpers (recolour, speckle, inner_shapes, spread_tones, tone, ore_on, ...) without
writing the shipped tiles, then draws your options as <tile>_<code>.png (limestone_L1, gypsum_G5, ...), the names the
owner picks from. Once the owner has picked, move the pick's code into Docs/Tools/make_tiles.py so it reproduces the
picked candidate pixel for pixel (same helper calls, same seeds), and check that with compare_tiles.py.

Usage: python candidates.py <project root> <out dir>
Then: python Docs/Tools/voxel_review_sheet.py <project root> <sheet dir> <out dir> [--batch ...]
Needs Pillow. Pattern from the strata batch (PR #102, notes strata-voxels-2026-11-29/candidates.py)."""
import os
import sys

ROOT, OUTC = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2])
os.makedirs(OUTC, exist_ok=True)
_base = os.path.join(OUTC, '_make_tiles_base')  # make_tiles.py wants an out dir; nothing is written to it below
src = open(os.path.join(ROOT, 'Docs/Tools/make_tiles.py'), encoding='utf-8').read()
src = src.split('for name, im in tiles.items():')[0]  # helpers + every shipped tile, but no saving and no sheet
_argv = sys.argv
sys.argv = ['make_tiles.py', ROOT, _base]
sys.path.insert(0, os.path.join(ROOT, 'Docs/Tools'))  # make_tiles.py imports flora_shapes, coral_shapes, box_shapes
exec(compile(src, 'make_tiles.py', 'exec'))  # defines load, recolour, ALL, speckle, inner_shapes, tone, tiles, ...
sys.argv = _argv
C = {}

# --- CANDIDATES: one block per voxel, three options each, a recommendation first ------------------------------------
# Start from a recoloured Kenney tile (load('stone'), load('greystone'), load('dirt'), load('trunk_side'), ...), then a
# few flat shapes the size of that tile's own details. Keep the base close to the neighbour block it will sit in.
_stone = load('stone')
_x1 = spread_tones(recolour(_stone, ALL, 44, sat_abs=.12, val=1.20), .60)  # example: warm cream-grey stone, calmer
C['example_X1'] = speckle(_x1, 211, 10, [tone(_x1, .80), tone(_x1, .85)], 2.6, 3.8, (5, 6), True)  # ~10 even pores
_x2 = recolour(_stone, ALL, 30, sat_abs=.25, val=.95)
C['example_X2'] = inner_shapes(_x2, 7, 5, 6, 10, [tone(_x2, .86), tone(_x2, 1.12)], (4, 6))  # 5 shapes inside edges
# --------------------------------------------------------------------------------------------------------------------

for name, im in C.items():
    im.save(os.path.join(OUTC, name + '.png'))
print(len(C), 'candidates ->', OUTC)
