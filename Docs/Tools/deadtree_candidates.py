"""DeadTree template candidates (V6v S4b dead fringe): dead lodgepole pine snags round geothermal spring fields, as
plant templates (spec §11.5), grown from a seed. Needs only the standard library; seeded and deterministic.

Usage: python Docs/Tools/deadtree_candidates.py <out dir> [--per 8] [--log std:LogBleached] [--prefix DeadTree]

A dead lodgepole is a slender, straight, bare pole (1 x 1) with a broken top and a few short branch stubs left in its
upper half; the lower trunk has pruned itself clean. Families (the letter after the prefix, then the seed):
- p pole:   a bare pole 5-8 high, no stubs (the set's band makes it 4-9);
- s stub:   one stub of 1-2 in the upper half;
- d two:    two stubs on different sides and at different heights;
- r roots:  two or three exposed roots lying on the ground round the foot (eroded sinter ground), 0-1 stub;
- k snapped: a stump 4-5 high, its broken top lying on the ground beside it (3-5 long, pointing away);
- y fork:   a pole whose top splits: an arm of 2 under the top and one or two upright logs on its end.

Voxels: one wood (`--log`), upright logs without suffix, lying stubs, roots and the fallen top with #x/#z. A stub
sits at least at layer 2, so layer 1 stays bare trunk and can be the band (the set grows or shrinks the pole). No
two stubs share a layer or a side, so no shape is symmetric under a turn. The template has no leaves, so the end-grain
test does not apply: broken tops and stub ends show the log's grey rings, as fallen logs show their ends. Identical
shapes over the 8 orientations are skipped. Writes <prefix>_<family><seed>.json and <prefix>Candidates.set.json."""
import json
import os
import random
import sys

CHARS = '0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ'
DIRS = [(1, 0), (0, 1), (-1, 0), (0, -1)]

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
_pos = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))]


class Snag:
    def __init__(self, log):
        self.v, self.log = {}, log

    def pole(self, h, x=0, z=0, y0=0):
        for y in range(y0, y0 + h):
            self.v[(x, y, z)] = self.log

    def lying(self, x, y, z, d, length):
        """A straight lying log from next to (x, y, z) along d; returns its far end."""
        ax = 'x' if d[0] else 'z'
        for i in range(1, length + 1):
            self.v[(x + d[0] * i, y, z + d[1] * i)] = f'{self.log}#{ax}'
        return x + d[0] * length, y, z + d[1] * length


def stubs(t, rng, h, count, lo_frac=0.45):
    """`count` stubs on different sides and layers in the upper part of a pole of height h (below its top)."""
    lo = max(2, int(h * lo_frac))
    layers = list(range(lo, h - 1))
    rng.shuffle(layers)
    sides = DIRS[:]
    rng.shuffle(sides)
    used = []
    for layer in layers:
        if len(used) == count:
            break
        if any(abs(layer - u) < 2 for u in used):
            continue
        d = sides[len(used)]
        length = 2 if layer >= 3 and rng.random() < 0.35 else 1
        t.lying(0, layer, 0, d, length)
        used.append(layer)
    return used


def grow(family, seed, log):
    rng = random.Random(f'{family}{seed}')
    t = Snag(log)
    if family == 'p':
        t.pole(rng.randint(5, 8))
    elif family == 's':
        h = rng.randint(5, 8)
        t.pole(h)
        stubs(t, rng, h, 1)
    elif family == 'd':
        h = rng.randint(6, 8)
        t.pole(h)
        stubs(t, rng, h, 2, 0.3)
    elif family == 'r':
        h = rng.randint(5, 8)
        t.pole(h)
        sides = DIRS[:]
        rng.shuffle(sides)
        for d in sides[:rng.choice([2, 2, 3])]:
            t.lying(0, 0, 0, d, rng.choice([1, 1, 2]))
        if rng.random() < 0.6:
            stubs(t, rng, h, 1)
    elif family == 'k':
        h = rng.randint(4, 5)
        t.pole(h)
        d = rng.choice(DIRS)
        side = (d[1], -d[0]) if rng.random() < 0.5 else (-d[1], d[0])
        off = rng.choice([1, 2])  # the top fell a little beside the stump, not in line with it
        sx, sz = side[0] * off, side[1] * off
        length = rng.randint(3, 5)
        start = rng.choice([1, 2])  # gap between stump and the near end
        ax = 'x' if d[0] else 'z'
        for i in range(start, start + length):
            t.v[(sx + d[0] * i, 0, sz + d[1] * i)] = f'{log}#{ax}'
        if rng.random() < 0.5:
            stubs(t, rng, h, 1, 0.5)
    elif family == 'y':
        h = rng.randint(6, 8)
        t.pole(h)
        d = rng.choice(DIRS)
        layer = h - rng.choice([2, 3])
        ex, ey, ez = t.lying(0, layer, 0, d, 2)  # a gap of one, or the top reads as a 1 x 2 twin stem
        t.pole(rng.choice([1, 2]), ex, ez, ey + 1)
        if rng.random() < 0.5:
            stubs(t, rng, layer, 1, 0.5)
    return t


def shape_key(vox):
    """The shape under its 8 orientations, smallest form (for skipping identical candidates)."""
    best = None
    for o in range(8):
        pts = []
        for (x, y, z), s in vox.items():
            if o & 4:
                x = -x
            for _ in range(o & 3):
                x, z = z, -x
            pts.append((x, y, z, s.endswith('#x') or s.endswith('#z')))
        k = tuple(sorted(pts))
        best = k if best is None or k < best else best
    return best


def to_json(name, t):
    xs = [p[0] for p in t.v]; ys = [p[1] for p in t.v]; zs = [p[2] for p in t.v]
    x0, z0 = min(xs), min(zs)
    size = [max(xs) - x0 + 1, max(ys) + 1, max(zs) - z0 + 1]
    pal = sorted(set(t.v.values()))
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


def write_set(path, name, files):
    d = {'formatVersion': 1, 'kind': 'set', 'name': name, 'templates': [{'file': n, 'weight': 1.0} for n in files],
         'holeChance': 0, 'bumpChance': 0, 'hangChance': 0, 'altLeaf': '', 'altLeafChance': 0,
         'band': [-1, 1], 'ground': 'near', 'sink': [0, 1], 'sinkToLowestGround': False, 'spacing': 2}
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(d, f, indent=2)
        f.write('\n')


def main():
    if not _pos:
        sys.exit(__doc__)
    out = _pos[0]
    per = int(_opt('--per', '8'))
    log, prefix = _opt('--log', 'std:LogBleached'), _opt('--prefix', 'DeadTree')
    os.makedirs(out, exist_ok=True)
    names, seen = [], set()
    for family in 'psdrky':
        made, seed = 0, 0
        while made < per and seed < per * 20:
            seed += 1
            t = grow(family, seed, log)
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
