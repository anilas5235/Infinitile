"""Sea boulder template candidates: rocks for the ocean floors as plant templates (spec §11.5), grown from a seed as
noise-eroded ellipsoids. A set of its own, not the land Boulder sets; one base stone that each ocean swaps
(TemplateSwaps). Needs only the standard library.

Grid: layer 0 is the sunk layer. The set sinks every boulder by one (sink [1, 1], as the land boulders), so layer 0
sits in the floor: the stamp writes it only where the floor dips (a template never replaces terrain), and layer 1 is
the first layer standing on the floor. Layer 0 always covers the footprint of layer 1, so a boulder on a step or a
dip still rests on stone. "Visible" sizes below count the layers from 1 up.

Shapes (mode letter, then the name word):
- r round: one ellipsoid, a little elongated, sitting low (its widest layer at or near the floor), lightly eroded;
- i lump: an irregular rock, a main ellipsoid plus 1-3 smaller lobes pushed out to the sides and up, more erosion;
- f slab: a wide, low rock whose top is cut by a tilted plane, so one side stands as a steep face and the other
  runs down to the floor (a tilted bedrock slab, no stepped pyramid);
- t tilt: a gentler slab for the medium and large classes, falling one layer every 2-3 columns from a face of 2 or
  more layers;
- h heap: 3-5 small stones in a cluster, each 2-3 across, standing on the floor side by side (small class).
Size classes (the second letter, visible width across x/z and visible height):
- p pebble: 2-3 wide, 1-2 high (round only: heaps of 1-high single blocks read as noise);
- s small: 3-5 wide and at least 3 across the narrow side, 2-3 high;
- m medium: 5-7 wide, at least 4 across, 2-4 high;   l large: 7-9 wide, at least 5 across, 3-6 high.
Refused in every class but the pebbles (the visible part, layers 1 up): towers (height / narrower width 0.8 or more,
0.9 for large), terraces (3 or more high and 48 % or more of the column-to-neighbour steps exactly one layer: the
stepped dome), boxes (side silhouette 90 % or more filled with under 30 % one-layer steps).

Cleanup, so nothing floats and nothing reads as an error:
- only blocks face-joined to the floor layers (0 and 1) through other blocks are kept;
- a column has no air between its lowest and highest block, and starts at most one layer above the floor
  (a ledge over a one-block undercut at most);
- one smoothing pass first: air with 4 or more face neighbours is filled, blocks with 2 or fewer are dropped;
- one-block spikes (a block above layer 1 with a single face neighbour) are removed, repeatedly;
- slots (a column 2 or more below two of its side neighbours, a vertical groove) are raised to one below the lower
  neighbour, except at footprint corners, where the drop reads as rounding;
- on the top layer of a rock 3 or more high, pieces of 1-2 blocks and blocks with one neighbour (nubs) are removed;
- FIXES holds the review's few hand edits by name, so a name always rebuilds the reviewed shape;
- a shape that fills its visible bounding box (80 % or more; a pebble: all of it) reads as a placed box and is refused;
- the extent stays within 8 columns of the anchor and 40 layers (every class is far inside).

Candidates are deduplicated over the 8 orientations (Jaccard distance of the block sets, aligned on their bounding
box) and spread per size class, smallest class first, never within --min-distance of a smaller class's pick: the modes
take turns, each turn taking that mode's candidate farthest from the picks so far, never one closer than
--min-distance, so no two picks read as copies. Names carry the mode, the size and the seed: SeaBoulder_LumpM17 is mode i, size m, seed 17, so a name always gives the same template.

Usage: python Docs/Tools/sea_boulder_candidates.py <out dir> [--count p:6,s:8,m:8,l:8] [--tries 60]
       [--modes r,i,f,t,h] [--seeds LumpM17,RoundL3 ...] [--stone std:Stone] [--min-distance 0.2]
       [--sheet-copies <dir>]
--count is per size class, --tries the seeds per mode and size. --seeds writes exactly these candidates. Writes
<out dir>/<Size>/<Name>.json, one candidate set per size (SeaBoulderCandidates<Size>.set.json) and prints a table
(visible width, visible height, blocks, looks under the 8 orientations). --sheet-copies also writes each template with
"ground": 1 into <dir>/<Size>/, for template_sheet.py only: the sheet then draws the sunk layer under the sand, where
the set's sink puts it in the world."""
import sys, os, json, math, random

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
OUT = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))][0]
COUNT = {k: int(v) for k, v in (p.split(':') for p in _opt('--count', 'p:6,s:8,m:8,l:8').split(','))}
TRIES = int(_opt('--tries', '60'))
MODES = _opt('--modes', 'r,i,f,t,h').split(',')
SEEDS = [s for s in _opt('--seeds', '').split(',') if s]
STONE = _opt('--stone', 'std:Stone')
MIN_DIST = float(_opt('--min-distance', '0.2'))
SHEET = _opt('--sheet-copies', '')

EXTENT, MAX_HEIGHT = 8, 40
MODE_NAMES = {'r': 'Round', 'i': 'Lump', 'f': 'Slab', 'h': 'Heap', 't': 'Tilt'}
SIZE_NAMES = {'p': 'Pebble', 's': 'Small', 'm': 'Medium', 'l': 'Large'}
# Per size: visible width range (across), visible height range, and the modes it takes.
SIZES = {
    'p': dict(w=(2, 3), minw=2, h=(1, 2), modes='r'),
    's': dict(w=(3, 5), minw=3, h=(2, 3), modes='rifh'),
    'm': dict(w=(5, 7), minw=4, h=(2, 4), modes='rift'),
    'l': dict(w=(7, 9), minw=5, h=(3, 6), modes='rift'),
}
FACES = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)]
# Hand fixes from the review, applied after the cleanup, so a name still rebuilds the reviewed shape:
# name -> blocks to add (x, y, z relative to the anchor column, y the grid layer).
FIXES = {
    'SeaBoulder_SlabL18': [(2, 3, 4), (4, 3, 2)],          # two rim grooves on a diagonal edge, raised by one
}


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
    s = lambda t: t * t * (3 - 2 * t)
    tx, ty, tz = s(fx - ix), s(fy - iy), s(fz - iz)
    lerp = lambda a, b, t: a + (b - a) * t
    c = [[[_hash(seed, ix + i, iy + j, iz + k) for k in (0, 1)] for j in (0, 1)] for i in (0, 1)]
    x00 = lerp(c[0][0][0], c[1][0][0], tx); x10 = lerp(c[0][1][0], c[1][1][0], tx)
    x01 = lerp(c[0][0][1], c[1][0][1], tx); x11 = lerp(c[0][1][1], c[1][1][1], tx)
    return lerp(lerp(x00, x10, ty), lerp(x01, x11, ty), tz)


def fbm(seed, x, y, z):
    return 0.65 * noise(seed, x, y, z, 2.6) + 0.35 * noise(seed + 101, x, y, z, 1.3)


# --- shape ----------------------------------------------------------------------------------------------------------
class Lobe:
    """An ellipsoid turned about y: centre (cx, cy, cz), radii (rx, ry, rz), angle."""

    def __init__(self, cx, cy, cz, rx, ry, rz, angle):
        self.c, self.r, self.ca, self.sa = (cx, cy, cz), (rx, ry, rz), math.cos(angle), math.sin(angle)

    def d(self, x, y, z):
        dx, dy, dz = x - self.c[0], y - self.c[1], z - self.c[2]
        u, v = dx * self.ca + dz * self.sa, -dx * self.sa + dz * self.ca
        return math.sqrt((u / self.r[0]) ** 2 + (dy / self.r[1]) ** 2 + (v / self.r[2]) ** 2)


def grow(mode, size, seed):
    """The blocks of one candidate as a set of (x, y, z): x and z relative to the anchor column, y the grid layer
    (0 = the sunk layer, 1 = the first layer on the floor). None when the shape misses its size class."""
    rng = random.Random(seed * 7919 + ord(mode) * 131 + ord(size) * 17 + 5)
    sz = SIZES[size]
    w = rng.uniform(sz['w'][0] - 0.2, sz['w'][1] + 0.4)          # target width across the long axis
    h = rng.uniform(sz['h'][0], sz['h'][1] + 0.6)                # target visible height
    elong = rng.uniform(1.0, 1.5)
    angle = rng.uniform(0, math.pi)
    ox, oz = rng.choice((0.0, 0.5)), rng.choice((0.0, 0.5))      # odd or even widths
    nseed = rng.randrange(1 << 30)
    lobes, amp, cut = [], 0.0, None
    rx, rz = w / 2, w / 2 / elong
    if mode == 'r':
        # The widest layer at the floor or one above: a rock half sunk into the sand, not a ball on it.
        cy = rng.uniform(0.3, 1.1)
        lobes.append(Lobe(ox, cy, oz, rx, h + 1 - cy + rng.uniform(0.0, 0.4), rz, angle))
        amp = rng.uniform(0.08, 0.16)
    elif mode == 'i':
        cy = 1 + rng.uniform(-0.3, 0.5)
        main = Lobe(ox, cy, oz, rx * 0.85, (h + 1 - cy) * 0.9, rz * 0.9, angle)
        lobes.append(main)
        for _ in range(rng.randint(1, 3)):
            a = rng.uniform(0, 2 * math.pi)
            off = rng.uniform(0.35, 0.6) * w / 2
            lr = rng.uniform(0.4, 0.65) * w / 2
            lobes.append(Lobe(ox + off * math.cos(a), cy + rng.uniform(-0.3, 0.7) * (h - 1), oz + off * math.sin(a),
                              lr, rng.uniform(0.5, 0.85) * (h + 1 - cy), lr * rng.uniform(0.7, 1.0), rng.uniform(0, math.pi)))
        amp = rng.uniform(0.1, 0.2)
    elif mode == 'f':
        cy = 1 + rng.uniform(-0.2, 0.4)
        lobes.append(Lobe(ox, cy, oz, rx, (h + 1.6) * rng.uniform(1.2, 1.6), rz * rng.uniform(1.0, 1.25), angle))
        tilt = rng.uniform(0, 2 * math.pi)
        slope = h / (w * rng.uniform(0.55, 0.85))               # the top falls this much per block across
        top = 1 + h * rng.uniform(0.55, 0.75)
        cut = (math.cos(tilt), math.sin(tilt), slope, top)
        amp = rng.uniform(0.08, 0.16)
    elif mode == 't':
        # A gentle tilted slab: one layer every 2-3 columns, the high side a face of 2 or more layers.
        cy = 1 + rng.uniform(-0.2, 0.3)
        lobes.append(Lobe(ox, cy, oz, rx, (h + 1.6) * rng.uniform(1.3, 1.7), rz * rng.uniform(1.05, 1.3), angle))
        tilt = rng.uniform(0, 2 * math.pi)
        slope = rng.uniform(0.33, 0.5)
        top = 1 + h - slope * w * rng.uniform(0.25, 0.4)       # the top at the high rim lands near h
        cut = (math.cos(tilt), math.sin(tilt), slope, top)
        amp = rng.uniform(0.06, 0.12)
    else:  # heap
        n = rng.randint(2, 3) if size == 'p' else rng.randint(3, 5)
        a0 = rng.uniform(0, 2 * math.pi)
        for k in range(n):
            a = a0 + k * 2 * math.pi / n + rng.uniform(-0.5, 0.5)
            off = 0 if k == 0 else rng.uniform(0.25, 0.5) * w
            lr = rng.uniform(0.75, 1.1) if size == 'p' else rng.uniform(1.2, 1.6) if k == 0 else rng.uniform(0.8, 1.3)
            lh = min(lr * rng.uniform(0.7, 1.2), h) if k else max(1.2, min(lr * 1.7, h + 0.1))
            lobes.append(Lobe(ox + off * math.cos(a), 0.9, oz + off * math.sin(a), lr, lh, lr * rng.uniform(0.8, 1.2),
                              rng.uniform(0, math.pi)))
        amp = rng.uniform(0.0, 0.08)

    R = EXTENT
    blocks = set()
    for y in range(0, min(MAX_HEIGHT, 9)):
        for x in range(-R, R + 1):
            for z in range(-R, R + 1):
                px, py, pz = x, y + 0.5, z
                if cut and py > cut[3] - cut[2] * (px * cut[0] + pz * cut[1]) + 0.12 * noise(nseed + 7, x, y, z, 2.2):
                    continue
                d = min(l.d(px, py, pz) for l in lobes)
                if d < 1 + amp * fbm(nseed, x, y, z):
                    blocks.add((x, y, z))
    blocks = tidy(smooth(blocks))
    if not blocks: return None
    blocks = tidy(trim_top(fill_slots(blocks)))
    if not blocks: return None
    return recentre(blocks)


SIDE = ((1, 0), (-1, 0), (0, 1), (0, -1))


def heights(blocks):
    hm = {}
    for x, y, z in blocks:
        if y >= 1: hm[(x, z)] = max(hm.get((x, z), 0), y)
    return hm


def fill_slots(blocks):
    """A column 2 or more layers below two of its side neighbours shows as a vertical groove: it is raised to one below
    the lower of those neighbours. Footprint corners (two footprint neighbours at a right angle) stay: there the drop
    reads as the rock's rounding."""
    blocks = set(blocks)
    while True:
        hm = heights(blocks)
        raised = False
        for (x, z), h in sorted(hm.items()):
            inside = [(dx, dz) for dx, dz in SIDE if (x + dx, z + dz) in hm]
            if len(inside) == 2 and inside[0][0] != -inside[1][0] and inside[0][1] != -inside[1][1]: continue
            high = sorted(hm[(x + dx, z + dz)] for dx, dz in inside if hm[(x + dx, z + dz)] >= h + 2)
            if len(high) < 2: continue
            blocks |= {(x, y, z) for y in range(h + 1, high[0])}
            raised = True
        if not raised: return blocks


def trim_top(blocks):
    """On the highest layer of a rock 3 or more high, a piece of 1 or 2 blocks (joined along the layer) and a block
    with at most one neighbour along the layer are nubs on top: they are removed."""
    top = max(p[1] for p in blocks)
    if top < 3: return blocks
    layer = {p for p in blocks if p[1] == top}
    small = set()
    for pc in pieces(layer):
        if len(pc) <= 2: small |= pc
    small |= {p for p in layer if sum((p[0] + dx, top, p[2] + dz) in layer for dx, dz in SIDE) <= 1}
    return blocks - small


def smooth(blocks):
    """One majority pass above the floor layer: fills air with 4 or more face neighbours, then drops blocks with 2 or
    fewer (single notches and nubs read as noise in the block style)."""
    n = lambda p, b: sum((p[0] + f[0], p[1] + f[1], p[2] + f[2]) in b for f in FACES)
    cand = {(p[0] + f[0], p[1] + f[1], p[2] + f[2]) for p in blocks for f in FACES} - blocks
    blocks = blocks | {p for p in cand if p[1] >= 1 and n(p, blocks) >= 4}
    return {p for p in blocks if p[1] <= 1 or n(p, blocks) >= 3}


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


def tidy(blocks):
    """The cleanup rules of the docstring, until nothing changes."""
    blocks = set(blocks)
    while True:
        before = set(blocks)
        # columns: no air inside, the lowest block at most on layer 2 (one undercut layer over the floor layer 1)
        cols = {}
        for x, y, z in blocks: cols.setdefault((x, z), []).append(y)
        blocks = set()
        for (x, z), ys in cols.items():
            lo, hi = min(ys), max(ys)
            if lo > 2: continue
            blocks |= {(x, y, z) for y in range(lo, hi + 1)}
        # one-block spikes above the floor layer
        while True:
            spikes = {p for p in blocks if p[1] > 1 and sum((p[0] + f[0], p[1] + f[1], p[2] + f[2]) in blocks for f in FACES) <= 1}
            if not spikes: break
            blocks -= spikes
        # the sunk layer covers the footprint of layer 1; only the visible part decides
        blocks = {p for p in blocks if p[1] >= 1}
        blocks |= {(x, 0, z) for x, y, z in blocks if y == 1}
        # keep blocks face-joined to the floor layers
        keep = set()
        for pc in pieces(blocks):
            if any(p[1] <= 1 for p in pc): keep |= pc
        blocks = keep
        if blocks == before: return blocks


def recentre(blocks):
    """Moves the anchor column to the visible footprint's centre (the column with a floor block nearest to it)."""
    foot = [(x, z) for x, y, z in blocks if y == 1]
    if not foot: return None
    mx, mz = sum(p[0] for p in foot) / len(foot), sum(p[1] for p in foot) / len(foot)
    ax, az = min(foot, key=lambda p: ((p[0] - mx) ** 2 + (p[1] - mz) ** 2, p))
    return {(x - ax, y, z - az) for x, y, z in blocks}


def measure(blocks):
    vis = [p for p in blocks if p[1] >= 1]
    xs, zs = [p[0] for p in vis], [p[2] for p in vis]
    return max(max(xs) - min(xs) + 1, max(zs) - min(zs) + 1), max(p[1] for p in vis), len(vis)


def metrics(blocks):
    """Visible part: narrower and wider width, height, side fill (the fuller of the x and z side silhouettes against
    its bounding rectangle) and step1 (the share of column-to-neighbour steps, the footprint rim included, that are
    exactly one layer: terraces and stairs)."""
    vis = [p for p in blocks if p[1] >= 1]
    wx = max(p[0] for p in vis) - min(p[0] for p in vis) + 1
    wz = max(p[2] for p in vis) - min(p[2] for p in vis) + 1
    h = max(p[1] for p in vis)
    fills = []
    for a in (0, 2):
        sil = {(p[a], p[1]) for p in vis}
        fills.append(len(sil) / ((wx if a == 0 else wz) * h))
    hm = heights(blocks)
    pairs = [abs(hc - hm.get((x + dx, z + dz), 0)) for (x, z), hc in hm.items() for dx, dz in SIDE]
    return min(wx, wz), max(wx, wz), h, max(fills), sum(d == 1 for d in pairs) / len(pairs)


def refusal(blocks, size):
    """Why a shape is refused in its size class, or None."""
    if blocks is None: return 'empty'
    wmin, wmax, h, side, step1 = metrics(blocks)
    sz = SIZES[size]
    if not (sz['w'][0] <= wmax <= sz['w'][1] and wmin >= sz['minw'] and sz['h'][0] <= h <= sz['h'][1]): return 'class'
    if size != 'p' and h / wmin >= (0.9 if size == 'l' else 0.8): return 'tower'
    if h >= 3 and step1 >= 0.48: return 'terraces'
    if side >= 0.9 and step1 < 0.3: return 'box'
    return None


def fits(blocks, size):
    if refusal(blocks, size): return False
    w, h, n = measure(blocks)
    if max(max(abs(p[0]), abs(p[2])) for p in blocks) > EXTENT: return False
    if n < {'p': 3, 's': 5, 'm': 14, 'l': 30}[size]: return False
    vis = [p for p in blocks if p[1] >= 1]
    bx = (max(p[0] for p in vis) - min(p[0] for p in vis) + 1) * (max(p[2] for p in vis) - min(p[2] for p in vis) + 1) * h
    return n < bx * (0.999 if size == 'p' else 0.8)                    # not a box


def orient(blocks, o):
    """Orientation o (0..7): bit 2 mirrors x first, bits 0-1 count quarter turns (x, z) -> (z, -x); aligned on the
    bounding box."""
    pts = []
    for x, y, z in blocks:
        if o & 4: x = -x
        for _ in range(o & 3): x, z = z, -x
        pts.append((x, y, z))
    mx, mz = min(p[0] for p in pts), min(p[2] for p in pts)
    return frozenset((x - mx, y, z - mz) for x, y, z in pts)


def jd(a, b):
    return 1 - len(a & b) / len(a | b)


def distance(a, b):
    """The least Jaccard distance between a and b over b's 8 orientations."""
    a0 = orient(a, 0)
    return min(jd(a0, orient(b, o)) for o in range(8))


def looks(blocks, th=0.2):
    """How many of the 8 orientations differ from each other by at least th."""
    reps = []
    for o in range(8):
        s = orient(blocks, o)
        if all(jd(s, r) >= th for r in reps): reps.append(s)
    return len(reps)


# --- output ---------------------------------------------------------------------------------------------------------
def template(name, blocks):
    xs, ys, zs = [p[0] for p in blocks], [p[1] for p in blocks], [p[2] for p in blocks]
    x0, z0 = min(xs + [0]), min(zs + [0])
    sx, sy, sz = max(xs + [0]) - x0 + 1, max(ys) + 1, max(zs + [0]) - z0 + 1
    layers = [[''.join('0' if (x + x0, y, z + z0) in blocks else '.' for x in range(sx)) for z in range(sz)]
              for y in range(sy)]
    return {'formatVersion': 1, 'kind': 'template', 'name': name, 'size': [sx, sy, sz], 'anchor': [-x0, -z0],
            'ground': 0, 'trunk': [[0, 0]], 'palette': [STONE], 'layers': layers}


def write(path, t):
    """The JSON layout of the shipped templates: one layer row per line."""
    head = json.dumps({k: v for k, v in t.items() if k != 'layers'}, ensure_ascii=False)[:-1]
    body = ',\n'.join('    [\n' + ',\n'.join(f'      "{row}"' for row in layer) + '\n    ]' for layer in t['layers'])
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        f.write(head.replace('{', '{\n  ', 1).replace(', "', ',\n  "') + ',\n  "layers": [\n' + body + '\n  ]\n}\n')


def build(mode, size, seed):
    """grow() plus the review's hand fix for that name, if any."""
    b = grow(mode, size, seed)
    if b is not None and name_of(mode, size, seed) in FIXES: b = b | set(FIXES[name_of(mode, size, seed)])
    return b


def name_of(mode, size, seed):
    return f'SeaBoulder_{MODE_NAMES[mode]}{size.upper()}{seed}'


def parse(spec):
    """'LumpM17' -> ('i', 'm', 17)."""
    for m, word in MODE_NAMES.items():
        if spec.startswith(word):
            rest = spec[len(word):]
            return m, rest[0].lower(), int(rest[1:])
    raise SystemExit(f'unknown candidate {spec}')


def spread(size, earlier):
    """COUNT[size] candidates of a size class, farthest-first by distance, each at least MIN_DIST from the others and
    from the picks of the smaller classes (earlier)."""
    found = []
    for mode in SIZES[size]['modes']:
        if mode not in MODES: continue
        for seed in range(TRIES):
            b = build(mode, size, seed)
            if not fits(b, size): continue
            if any(distance(b, e) < MIN_DIST for e in earlier): continue
            if all(distance(b, f[2]) >= 0.08 for f in found): found.append((mode, seed, b))
    if not found: return [], 0
    # the modes take turns; each turn takes that mode's find farthest from the picks so far
    modes = [m for m in SIZES[size]['modes'] if any(f[0] == m for f in found)]
    picks = [max(found, key=lambda f: (measure(f[2])[2], -f[1]))]
    turn = 0
    while len(picks) < min(COUNT.get(size, 0), len(found)) and modes:
        mode = modes[turn % len(modes)]; turn += 1
        left = [f for f in found if f[0] == mode and f not in picks]
        best = max(left, key=lambda f: (min(distance(f[2], p[2]) for p in picks), -f[1]), default=None)
        if best is None or min(distance(best[2], p[2]) for p in picks) < MIN_DIST:
            modes.remove(mode); continue
        picks.append(best)
    picks.sort(key=lambda f: (measure(f[2])[2], f[0], f[1]))
    return picks, len(found)


written = {}
if SEEDS:
    jobs = {}
    for spec in SEEDS:
        m, s, seed = parse(spec)
        b = build(m, s, seed)
        if b is None: print(spec, 'grows nothing, left out'); continue
        jobs.setdefault(s, []).append((m, seed, b))
    plan = [(s, jobs[s], len(jobs[s])) for s in 'psml' if s in jobs]
else:
    plan, earlier = [], []
    for s in 'psml':
        if s not in COUNT: continue
        picks, found = spread(s, earlier)
        plan.append((s, picks, found)); earlier += [p[2] for p in picks]
for size, picks, found in plan:
    folder = os.path.join(OUT, SIZE_NAMES[size])
    os.makedirs(folder, exist_ok=True)
    print(f'{SIZE_NAMES[size]}: {found} distinct, {len(picks)} written')
    for mode, seed, b in picks:
        name = name_of(mode, size, seed)
        t = template(name, b)
        write(os.path.join(folder, name + '.json'), t)
        if SHEET:
            os.makedirs(os.path.join(SHEET, SIZE_NAMES[size]), exist_ok=True)
            write(os.path.join(SHEET, SIZE_NAMES[size], name + '.json'), dict(t, ground=1))
        written.setdefault(size, []).append(name)
        w, h, n = measure(b)
        near = min((distance(b, q[2]) for q in picks if q[2] is not b), default=1.0)
        print(f'  {name:26s} w {w}  h {h}  blocks {n:3d}  looks {looks(b)}/8  nearest {near:.2f}')
for size, names in written.items():
    s = {'formatVersion': 1, 'kind': 'set', 'name': 'SeaBoulderCandidates' + SIZE_NAMES[size],
         'templates': [{'file': n, 'weight': 1.0} for n in names],
         'holeChance': 0, 'bumpChance': 0, 'hangChance': 0, 'altLeaf': '', 'altLeafChance': 0, 'band': [0, 0],
         'ground': 'near', 'sink': [1, 1], 'sinkToLowestGround': False, 'spacing': 2}
    with open(os.path.join(OUT, SIZE_NAMES[size], f'SeaBoulderCandidates{SIZE_NAMES[size]}.set.json'), 'w',
              encoding='utf-8', newline='\n') as f:
        json.dump(s, f, indent=2); f.write('\n')
