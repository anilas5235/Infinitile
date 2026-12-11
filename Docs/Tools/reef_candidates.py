"""Coral reef template candidates (V6b S3b, DEC-623): Minecraft-like coral trees, claws and mushrooms as plant templates
(§11.5). Each candidate is grown by the warm-ocean coral feature rules from a seed, in one colour (DEC-624, pink as
authored; the flora rules swap the colour), with living coral only (DEC-620):

- a coral block takes a cell that is water (or holds a coral plant) with water above it; a coral plant (branch or floor
  fan) may stand on top of it and a wall fan on each of its four sides, if that cell is still water;
- tree (mode t): a stem of 1–3 blocks, then 2–4 branches out of the stem top, each 2–6 blocks that climb and step
  outwards; low tree (mode l): a stem of 1, then 2–4 branches of 2–4 blocks;
- claw (mode c): one base block and 2–3 arms (forward, left, right) that rise and reach forward;
- mushroom (mode m): a box of 4–6 per side, sunk 1–3 into the floor, built as its shell without the twelve edges and
  with holes; flat mushroom (mode f): 6–8 across, 3–4 high, sunk 1–2. One sunk layer stays in the template (ground 1),
  so a dip in the floor under it is filled, never terrain replaced.

Then the shapes are cleaned up:
- a tree branch never ends in one cube set diagonally off the rest: such a cube gets one block on top (its plant moves
  up), and the tips of the branches get a plant with a higher chance;
- with --claw-joins filled, a claw whose arm hangs on edge joins gets the elbow cell filled (a step under the upper cube, or
  the corner of a flat diagonal), so the claw is one face-joined piece;
- a mushroom needs at least 12 blocks and two layers above the floor, and keeps three of four wall fans;
- a head is at most --height high, plants included, so it fits under shallow water.

Empty template cells are '.', which the stamp leaves as they are, so the water stays. Candidates are deduplicated over
the 8 orientations (blocks only) and picked across the size range of each mode. Names carry the mode and the seed
(CoralTree_t173 is mode t, seed 173), so a seed always gives the same template.

Usage: python Docs/Tools/reef_candidates.py <out dir> [--modes t,l,c,m,f] [--count 12] [--tries 400]
       [--seeds t:173,147 c:252 ...] [--claw-joins diagonal|filled] [--max-chain 99] [--max-stairs 99] [--height 9] [--colour Pink]
--seeds writes exactly these candidates instead of a spread. --max-chain n keeps only claws whose face-joined pieces
reach the ground piece through at most n edge joins in a row, --max-stairs n only claws with at most n single-cube
stairs (two one-block pieces at an edge, one higher). Both read as cubes stacked on corners. With diagonal joins a
claw's lone end cube gets a block on top, as the trees' do. Writes <out dir>/<Family>/<Name>.json and a candidate set
per family; render them with template_sheet.py."""
import sys, os, json, random

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
OUT = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))][0]
COUNT, TRIES, HEIGHT = int(_opt('--count', '12')), int(_opt('--tries', '400')), int(_opt('--height', '9'))
COLOUR, CLAW_JOINS = _opt('--colour', 'Pink'), _opt('--claw-joins', 'diagonal')
MAX_CHAIN = int(_opt('--max-chain', '99'))
MAX_STAIRS = int(_opt('--max-stairs', '99'))
MODES = _opt('--modes', 't,l,c,m,f').split(',')
SEEDS = {}
if '--seeds' in _args:
    for spec in _args[_args.index('--seeds') + 1:]:
        if spec.startswith('--') or ':' not in spec: break
        mode, seeds = spec.split(':')
        SEEDS[mode] = [int(s) for s in seeds.split(',')]

DIRS = [(0, 1), (1, 0), (0, -1), (-1, 0)]          # +z, +x, −z, −x: clockwise seen from above
FAN_SUFFIX = {(0, 1): '', (1, 0): '#+x', (0, -1): '#-z', (-1, 0): '#-x'}   # a wall fan's front, its block behind
cw = lambda d: DIRS[(DIRS.index(d) + 1) % 4]
ccw = lambda d: DIRS[(DIRS.index(d) + 3) % 4]
BLOCK, BRANCH, FAN = 'B', 'P', 'F'                  # wall fans are ('W', dir)
FACES = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)]


class Reef:
    """A growing coral feature: cells {(x, y, z): kind}; y < floor is ground (never water)."""

    def __init__(self, rng, top=0.25, side=0.2, floor=0):
        self.rng, self.top, self.side, self.floor, self.cells = rng, top, side, floor, {}

    def water(self, p):
        return p[1] >= self.floor and p not in self.cells

    def coral(self, p):
        """Minecraft's placeCoralBlock: a block where water or a coral plant is and water is above, then decoration."""
        above = (p[0], p[1] + 1, p[2])
        here = self.cells.get(p)
        if not ((self.water(p) or here in (BRANCH, FAN)) and self.water(above)): return False
        self.cells[p] = BLOCK
        if self.rng.random() < self.top: self.cells[above] = self.rng.choice((BRANCH, FAN))
        for d in DIRS:
            if self.rng.random() < self.side:
                q = (p[0] + d[0], p[1], p[2] + d[1])
                if self.water(q): self.cells[q] = ('W', d)
        return True


def tree(rng, stem=(1, 3), branches=(2, 4), length=(2, 6)):
    r = Reef(rng)
    x, y, z = 0, 0, 0
    for _ in range(rng.randint(*stem)):
        if not r.coral((x, y, z)): return r
        y += 1
    top = (x, y, z)
    dirs = DIRS[:]; rng.shuffle(dirs)
    for d in dirs[:rng.randint(*branches)]:
        x, y, z = top[0] + d[0], top[1], top[2] + d[1]
        m = 0
        for n in range(rng.randint(*length)):
            if not r.coral((x, y, z)): break
            m += 1; y += 1
            if n == 0 or (m >= 2 and rng.random() < 0.25):
                x, z = x + d[0], z + d[1]; m = 0
    return r


def low_tree(rng):
    return tree(rng, (1, 1), (2, 4), (2, 4))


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


def mushroom(rng, across=(3, 5), high=(3, 5), sinks=(1, 3)):
    i, j, k, sink = rng.randint(*high), rng.randint(*across), rng.randint(*across), rng.randint(*sinks)
    r = Reef(rng)
    ext = lambda a, n: a == 0 or a == n
    edge = lambda m, n, o: ext(m, j) and ext(n, i) or ext(o, k) and ext(n, i) or ext(m, j) and ext(o, k)
    shell = lambda m, n, o: ext(m, j) or ext(n, i) or ext(o, k)
    for m in range(j + 1):
        for n in range(i + 1):
            for o in range(k + 1):
                if edge(m, n, o) or not shell(m, n, o): continue
                if rng.random() < 0.1: continue                                                          # a hole
                r.coral((m - j // 2, n - sink, o - k // 2))
    # the box layer just under the floor fills a dip there (the stamp never replaces terrain)
    for m in range(j + 1):
        for o in range(k + 1):
            if not edge(m, sink - 1, o) and shell(m, sink - 1, o): r.cells[(m - j // 2, -1, o - k // 2)] = BLOCK
    return r


def flat_mushroom(rng):
    return mushroom(rng, (5, 7), (2, 3), (1, 2))


def thin_fans(cells, rng, keep=0.75):
    """Keeps each wall fan with this chance. The fans are thinned after growing because a fan grown in a cell blocks a
    coral block there, so growing with fewer fans would change the shape."""
    return {p: c for p, c in sorted(cells.items()) if not isinstance(c, tuple) or rng.random() < keep}


def tidy(cells):
    """Drops what the template cannot keep: plants with a block straight above, wall fans without their block."""
    out = dict(cells)
    for p, c in cells.items():
        if c in (BRANCH, FAN) and (cells.get((p[0], p[1] + 1, p[2])) == BLOCK or cells.get((p[0], p[1] - 1, p[2])) != BLOCK):
            del out[p]
        elif isinstance(c, tuple) and cells.get((p[0] - c[1][0], p[1], p[2] - c[1][1])) != BLOCK:
            del out[p]
    return out


def pieces(blocks):
    """The face-joined pieces of a set of blocks."""
    left, out = set(blocks), []
    while left:
        s = left.pop(); todo, piece = [s], {s}
        while todo:
            p = todo.pop()
            for f in FACES:
                q = (p[0] + f[0], p[1] + f[1], p[2] + f[2])
                if q in left: left.discard(q); piece.add(q); todo.append(q)
        out.append(piece)
    return out


def cap_nubs(cells):
    """A cube joined to the rest only at an edge, with no block in the 3 × 3 cells above it, gets a block on top."""
    cells = dict(cells)
    blocks = {p for p, c in cells.items() if c == BLOCK and p[1] >= 0}
    for piece in pieces(blocks):
        if len(piece) != 1: continue
        (p,) = piece
        if p[1] == 0 or any((p[0] + dx, p[1] + 1, p[2] + dz) in blocks for dx in (-1, 0, 1) for dz in (-1, 0, 1)): continue
        up = (p[0], p[1] + 1, p[2])
        plant = cells.get(up)
        cells[up] = BLOCK
        if plant in (BRANCH, FAN): cells[(p[0], p[1] + 2, p[2])] = plant
    return tidy(cells)


def tip_plants(cells, rng, chance=0.2):
    """A branch tip (a block with no block in the 3 × 3 cells above, off the stem) without a plant may get one."""
    cells = dict(cells)
    blocks = {p for p, c in cells.items() if c == BLOCK}
    for p in sorted(blocks):
        up = (p[0], p[1] + 1, p[2])
        if (p[0], p[2]) == (0, 0) or up in cells: continue
        if any((p[0] + dx, p[1] + 1, p[2] + dz) in blocks for dx in (-1, 0, 1) for dz in (-1, 0, 1)): continue
        if rng.random() < chance: cells[up] = rng.choice((BRANCH, FAN))
    return cells


def fill_elbows(cells):
    """While two face-joined pieces meet only at an edge, fills the elbow: the cell under the upper cube for a step,
    the corner with more block neighbours for a flat diagonal. So every block joins the next through a face."""
    cells = dict(cells)
    while True:
        blocks = {p for p, c in cells.items() if c == BLOCK and p[1] >= -1}
        pid = {p: i for i, piece in enumerate(pieces(blocks)) for p in piece}
        cell = None
        for a in sorted(blocks, key=lambda p: (p[1], p)):
            for dx in (-1, 0, 1):
                for dy in (-1, 0, 1):
                    for dz in (-1, 0, 1):
                        b = (a[0] + dx, a[1] + dy, a[2] + dz)
                        if abs(dx) + abs(dy) + abs(dz) != 2 or b not in blocks or pid[a] == pid[b]: continue
                        if dy:
                            lo, up = (a, b) if a[1] < b[1] else (b, a)
                            cell = (up[0], lo[1], up[2])
                        else:
                            near = lambda q: sum((q[0] + f[0], q[1] + f[1], q[2] + f[2]) in blocks for f in FACES)
                            cell = max([(a[0] + dx, a[1], a[2]), (a[0], a[1], a[2] + dz)], key=near)
                        break
                    if cell: break
                if cell: break
            if cell: break
        if not cell: return tidy(cells)
        cells[cell] = BLOCK
        cells = tidy(cells)


def chain(cells):
    """The most edge joins in a row from a face-joined piece to a piece on the floor (y ≤ 0)."""
    blocks = {p for p, c in cells.items() if c == BLOCK}
    pcs = pieces(blocks)
    pid = {p: i for i, pc in enumerate(pcs) for p in pc}
    hops = {i: 0 for i, pc in enumerate(pcs) if any(p[1] <= 0 for p in pc)}
    todo = list(hops)
    while todo:
        i = todo.pop(0)
        for p in pcs[i]:
            for dx in (-1, 0, 1):
                for dy in (-1, 0, 1):
                    for dz in (-1, 0, 1):
                        q = (p[0] + dx, p[1] + dy, p[2] + dz)
                        if abs(dx) + abs(dy) + abs(dz) == 2 and q in pid and pid[q] not in hops:
                            hops[pid[q]] = hops[i] + 1; todo.append(pid[q])
    return max(hops.values(), default=0)


def stairs(cells):
    """Pairs of one-block pieces off the floor that touch at an edge and differ in height."""
    blocks = {p for p, c in cells.items() if c == BLOCK and p[1] >= 0}
    lone = sorted(p for p in (next(iter(pc)) for pc in pieces(blocks) if len(pc) == 1) if p[1] > 0)
    return sum(1 for i, a in enumerate(lone) for b in lone[i + 1:]
               if a[1] != b[1] and sum(abs(a[k] - b[k]) for k in range(3)) == 2 and max(abs(a[k] - b[k]) for k in range(3)) == 1)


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


# mode: family, grower, ground layer, least visible blocks, least visible layers
MODE = {'t': ('CoralTree', tree, 0, 5, 1), 'l': ('CoralTree', low_tree, 0, 5, 1), 'c': ('CoralClaw', claw, 0, 4, 1),
        'm': ('CoralMushroom', mushroom, 1, 12, 2), 'f': ('CoralMushroom', flat_mushroom, 1, 12, 2)}


def grow(mode, seed):
    """The finished candidate of a mode and seed, or None when it fails a limit."""
    fam, grower, _, least, layers = MODE[mode]
    key = {'t': 'CoralTree', 'c': 'CoralClaw', 'm': 'CoralMushroom'}.get(mode, fam + mode.upper())
    cells = tidy(grower(random.Random(f'{key}{seed}')).cells)
    if fam == 'CoralTree':
        cells = tip_plants(cap_nubs(cells), random.Random(f'tip{key}{seed}'))
    if fam == 'CoralClaw': cells = fill_elbows(cells) if CLAW_JOINS == 'filled' else cap_nubs(cells)
    if fam == 'CoralClaw' and stairs(cells) > MAX_STAIRS: return None
    if fam == 'CoralClaw' and chain(cells) > MAX_CHAIN: return None
    if fam == 'CoralMushroom': cells = thin_fans(cells, random.Random(f'fan{key}{seed}'))
    visible = [p for p, c in cells.items() if c == BLOCK and p[1] >= 0]
    if len(visible) < least or len({p[1] for p in visible}) < layers or not connected(cells): return None
    if max(p[1] for p in cells) + 1 > HEIGHT: return None
    return cells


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


def spread(mode):
    """COUNT distinct candidates of a mode, from the fewest to the most blocks."""
    found = {}
    for seed in range(TRIES):
        cells = grow(mode, seed)
        if cells is None: continue
        key = canon(cells)
        if key not in found: found[key] = (seed, cells)
    ranked = sorted(found.values(), key=lambda f: (sum(c == BLOCK for c in f[1].values()), max(p[1] for p in f[1]), f[0]))
    return [ranked[round(i * (len(ranked) - 1) / max(1, COUNT - 1))] for i in range(min(COUNT, len(ranked)))], len(found)


written = {}
for mode in (SEEDS if SEEDS else MODES):
    fam, _, ground, _, _ = MODE[mode]
    if SEEDS:
        picks = [(s, grow(mode, s)) for s in SEEDS[mode]]
        for s, c in picks:
            if c is None: print(f'{fam} {mode}{s} fails a limit, left out')
        picks, found = [p for p in picks if p[1] is not None], len(picks)
    else:
        picks, found = spread(mode)
    folder = os.path.join(OUT, fam)
    os.makedirs(folder, exist_ok=True)
    for seed, cells in picks:
        name = f'{fam}_{mode}{seed}'
        write(os.path.join(folder, name + '.json'), template(name, cells, ground))
        written.setdefault(fam, []).append(name)
    print(fam, mode, found, 'distinct,' if not SEEDS else 'asked,', len(picks), 'written:',
          ', '.join(f'{mode}{s} ({sum(c == BLOCK for c in cells.values())} blocks, H {max(p[1] for p in cells) + 1}'
                    + (f', chain {chain(cells)}, stairs {stairs(cells)})' if mode == 'c' else ')')
                    for s, cells in picks))
for fam, names in written.items():
    s = {'formatVersion': 1, 'kind': 'set', 'name': fam + 'Candidates', 'templates': [{'file': n, 'weight': 1.0} for n in names],
         'holeChance': 0, 'bumpChance': 0, 'hangChance': 0, 'altLeaf': '', 'altLeafChance': 0, 'band': [0, 0],
         'ground': 'near', 'sink': [0, 0], 'sinkToLowestGround': False, 'spacing': 1}
    with open(os.path.join(OUT, fam, fam + 'Candidates.set.json'), 'w', encoding='utf-8', newline='\n') as f:
        json.dump(s, f, indent=2); f.write('\n')
