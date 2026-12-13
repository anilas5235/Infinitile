"""Offline checks for plant templates, before a sheet goes to the reviewer or the owner.
Collects the checks the T2 review used (round-3 review tools: orientation variety, likeness inside a kind) plus the
limits PlantTemplateValidator enforces and a floating-voxel check. Needs only the standard library.

Usage: python .claude/skills/new-template/template_checks.py <dir> [<dir> ...] [--edges] [--strict]
  <dir>    a folder of template JSONs (a kind), or a parent of kind folders; *.set.json files are skipped.
  --edges  voxels joined only at an edge count as joined (Minecraft's coral trees); default: faces only.
  --strict exit 1 on any limit error, floating voxel or copy pair (for a script); default: report only.

Per template: size as x × z × height, extent from the anchor column (at most 8), height (at most 40, without the set's band growth),
floating voxels (not joined to the ground layer), trunk shape faults, and how many distinct looks its 8 orientations give
(3D and side silhouette, Jaccard distance; 1 look = it reads the same turned or mirrored).
Trunk faults (upright logs: a Log voxel without an #x/#z suffix): in the bare stem (the layers below the lowest
leaf layer) two upright logs that touch only at a corner (DIAGONAL TRUNK: reads as two thin trunks glued together),
and a ground-layer trunk that is not 1 x 1 or 2 x 2 and keeps that footprint into the next layer (TRUNK: a 1 x 2 or
an L; a flare that changes from layer to layer passes). Upright logs touching only at a corner inside the crown are
listed as a note, not counted.
Per kind folder: pairs whose best side-silhouette distance over the 8 orientations is under 0.2 ("reads as a copy").
The numbers are hints for the reviewer; the in-game shots decide."""
import glob
import json
import os
import sys

DIGITS = '0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ'
MAX_EXTENT, MAX_HEIGHT = 8, 40
COPY, VARIANT_3D, VARIANT_SIL = 0.2, 0.2, 0.15

args = [a for a in sys.argv[1:] if not a.startswith('--')]
EDGES, STRICT = '--edges' in sys.argv, '--strict' in sys.argv
if not args:
    sys.exit(__doc__)


def load(path):
    d = json.load(open(path, encoding='utf-8'))
    if d.get('kind') != 'template':
        return None
    pal = d['palette']
    ax, az = d['anchor']
    g = d.get('ground', 0)
    cells = {}
    for y, layer in enumerate(d['layers']):
        for z, row in enumerate(layer):
            for x, ch in enumerate(row):
                if ch != '.':
                    cells[(x - ax, y - g, z - az)] = pal[DIGITS.index(ch)]
    return d['name'], d['size'], cells


def orient(cells, o):
    """The engine's TemplateShape.Orient: mirror x (bit 2), then quarter turns (x, z) -> (z, -x)."""
    out = {}
    for (x, y, z), v in cells.items():
        if o & 4:
            x = -x
        for _ in range(o & 3):
            x, z = z, -x
        out[(x, y, z)] = v
    return out


def kind_of(v):
    return 'L' if 'Log' in v else 'F' if 'Leaves' in v else v.split('#')[0]


def jd(a, b):
    return 1 - len(a & b) / max(1, len(a | b))


def looks(sets, th):
    reps = []
    for s in sets:
        if all(jd(s, r) > th for r in reps):
            reps.append(s)
    return len(reps)


def silhouette(cells):
    return {(x, y) for (x, y, z) in cells}


def floating(cells):
    steps = [(dx, dy, dz) for dx in (-1, 0, 1) for dy in (-1, 0, 1) for dz in (-1, 0, 1)
             if (dx, dy, dz) != (0, 0, 0) and (abs(dx) + abs(dy) + abs(dz) == 1 or (EDGES and abs(dx) + abs(dy) + abs(dz) == 2))]
    seen = [p for p in cells if p[1] <= 0]
    todo = list(seen)
    seen = set(seen)
    while todo:
        x, y, z = todo.pop()
        for dx, dy, dz in steps:
            q = (x + dx, y + dy, z + dz)
            if q in cells and q not in seen:
                seen.add(q)
                todo.append(q)
    return sorted(p for p in cells if p not in seen)


def upright_log(v):
    return 'Log' in v and v.split('#')[1] not in ('x', 'z') if '#' in v else 'Log' in v


def trunk_faults(cells):
    """Stem diagonals, a ground footprint that is neither 1 x 1 nor 2 x 2, and crown diagonals (a note)."""
    logs = {}
    for (x, y, z), v in cells.items():
        if upright_log(v):
            logs.setdefault(y, set()).add((x, z))
    if not logs:
        return [], []
    leaf_ys = [y for (x, y, z), v in cells.items() if 'Leaves' in v]
    stem_top = min(leaf_ys) if leaf_ys else max(logs) + 1
    faults, notes = [], []
    for y in sorted(logs):
        s = logs[y]
        for (x, z) in sorted(s):
            for dz in (1, -1):
                if (x + 1, z + dz) in s and (x + 1, z) not in s and (x, z + dz) not in s:
                    (faults if y < stem_top else notes).append(f'y{y} ({x},{z})-({x + 1},{z + dz})')
    base = min(logs)
    foot = logs[base]
    xs, zs = {x for x, z in foot}, {z for x, z in foot}
    proper = len(foot) == 1 or (len(foot) == 4 and len(xs) == 2 and len(zs) == 2)
    if not proper and logs.get(base + 1) == foot and base < stem_top:
        faults.append(f'TRUNK {len(foot)} columns {sorted(foot)} not 1x1 or 2x2')
    return faults, notes


folders = []
for a in args:
    subs = [s for s in sorted(glob.glob(os.path.join(a, '*'))) if os.path.isdir(s)]
    folders += subs if subs and not glob.glob(os.path.join(a, '*.json')) else [a]

problems = 0
for folder in folders:
    templates = []
    for p in sorted(glob.glob(os.path.join(folder, '*.json'))):
        if p.endswith('.set.json'):
            continue
        t = load(p)
        if t:
            templates.append(t)
    if not templates:
        continue
    print(f'== {os.path.basename(os.path.normpath(folder))} ({len(templates)} templates)')
    for name, size, cells in templates:
        if not cells:
            problems += 1
            print(f'  {name:24s} EMPTY: no voxels')
            continue
        extent = max(max(abs(x), abs(z)) for x, y, z in cells)
        flags = []
        if extent > MAX_EXTENT:
            flags.append(f'EXTENT {extent} > {MAX_EXTENT}')
        if size[1] > MAX_HEIGHT:
            flags.append(f'HEIGHT {size[1]} > {MAX_HEIGHT}')
        lost = floating(cells)
        if lost:
            flags.append(f'FLOATING {len(lost)}: {lost[:4]}')
        faults, notes = trunk_faults(cells)
        diag = [f for f in faults if not f.startswith('TRUNK')]
        if diag:
            flags.append(f'DIAGONAL TRUNK {len(diag)}: {diag[:3]}')
        flags += [f for f in faults if f.startswith('TRUNK')]
        problems += len(flags)
        typed = [set((p, kind_of(v)) for p, v in orient(cells, o).items()) for o in range(8)]
        sils = [silhouette(orient(cells, o)) for o in range(8)]
        print(f'  {name:24s} {size[0]}x{size[2]}x{size[1]:<3d} {len(cells):4d} voxels  extent {extent}  '
              f'looks 3D {looks(typed, VARIANT_3D)}/8 sil {looks(sils, VARIANT_SIL)}/8  ' + '  '.join(flags)
              + (f'  (note: crown diagonal logs {notes[:2]})' if notes else ''))
    for i in range(len(templates)):
        for j in range(i + 1, len(templates)):
            a = silhouette(templates[i][2])
            d = min(jd(a, silhouette(orient(templates[j][2], o))) for o in range(8))
            if d < COPY:
                problems += 1
                print(f'  COPY? {templates[i][0]} ~ {templates[j][0]}: side-silhouette distance {d:.2f}')

sys.exit(1 if STRICT and problems else 0)
