"""Pine template candidates (V6b S4a, DEC-715): Scots pines for the mountain forest as plant templates (spec §11.5,
§11.6), grown from a seed. Needs only the standard library; seeded and deterministic.

Usage: python Docs/Tools/pine_candidates.py <out dir> [--per 12] [--log std:LogPine] [--upper <voxel>]
       [--leaf std:LeavesSpruce] [--prefix Pine]

A Scots pine is a tall, bare, straight trunk with its crown in the top third: a few flat needle clumps on short
straight branches, set at different heights and to different sides, under a rounded or flat top clump. Young pines
are narrower and more conical. Families (the letter after the prefix, then the seed):
- y young: 11-14 high, crown in the top ~45 %, two or three tiers of small clumps, a rounded tip;
- m mature: 15-20 high, crown in the top third, two or three side clumps and a top clump;
- t tall: 20-26 high, crown in the top ~30 %, three or four side clumps on longer branches;
- f flat: 17-23 high, crown in the top ~25 %, a wide flat top (an old umbrella pine) leaning to one side, one or two
  side clumps.

Voxels: one wood per tree (DEC-751): trunk and branches are `--log`, clumps `--leaf`. `--upper` (default: `--log`)
recolours the trunk from 0.6 x the crown base up and the branches, for two-tone trials (the owner turned two-tone
down). The lowest side branch reaches two further than its clump's radius and the leaves near the trunk are cleared,
so two bare limb logs show under the crown. Branches are straight lying logs (#x/#z) whose outer end sits inside a clump, so no log end faces air; the
trunk top is covered by the top clump. Only the face-joined piece holding the trunk is kept, so nothing floats. Every
template marks layer 1 as its band (the set grows or shrinks the bare trunk). Identical shapes over the 8 orientations
are skipped. Writes <prefix>_<family><seed>.json and <prefix>Candidates.set.json."""
import json
import os
import random
import sys

CHARS = '0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ'
DIRS = [(1, 0), (0, 1), (-1, 0), (0, -1)]
MAX_EXTENT = 8

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
_pos = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))]


class Tree:
    def __init__(self, log, upper, leaf):
        self.v, self.log, self.upper, self.leaf = {}, log, upper, leaf

    def put_log(self, p, voxel):
        self.v[p] = voxel  # logs win over leaves

    def put_leaf(self, p):
        if p not in self.v:
            self.v[p] = self.leaf

    def disc(self, cx, y, cz, rx, rz, rng, ragged):
        """A rounded ellipse of leaves; `ragged` is the chance an outer rim cell is left out."""
        rx, rz = max(rx, 0), max(rz, 0)
        for dx in range(-rx, rx + 1):
            for dz in range(-rz, rz + 1):
                fx = dx / (rx + 0.5) if rx else (0 if dx == 0 else 9)
                fz = dz / (rz + 0.5) if rz else (0 if dz == 0 else 9)
                d = fx * fx + fz * fz
                if d > 1.0:
                    continue
                if d > 0.55 and rng.random() < ragged:
                    continue
                self.put_leaf((cx + dx, y, cz + dz))

    def clump(self, cx, y, cz, r, rng, ragged=0.25, under=True, cap=True):
        """A flat needle clump around (cx, y, cz): a thin underside, the full disc, a smaller disc on top."""
        e = rng.choice([0, 0, 1])  # one axis a little longer
        rx, rz = (r + e, r) if rng.random() < 0.5 else (r, r + e)
        if under and r >= 2:
            self.disc(cx, y - 1, cz, rx - 1, rz - 1, rng, ragged)
        self.disc(cx, y, cz, rx, rz, rng, ragged)
        self.disc(cx, y + 1, cz, rx - 1, rz - 1, rng, ragged * 0.6)
        if cap and r >= 3:
            self.disc(cx, y + 2, cz, rx - 2, rz - 2, rng, ragged * 0.5)

    def branch(self, y, d, length):
        """A straight lying log from the trunk; returns its tip."""
        ax = 'x' if d[0] else 'z'
        for i in range(1, length + 1):
            self.put_log((d[0] * i, y, d[1] * i), f'{self.upper}#{ax}')
        return d[0] * length, y, d[1] * length

    def clear_near_trunk(self, d, y0, y1, reach):
        """Leaves in layers y0..y1 within `reach` of the trunk along d go, so the limb shows bare."""
        for p in [p for p, s in self.v.items() if s == self.leaf and y0 <= p[1] <= y1]:
            along = p[0] * d[0] + p[2] * d[1]
            if 0 <= along <= reach and abs(p[0] * d[1] + p[2] * d[0]) <= reach:
                del self.v[p]

    def trunk(self, top, colour_from):
        for y in range(top + 1):
            self.put_log((0, y, 0), self.upper if y >= colour_from else self.log)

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

    def cap_log_ends(self):
        """Any lying log end or high upright log top that still faces air gets a leaf (hole noise aside)."""
        leaves = [p for p, s in self.v.items() if s == self.leaf]
        base = min(p[1] for p in leaves) if leaves else 99
        for (x, y, z), s in list(self.v.items()):
            if s.endswith('#x'):
                ends = [(x + 1, y, z), (x - 1, y, z)]
            elif s.endswith('#z'):
                ends = [(x, y, z + 1), (x, y, z - 1)]
            elif 'Log' in s and y >= base - 2:
                ends = [(x, y + 1, z)]
            else:
                ends = []
            for q in ends:
                self.put_leaf(q)

    def clip(self):
        self.v = {p: s for p, s in self.v.items() if abs(p[0]) <= MAX_EXTENT and abs(p[2]) <= MAX_EXTENT and p[1] >= 0}


def spread_dirs(rng, n):
    """n side directions, never two on one side in a row, starting anywhere."""
    start = rng.randrange(4)
    order = [DIRS[(start + k * rng.choice([1, 2, 3])) % 4] for k in range(n)]
    for k in range(1, n):
        if order[k] == order[k - 1]:
            order[k] = DIRS[(DIRS.index(order[k]) + 1) % 4]
    return order


def grow(family, seed, log, upper, leaf):
    rng = random.Random(f'{family}{seed}')
    t = Tree(log, upper, leaf)
    if family == 'y':
        h = rng.randint(11, 14)
        base = h - max(4, round(h * rng.uniform(0.40, 0.48)))
        top = h - 2
        t.trunk(top, base - 2)
        tiers = rng.choice([2, 3])
        ys = sorted({base + round(i * (top - 1 - base) / max(tiers - 1, 1)) for i in range(tiers)})
        dirs = spread_dirs(rng, len(ys))
        for i, y in enumerate(ys):
            r = 2 if i < len(ys) - 1 else 1
            off = dirs[i] if rng.random() < 0.6 else (0, 0)
            cx, cz = off[0] * (1 if r == 2 else 0), off[1] * (1 if r == 2 else 0)
            if (cx, cz) != (0, 0):
                t.branch(y, off, 1)
            t.clump(cx, y, cz, r, rng, ragged=0.2, under=False, cap=False)
        t.put_leaf((0, top + 1, 0))
        t.disc(0, top, 0, 1, 1, rng, 0.0)
        t.put_leaf((0, top + 2, 0)) if rng.random() < 0.5 else None
    else:
        if family == 'm':
            h, share, sides, blen, rtop = rng.randint(15, 20), rng.uniform(0.30, 0.36), rng.choice([2, 3, 3]), (1, 2), (2, 3)
        elif family == 't':
            h, share, sides, blen, rtop = rng.randint(20, 26), rng.uniform(0.27, 0.33), rng.choice([3, 4]), (2, 3), (3, 3)
        else:  # f
            h, share, sides, blen, rtop = rng.randint(17, 23), rng.uniform(0.22, 0.28), rng.choice([1, 2]), (2, 3), (3, 4)
        crown = max(5, round(h * share))
        base = h - crown
        top = h - 3 if family != 'f' else h - 2
        t.trunk(top, round(0.6 * base))
        # side clumps between the crown base and two below the top clump, spread out in height
        span = max(top - 2 - base, 1)
        ys = sorted(base + round((i + rng.uniform(0.0, 0.6)) * span / sides) for i in range(sides))
        for i in range(1, sides):  # at least two layers of air between clumps on the same height band
            ys[i] = max(ys[i], ys[i - 1] + 3)
        ys = [min(y, top - 2) for y in ys]
        dirs = spread_dirs(rng, sides)
        for i, y in enumerate(ys):
            length = rng.randint(*blen)
            r = 2 if rng.random() < 0.7 else (3 if length >= 2 else 2)
            if i == 0:
                length = r + 2  # the lowest branch reaches furthest and shows two bare limb logs
            tip = t.branch(y, dirs[i], length)
            t.clump(tip[0], tip[1], tip[2], r, rng, under=rng.random() < 0.3, cap=False)
            if i == 0:
                t.clear_near_trunk(dirs[i], y - 1, y + 1, 2)
        # the top clump: rounded (m, t) or wide and flat (f), shifted off the trunk to one side
        lean = rng.choice(DIRS)
        r = rng.randint(*rtop)
        if family == 'f':
            t.branch(top - 1, lean, 2)
            cx, cz = lean[0] * 2, lean[1] * 2
            t.clump(cx, top, cz, r, rng, ragged=0.3, cap=False)
            t.disc(cx, top + 1, cz, r - 1, r - 1, rng, 0.2)
        else:
            sx = lean[0] if rng.random() < 0.6 else 0
            sz = lean[1] if sx == 0 and rng.random() < 0.6 else 0
            t.clump(sx, top, sz, r, rng)
            t.disc(sx, top + 2, sz, 1, 1, rng, 0.0)
    t.clip()
    t.keep_joined()
    t.cap_log_ends()
    t.clip()
    t.keep_joined()
    return t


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
    pal = sorted(set(t.v.values()), key=lambda s: ('Leaves' in s, s))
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
         'holeChance': 0.1, 'bumpChance': 0.05, 'hangChance': 0, 'altLeaf': '', 'altLeafChance': 0,
         'band': [-1, 2], 'ground': 'near', 'sink': [0, 0], 'sinkToLowestGround': False, 'spacing': spacing}
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(d, f, indent=2)
        f.write('\n')


def main():
    if not _pos:
        sys.exit(__doc__)
    out = _pos[0]
    per = int(_opt('--per', '12'))
    log = _opt('--log', 'std:LogPine')
    upper = _opt('--upper', log)
    leaf, prefix = _opt('--leaf', 'std:LeavesSpruce'), _opt('--prefix', 'Pine')
    os.makedirs(out, exist_ok=True)
    names, seen = [], set()
    for family in 'ymtf':
        made, seed = 0, 0
        while made < per and seed < per * 20:
            seed += 1
            t = grow(family, seed, log, upper, leaf)
            k = shape_key(t.v)
            if k in seen:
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
