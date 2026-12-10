"""Iceberg template candidates (V6b S3a2): Earth-like and Minecraft-like icebergs for the frozen oceans as plant templates
(spec §11.5), grown from a seed as noise-eroded ellipse stacks. Needs only the standard library.

A berg is built around its anchor column in three parts, measured from the water line (template layer `ground` is the
first air layer above the sea surface, the layers below it sit in the water):

- under water: a stack of tilted ellipses whose radius widens from the water line to a bulge about a quarter down and
  then tapers to the keel; the ellipse centre drifts layer by layer, so the keel sits off the anchor;
- the water line (layer `ground`): a low shelf, a little smaller than the ellipse below it;
- above water: one or two peaks, each a cross-section that shrinks with height (exponent q: about 1 is a cone, 3 and more
  is steep faced with a flat top) and leans, so one face overhangs.

Shapes (mode letter, then the name word):
- p pinnacle: one tall, narrow peak that leans;
- t twin: two peaks with a saddle between (Earth's dry-dock bergs);
- w wedge: one peak pushed to the shelf's edge, a cliff on one side and a slope on the other;
- b block: a tabular berg, flat topped with steep sides;
- d dome: a rounded berg.
Sizes (the second letter): g growler (5-7 across), s small, m medium, l large (at most 20 under water), x extra
large (24 under water, too deep for the plain Frozen Ocean's floor at about 25; for the Deep Frozen Ocean). The
above-water part is about 40-50 % of the height (UP_SCALE), tabular bergs about a quarter (BLOCK_UP_SCALE).

Every surface is eroded by a seeded 3D value noise. Then the shape is cleaned up: only the biggest face-joined piece is
kept, enclosed water pockets are filled, stubs (a block above water joined by one side face only) are removed, and the
extent stays within 8 columns of the anchor and 40 layers.

Voxels: std:PackedIce for the body; std:BlueIce for one or two slanted veins through the berg and for the lower part
of the keel (with noise); std:Snow on every block above the water line whose top is open to the sky (growlers stay bare
ice). Growlers and small bergs get one vein only.

Candidates are deduplicated over the 8 orientations (Jaccard distance of the block sets, aligned on the anchor) and
spread per size class (farthest-first by that distance). Names carry the mode, the size and the seed:
Iceberg_PinnacleM17 is mode p, size m, seed 17, so a name always gives the same template.

Usage: python Docs/Tools/iceberg_candidates.py <out dir> [--count g:3,s:4,m:5,l:4,x:2] [--tries 40] [--modes p,t,w,b,d]
       [--seeds PinnacleM17,TwinL3 ...] [--snow 1] [--veins 1]
--count is per size class; --tries is the number of seeds per mode and size. --seeds writes exactly these candidates.
Writes <out dir>/<Size>/<Name>.json, one candidate set per size (IcebergCandidates<Size>.set.json) and prints a table
(size, above / under water, the above-water share, blocks)."""
import sys, os, json, math, random

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
OUT = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))][0]
COUNT = {k: int(v) for k, v in (p.split(':') for p in _opt('--count', 'g:3,s:4,m:5,l:4,x:2').split(','))}
TRIES = int(_opt('--tries', '40'))
MODES = _opt('--modes', 'p,t,w,b,d').split(',')
SEEDS = [s for s in _opt('--seeds', '').split(',') if s]
SNOW, VEINS = _opt('--snow', '1') == '1', _opt('--veins', '1') == '1'

DIGITS = '0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ'
EXTENT, MAX_HEIGHT = 8, 40
PACKED, BLUE, SNOWV = 'std:PackedIce', 'std:BlueIce', 'std:Snow'
MODE_NAMES = {'p': 'Pinnacle', 't': 'Twin', 'w': 'Wedge', 'b': 'Block', 'd': 'Dome'}
SIZE_NAMES = {'g': 'Growler', 's': 'Small', 'm': 'Medium', 'l': 'Large', 'x': 'Huge'}
# Per size: waterline radius, above-water height, under-water depth (ranges).
SIZES = {
    'g': dict(r=(1.6, 2.6), up=(1, 3), down=(3, 6)),
    's': dict(r=(2.8, 3.8), up=(3, 5), down=(7, 11)),
    'm': dict(r=(4.0, 5.2), up=(5, 8), down=(12, 17)),
    'l': dict(r=(5.2, 6.6), up=(7, 10), down=(17, 22)),
    'x': dict(r=(6.0, 7.0), up=(10, 13), down=(25, 27)),
}
# The drawn above-water height is scaled after the draws (so a seed keeps its shape), then capped by the 40 layers.
UP_SCALE = {'g': 1.5, 's': 1.6, 'm': 1.6, 'l': 1.6, 'x': 1.25}
BLOCK_UP_SCALE = 1.2  # tabular bergs stay low and wide
HUGE_DOWN = 24  # extra large keels are cut to this depth to leave room above water


# --- noise ----------------------------------------------------------------------------------------------------------
def _hash(seed, x, y, z):
    h = (seed * 0x9E3779B1 + x * 0x85EBCA77 + y * 0xC2B2AE3D + z * 0x27D4EB2F) & 0xFFFFFFFF
    h ^= h >> 15
    h = (h * 0x2C1B3C6D) & 0xFFFFFFFF
    h ^= h >> 12
    h = (h * 0x297A2D39) & 0xFFFFFFFF
    h ^= h >> 15
    return h / 0xFFFFFFFF * 2 - 1


def noise(seed, x, y, z, scale):
    """Smooth 3D value noise in -1..1 with cells of `scale` voxels."""
    fx, fy, fz = x / scale, y / scale, z / scale
    ix, iy, iz = math.floor(fx), math.floor(fy), math.floor(fz)
    tx, ty, tz = fx - ix, fy - iy, fz - iz
    s = lambda t: t * t * (3 - 2 * t)
    tx, ty, tz = s(tx), s(ty), s(tz)
    lerp = lambda a, b, t: a + (b - a) * t
    c = [[[_hash(seed, ix + i, iy + j, iz + k) for k in (0, 1)] for j in (0, 1)] for i in (0, 1)]
    x00 = lerp(c[0][0][0], c[1][0][0], tx); x10 = lerp(c[0][1][0], c[1][1][0], tx)
    x01 = lerp(c[0][0][1], c[1][0][1], tx); x11 = lerp(c[0][1][1], c[1][1][1], tx)
    return lerp(lerp(x00, x10, ty), lerp(x01, x11, ty), tz)


def fbm(seed, x, y, z):
    return 0.65 * noise(seed, x, y, z, 3.5) + 0.35 * noise(seed + 101, x, y, z, 1.7)


# --- shape ----------------------------------------------------------------------------------------------------------
def ellipse(dx, dz, rx, rz, angle):
    ca, sa = math.cos(angle), math.sin(angle)
    u, v = dx * ca + dz * sa, -dx * sa + dz * ca
    return math.sqrt((u / rx) ** 2 + (v / rz) ** 2)


def grow(mode, size, seed):
    """The blocks of one candidate as {(x, y, z): voxel}, x and z relative to the anchor, y relative to the water line
    (0 = the first layer above the sea surface)."""
    rng = random.Random(seed * 7919 + ord(mode) * 131 + ord(size))
    sz = SIZES[size]
    r = rng.uniform(*sz['r'])
    up = rng.randint(*sz['up'])
    down = rng.randint(*sz['down'])
    if size == 'l':  # large bergs fit the plain Frozen Ocean's floor (about 25 down)
        down = min(down, 20)
    if mode == 'b':  # tabular: lower and wider above water
        up = max(1, round(up * 0.8))
    if mode == 'p':
        up = min(sz['up'][1] + 2, up + 2)
    if size == 'x':
        down = min(down, HUGE_DOWN)
    k = BLOCK_UP_SCALE if mode == 'b' else UP_SCALE[size]
    up = min(round(up * k), MAX_HEIGHT - down)
    elong = rng.uniform(1.0, 1.45)
    angle = rng.uniform(0, math.pi)
    rx, rz = r * elong ** 0.5, r / elong ** 0.5
    bulge = rng.uniform(1.12, 1.3)
    bulge_at = rng.uniform(0.15, 0.35)
    keel = rng.uniform(0.25, 0.45)
    drift = (rng.uniform(-0.09, 0.09), rng.uniform(-0.09, 0.09))
    amp = rng.uniform(0.16, 0.26)
    nseed = rng.randrange(1 << 30)
    blocks = {}
    R = EXTENT

    def inside_under(x, y, z):
        t = -y / down  # 0 at the water line, 1 at the keel
        if t <= bulge_at:
            f = 1 + (bulge - 1) * math.sin(t / bulge_at * math.pi / 2)
        else:
            u = (t - bulge_at) / (1 - bulge_at)
            f = bulge - (bulge - keel) * u ** 1.6
        cx, cz = drift[0] * -y, drift[1] * -y
        d = ellipse(x - cx, z - cz, rx * f, rz * f, angle + 0.02 * y)
        return d < 1 + amp * fbm(nseed, x, y, z)

    for y in range(-down, 0):
        for x in range(-R, R + 1):
            for z in range(-R, R + 1):
                if inside_under(x, y, z):
                    blocks[(x, y, z)] = PACKED

    # Above water: parts, each a cross-section over the layers 0..h-1 (see above_inside).
    parts = []
    base = rng.uniform(0.82, 0.98)  # the above-water foot against the water-line ellipse: a narrow ledge or none
    a = rng.uniform(0, 2 * math.pi)
    if mode == 'p':  # a cliff-walled foot and a leaning spire on it
        foot = max(1, round(up * rng.uniform(0.25, 0.45)))
        parts.append(('cap', 0, 0, foot, base, rng.uniform(6, 9), 0, a))
        off = r * rng.uniform(0.1, 0.35)
        parts.append(('cap', off * math.cos(a), off * math.sin(a), up, rng.uniform(0.38, 0.52) * (1.3 if size == 's' else 1.0), rng.uniform(3.0, 4.5),
                      rng.uniform(0.15, 0.3) if size in 'lx' else rng.uniform(0.1, 0.22), a + rng.uniform(-0.8, 0.8)))
    elif mode == 't':  # two spires on a low foot, a saddle between
        foot = max(1, round(up * rng.uniform(0.2, 0.35)))
        parts.append(('cap', 0, 0, foot, base, rng.uniform(6, 9), 0, a))
        sep = r * rng.uniform(0.42, 0.6)
        h2 = max(foot + 2, round(up * rng.uniform(0.55, 0.8)))
        for h, s in ((up, 1), (h2, -1)):
            parts.append(('cap', s * sep * math.cos(a), s * sep * math.sin(a), h, rng.uniform(0.38, 0.5),
                          rng.uniform(3.0, 4.5), rng.uniform(0.0, 0.15), a + (0 if s > 0 else math.pi) + rng.uniform(-0.6, 0.6)))
    elif mode == 'w':  # a sloping top: a cliff on the high side, a ramp down to the water on the other
        parts.append(('wedge', 0, 0, up, base, rng.uniform(0.35, 0.55), rng.uniform(0.05, 0.15), a))
    elif mode == 'b':  # tabular: flat top, steep walls
        parts.append(('cap', 0, 0, up, base, rng.uniform(5, 8), rng.uniform(0.0, 0.1), a))
    else:  # dome, sometimes with a lower knob on one side
        parts.append(('cap', 0, 0, up, base * rng.uniform(0.85, 1.0), rng.uniform(3.0, 4.0), rng.uniform(0.0, 0.1), a))
        if size in 'ml' and rng.random() < 0.5:
            b = a + rng.uniform(2, 4)
            parts.append(('cap', 0.5 * r * math.cos(b), 0.5 * r * math.sin(b), max(2, up // 2), 0.45, 2.0, 0.0, b))

    def above_inside(x, y, z):
        n = 0.14 * noise(nseed + 3, x, y * 0.35, z, 2.2) + 0.08 * noise(nseed + 5, x, y, z, 1.3)  # vertical flutes
        for kind, cx, cz, h, rad, q, lean, la in parts:
            if y >= h + 1:
                continue
            ls = 1.0 if size == 'g' else k  # a taller spire leans less per layer, the same in total
            px, pz = cx + math.cos(la) * lean * y / ls, cz + math.sin(la) * lean * y / ls
            if kind == 'cap':
                if y >= h:
                    continue
                f = (1 - (y / h) ** q) ** 0.8
                ex, ez = rx * rad * f + 0.01, rz * rad * f + 0.01
                if size in 'smlx':  # spire tops stay at least 2 x 1, never a stick of single blocks
                    ex, ez = max(ex, 0.9), max(ez, 0.9)
                if ellipse(x - px, z - pz, ex, ez, angle) < 1 + n:
                    return True
            else:  # wedge: the local top rises along the direction la
                d = ellipse(x - px, z - pz, rx * rad * (1 - 0.12 * y / h), rz * rad * (1 - 0.12 * y / h), angle)
                if d >= 1 + n:
                    continue
                s = ((x * math.cos(la) + z * math.sin(la)) / (r * rad) + 1) / 2
                qq = 1 - (1 - q) / k  # the extra height goes into the cliff, not the ramp
                top = h * (qq + (1 - qq) * min(1.0, max(0.0, s)) ** 0.8) + 0.6 * noise(nseed + 9, x, 0, z, 3.0)
                if y < top:
                    return True
        return False

    for y in range(0, up + 1):
        for x in range(-R, R + 1):
            for z in range(-R, R + 1):
                if above_inside(x, y, z):
                    blocks[(x, y, z)] = PACKED
    if not any((x, 0, z) in blocks for x in range(-R, R + 1) for z in range(-R, R + 1)):
        return None
    blocks = clean(blocks)
    if not blocks or not any(y == 0 for _, y, _ in blocks):
        return None
    paint(blocks, rng, nseed, down, size)
    return blocks


NB = ((1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1))


def clean(blocks):
    blocks = {p: v for p, v in blocks.items() if abs(p[0]) <= EXTENT and abs(p[2]) <= EXTENT}
    for _ in range(3):  # stubs above water: a block held by one side face only, nothing below or above it
        drop = [p for p in blocks if p[1] > 0
                and sum((p[0] + d[0], p[1] + d[1], p[2] + d[2]) in blocks for d in NB) <= 1
                and (p[0], p[1] - 1, p[2]) not in blocks]
        for p in drop:
            del blocks[p]
    # thin spires: a column top of more than two blocks with no side neighbours reads as a stick; keep two
    tops = {}
    for (x, y, z) in blocks:
        if y > tops.get((x, z), -99):
            tops[(x, z)] = y
    lone = lambda x, y, z: not any((x + dx, y, z + dz) in blocks for dx, dz in ((1, 0), (-1, 0), (0, 1), (0, -1)))
    for (x, z), y in tops.items():
        run = 0
        while y - run > 0 and (x, y - run, z) in blocks and lone(x, y - run, z):
            run += 1
        for k in range(max(0, run - 2)):
            del blocks[(x, y - k, z)]
    # the biggest face-joined piece
    seen, best = set(), set()
    for p in blocks:
        if p in seen:
            continue
        piece, stack = {p}, [p]
        seen.add(p)
        while stack:
            c = stack.pop()
            for d in NB:
                q = (c[0] + d[0], c[1] + d[1], c[2] + d[2])
                if q in blocks and q not in seen:
                    seen.add(q); piece.add(q); stack.append(q)
        if len(piece) > len(best):
            best = piece
    blocks = {p: blocks[p] for p in best}
    if not blocks:
        return blocks
    # fill enclosed pockets
    xs = [p[0] for p in blocks]; ys = [p[1] for p in blocks]; zs = [p[2] for p in blocks]
    lo, hi = (min(xs) - 1, min(ys) - 1, min(zs) - 1), (max(xs) + 1, max(ys) + 1, max(zs) + 1)
    outside, stack = {lo}, [lo]
    while stack:
        c = stack.pop()
        for d in NB:
            q = (c[0] + d[0], c[1] + d[1], c[2] + d[2])
            if all(lo[i] <= q[i] <= hi[i] for i in range(3)) and q not in blocks and q not in outside:
                outside.add(q); stack.append(q)
    for x in range(lo[0], hi[0] + 1):
        for y in range(lo[1], hi[1] + 1):
            for z in range(lo[2], hi[2] + 1):
                if (x, y, z) not in blocks and (x, y, z) not in outside:
                    blocks[(x, y, z)] = PACKED
    return blocks


def paint(blocks, rng, nseed, down, size='m'):
    if VEINS:
        veins = rng.choice((1, 1, 2))
        for _ in range(1 if size in 'gs' else veins):
            # a slanted plane through a point near the anchor; blocks close to it turn blue
            a = rng.uniform(0, math.pi)
            tilt = rng.uniform(0.15, 0.5)
            ox = rng.uniform(-2, 2)
            nx, nz = math.cos(a), math.sin(a)
            width = rng.uniform(0.4, 0.55)
            for (x, y, z) in blocks:
                d = (x * nx + z * nz) - ox - tilt * y
                if abs(d + 0.35 * noise(nseed + 7, x, y, z, 3.0)) < width:
                    blocks[(x, y, z)] = BLUE
    for (x, y, z) in blocks:  # the lower keel
        if y < -down * 0.55 and noise(nseed + 13, x, y, z, 2.5) + (-y / down - 0.55) * 1.5 > 0.25:
            blocks[(x, y, z)] = BLUE
    if SNOW and size != 'g':
        tops = {}
        for (x, y, z) in blocks:
            if y >= 0 and y > tops.get((x, z), -99):
                tops[(x, z)] = y
        for (x, z), y in tops.items():
            if y >= 1 or (y == 0 and _shelf_snow(blocks, x, z)):
                blocks[(x, y, z)] = SNOWV


def _shelf_snow(blocks, x, z):
    """A shelf block gets snow when it lies against a higher part (snow drifts against the peak), not on the rim."""
    return any((x + dx, 1, z + dz) in blocks for dx, dz in ((1, 0), (-1, 0), (0, 1), (0, -1)))


# --- orientations and likeness --------------------------------------------------------------------------------------
def orient(cells, o):
    out = set()
    for (x, y, z) in cells:
        if o & 4:
            x = -x
        for _ in range(o & 3):
            x, z = z, -x
        out.add((x, y, z))
    return out


def distance(a, b):
    """The smallest Jaccard distance between a and b turned and mirrored."""
    best = 1.0
    sa = set(a)
    for o in range(8):
        sb = orient(b, o)
        inter = len(sa & sb)
        best = min(best, 1 - inter / len(sa | sb))
    return best


# --- output ---------------------------------------------------------------------------------------------------------
def template(name, blocks):
    xs = [p[0] for p in blocks]; ys = [p[1] for p in blocks]; zs = [p[2] for p in blocks]
    x0, x1, y0, y1, z0, z1 = min(xs), max(xs), min(ys), max(ys), min(zs), max(zs)
    palette = [v for v in (PACKED, BLUE, SNOWV) if v in blocks.values()]
    layers = []
    for y in range(y0, y1 + 1):
        layer = []
        for z in range(z0, z1 + 1):
            layer.append(''.join(DIGITS[palette.index(blocks[(x, y, z)])] if (x, y, z) in blocks else '.'
                                 for x in range(x0, x1 + 1)))
        layers.append(layer)
    return {'formatVersion': 1, 'kind': 'template', 'name': name, 'size': [x1 - x0 + 1, y1 - y0 + 1, z1 - z0 + 1],
            'anchor': [-x0, -z0], 'ground': -y0, 'trunk': [], 'palette': palette, 'layers': layers}


def write(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(data, f, indent=2)
        f.write('\n')


def candidate_set(name, files):
    return {'formatVersion': 1, 'kind': 'set', 'name': name,
            'templates': [{'file': f, 'weight': 1.0} for f in files],
            'holeChance': 0, 'bumpChance': 0, 'hangChance': 0, 'altLeaf': '', 'altLeafChance': 0,
            'band': [0, 0], 'ground': 'water', 'sink': [0, 0], 'sinkToLowestGround': False, 'spacing': 5}


def stats(blocks):
    up = max(p[1] for p in blocks) + 1
    down = -min(p[1] for p in blocks)
    xs = [p[0] for p in blocks]; zs = [p[2] for p in blocks]
    return up, down, max(xs) - min(xs) + 1, max(zs) - min(zs) + 1


def name_of(mode, size, seed):
    return 'Iceberg_%s%s%d' % (MODE_NAMES[mode], size.upper(), seed)


def parse(name):
    rest = name[len('Iceberg_'):] if name.startswith('Iceberg_') else name
    for m, w in MODE_NAMES.items():
        if rest.startswith(w):
            rest = rest[len(w):]
            return m, rest[0].lower(), int(rest[1:])
    raise SystemExit('unknown candidate name ' + name)


def main():
    picked = {}  # size -> [(name, blocks)]
    if SEEDS:
        for n in SEEDS:
            m, s, seed = parse(n)
            b = grow(m, s, seed)
            if b is None:
                raise SystemExit(n + ' grows nothing')
            picked.setdefault(s, []).append((name_of(m, s, seed), b))
    else:
        for s in SIZES:
            if COUNT.get(s, 0) <= 0:
                continue
            pool = []
            for m in MODES:
                if s == 'g' and m in 'tw':  # growlers are too small for two peaks or a wedge
                    continue
                for seed in range(1, TRIES + 1):
                    b = grow(m, s, seed)
                    if b is None:
                        continue
                    if all(distance(b, o) > 0.25 for _, o in pool):
                        pool.append((name_of(m, s, seed), b))
            # farthest-first spread, one per mode first
            chosen = []
            for m in MODES:
                first = next(((n, b) for n, b in pool if parse(n)[0] == m), None)
                if first and len(chosen) < COUNT[s]:
                    chosen.append(first)
            while len(chosen) < COUNT[s] and len(chosen) < len(pool):
                best = max((c for c in pool if c not in chosen),
                           key=lambda c: min(distance(c[1], o) for _, o in chosen))
                chosen.append(best)
            picked[s] = chosen
            print('%s: %d distinct shapes, %d picked' % (SIZE_NAMES[s], len(pool), len(chosen)))
    print('%-24s %8s %6s %6s %6s %7s' % ('name', 'across', 'above', 'under', 'share', 'blocks'))
    for s, items in picked.items():
        folder = SIZE_NAMES[s]
        for n, b in items:
            write(os.path.join(OUT, folder, n + '.json'), template(n, b))
            up, down, ax, az = stats(b)
            print('%-24s %3dx%-4d %6d %6d %5.0f%% %7d' % (n, ax, az, up, down, 100 * up / (up + down), len(b)))
        write(os.path.join(OUT, folder, 'IcebergCandidates%s.set.json' % folder),
              candidate_set('IcebergCandidates' + folder, [n for n, _ in items]))


if __name__ == '__main__':
    main()
