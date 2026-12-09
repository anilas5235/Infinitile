"""Coral reef template candidates (V6b S3b, DEC-623): Minecraft-like coral trees, claws and mushrooms as plant templates
(§11.5). Each candidate is grown by the warm-ocean coral feature rules from a seed, in one colour (DEC-624, pink as
authored; the flora rules swap the colour), with living coral only (DEC-620):

- a coral block takes a cell that is water (or holds a coral plant) with water above it; a coral plant (branch or floor
  fan) may stand on top of it and a wall fan on each of its four sides, if that cell is still water;
- tree: a stem of 1–3 blocks, then 2–4 branches out of the stem top, each 2–6 blocks that climb and step outwards;
- claw: one base block and 2–3 arms (forward, left, right) that rise and reach forward;
- mushroom: a box of 4–6 per side, sunk 1–3 into the floor, built as its shell without the twelve edges and with holes.
  One sunk layer stays in the template (ground 1), so a dip in the floor under it is filled, never terrain replaced.

Empty template cells are '.', which the stamp leaves as they are, so the water stays. Candidates are deduplicated over
the 8 orientations (blocks only) and picked across the size range of each family.

Usage: python Docs/Tools/reef_candidates.py <out dir> [--count 12] [--tries 400] [--top 0.25] [--side 0.2]
       [--colour Pink]
Writes <out dir>/<Family>/<Family>_c<n>.json and <Family>Candidates.set.json; render them with template_sheet.py."""
import sys, os, json, random

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
OUT = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))][0]
COUNT, TRIES = int(_opt('--count', '12')), int(_opt('--tries', '400'))
P_TOP, P_SIDE = float(_opt('--top', '0.25')), float(_opt('--side', '0.2'))
COLOUR = _opt('--colour', 'Pink')

DIRS = [(0, 1), (1, 0), (0, -1), (-1, 0)]          # +z, +x, −z, −x: clockwise seen from above
FAN_SUFFIX = {(0, 1): '', (1, 0): '#+x', (0, -1): '#-z', (-1, 0): '#-x'}   # a wall fan's front, its block behind
cw = lambda d: DIRS[(DIRS.index(d) + 1) % 4]
ccw = lambda d: DIRS[(DIRS.index(d) + 3) % 4]
BLOCK, BRANCH, FAN = 'B', 'P', 'F'                  # wall fans are ('W', dir)


class Reef:
    """A growing coral feature: cells {(x, y, z): kind}; y < floor is ground (never water)."""

    def __init__(self, rng, floor=0):
        self.rng, self.floor, self.cells = rng, floor, {}

    def water(self, p):
        return p[1] >= self.floor and p not in self.cells

    def coral(self, p):
        """Minecraft's placeCoralBlock: a block where water or a coral plant is and water is above, then decoration."""
        above = (p[0], p[1] + 1, p[2])
        here = self.cells.get(p)
        if not ((self.water(p) or here in (BRANCH, FAN)) and self.water(above)): return False
        self.cells[p] = BLOCK
        if self.rng.random() < P_TOP: self.cells[above] = self.rng.choice((BRANCH, FAN))
        for d in DIRS:
            if self.rng.random() < P_SIDE:
                q = (p[0] + d[0], p[1], p[2] + d[1])
                if self.water(q): self.cells[q] = ('W', d)
        return True


def tree(rng):
    r = Reef(rng)
    x, y, z = 0, 0, 0
    for _ in range(rng.randint(1, 3)):
        if not r.coral((x, y, z)): return r
        y += 1
    top = (x, y, z)
    dirs = DIRS[:]; rng.shuffle(dirs)
    for d in dirs[:rng.randint(2, 4)]:
        x, y, z = top[0] + d[0], top[1], top[2] + d[1]
        m = 0
        for n in range(rng.randint(2, 6)):
            if not r.coral((x, y, z)): break
            m += 1; y += 1
            if n == 0 or (m >= 2 and rng.random() < 0.25):
                x, z = x + d[0], z + d[1]; m = 0
    return r


def claw(rng):
    r = Reef(rng)
    if not r.coral((0, 0, 0)): return r
    fwd = rng.choice(DIRS)
    arms = [fwd, cw(fwd), ccw(fwd)]; rng.shuffle(arms)
    for d2 in arms[:rng.randint(2, 3)]:
        x, y, z = d2[0], 0, d2[1]
        if d2 == fwd:
            d3, k = (fwd[0], 0, fwd[1]), rng.randint(2, 4)
        else:
            y += 1
            d3, k = rng.choice(((d2[0], 0, d2[1]), (0, 1, 0))), rng.randint(3, 5)
        for _ in range(rng.randint(1, 2)):
            if not r.coral((x, y, z)): break
            x, y, z = x + d3[0], y + d3[1], z + d3[2]
        x, y, z = x - d3[0], y - d3[1] + 1, z - d3[2]
        for _ in range(k):
            x, z = x + fwd[0], z + fwd[1]
            if not r.coral((x, y, z)): break
            if rng.random() < 0.25: y += 1
    return r


def mushroom(rng):
    i, j, k, sink = rng.randint(3, 5), rng.randint(3, 5), rng.randint(3, 5), rng.randint(1, 3)
    r = Reef(rng)
    ext = lambda a, n: a == 0 or a == n
    for m in range(j + 1):
        for n in range(i + 1):
            for o in range(k + 1):
                if ext(m, j) and ext(n, i) or ext(o, k) and ext(n, i) or ext(m, j) and ext(o, k): continue   # an edge
                if not (ext(m, j) or ext(n, i) or ext(o, k)): continue                                    # inside
                if rng.random() < 0.1: continue                                                          # a hole
                r.coral((m - j // 2, n - sink, o - k // 2))
    # the box layer just under the floor fills a dip there (the stamp never replaces terrain)
    for m in range(j + 1):
        for o in range(k + 1):
            n = sink - 1
            if ext(m, j) and ext(n, i) or ext(o, k) and ext(n, i) or ext(m, j) and ext(o, k): continue
            if not (ext(m, j) or ext(n, i) or ext(o, k)): continue
            r.cells[(m - j // 2, -1, o - k // 2)] = BLOCK
    return r


def tidy(cells):
    """Drops what the template cannot keep: plants with a block straight above, wall fans without their block."""
    out = dict(cells)
    for p, c in cells.items():
        if c in (BRANCH, FAN) and (cells.get((p[0], p[1] + 1, p[2])) == BLOCK or cells.get((p[0], p[1] - 1, p[2])) != BLOCK):
            del out[p]
        elif isinstance(c, tuple) and cells.get((p[0] - c[1][0], p[1], p[2] - c[1][1])) != BLOCK:
            del out[p]
    return out


def connected(cells):
    """Every block is joined to a ground block (y ≤ 0) through blocks sharing a face or an edge."""
    blocks = {p for p, c in cells.items() if c == BLOCK}
    todo = [p for p in blocks if p[1] <= 0]
    seen = set(todo)
    while todo:
        x, y, z = todo.pop()
        for dx in (-1, 0, 1):
            for dy in (-1, 0, 1):
                for dz in (-1, 0, 1):
                    q = (x + dx, y + dy, z + dz)
                    if abs(dx) + abs(dy) + abs(dz) <= 2 and q in blocks and q not in seen:
                        seen.add(q); todo.append(q)
    return len(seen) == len(blocks)


def canon(cells):
    """The blocks' shape as a key that is the same in all 8 orientations."""
    blocks = [p for p, c in cells.items() if c == BLOCK]
    keys = []
    for mirror in (1, -1):
        for turn in range(4):
            pts = []
            for x, y, z in blocks:
                x *= mirror
                for _ in range(turn): x, z = z, -x
                pts.append((x, y, z))
            mx, mz = min(p[0] for p in pts), min(p[2] for p in pts)
            keys.append(tuple(sorted((x - mx, y, z - mz) for x, y, z in pts)))
    return min(keys)


def template(name, cells, ground):
    xs, ys, zs = [p[0] for p in cells], [p[1] for p in cells], [p[2] for p in cells]
    x0, y0, z0 = min(xs + [0]), min(ys + [-ground]), min(zs + [0])
    sx, sy, sz = max(xs + [0]) - x0 + 1, max(ys) - y0 + 1, max(zs + [0]) - z0 + 1
    palette = [f'std:CoralBlock{COLOUR}', f'std:CoralBranch{COLOUR}', f'std:CoralFan{COLOUR}']
    idx = {BLOCK: 0, BRANCH: 1, FAN: 2}
    for d, suf in FAN_SUFFIX.items():
        if any(c == ('W', d) for c in cells.values()):
            idx[('W', d)] = len(palette); palette.append(f'std:CoralWallFan{COLOUR}{suf}')
    used = sorted({idx[c] for c in cells.values()})
    remap = {old: new for new, old in enumerate(used)}
    palette = [palette[i] for i in used]
    digits = '0123456789abcdefghijklmnopqrstuvwxyz'
    layers = []
    for y in range(sy):
        layers.append([''.join(digits[remap[idx[cells[(x + x0, y + y0, z + z0)]]]] if (x + x0, y + y0, z + z0) in cells else '.'
                               for x in range(sx)) for z in range(sz)])
    return {'formatVersion': 1, 'kind': 'template', 'name': name, 'size': [sx, sy, sz], 'anchor': [-x0, -z0],
            'ground': -y0, 'trunk': [[0, 0]], 'palette': palette, 'layers': layers}


def write(path, t):
    """The JSON layout of the shipped templates: one layer row per line."""
    head = json.dumps({k: v for k, v in t.items() if k != 'layers'}, ensure_ascii=False)[:-1]
    body = ',\n'.join('    [\n' + ',\n'.join(f'      "{row}"' for row in layer) + '\n    ]' for layer in t['layers'])
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        f.write(head.replace('{', '{\n  ', 1).replace(', "', ',\n  "') + ',\n  "layers": [\n' + body + '\n  ]\n}\n')


FAMILIES = {'CoralTree': (tree, 0, 5), 'CoralClaw': (claw, 0, 4), 'CoralMushroom': (mushroom, 1, 8)}
for fam, (grow, ground, least) in FAMILIES.items():
    found = {}
    for seed in range(TRIES):
        cells = tidy(grow(random.Random(f'{fam}{seed}')).cells)
        blocks = sum(1 for c in cells.values() if c == BLOCK)
        if blocks < least or not connected(cells): continue
        key = canon(cells)
        if key not in found: found[key] = (seed, cells, blocks)
    ranked = sorted(found.values(), key=lambda f: (f[2], max(p[1] for p in f[1]), f[0]))
    picks = [ranked[round(i * (len(ranked) - 1) / max(1, COUNT - 1))] for i in range(min(COUNT, len(ranked)))]
    folder = os.path.join(OUT, fam)
    os.makedirs(folder, exist_ok=True)
    names = []
    for n, (seed, cells, blocks) in enumerate(picks):
        name = f'{fam}_c{n:02d}'
        write(os.path.join(folder, name + '.json'), template(name, cells, ground))
        names.append(name)
    s = {'formatVersion': 1, 'kind': 'set', 'name': fam + 'Candidates', 'templates': [{'file': n, 'weight': 1.0} for n in names],
         'holeChance': 0, 'bumpChance': 0, 'hangChance': 0, 'altLeaf': '', 'altLeafChance': 0, 'band': [0, 0],
         'ground': 'near', 'sink': [0, 0], 'sinkToLowestGround': False, 'spacing': 1}
    with open(os.path.join(folder, fam + 'Candidates.set.json'), 'w', encoding='utf-8', newline='\n') as f:
        json.dump(s, f, indent=2); f.write('\n')
    print(fam, len(found), 'distinct,', len(picks), 'written, blocks', [p[2] for p in picks], 'seeds', [p[0] for p in picks])
