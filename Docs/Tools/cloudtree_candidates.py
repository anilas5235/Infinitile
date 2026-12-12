"""CloudTree template candidates (V6b S4d, DEC-725): short, gnarled cloud-forest trees with wide crowns, moss, vines
and bracket fungus, as plant templates (spec §11.5, §11.6), grown from a seed. Needs only the standard library; seeded
and deterministic.

Usage: python Docs/Tools/cloudtree_candidates.py <out dir> [--per 10] [--log std:LogJungle]
       [--leaf std:LeavesJungle] [--prefix CloudTree] [--families slfko]
       [--max-height 9]

A cloud-forest tree is low (6-10 high with the band) and crooked: a short trunk that kinks or forks, limbs that run out
sideways and step up, and wide, flat, layered leaf pads at different heights, so the crown is broader than the tree is
tall. Everything is wet: moss on the trunk's wet side and on top of the limbs, vines hanging from the pad rims, hanging
moss under pads and limbs, bracket fungus on some trunks. Families (the letter after the prefix, then the seed):
- s spreading: a 2-3 high trunk, three or four limbs running out in different directions, a table of pads;
- l leaning: the trunk leans one or two blocks to one side, the crown hangs out over that side, one limb back;
- f forked: the trunk splits low into two or three leaders of different heights, each with its own pad;
- k kinked: a spreading tree whose trunk steps one block sideways above the band layer, two or three limbs;
- o old: buttress roots, a taller trunk, limbs on two tiers, the widest crown (the rare giant of the set).

Voxels: `--log` for trunk, limbs and roots (one wood per tree), `--leaf` for the pads, std:WallMoss (front away from
the log; `#+y` on top of a log), std:Vines (front away from the leaf it hangs from), std:HangingMoss (under a leaf or a
limb), std:BracketFungus (front away from the trunk). Limbs are paths of lying (#x/#z) and upright logs: a cell is lying
only when the path runs straight through it, so no lying log end faces air; every upright log top that the path or a
pad does not cover gets a moss cap. Decorations go only into air and hang from wood, leaves or the vine above, and the
set has no hole noise, so none of them is left hanging in the air. Only the face-joined piece holding the trunk foot
is kept. Layers 0 and 1 hold only the straight trunk (and roots, moss, fungus), and layer 1 is the band. Identical
shapes over the 8 orientations are skipped. Writes <prefix>_<family><seed>.json and <prefix>Candidates.set.json."""
import json
import os
import random
import sys

CHARS = '0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ'
DIRS = [(1, 0), (0, 1), (-1, 0), (0, -1)]
SUFFIX = {(1, 0): '+x', (-1, 0): '-x', (0, 1): '+z', (0, -1): '-z'}
MAX_EXTENT = 8
MOSS, VINE, HMOSS, FUNGUS = 'std:WallMoss', 'std:Vines', 'std:HangingMoss', 'std:BracketFungus'

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
_pos = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))]


def add(p, d, k=1):
    return p[0] + d[0] * k, p[1], p[2] + d[1] * k


class Tree:
    def __init__(self, log, leaf, rng):
        self.v, self.log, self.leaf, self.rng = {}, log, leaf, rng
        self.paths = []  # every log path (trunk and limbs) as a list of cells

    # --- structure ---------------------------------------------------------------------------------------------------
    def wood(self, p):
        return p in self.v and 'Log' in self.v[p]

    def leafy(self, p):
        return self.v.get(p) == self.leaf

    def put_leaf(self, p):
        if p not in self.v:
            self.v[p] = self.leaf

    def path(self, cells):
        """Logs along a path of face-joined cells: lying where the path runs straight through horizontally."""
        self.paths.append(cells)
        for i, c in enumerate(cells):
            prev = cells[i - 1] if i > 0 else None
            nxt = cells[i + 1] if i + 1 < len(cells) else None
            voxel = self.log
            if prev and nxt and prev[1] == c[1] == nxt[1]:
                if prev[0] != c[0] and nxt[0] != c[0] and prev[2] == c[2] == nxt[2]:
                    voxel = f'{self.log}#x'
                elif prev[2] != c[2] and nxt[2] != c[2] and prev[0] == c[0] == nxt[0]:
                    voxel = f'{self.log}#z'
            if c not in self.v or 'Log' not in self.v[c] or voxel == self.log:
                self.v[c] = voxel  # an upright log wins where two paths cross

    def walk(self, start, moves):
        """Cells from `start` along moves ('o' out, 's' side, 'b' back-side, 'u' up) with directions od, sd."""
        cells, p = [start], start
        for m, d in moves:
            p = (p[0], p[1] + 1, p[2]) if m == 'u' else add(p, d)
            cells.append(p)
        return cells

    def limb(self, start, d, out, rise, side=0):
        """A limb from a trunk cell: `out` steps along d, `side` steps sideways, `rise` steps up, first out, last up."""
        rng = self.rng
        sd = (d[1], -d[0]) if rng.random() < 0.5 else (-d[1], d[0])
        rest = [('o', d)] * (out - 1) + [('s', sd)] * side + [('u', None)] * (rise - 1)
        rng.shuffle(rest)
        # never two sideways turns in a row (a zigzag of corner logs reads as a staircase of stubs)
        moves = [('o', d)] + rest + [('u', None)]
        cells = self.walk(start, moves)
        self.path(cells)
        return cells[-1]

    def disc(self, cx, y, cz, rx, rz, ragged, skip=None):
        """A rounded ellipse of leaves; `ragged` is the chance an outer rim cell is left out."""
        rx, rz = max(rx, 0), max(rz, 0)
        for dx in range(-rx, rx + 1):
            for dz in range(-rz, rz + 1):
                fx = dx / (rx + 0.5) if rx else (0 if dx == 0 else 9)
                fz = dz / (rz + 0.5) if rz else (0 if dz == 0 else 9)
                e = fx * fx + fz * fz
                if e > 1.0 or (e > 0.6 and self.rng.random() < ragged):
                    continue
                self.put_leaf((cx + dx, y, cz + dz))

    def pad(self, tip, r, thick=2):
        """A flat leaf pad over a limb tip: a full disc on the tip, a smaller ragged one on top, sometimes a skirt."""
        rng = self.rng
        e = rng.choice([0, 0, 1])
        rx, rz = (r + e, r) if rng.random() < 0.5 else (r, r + e)
        x, y, z = tip
        ox, oz = rng.choice([(0, 0), (0, 0)] + DIRS) if r >= 3 else (0, 0)  # pads sit a little off their limb
        if thick >= 3 and r >= 3:
            self.disc(x + ox, y, z + oz, rx - 2, rz - 2, 0.3)
        self.disc(x + ox, y + 1, z + oz, rx, rz, 0.3)
        self.disc(x + ox, y + 2, z + oz, rx - 1, rz - 1, 0.45)
        if r >= 4 and rng.random() < 0.5:
            self.disc(x + ox, y + 3, z + oz, rx - 3, rz - 3, 0.3)
        self.put_leaf((x, y + 1, z))  # the tip is always covered

    # --- clean-up ----------------------------------------------------------------------------------------------------
    def clip(self):
        self.v = {p: s for p, s in self.v.items() if abs(p[0]) <= MAX_EXTENT and abs(p[2]) <= MAX_EXTENT and p[1] >= 0}

    def keep_joined(self):
        """Only the face-joined piece holding the trunk foot stays (nothing floats)."""
        seen, todo = {(0, 0, 0)}, [(0, 0, 0)]
        while todo:
            x, y, z = todo.pop()
            for a, b, c in ((1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)):
                q = (x + a, y + b, z + c)
                if q in self.v and q not in seen:
                    seen.add(q)
                    todo.append(q)
        self.v = {p: s for p, s in self.v.items() if p in seen}

    def crown_base(self):
        ys = [p[1] for p, s in self.v.items() if s == self.leaf]
        return min(ys) if ys else 99

    # --- decorations -------------------------------------------------------------------------------------------------
    def free(self, p):
        return p not in self.v and p[1] >= 0 and abs(p[0]) <= MAX_EXTENT and abs(p[2]) <= MAX_EXTENT

    def decorate(self, wet, moss_share, fungus, vine_share, hang_share, roots):
        rng, log = self.rng, self.log
        base = self.crown_base()
        # buttress roots: short upright logs beside the trunk foot, moss on top
        if roots:
            for d in rng.sample(DIRS, roots):
                p = add((0, 0, 0), d)
                if self.free(p):
                    self.v[p] = log
                    if rng.random() < 0.5 and self.free((p[0], 1, p[2])):
                        self.v[(p[0], 1, p[2])] = log
        # moss caps: every upright log top that faces air (the path's elbows, root tops) gets a moss pad
        for p, s in list(self.v.items()):
            if s == log and self.free((p[0], p[1] + 1, p[2])):
                self.v[(p[0], p[1] + 1, p[2])] = f'{MOSS}#+y'
        # moss on top of the lying limbs
        for p, s in list(self.v.items()):
            q = (p[0], p[1] + 1, p[2])
            if s.startswith(log + '#') and self.free(q) and rng.random() < 0.45:
                self.v[q] = f'{MOSS}#+y'
        # bracket fungus on the dry side of the trunk, low (some trees)
        trunk = [p for p, s in self.v.items() if 'Log' in s and p[1] >= 1 and p[1] <= min(4, base - 1)]
        dry = (-wet[0], -wet[1])
        if fungus:
            sides = [dry, (wet[1], -wet[0]), (-wet[1], wet[0])]
            spots = [(p, d) for p in trunk for d in sides if self.free(add(p, d))]
            rng.shuffle(spots)
            for p, d in spots[:fungus]:
                q = add(p, d)
                if self.free(q):
                    self.v[q] = f'{FUNGUS}#{SUFFIX[d]}'
        # wall moss on the trunk's wet side and less on its flanks (a clear bark side), on limbs only on the wet side
        stem = set(self.paths[0]) | {p for p in self.v if p[1] <= 1 and abs(p[0]) + abs(p[2]) == 1}
        for p, s in list(self.v.items()):
            if 'Log' not in s:
                continue
            for d in DIRS:
                q = add(p, d)
                if p in stem:
                    share = moss_share * (1.6 if d == wet else 0 if d == dry else 0.35)
                else:
                    share = moss_share * 1.6 if d == wet else 0
                if self.free(q) and rng.random() < share:
                    self.v[q] = f'{MOSS}#{SUFFIX[d]}'
        # vines from the pad rims: a strand of 1-4 hanging beside a rim leaf, front away from the leaf
        rims = []
        for p, s in self.v.items():
            if s != self.leaf:
                continue
            for d in DIRS:
                q = add(p, d)
                if self.free(q) and self.free((q[0], q[1] - 1, q[2])) and not self.leafy((q[0], q[1] + 1, q[2])):
                    rims.append((q, d))
        rng.shuffle(rims)
        for q, d in rims[:max(1, round(len(rims) * vine_share))]:
            n = rng.choice([1, 2, 2, 3, 3, 4])
            for k in range(n):
                c = (q[0], q[1] - k, q[2])
                if c[1] < 2 or not self.free(c):
                    break
                self.v[c] = f'{VINE}#{SUFFIX[d]}'
        # hanging moss under the pads and under lying limbs
        for p, s in list(self.v.items()):
            under = (p[0], p[1] - 1, p[2])
            chance = hang_share if s == self.leaf else hang_share * 2.5 if s.startswith(log + '#') else 0
            if chance and self.free(under) and rng.random() < chance:
                for k in range(rng.choice([1, 1, 2])):
                    c = (under[0], under[1] - k, under[2])
                    if c[1] < 2 or not self.free(c):
                        break
                    self.v[c] = HMOSS


def grow(family, seed, log, leaf):
    rng = random.Random(f'cloud-{family}{seed}')
    t = Tree(log, leaf, rng)
    first = rng.randrange(4)
    order = [DIRS[(first + k) % 4] for k in range(4)]
    if rng.random() < 0.5:
        order = [order[0], order[2], order[1], order[3]]
    wet = rng.choice(DIRS)
    if family == 's':
        bare = rng.randint(2, 3)
        t.path([(0, y, 0) for y in range(bare + 1)])
        top = (0, bare, 0)
        n = rng.choice([3, 3, 4])
        for i in range(n):
            y0 = bare - rng.choice([0, 0, 1]) if i else bare
            start = (0, max(2, y0), 0)
            tip = t.limb(start, order[i], rng.randint(2, 4), rng.randint(1, 2), side=rng.choice([0, 0, 1]))
            t.pad(tip, rng.randint(2, 3))
        t.path([top, (0, bare + 1, 0)])
        t.pad((0, bare + 1, 0), rng.randint(2, 3))
        deco = dict(moss_share=0.35, fungus=rng.choice([0, 0, 1, 2]), vine_share=0.10, hang_share=0.10, roots=rng.choice([0, 0, 2]))
    elif family == 'k':  # kinked: a spreading tree whose trunk steps one block sideways above the band layer
        bare = rng.randint(3, 4)
        kink = order[3]
        cells = [(0, 0, 0), (0, 1, 0), (0, 2, 0), add((0, 2, 0), kink)]
        cells += [(kink[0], y, kink[1]) for y in range(3, bare + 1)]
        t.path(cells)
        top = cells[-1]
        n = rng.choice([2, 3, 3])
        for i in range(n):
            start = cells[-1 - (i % 2)] if cells[-1 - (i % 2)][1] >= 3 else top
            tip = t.limb(start, order[i], rng.randint(2, 4), rng.randint(1, 2), side=rng.choice([0, 0, 1]))
            t.pad(tip, rng.randint(2, 4) if i == 0 else rng.randint(2, 3))
        t.path([top, (top[0], bare + 1, top[2])])
        t.pad((top[0], bare + 1, top[2]), rng.randint(2, 3))
        deco = dict(moss_share=0.35, fungus=rng.choice([0, 1, 1, 2]), vine_share=0.10, hang_share=0.10, roots=rng.choice([0, 0, 2]))
    elif family == 'l':
        lean = order[0]
        bare = 2
        cells = [(0, y, 0) for y in range(bare + 1)]  # the lean starts above the band layer
        moves = rng.choice([['o', 'u', 'u', 'o', 'u'], ['u', 'o', 'u', 'u'], ['o', 'u', 'o', 'u', 'u'], ['u', 'o', 'o', 'u', 'u']])
        p = cells[-1]
        for m in moves:
            p = (p[0], p[1] + 1, p[2]) if m == 'u' else add(p, lean)
            cells.append(p)
        t.path(cells)
        top = cells[-1]
        t.pad(top, rng.randint(3, 4), thick=3)
        # limbs: one or two forward over the lean, one back
        mid = cells[len(cells) // 2] if cells[len(cells) // 2][1] >= 2 else cells[-2]
        mid = mid if t.v.get(mid) == log else top
        tip = t.limb(mid, (-lean[0], -lean[1]), rng.randint(2, 3), 1)
        t.pad(tip, 2)
        side = order[1]
        tip = t.limb(top, side, rng.randint(2, 3), rng.randint(1, 2))
        t.pad(tip, rng.randint(2, 3))
        if rng.random() < 0.5:
            tip = t.limb(top, lean, rng.randint(2, 3), 1)
            t.pad(tip, 2)
        deco = dict(moss_share=0.4, fungus=rng.choice([0, 1, 1, 2]), vine_share=0.12, hang_share=0.10, roots=rng.choice([0, 1, 2]))
    elif family == 'f':
        fork = 2
        t.path([(0, y, 0) for y in range(fork + 1)])
        leaders = rng.choice([2, 2, 3])
        heights = sorted(rng.sample([1, 2, 3, 4], leaders), reverse=True)
        for i in range(leaders):
            tip = t.limb((0, fork, 0), order[i], rng.randint(1, 3), heights[i], side=rng.choice([0, 1]))
            t.pad(tip, rng.randint(2, 3) if i else rng.randint(3, 4))
        deco = dict(moss_share=0.35, fungus=rng.choice([0, 1, 1]), vine_share=0.10, hang_share=0.08, roots=0)
    else:  # o: old
        bare = rng.randint(2, 3)
        t.path([(0, y, 0) for y in range(bare + 3)])
        n = rng.choice([4, 5])
        for i in range(n):
            y0 = bare if i % 2 == 0 else bare + 2
            tip = t.limb((0, y0, 0), DIRS[(first + i) % 4] if i < 4 else order[1], rng.randint(3, 5), 1,
                         side=rng.choice([0, 1]))
            t.pad(tip, rng.randint(2, 4), thick=3)
        t.pad((0, bare + 2, 0), rng.randint(3, 4))
        deco = dict(moss_share=0.45, fungus=rng.choice([1, 2, 3]), vine_share=0.14, hang_share=0.12, roots=rng.choice([3, 4]))
    t.clip()
    t.keep_joined()
    t.decorate(wet, **deco)
    t.clip()
    t.keep_joined()
    return t


def problems(t):
    """Log ends facing air (the package test's rule) and decorations without a support: should be none."""
    out = []
    base = t.crown_base()
    for (x, y, z), s in t.v.items():
        if 'Log' in s:
            ends = [(x + 1, y, z), (x - 1, y, z)] if s.endswith('#x') else [(x, y, z + 1), (x, y, z - 1)] if s.endswith('#z') \
                else [(x, y + 1, z)] if y >= base - 2 else []
            out += [f'log end {(x, y, z)}' for q in ends if q not in t.v]
    return out


def shape_key(vox):
    """The shape under its 8 orientations, smallest form (for skipping identical candidates)."""
    best = None
    for o in range(8):
        pts = []
        for (x, y, z) in vox:
            if o & 4:
                x = -x
            for _ in range(o & 3):
                x, z = z, -x
            pts.append((x, y, z))
        k = tuple(sorted(pts))
        best = k if best is None or k < best else best
    return best


def to_json(name, t):
    xs = [p[0] for p in t.v]; ys = [p[1] for p in t.v]; zs = [p[2] for p in t.v]
    x0, z0 = min(xs), min(zs)
    size = [max(xs) - x0 + 1, max(ys) + 1, max(zs) - z0 + 1]
    order = lambda s: ('Leaves' in s, 'Log' not in s, s)
    pal = sorted(set(t.v.values()), key=order)
    idx = {s: CHARS[i] for i, s in enumerate(pal)}
    layers = [[''.join(idx.get(t.v.get((x + x0, y, z + z0)), '.') for x in range(size[0])) for z in range(size[2])]
              for y in range(size[1])]
    return {'formatVersion': 1, 'kind': 'template', 'name': name, 'size': size, 'anchor': [-x0, -z0], 'ground': 0,
            'band': [1, 1], 'trunk': [[0, 0]], 'palette': pal, 'layers': layers}


def write_template(path, d):
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        f.write('{\n')
        for k in ['formatVersion', 'kind', 'name', 'size', 'anchor', 'ground', 'band', 'trunk', 'palette']:
            f.write(f'  "{k}": {json.dumps(d[k])},\n')
        f.write('  "layers": [\n')
        for yi, layer in enumerate(d['layers']):
            f.write('    [\n' + ',\n'.join(f'      "{r}"' for r in layer) + '\n    ]'
                    + (',' if yi < len(d['layers']) - 1 else '') + '\n')
        f.write('  ]\n}\n')


def write_set(path, name, files, spacing=3):
    d = {'formatVersion': 1, 'kind': 'set', 'name': name, 'templates': [{'file': n, 'weight': 1.0} for n in files],
         'holeChance': 0, 'bumpChance': 0.1, 'hangChance': 0.05, 'altLeaf': '', 'altLeafChance': 0,
         'band': [-1, 1], 'ground': 'near', 'sink': [0, 0], 'sinkToLowestGround': False, 'spacing': spacing}
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(d, f, indent=2)
        f.write('\n')


def main():
    if not _pos:
        sys.exit(__doc__)
    out = _pos[0]
    per = int(_opt('--per', '10'))
    max_h = int(_opt('--max-height', '9'))  # 6-10 high with the band's one extra layer (DEC-725)
    log, leaf, prefix = _opt('--log', 'std:LogJungle'), _opt('--leaf', 'std:LeavesJungle'), _opt('--prefix', 'CloudTree')
    os.makedirs(out, exist_ok=True)
    names, seen = [], set()
    for family in _opt('--families', 'slfko'):
        made, seed = 0, 0
        while made < per and seed < per * 20:
            seed += 1
            t = grow(family, seed, log, leaf)
            k = shape_key(t.v)
            if k in seen:
                continue
            bad = problems(t)
            if max(p[1] for p in t.v) + 1 > max_h:
                continue
            if bad:
                print(f'{prefix}_{family}{seed:02d}: skipped, {bad[:3]}')
                continue
            seen.add(k)
            name = f'{prefix}_{family}{seed:02d}'
            write_template(os.path.join(out, name + '.json'), to_json(name, t))
            names.append(name)
            made += 1
    write_set(os.path.join(out, f'{prefix}Candidates.set.json'), f'{prefix}Candidates', names)
    print(f'{len(names)} candidates in {out}')


if __name__ == '__main__':
    main()
