"""Palm template candidates (V6v S5 islands): coconut palms for atoll islets and warm island beaches, as plant templates
(spec §11.5), grown from a seed. Needs only the standard library; seeded and deterministic.

Usage: python Docs/Tools/palm_candidates.py <out dir> [--per 4] [--log std:LogPalm] [--leaves std:LeavesPalm]
       [--prefix Palm] [--styles shd] [--families lcu]

A coconut palm is a 1 x 1 trunk without branches that leans or curves, with a crown of long drooping fronds on top.
Names are <prefix>_<style><family><seed>.

Trunk families (the second letter):
- l lean:    8-10 high, two or three steps spread over the lower trunk: a steady lean;
- c curve:   9-11 high, three or four steps packed at the foot, then upright: leans out from the base and curves up
             (the beach palm);
- u upright: 10-11 high, none or one step near the foot: a tall, nearly straight palm.

Crown styles (the first letter; the shape directions offered in the first review round):
- s stair:  fronds run out flat for 1-2 and then droop one layer per 1-2 blocks, each drop joined by faces (a leaf
            under the last one), so a frond reads as a smooth arc;
- h hook:   fronds run out flat for 3-4 and their tips hang straight down 1-2 (the stylised block palm);
- d tuft:   a 3 x 3 leaf cap with a raised centre and five or six short fronds that droop from its rim (chunkier).

A lean step is two upright logs side by side in one layer (the trunk moves one column there), never logs touching
only at an edge or corner, so the trunk stays joined by faces. Steps lie at layer 2 or higher (layer 1 is the band)
and at least three layers under the lowest leaf: every upright log from two under the crown up has a log or leaf on
top, so no log top faces air. Diagonal fronds step x and z in turn. Nothing lies more than 8 columns from the anchor;
a frond that would is cut short. Identical shapes over the 8 orientations are skipped. Writes
<prefix>_<style><family><seed>.json and <prefix>Candidates.set.json."""
import json
import math
import os
import random
import sys

CHARS = '0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ'
AXES = [(1, 0), (0, 1), (-1, 0), (0, -1)]
DIRS8 = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)]
MAX_EXTENT = 8

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
_pos = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))]


class Palm:
    def __init__(self, log, leaves):
        self.v, self.log, self.leaves = {}, log, leaves

    def leaf(self, x, y, z):
        if max(abs(x), abs(z)) > MAX_EXTENT:
            return False
        if (x, y, z) not in self.v:
            self.v[(x, y, z)] = self.leaves
        return True


def frond_cells(d, length, rng):
    """Columns of a frond along one of 8 directions, from next to the crown centre; diagonal fronds step x and z in
    turn. Returns [(dx, dz, distance)]."""
    dx, dz = d
    if dx and dz:
        first_x = rng.random() < 0.5
        x = z = 0
        cells = []
        for k in range(length):
            if (k % 2 == 0) == first_x:
                x += dx
            else:
                z += dz
            cells.append((x, z, math.hypot(x, z)))
        return cells
    return [(dx * i, dz * i, float(i)) for i in range(1, length + 1)]


def droop_profile(style, dist, flat, rate):
    """Layers under the crown layer at a distance along a stair frond."""
    if dist <= flat:
        return 0
    return int(math.ceil((dist - flat) / rate))


def crown(p, rng, style, cx, top, cz, max_drop):
    """The frond crown round the top log (cx, top, cz), hanging at most max_drop layers under the crown layer.
    Returns the lowest leaf layer."""
    cy = top + 1
    p.leaf(cx, cy, cz)  # covers the top log
    if style == 'd':
        ring = [(1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, 1), (-1, -1), (1, -1)]
        missing = rng.sample(ring[4:], rng.randint(0, 2))
        for (x, z) in ring:
            if (x, z) not in missing:
                p.leaf(cx + x, cy, cz + z)
        p.leaf(cx, cy + 1, cz)
        if rng.random() < 0.5:
            ax, az = rng.choice(AXES)
            p.leaf(cx + ax, cy + 1, cz + az)
    elif rng.random() < 0.5:
        p.leaf(cx, cy + 1, cz)  # a young spear frond
    n = {'s': rng.randint(5, 7), 'h': rng.randint(5, 7), 'd': rng.randint(5, 6)}[style]
    # Keep at least one axis and one diagonal frond, never all eight, so no turn maps the crown onto itself.
    dirs = rng.sample(DIRS8, n)
    lowest = cy
    for d in dirs:
        diag = d[0] and d[1]
        if style == 's':
            length = rng.randint(4, 5) + (2 if diag else 0)
            flat, rate = rng.uniform(1.0, 2.2), rng.uniform(1.0, 1.7)
        elif style == 'h':
            length = rng.randint(3, 4) + (2 if diag else 0)
        else:
            length = rng.randint(3, 4) + (2 if diag else 0)
            flat, rate = 1.5, rng.uniform(0.9, 1.3)
        cells = frond_cells(d, length, rng)
        h = 0
        last = None
        for (x, z, dist) in cells:
            if style == 'h':
                want = 0
            else:
                want = droop_profile(style, dist, flat, rate)
            want = min(want, max_drop)
            px, pz = cx + x, cz + z
            if max(abs(px), abs(pz)) > MAX_EXTENT:
                break
            if want > h:
                for k in range(h, want + 1):  # a drop joined by faces: the leaves straight under each other
                    p.leaf(px, cy - k, pz)
                h = want
            else:
                p.leaf(px, cy - h, pz)
            last = (px, pz)
            lowest = min(lowest, cy - h)
        if style == 'h' and last:
            hang = min(rng.randint(1, 2), max_drop)
            for k in range(1, hang + 1):
                p.leaf(last[0], cy - k, last[1])
            lowest = min(lowest, cy - hang)
    return lowest


def plan_steps(family, rng, height):
    """Layers where the trunk moves one column, by family; the last lies at most at height - 5, so the crown can hang
    two layers and every log top near it stays covered."""
    top = height - 5
    room = list(range(2, top + 1))
    if family == 'u':
        return sorted(rng.sample(room[:2], rng.randint(0, 1)))
    if family == 'c':
        steps, y, gap = [], 2, 1
        count = rng.randint(3, 4)
        while len(steps) < count and y <= top:
            steps.append(y)
            y += gap
            gap += rng.randint(0, 1)
        return steps
    count = min(len(room), rng.randint(2, 3))
    return sorted({2 + round((top - 2) * i / max(1, count - 1)) for i in range(count)})


def grow(style, family, seed, log, leaves):
    rng = random.Random(ord(style) * 10007 + ord(family) * 101 + seed)
    height = {'l': rng.randint(8, 10), 'c': rng.randint(9, 11), 'u': rng.randint(10, 11)}[family]
    steps = plan_steps(family, rng, height)
    # Every upright log from two under the lowest leaf up needs a log or leaf on top, so the crown may hang only as
    # low as the last step allows (a step leaves the old column's top open).
    max_drop = min(3, height - 3 - steps[-1]) if steps else 3
    lean = rng.choice(AXES)
    side = (lean[1], -lean[0]) if rng.random() < 0.5 else (-lean[1], lean[0])
    diagonal = family != 'u' and rng.random() < 0.4
    p = Palm(log, leaves)
    x = z = 0
    for y in range(height):
        p.v[(x, y, z)] = log
        if y in steps:
            d = side if diagonal and steps.index(y) % 2 == 1 else lean
            x, z = x + d[0], z + d[1]
            p.v[(x, y, z)] = log
    crown(p, rng, style, x, height - 1, z, max_drop)
    return p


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
            pts.append((x, y, z, 'Leaves' in s))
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
         'holeChance': 0, 'bumpChance': 0, 'hangChance': 0.05, 'altLeaf': '', 'altLeafChance': 0,
         'band': [-1, 1], 'ground': 'near', 'sink': [0, 0], 'sinkToLowestGround': False, 'spacing': 2}
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(d, f, indent=2)
        f.write('\n')


def main():
    if not _pos:
        sys.exit(__doc__)
    out = _pos[0]
    per = int(_opt('--per', '4'))
    log, leaves, prefix = _opt('--log', 'std:LogPalm'), _opt('--leaves', 'std:LeavesPalm'), _opt('--prefix', 'Palm')
    styles, families = _opt('--styles', 'shd'), _opt('--families', 'lcu')
    os.makedirs(out, exist_ok=True)
    names, seen = [], set()
    for style in styles:
        for family in families:
            made, seed = 0, 0
            while made < per and seed < per * 20:
                seed += 1
                t = grow(style, family, seed, log, leaves)
                k = shape_key(t.v)
                if k in seen:
                    continue
                seen.add(k)
                name = f'{prefix}_{style}{family}{seed:02d}'
                write_template(os.path.join(out, name + '.json'), to_json(name, t))
                names.append(name)
                made += 1
    write_set(os.path.join(out, f'{prefix}Candidates.set.json'), f'{prefix}Candidates', names)
    print(f'{len(names)} candidates in {out}')


if __name__ == '__main__':
    main()
