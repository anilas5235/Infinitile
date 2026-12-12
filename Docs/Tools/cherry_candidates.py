"""Cherry template candidates (V6b S4e, DEC-722): blossom trees for the Cherry Grove as plant templates (spec §11.5,
§11.6), grown from a seed after Minecraft's cherry tree (a short trunk, one to three branches that step out and up,
and wide blossom blobs with leaves hanging under their rims). Needs only the standard library; seeded and
deterministic.

Usage: python Docs/Tools/cherry_candidates.py <out dir> [--per 10] [--log std:LogCherry] [--leaf std:LeavesCherry]
       [--prefix Cherry]

Families (the letter after the prefix, then the seed):
- c classic: Minecraft's rules: trunk 7-8, one to three branches (the second opposite the first, the third the trunk
  itself going on to a top blob), each branch one or two logs straight out, then a random staircase out and up to its
  end 2-5 out and 0-1 under the top; a blob on every branch end;
- w wide: trunk 6-8, two or three branches in different directions (opposite or square to each other), 3-5 out, the
  ends at different heights, so the crown is broad, low and lopsided;
- s small: trunk 4-6, one short branch or none, one or two smaller blobs (young cherries, rare);
- l leaning: the trunk itself steps over to one side above 2-3 straight logs and carries the main blob there, with one
  short branch back the other way under a smaller blob.

Blobs follow Minecraft's cherry foliage: five layers from two under to two over the attachment (the cell above the
branch end): radius r-1, r, r, r-1, r-2 from the bottom, square rows with the corners cut and some cells near the
corners left out, the wide bottom row's rim a little holed; under the two bottom rows single leaves hang, now and then
two long. Radius r is 3 (blobs 7 wide) for big trees, 2 for small ones. Relief (on by default, `--plain` turns it off): the
near-corner holes at Minecraft's 0.5, the top row one cell out along the branch and the second row one cell sideways,
so the blobs read as blossom clouds rather than stepped pink boxes and two-blob trees are not mirror images. Relief
draws from a second rng, so the trunks and branches are the same with or without it.

Voxels: one wood per tree (DEC-751 rule): trunk and branches are `--log` (`#x`/`#z` for lying logs, upright logs
plain), blossoms `--leaf`. Lying logs always end in another log or in leaves; any upright log top that faces air gets
a leaf. Only the face-joined piece holding the trunk foot is kept, so nothing floats. Every template marks layer 1 as
its band (the set grows or shrinks the bare trunk). Identical shapes over the 8 orientations are skipped. Writes
<prefix>_<family><seed>.json and <prefix>Candidates.set.json."""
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
    def __init__(self, log, leaf, relief=None):
        """`relief` seeds the second rng of the blob relief (see `blob`); None draws plain Minecraft blobs."""
        self.v, self.log, self.leaf = {}, log, leaf
        self.relief = random.Random(relief) if relief is not None else None
        self.blobs = 0

    def put_log(self, p, axis=None):
        self.v[p] = f'{self.log}#{axis}' if axis else self.log  # logs win over leaves

    def put_leaf(self, p):
        if p not in self.v:
            self.v[p] = self.leaf

    def trunk(self, top):
        for y in range(top + 1):
            self.put_log((0, y, 0))

    def branch(self, start, d, out, rise, straight, rng):
        """Minecraft's cherry branch: `straight` lying logs out from `start` along d, then a random staircase to the
        end `out` along d and `rise` up from the start: each step goes up with the share of height still to climb.
        Returns the last log."""
        x, y, z = start
        ax = 'x' if d[0] else 'z'
        ex, ey, ez = start[0] + d[0] * out, start[1] + rise, start[2] + d[1] * out
        for _ in range(straight):
            x, z = x + d[0], z + d[1]
            self.put_log((x, y, z), ax)
        while (x, y, z) != (ex, ey, ez):
            left = abs(ex - x) + abs(ez - z) + abs(ey - y)
            up = rng.random() < abs(ey - y) / left
            if up:
                y += 1
                self.put_log((x, y, z))
            else:
                x, z = x + d[0], z + d[1]
                self.put_log((x, y, z), ax)
        # a lying log whose next step went up becomes the upright elbow, so its outer end shows no grain
        return x, y, z

    def fix_elbows(self):
        """A lying log with an upright log above it and no log beyond it along its axis is an elbow: make it upright."""
        for (x, y, z), s in list(self.v.items()):
            for ax, d in (('#x', (1, 0)), ('#z', (0, 1))):
                if not s.endswith(ax):
                    continue
                for sg in (1, -1):
                    beyond = self.v.get((x + d[0] * sg, y, z + d[1] * sg), '')
                    back = self.v.get((x - d[0] * sg, y, z - d[1] * sg), '')
                    above = self.v.get((x, y + 1, z), '')
                    if 'Log' in back and 'Log' not in beyond and above == self.log:
                        self.v[(x, y, z)] = self.log

    def row(self, cx, y, cz, r, rng, wide_bottom=False, hang=0.0, ext=0.0, corner=0.25):
        """One row of Minecraft's cherry foliage; with relief, the near-corner cells the main rng kept are dropped one in
        three from the second rng (Minecraft's corner-hole chance 0.5 from the 0.25 here), with the hangs under them.
        The main rng runs as without relief, so trunks and branches stay the same."""
        before = set(self.v)
        self._row(cx, y, cz, r, rng, wide_bottom, hang, ext, corner)
        if self.relief is None or r < 1:
            return
        for dx in range(-r, r + 1):
            for dz in range(-r, r + 1):
                a, b = abs(dx), abs(dz)
                near = (a + b > 2 * r - 2 and not (a == r and b == r)) if r > 2 else (a == r and b == r)
                p = (cx + dx, y, cz + dz)
                if near and p in self.v and p not in before and self.relief.random() < 1 / 3:
                    del self.v[p]
                    for k in (1, 2):
                        q = (p[0], y - k, p[2])
                        if q in self.v and q not in before:
                            del self.v[q]
                        else:
                            break

    def _row(self, cx, y, cz, r, rng, wide_bottom=False, hang=0.0, ext=0.0, corner=0.25):
        """One square row of Minecraft's cherry foliage around (cx, cz); leaves hang under its rim."""
        if r < 0:
            return
        placed = []
        for dx in range(-r, r + 1):
            for dz in range(-r, r + 1):
                ax_, az_ = abs(dx), abs(dz)
                if wide_bottom and (ax_ == r or az_ == r) and rng.random() < 0.25:
                    continue
                if r > 2:
                    if (ax_ == r and az_ == r) or (ax_ + az_ > 2 * r - 2 and rng.random() < corner):
                        continue
                elif ax_ == r and az_ == r and r > 0 and rng.random() < corner:
                    continue
                p = (cx + dx, y, cz + dz)
                self.put_leaf(p)
                placed.append((dx, dz, p))
        if hang <= 0:
            return
        for dx, dz, (px, py, pz) in placed:
            if max(abs(dx), abs(dz)) < r - (1 if r > 2 else 0):
                continue  # only under the rim
            if rng.random() < hang and (px, py - 1, pz) not in self.v:
                self.put_leaf((px, py - 1, pz))
                if rng.random() < ext and (px, py - 2, pz) not in self.v:
                    self.put_leaf((px, py - 2, pz))

    def blob(self, at, r, rng, hang=1 / 6, ext=1 / 3, flat=False):
        """Minecraft's cherry foliage at the attachment `at` (the cell above a branch end)."""
        cx, y, cz = at
        sx, sz, px, pz = 0, 0, 0, 0
        if self.relief is not None:
            # the top row one cell out along the branch, the second row one cell sideways (alternating per blob):
            # the dome leans with the branch and two-blob trees lose their mirror look
            sx, sz = (cx > 0) - (cx < 0), (cz > 0) - (cz < 0)
            if abs(cx) >= abs(cz):
                sz = 0
            else:
                sx = 0
            sg = 1 if self.blobs % 2 == 0 else -1
            self.blobs += 1
            px, pz = (0, sg) if sz == 0 and sx != 0 else (sg, 0)
        if not flat:
            self.row(cx + sx, y + 2, cz + sz, r - 2, rng)
        self.row(cx + px, y + 1, cz + pz, r - 1, rng)
        self.row(cx, y, cz, r, rng)
        self.row(cx, y - 1, cz, r, rng, wide_bottom=True, hang=hang, ext=ext)
        self.row(cx, y - 2, cz, r - 1, rng, hang=hang, ext=ext)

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
        """Any lying log end or upright log top (from two under the crown base) that faces air gets a leaf."""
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


def grow(family, seed, log, leaf, relief=True):
    rng = random.Random(f'cherry{family}{seed}')
    t = Tree(log, leaf, f'relief{family}{seed:02d}' if relief else None)
    d0 = rng.choice(DIRS)
    if family == 'c':
        h = rng.randint(7, 8)  # Minecraft: base 7, +0..1
        k = rng.choice([1, 2, 3])
        i = max(0, h - 1 - rng.randint(3, 4))
        j = max(0, h - 1 - rng.randint(3, 4))
        if j >= i:
            j += 1
        top = h - 1 if k == 3 else (max(i, j) if k == 2 else i)
        t.trunk(top)
        if k == 3:
            t.blob((0, h, 0), 3, rng)
        dirs = [d0, (-d0[0], -d0[1])]
        for n, start in enumerate([i, j][:min(k, 2)]):
            end = h - 1 - rng.randint(0, 1)
            straight = 2 if start < top else 1
            out = rng.randint(2, 4) + (1 if start < top else 0)
            last = t.branch((0, start, 0), dirs[n], out, max(end - start, 0), straight, rng)
            t.blob((last[0], last[1] + 1, last[2]), 3, rng)
    elif family == 'w':
        h = rng.randint(6, 8)
        k = rng.choice([2, 3, 3])
        square = rng.random() < 0.5
        d1 = (d0[1], -d0[0]) if square else (-d0[0], -d0[1])
        d2 = (-d1[0], -d1[1]) if square else (d0[1], -d0[0])
        starts = sorted(rng.sample(range(max(2, h - 5), h - 1), k)) if h - 1 - max(2, h - 5) >= k else [h - 4, h - 3, h - 2][:k]
        top = max(starts)
        t.trunk(top)
        for n, (d, start) in enumerate(zip([d0, d1, d2], starts)):
            out = rng.randint(3, 5) if n < 2 else rng.randint(2, 3)
            end = h - 1 - rng.randint(0, 2)
            r = 3 if n < 2 else 2
            last = t.branch((0, start, 0), d, out, max(end - start, 0), 1, rng)
            t.blob((last[0], last[1] + 1, last[2]), r, rng, flat=(n == 2))
    elif family == 's':
        h = rng.randint(4, 6)
        if rng.random() < 0.4:
            t.trunk(h - 1)
            t.blob((0, h, 0), rng.choice([2, 3]), rng, hang=0.1)
        else:
            start = h - 3
            top = h - 1
            t.trunk(top)
            t.blob((0, h, 0), 2, rng, hang=0.1)
            last = t.branch((0, start, 0), d0, rng.randint(2, 3), rng.randint(1, 2), 1, rng)
            t.blob((last[0], last[1] + 1, last[2]), 2, rng, hang=0.1)
    else:  # l leaning
        h = rng.randint(7, 9)
        base = rng.randint(2, 3)
        t.trunk(base)
        last = t.branch((0, base, 0), d0, rng.randint(3, 4), h - 1 - base, 0, rng)
        t.blob((last[0], last[1] + 1, last[2]), 3, rng)
        back = (-d0[0], -d0[1]) if rng.random() < 0.6 else (d0[1], -d0[0])
        # the short branch back leaves the leaning stem one or two above the straight trunk
        stem = sorted(p for p, s in t.v.items() if 'Log' in s and p[1] in (base + 1, base + 2))
        start = stem[0] if stem else (0, base, 0)
        last2 = t.branch(start, back, rng.randint(2, 3),
                         rng.randint(1, 2), 1, rng)
        t.blob((last2[0], last2[1] + 1, last2[2]), 2, rng)
    t.fix_elbows()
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
         'holeChance': 0.2, 'bumpChance': 0.1, 'hangChance': 0.05, 'altLeaf': '', 'altLeafChance': 0,
         'band': [-1, 1], 'ground': 'near', 'sink': [0, 0], 'sinkToLowestGround': False, 'spacing': spacing}
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(d, f, indent=2)
        f.write('\n')


def main():
    if not _pos:
        sys.exit(__doc__)
    out = _pos[0]
    per = int(_opt('--per', '10'))
    log, leaf = _opt('--log', 'std:LogCherry'), _opt('--leaf', 'std:LeavesCherry')
    prefix = _opt('--prefix', 'Cherry')
    os.makedirs(out, exist_ok=True)
    names, seen = [], set()
    for family in 'cwsl':
        made, seed = 0, 0
        while made < per and seed < per * 20:
            seed += 1
            t = grow(family, seed, log, leaf, '--plain' not in _args)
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
