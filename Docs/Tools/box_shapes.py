"""Box-model voxels (ocean voxel session, 2026-12-09): small boxes standing on the block floor, such as sea pickles,
tube sponges and the leaning tube worms, or growing out of the wall behind them (WALL: the gypsum crystal cluster, and the pointed clusters of the geode crystals, built of Point), and loose stones (Stone). Like the Torch, a box is five quads (four sides and a top) and the model is data only.

One tile per voxel is the front view of its boxes, so it is also the flat inventory icon. Every box has its own
rectangle in the tile: its x range in texels (1/16 block) and its height from the bottom. All four sides of a box show
that rectangle, so a box needs a square footprint. The top shows either the rectangle's top texel row, stretched over
the box depth (top='tip'), or a square of the tile just above the rectangle (top='cap').

    python Docs/Tools/box_shapes.py <project root>              writes the JSON box model of every layout
    python Docs/Tools/box_shapes.py <project root> --check      fails if a written model differs

make_tiles.py imports LAYOUTS and tile(); voxel_review_sheet.py imports render() for a 3D preview. The GUIDs come from
the asset names (uuid5), so a re-run writes the same files."""
import math
import os
import sys
import uuid

from PIL import Image, ImageDraw

N = 128  # tile size in px
T = 8    # px per texel (16 texels per block)


class Box:
    """A box standing on the block floor: x0..x1 and z0..z1 in texels (square footprint), its top h texels up. y0
    lifts its underside off the floor (a head on a stalk; a head wider than its stalk needs under=True, a bottom face
    showing its lowest texel row). lean = (axis 'x' or 'z', degrees) tips it about the floor point under its middle, so
    a stalk and its head lean as one; its tile rectangle stays upright. tx: the x of its tile rectangle when it shows
    another box's (a copy of that box standing elsewhere); by default its own x0. ty: the row its rectangle starts at (a
    shorter copy shows the top of the other box); by default its own y0."""

    def __init__(self, x0, z0, w, h, top='tip', y0=0, lean=None, under=False, tx=None, ty=None):
        self.x0, self.x1, self.z0, self.z1, self.h, self.top = x0, x0 + w, z0, z0 + w, h, top
        self.w, self.y0, self.lean, self.under = w, y0, lean, under
        self.tx = x0 if tx is None else tx
        self.foot = 0  # how far it reaches below its floor point; cut off at the floor (crystal())
        self.ty = y0 if ty is None else ty; self.tt = self.ty + h - y0  # its rectangle's rows
        assert 0 <= self.x0 and self.x1 <= 16 and 0 <= self.z0 and self.z1 <= 16, 'box inside the block'
        assert h + (w if top == 'cap' else 0) <= 16, 'rectangle (and cap) inside the tile'


# Tube worms: five worms in the tile, by their tile x: the top in texels, and how many of those rows are the plume.
WORM_TOP = {1: 12, 4: 7, 7: 15, 10: 10, 13: 13}
WORM_PLUME = {1: 5, 4: 1, 7: 3, 10: 4, 13: 2}


def worm(x, z, tx, lean):
    """One tube worm at x, z showing the tile's worm tx: a tube 2 texels wide and the slimmer plume that comes out of it."""
    foot = WORM_TOP[tx] - WORM_PLUME[tx]
    return [Box(x, z, 2, foot, lean=lean, tx=tx), Box(x + .25, z + .25, 1.5, WORM_TOP[tx], y0=foot, lean=lean, tx=tx + .25)]


def crystal(x, z, w, h, axis, deg, tx, ty=0):
    """One plain slanted crystal of the gypsum crystal cluster."""
    b = Box(x, z, w, h, lean=(axis, deg), tx=tx, ty=ty)
    b.foot = round(1.02 * w / 2 * math.tan(math.radians(abs(deg))), 3)  # it starts inside the wall, so its high side shows no gap
    return b


class Point:
    """A pointed crystal of a WALL layout, in texels on the back wall: x, y the middle of its foot (y up), a square shaft w
    wide and shaft long, then a pyramid of tip. It leans by deg towards az (degrees from +x towards up) and is turned by
    twist about its own axis. tx, ty: its rectangle in the tile, as for a Box (a copy shows the top of a longer crystal);
    a pixel column that two crystals share shows as a spike beside their tips."""

    def __init__(self, x, y, w, shaft, tip, az, deg, twist, tx, ty=0):
        self.x, self.y, self.w, self.shaft, self.tip, self.tx, self.ty = x, y, w, shaft, tip, tx, ty
        self.h = shaft + tip; self.tt = ty + self.h
        # turned as twist, lean, direction; the direction folded into -90..90 by leaning the other way
        flip = not (az + 90) % 360 < 180
        self.az, self.deg = (az + 90) % 180 - 90, -deg if flip else deg
        self.twist = (twist - self.az + 45) % 90 - 45
        t = math.radians(self.twist); assert shaft > w / 2 * (abs(math.cos(t)) + abs(math.sin(t))) * math.tan(math.radians(deg)), 'the tip starts in front of the wall'
        assert -90 < self.az and tx + w <= 16 and self.tt <= 16, 'direction, rectangle inside the tile'


class Stone:
    """A loose stone lying on the block floor (LooseStones), in texels about its middle x, z: levels are (y, x0, x1, z0, z1)
    from its foot (a little under the floor, so a tipped stone shows no gap) to its flat top, joined by four leaning sides
    each. It is tipped by tx and tz degrees about x and z, then turned by yaw. a, b, t: the tile corners (u, v) of its x
    sides (front and back), its z sides (left and right) and its top, one texel of stone per texel of tile. A side has
    a rectangle as wide as the stone at its widest; the model shows the part of it inside its leaning edges."""

    def __init__(self, x, z, levels, yaw, tx, tz, a, b, t):
        self.x, self.z, self.levels, self.yaw, self.tx, self.tz, self.a, self.b, self.t = x, z, levels, yaw, tx, tz, a, b, t
        self.x0, self.x1 = min(l[1] for l in levels), max(l[2] for l in levels)
        self.z0, self.z1 = min(l[3] for l in levels), max(l[4] for l in levels)


# Loose stones: a big and a middle one with bevelled edges and a small one, each its own form, size and turn.
STONES = {
    'LooseStones': [
        Stone(6.2, 6.6, [(-.7, -4.1, 4.1, -3.5, 3.5), (2.5, -3.7, 4, -3.3, 3), (4.9, -1.2, 2.7, -2, .9)], 24, 6, -5, (.4, .4), (9, .4), (.4, 10.6)),
        Stone(11.9, 10.9, [(-.6, -2.6, 2.6, -2.3, 2.3), (1.5, -2.3, 2.5, -2.2, 2), (2.9, -1.5, .8, -.6, 1.3)], -30, -6, 8, (.4, 6.4), (6, 6.4), (4.8, 10.6)),
        Stone(5.6, 13, [(-.5, -1.8, 1.8, -1.6, 1.6), (1.8, -.8, 1.3, -1.1, .7)], 62, 7, 5, (11, 6.4), (11, 9.2), (7.6, 10.6)),
    ],
}


# The layouts: shape name -> boxes. No two boxes of one layout share tile space, except copies (tx).
LAYOUTS = {
    # Sea pickles: 1 to 4 slender colonies, 3 texels wide, 4 to 7 high; the top shows the glowing tip row.
    'SeaPickle1': [Box(7, 6, 3, 6)],
    'SeaPickle2': [Box(4, 8, 3, 6), Box(9, 4, 3, 4)],
    'SeaPickle3': [Box(2, 8, 3, 5), Box(6, 3, 3, 7), Box(11, 9, 3, 4)],
    'SeaPickle4': [Box(1, 3, 3, 6), Box(5, 10, 3, 4), Box(9, 4, 3, 7), Box(12, 11, 3, 5)],
    # Tube sponge: three tubes of different heights, open at the top (the cap square shows the opening).
    'TubeSponge': [Box(2, 3, 4, 10, 'cap'), Box(7, 9, 3, 6, 'cap'), Box(11, 4, 3, 8, 'cap')],
    # Tube worms: a tuft of eight that lean out from the middle; three worms of the tile stand twice.
    'TubeWorm': (worm(7, 7, 7, ('x', -4)) + worm(4, 10, 1, ('x', 14)) + worm(9, 3, 13, ('x', -13)) + worm(2, 6, 10, ('z', 17))
                 + worm(12, 7, 4, ('z', -18)) + worm(9, 11, 10, ('x', 21)) + worm(4, 5, 1, ('z', 8)) + worm(5, 1, 4, ('x', -15))),
    # Gypsum crystals: a pinwheel of seven, unlike in length and thickness, so no view of it is a plus; the two short
    # ones show the top of the fourth and fifth. In the tile the longest stands in the middle (the inventory icon).
    'GypsumCrystalCluster': [crystal(6, 6, 4, 12, 'x', -7, 6), crystal(4.5, 8.5, 3, 9.5, 'z', 24, 3), crystal(9, 5, 3, 7.5, 'z', -33, 0),
                             crystal(8.5, 9, 2.5, 8.5, 'x', 29, 10.5), crystal(5, 4.5, 2.5, 6, 'x', -37, 13.5),
                             crystal(4.5, 5.5, 2, 4.5, 'z', 50, 10.5, 4), crystal(10, 9.5, 2, 4.5, 'z', -47, 13.5, 1.5)],
    # Geode crystals, one form each: a big crystal off the middle and unlike smaller ones round it, so no view of them is a
    # flower or a plus. Amethyst low and broad, quartz tall and slim, citrine thick, celestine with blunt ends.
    'AmethystCluster': [Point(7, 8.6, 4, 3.6, 4.2, 50, 8, 12, 6), Point(11, 7.4, 3.25, 3, 3.8, -12, 22, 35, 2.625), Point(4.4, 11.8, 2.75, 2, 3.2, 140, 28, 55, 10.125),
                        Point(10.4, 12, 2.5, 1.8, 3, 55, 30, 5, 0), Point(6.4, 4.4, 3, 2.2, 3.4, 255, 26, 40, 13), Point(12, 3.6, 2.5, 1.45, 3, -45, 38, 20, 0, .35)],
    'QuartzCluster': [Point(7.4, 8.4, 3.4, 9.4, 4.2, 50, 10, 15, 6.3), Point(10.4, 7, 2.6, 6, 3.2, -22, 27, 35, 3.2), Point(5.4, 10.6, 2.2, 4.4, 2.8, 140, 30, 55, 10.2),
                      Point(6.2, 5.2, 2.2, 2.8, 2.6, 240, 40, 30, 13), Point(10.6, 11.2, 2, 2.2, 2.4, 42, 42, 10, .6)],
    'CitrineCluster': [Point(7, 8.4, 5, 5, 4.6, 45, 10, 14, 5.2), Point(11.4, 7, 4, 3, 3.8, -20, 28, 35, .8), Point(5, 12, 3.4, 2, 3.2, 125, 32, 60, 11),
                       Point(6, 4.1, 3.4, 1.8, 3.2, 245, 36, 30, 11, .2)],
    'CelestineCluster': [Point(7, 8.4, 4.4, 8, 2.4, 45, 10, 14, 5.8), Point(11, 7, 3.4, 5, 2, -20, 28, 35, 2), Point(5, 11.6, 3, 3.2, 1.8, 130, 30, 60, 10.6),
                         Point(6, 4.6, 3, 2, 1.8, 245, 36, 30, 10.6, 1.2)],
}
WALL = {'GypsumCrystalCluster', 'AmethystCluster', 'QuartzCluster', 'CitrineCluster', 'CelestineCluster'}  # models that grow out of the back wall (z = 0) towards +Z, for a voxel with facing Full
SELF_LIT = {'GypsumCrystalCluster'}  # models whose faces light themselves (light_emission 15, no ambient occlusion)
TURNED = {'TubeWorm'}  # models with random_rotation: a quarter turn picked per column, so a group of them does not repeat


def rect(b):
    """The box's side rectangle in the tile, in px (left, top, right, bottom); the cap square sits on top of it."""
    return b.tx * T, N - b.tt * T, (b.tx + b.w) * T, N - b.ty * T


def tile(boxes, paint):
    """The tile of one layout: paint(box, i, j) gives the colour of texel column i (0 = left) and row j (0 = bottom) of
    the box's side, j == box.h .. box.h + w - 1 being the cap rows (cap boxes only); None leaves it clear."""
    im = Image.new('RGBA', (N, N), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    for b in boxes:
        rows = b.h + (b.w if b.top == 'cap' else 0)
        for j in range(b.y0, rows):
            for i in range(math.ceil(b.w)):
                c = paint(b, i, j)
                if c is None: continue
                x = (b.tx + i) * T; y = N - (j + 1) * T
                d.rectangle([x, y, min(x + T, (b.tx + b.w) * T) - 1, y + T - 1], fill=tuple(c[:3]) + (255,))
    return im


def quads(b):
    """The five quads of a box as (name, positions p00..p03, uvs uv00..uv03), in the Torch's conventions: every side
    shows the tile rectangle unmirrored as seen from outside, the normal (p01 - p00) x (p02 - p00) points out."""
    s = 1 / 16
    x0, x1, z0, z1, h = b.x0 * s, b.x1 * s, b.z0 * s, b.z1 * s, b.h * s
    y0 = (b.y0 - b.foot) * s
    u0, u1, v0, vh = b.tx * s, (b.tx + b.w) * s, b.ty * s, b.tt * s
    if b.top == 'cap': tv0, tv1 = vh, vh + b.w * s
    else: tv0, tv1 = vh - s, vh
    out = [
        ('Front', [(x0, y0, z1), (x1, y0, z1), (x0, h, z1), (x1, h, z1)], [(u1, v0), (u0, v0), (u1, vh), (u0, vh)]),
        ('Back', [(x0, y0, z0), (x0, h, z0), (x1, y0, z0), (x1, h, z0)], [(u0, v0), (u0, vh), (u1, v0), (u1, vh)]),
        ('Left', [(x0, y0, z0), (x0, y0, z1), (x0, h, z0), (x0, h, z1)], [(u1, v0), (u0, v0), (u1, vh), (u0, vh)]),
        ('Right', [(x1, y0, z0), (x1, h, z0), (x1, y0, z1), (x1, h, z1)], [(u0, v0), (u0, vh), (u1, v0), (u1, vh)]),
        ('Up', [(x0, h, z0), (x0, h, z1), (x1, h, z0), (x1, h, z1)], [(u0, tv0), (u0, tv1), (u1, tv0), (u1, tv1)]),
    ]
    if b.under: out.append(('Down', [(x0, y0, z0), (x1, y0, z0), (x0, y0, z1), (x1, y0, z1)],
                         [(u0, v0), (u1, v0), (u0, v0 + s), (u1, v0 + s)]))
    return [(n, *_cut([_leaned(b, q) for q in p], uv)) for n, p, uv in out] if b.foot else [(n, [_leaned(b, q) for q in p], uv) for n, p, uv in out] if b.lean else out


def _cut(p, uv):
    """The quad p with the UVs uv, its corners below the floor (y < 0) moved along its sides onto it, as VoxelModel does with
    cut_at_wall."""
    front = [q[1] > 1e-4 for q in p]; p, uv = list(p), list(uv)
    if all(q[1] >= 0 for q in p): return p, uv
    for i in range(4):
        if front[i]: continue
        a, b = i ^ 1, i ^ 2; assert front[a] != front[b], 'a side of the quad lies behind the wall'
        k = a if front[a] else b; t = p[i][1] / (p[i][1] - p[k][1])
        p[i], uv[i] = (tuple(v + t * (w - v) for v, w in zip(c[i], c[k])) for c in (p, uv))
    return p, uv


def point_parts(b):
    """A Point as (face, from, to, uv, rotations) in the wall frame: the four sides of its shaft, then the four slopes of
    its tip, each a flat plane turned about its lower edge and then with the shaft; rotations are (origin, axis, degrees)
    in order. Neighbouring faces show the tile mirrored, so light meets light at the edges: four big tones round a
    crystal, not eight. The shaft starts inside the wall, so a leaning one shows no gap; the model cuts it off there (cut_at_wall)."""
    r, n = b.w / 2, lambda v: round(v, 3) + 0.0
    slope, th = math.hypot(r, b.tip), math.degrees(math.atan2(r, b.tip))
    foot = (n(b.x), n(b.y), 0); lean = [(foot, a, n(v)) for a, v in (('z', b.twist), ('y', b.deg), ('z', b.az)) if abs(v) > 1e-6]
    x0, x1, y0, y1, z0, z1, z2 = (n(v) for v in (b.x - r, b.x + r, b.y - r, b.y + r, -1.45 * r * math.tan(math.radians(abs(b.deg))), b.shaft, b.shaft + slope))
    uv = lambda f, lo, hi: tuple(n(v) for v in ((b.tx, lo, b.tx + b.w, hi) if f in ('up', 'down') else (b.tx + b.w, lo, b.tx, hi)))
    out = [(f, (x0, y0, z0), (x1, y1, z1), uv(f, b.ty, b.ty + b.shaft), lean) for f in ('up', 'down', 'west', 'east')]
    for f, lo, hi, o, axis, deg in (('up', (x0, y1), (x1, y1), (foot[0], y1), 'x', th), ('down', (x0, y0), (x1, y0), (foot[0], y0), 'x', -th),
                                    ('west', (x0, y0), (x0, y1), (x0, foot[1]), 'y', th), ('east', (x1, y0), (x1, y1), (x1, foot[1]), 'y', -th)):
        out.append((f, lo + (z1,), hi + (z2,), uv(f, b.ty + b.shaft, b.tt), [(o + (z1,), axis, n(deg))] + lean))
    return out


def _turn(q, rotations):
    """The point q (texels) turned by each rotation in order, as VoxelModel.Turn does."""
    for o, axis, deg in rotations:
        c, s = math.cos(math.radians(deg)), math.sin(math.radians(deg)); x, y, z = (q[k] - o[k] for k in range(3))
        if axis == 'x': y, z = y * c - z * s, y * s + z * c
        elif axis == 'y': x, z = x * c + z * s, -x * s + z * c
        else: x, y = x * c - y * s, x * s + y * c
        q = (x + o[0], y + o[1], z + o[2])
    return q


def stone_parts(b):
    """A Stone as its bands (from, to, top, {face: uv}, rotations): between two levels a box whose upper rectangle is the
    next level's, so its sides lean and meet in shared edges; the last band has the stone's top. Opposite sides show the
    same rectangle, u along +x or +z on both."""
    n = lambda v: round(v, 3) + 0.0
    whole = [((b.x, 0, b.z), a, v) for a, v in (('x', b.tx), ('z', b.tz), ('y', b.yaw)) if v]; out = []
    for l, h in zip(b.levels, b.levels[1:]):
        rect = lambda e: (n(b.x + e[1]), n(b.z + e[3]), n(b.x + e[2]), n(b.z + e[4]))
        (x0, z0, x1, z1), top, uv = rect(l), rect(h), {}
        for faces, (u, v), i, first in ((('south', 'north'), b.a, 1, b.x0), (('east', 'west'), b.b, 3, b.z0)):
            u0, u1 = n(u + min(l[i], h[i]) - first), n(u + max(l[i + 1], h[i + 1]) - first)
            for f in faces: uv[f] = (*((u1, u0) if f in ('south', 'west') else (u0, u1)), n(v + l[0] - b.levels[0][0]), n(v + h[0] - b.levels[0][0]))
        uv = {f: (r[0], r[2], r[1], r[3]) for f, r in uv.items()}
        if h is b.levels[-1]: uv['up'] = (*b.t, n(b.t[0] + h[2] - h[1]), n(b.t[1] + h[4] - h[3]))
        out.append(((x0, l[0], z0), (x1, h[0], z1), top, uv, whole))
    return out


def stone_quads(b):
    """The quads of a Stone like quads(), its feet lifted to the floor (the preview draws no ground over them). A side's
    corner shows the tile at its own place in the side's rectangle, as VoxelModel.Bake does it."""
    out = []
    for (x0, y0, z0), (x1, y1, z1), (tx0, tz0, tx1, tz1), uvs, rotations in stone_parts(b):
        c = lambda x, y, z: ((tx1 if x else tx0, y1, tz1 if z else tz0) if y else (x1 if x else x0, y0, z1 if z else z0))
        for f, uv in uvs.items():
            p = {'south': [c(0, 0, 1), c(1, 0, 1), c(0, 1, 1), c(1, 1, 1)], 'north': [c(0, 0, 0), c(0, 1, 0), c(1, 0, 0), c(1, 1, 0)],
                 'west': [c(0, 0, 0), c(0, 0, 1), c(0, 1, 0), c(0, 1, 1)], 'east': [c(1, 0, 0), c(1, 1, 0), c(1, 0, 1), c(1, 1, 1)],
                 'up': [c(0, 1, 0), c(0, 1, 1), c(1, 1, 0), c(1, 1, 1)]}[f]
            at = [(q[0], q[2]) if f == 'up' else (q[0] if f in ('south', 'north') else q[2], q[1]) for q in p]
            lo, hi = [min(q[k] for q in at) for k in (0, 1)], [max(q[k] for q in at) for k in (0, 1)]
            u0, v0, u1, v1 = min(uv[0], uv[2]), uv[1], max(uv[0], uv[2]), uv[3]  # u runs along +x or +z on every face
            t = [(u0 + (q[0] - lo[0]) / (hi[0] - lo[0]) * (u1 - u0), v0 + (q[1] - lo[1]) / (hi[1] - lo[1]) * (v1 - v0)) for q in at]
            p = [_turn(q, rotations) for q in p]
            out.append((f, [(x / 16, max(y, 0) / 16, z / 16) for x, y, z in p], [(u / 16, v / 16) for u, v in t]))
    return out


def point_quads(b):
    """The eight quads of a Point like quads(), turned from the wall onto the floor (z of the wall is up)."""
    out = []
    for f, a, z, uv, rotations in point_parts(b):
        (x0, y0, z0), (x1, y1, z1), (u0, v0, u1, v1) = a, z, uv
        if f == 'up': p, t = [(x0, y1, z0), (x0, y1, z1), (x1, y1, z0), (x1, y1, z1)], [(u0, v0), (u0, v1), (u1, v0), (u1, v1)]
        elif f == 'down': p, t = [(x0, y0, z0), (x1, y0, z0), (x0, y0, z1), (x1, y0, z1)], [(u1, v0), (u0, v0), (u1, v1), (u0, v1)]
        elif f == 'west': p, t = [(x0, y0, z0), (x0, y0, z1), (x0, y1, z0), (x0, y1, z1)], [(u0, v0), (u0, v1), (u1, v0), (u1, v1)]
        else: p, t = [(x1, y0, z0), (x1, y1, z0), (x1, y0, z1), (x1, y1, z1)], [(u1, v0), (u0, v0), (u1, v1), (u0, v1)]
        out.append((f, *_cut([(x / 16, z / 16, 1 - y / 16) for x, y, z in (_turn(q, rotations) for q in p)], [(u / 16, v / 16) for u, v in t])))
    return out


def _leaned(b, q):
    """The point q (blocks) of box b turned by its lean about the floor point under its middle, in Unity's left-handed sense."""
    axis, deg = b.lean; r = math.radians(deg); c, s = math.cos(r), math.sin(r)
    o = ((b.x0 + b.x1) / 32, 0, (b.z0 + b.z1) / 32); x, y, z = (q[k] - o[k] for k in range(3))
    if axis == 'x': y, z = y * c - z * s, y * s + z * c
    else: x, y = x * c - y * s, x * s + y * c
    return x + o[0], y + o[1], z + o[2]


def _normal(p):
    a = [p[1][k] - p[0][k] for k in range(3)]; c = [p[2][k] - p[0][k] for k in range(3)]
    n = (a[1] * c[2] - a[2] * c[1], a[2] * c[0] - a[0] * c[2], a[0] * c[1] - a[1] * c[0])
    ln = math.sqrt(sum(v * v for v in n)) or 1
    return tuple(v / ln for v in n)


# --- 3D preview (review sheets) -------------------------------------------------------------------------------------
SHADE = {(0, 1, 0): 1.0, (1, 0, 0): .80, (0, 0, 1): .90}  # top, +x, +z faces (the ones the preview looks at)


CROSS = [('D1', [(0, 0, 0), (0, 1, 0), (1, 0, 1), (1, 1, 1)], [(0, 0), (0, 1), (1, 0), (1, 1)]),
         ('D2', [(0, 0, 1), (0, 1, 1), (1, 0, 0), (1, 1, 0)], [(0, 0), (0, 1), (1, 0), (1, 1)])]


def render(boxes, tex, px=128, light=1.0, bg=None, ground=None, turn=0):
    """An isometric view of the boxes (seen from +x +z, above) drawn from their quads and the tile tex, px wide per
    block, times light (a factor or an (r, g, b) tuple); boxes='cross' draws the tile on the two diagonal quads of a cross plant instead, 'cube' on a whole block; ground: an optional block
    tile drawn as the floor under them; turn: quarter turns of the boxes about the block's middle, like a model with
    random_rotation."""
    c30, s30 = math.cos(math.pi / 6), math.sin(math.pi / 6)
    W = px * 2 * c30; H = px * (2 * s30 + 1.2)
    im = Image.new('RGBA', (int(W) + 2, int(H) + 2), (bg or (0, 0, 0)) + ((255,) if bg else (0,)))
    ox, oy = W / 2, px * 1.2 + 1
    proj = lambda p: (ox + (p[0] - p[2]) * c30 * px, oy + (p[0] + p[2]) * s30 * px - p[1] * px - px * s30 * 0)
    tex = tex.convert('RGBA')

    def face(p3, uv, img, shade):
        (ax, ay), (bx, by), (cx, cy) = proj(p3[0]), proj(p3[1]), proj(p3[2])
        (au, av), (bu, bv), (cu, cv) = [(u * img.width, (1 - v) * img.height) for u, v in uv[:3]]
        # screen = A + a (B - A) + b (C - A); texture = uvA + a (uvB - uvA) + b (uvC - uvA)
        e1, e2 = (bx - ax, by - ay), (cx - ax, cy - ay)
        det = e1[0] * e2[1] - e1[1] * e2[0]
        if abs(det) < 1e-9: return
        i11, i12, i21, i22 = e2[1] / det, -e2[0] / det, -e1[1] / det, e1[0] / det  # (X,Y) - A -> (a, b)
        du1, dv1, du2, dv2 = bu - au, bv - av, cu - au, cv - av
        ka = (du1 * i11 + du2 * i21, du1 * i12 + du2 * i22)
        kb = (dv1 * i11 + dv2 * i21, dv1 * i12 + dv2 * i22)
        coef = (ka[0], ka[1], au - ka[0] * ax - ka[1] * ay, kb[0], kb[1], av - kb[0] * ax - kb[1] * ay)
        f = img.transform(im.size, Image.AFFINE, coef, Image.NEAREST)
        m = Image.new('L', im.size, 0)
        d = proj(p3[3])
        ImageDraw.Draw(m).polygon([(ax, ay), (bx, by), d, (cx, cy)], fill=255)
        m = Image.composite(f.getchannel('A'), m, m) if f.mode == 'RGBA' else m
        ks = [shade * c for c in (light if isinstance(light, tuple) else (light,) * 3)]
        f = Image.merge('RGB', [ch.point(lambda v, k=k: int(v * k)) for ch, k in zip(f.convert('RGB').split(), ks)]).convert('RGBA')
        f.putalpha(m)
        im.alpha_composite(f)

    if ground is not None:
        g = ground.convert('RGBA')
        face([(0, 0, 0), (0, 0, 1), (1, 0, 0), (1, 0, 1)], [(0, 0), (0, 1), (1, 0), (1, 1)], g, 1.0)
    if boxes == 'cross':  # far quad first; both faces show the tile
        for _, p, uv in CROSS[::-1]: face(p, uv, tex, .92)
        return im
    if boxes == 'cube':  # a whole block: the tile on its three faces in view
        for p, k in (([(0, 1, 0), (0, 1, 1), (1, 1, 0), (1, 1, 1)], 1.0), ([(1, 0, 0), (1, 1, 0), (1, 0, 1), (1, 1, 1)], .80),
                     ([(1, 0, 1), (0, 0, 1), (1, 1, 1), (0, 1, 1)], .90)):
            face(p, [(0, 0), (0, 1), (1, 0), (1, 1)], tex, k)
        return im
    def turned(q):
        for _ in range(turn % 4): q = (q[2], q[1], 1 - q[0])
        return q

    def near(b):
        m = turned((b.x / 16, 0, 1 - b.y / 16) if isinstance(b, Point) else (b.x / 16, 0, b.z / 16) if isinstance(b, Stone) else ((b.x0 + b.x1) / 32, 0, (b.z0 + b.z1) / 32))
        return round(m[0] + m[2], 6), 0 if isinstance(b, (Point, Stone)) else b.y0

    for b in sorted(boxes, key=near):  # far boxes first
        for _, p, uv in point_quads(b) if isinstance(b, Point) else stone_quads(b) if isinstance(b, Stone) else quads(b):
            p = [turned(q) for q in p]
            n = _normal(p)
            if isinstance(b, (Point, Stone)) or b.lean:  # the view comes from (1, ~.8, 1); shade by the share of each axis in the normal
                if n[0] + n[2] + .8 * n[1] > 1e-6: face(p, uv, tex, sum(SHADE[a] * n[k] ** 2 for k, a in enumerate(((1, 0, 0), (0, 1, 0), (0, 0, 1)))))
                continue
            n = tuple(round(v) for v in n)
            if n in SHADE: face(p, uv, tex, SHADE[n])
    return im


# --- Assets ---------------------------------------------------------------------------------------------------------
_NS = uuid.UUID('6f1c7f0e-2b55-4c4e-9a1a-6b3c1a0f5e21')
META = ('fileFormatVersion: 2\nguid: {}\nTextScriptImporter:\n  externalObjects: {{}}\n  userData: \n'
        '  assetBundleName: \n  assetBundleVariant: \n')


def guid(name):
    return uuid.uuid5(_NS, 'Infinitile/Shapes/' + name).hex


def _n(v):
    return str(int(v)) if v == int(v) else repr(v)


def _point_elements(b, lit):
    """The JSON elements of a Point: its shaft and the four planes of its tip."""
    turn = {'west': ', "rotation": 270', 'east': ', "rotation": 90'}; parts = point_parts(b); out = []
    for group in [parts[:4]] + [[p] for p in parts[4:]]:
        _, a, z, _, rotations = group[0]
        faces = ',\n'.join('        "%s": {"uv": [%s]%s%s}' % (f, ', '.join(_n(v) for v in uv), turn.get(f, ''), ', "light_emission": 15' if lit else '') for f, _, _, uv, _ in group)
        rots = ',\n'.join('        {"origin": [%s], "axis": "%s", "angle": %s}' % (', '.join(_n(v) for v in o), axis, _n(deg)) for o, axis, deg in rotations)
        out.append('    {\n      "from": [%s], "to": [%s],\n      "rotation": [\n%s\n      ],\n      "faces": {\n%s\n      }\n    }' % (
            ', '.join(_n(v) for v in a), ', '.join(_n(v) for v in z), rots, faces))
    return ',\n'.join(out)


def _wall_element(b, lit):
    """The JSON element of box b turned from the floor onto the back wall: a point (x, y, z) goes to (x, 16 - z, y), so the
    box grows along +Z. The tile rectangle still runs from its foot to its tip."""
    side = '"uv": [%s, %s, %s, %s]' % (_n(b.tx), _n(b.ty), _n(b.tx + b.w), _n(b.tt))
    tip = '"uv": [%s, %s, %s, %s]' % (_n(b.tx), _n(b.tt - 1), _n(b.tx + b.w), _n(b.tt))
    glow = ', "light_emission": 15' if lit else ''
    axis, deg = b.lean if b.lean[0] == 'x' else ('y', -b.lean[1])
    faces = [('south', tip), ('up', side), ('down', side), ('west', side + ', "rotation": 270'), ('east', side + ', "rotation": 90')]
    return ('    {\n'
            f'      "from": [{_n(b.x0)}, {_n(16 - b.z1)}, {_n(b.y0 - b.foot)}], "to": [{_n(b.x1)}, {_n(16 - b.z0)}, {_n(b.h)}],\n'
            f'      "rotation": {{"origin": [{_n((b.x0 + b.x1) / 2)}, {_n(16 - (b.z0 + b.z1) / 2)}, 0], "axis": "{axis}", "angle": {deg}}},\n'
            '      "faces": {\n' + ',\n'.join(f'        "{n}": {{{uv}{glow}}}' for n, uv in faces) + '\n      }\n    }')


def wall_model(boxes, lit):
    """The JSON box model of a WALL layout; its boxes all lean and stand on the floor (y0 = 0, top='tip'), or are Points."""
    for b in boxes:
        for _, p, _ in point_quads(b) if isinstance(b, Point) else quads(b):
            assert all(-1e-6 <= v <= 1 for q in p for v in q), f'crystal {boxes.index(b)} inside the block'
    return ('{\n  "comment": "Written by Docs/Tools/box_shapes.py: leaning boxes that grow out of the back wall towards +Z (the authored '
            'front of facing Full), every side shows its box\'s rectangle of the tile.",\n  "cut_at_wall": true,\n' + ('  "ambientocclusion": false,\n' if lit else '')
            + '  "elements": [\n' + ',\n'.join(_point_elements(b, lit) if isinstance(b, Point) else _wall_element(b, lit) for b in boxes) + '\n  ]\n}\n')


def model(boxes, turned=False):
    """The JSON box model of one layout (Standard/Models/<layout>.json), in texels: per box its top and its four sides,
    each side with the box's rectangle of the tile. It bakes to the quads quads() gives."""
    els = []
    for b in boxes:
        side = '[%s, %s, %s, %s]' % (_n(b.tx), _n(b.ty), _n(b.tx + b.w), _n(b.tt))
        v0, v1 = (b.tt, b.tt + b.w) if b.top == 'cap' else (b.tt - 1, b.tt)
        up = '[%s, %s, %s, %s]' % (_n(b.tx), _n(v0), _n(b.tx + b.w), _n(v1))
        turn = ('      "rotation": {"origin": [%s, 0, %s], "axis": "%s", "angle": %s},\n' % (
            _n((b.x0 + b.x1) / 2), _n((b.z0 + b.z1) / 2), *b.lean)) if b.lean else ''
        down = '        "down": {"uv": [%s, %s, %s, %s]},\n' % (_n(b.tx), _n(b.ty), _n(b.tx + b.w), _n(b.ty + 1)) if b.under else ''
        els.append('    {\n'
                   f'      "from": [{_n(b.x0)}, {_n(b.y0)}, {_n(b.z0)}], "to": [{_n(b.x1)}, {_n(b.h)}, {_n(b.z1)}],\n'
                   + turn +
                   '      "faces": {\n'
                   f'        "up": {{"uv": {up}}},\n'
                   + down +
                   f'        "south": {{"uv": {side}}},\n'
                   f'        "north": {{"uv": {side}}},\n'
                   f'        "west": {{"uv": {side}}},\n'
                   f'        "east": {{"uv": {side}}}\n'
                   '      }\n    }')
    return ('{\n  "comment": "Written by Docs/Tools/box_shapes.py: ' + ('leaning' if any(b.lean for b in boxes) else 'upright') + ' boxes on the block floor, every side shows '
            'its box\'s rectangle of the tile.",\n' + ('  "random_rotation": true,\n' if turned else '') + '  "elements": [\n' + ',\n'.join(els) + '\n  ]\n}\n')


def stone_model(stones):
    """The JSON box model of a STONES layout: one box per band of a stone, all showing the voxel's texture slot "stones"; the
    voxel's own texture stays the flat sprite of the inventory icon."""
    els = []; nums = lambda v: ', '.join(_n(x) for x in v)
    for b in stones:
        for a, z, top, uvs, rotations in stone_parts(b):
            rots = ',\n'.join('        {"origin": [%s], "axis": "%s", "angle": %s}' % (nums(o), axis, _n(deg)) for o, axis, deg in rotations)
            faces = ',\n'.join('        "%s": {"uv": [%s], "texture": "#stones"}' % (f, nums(uv)) for f, uv in uvs.items())
            els.append('    {\n      "from": [%s], "to": [%s], "top": [%s],\n      "rotation": [\n%s\n      ],\n      "faces": {\n%s\n      }\n    }' % (nums(a), nums(z), nums(top), rots, faces))
    return ('{\n  "comment": "Written by Docs/Tools/box_shapes.py: loose stones on the block floor, their feet a little under it; every '
            'box is one band of a stone, narrowed to its top.",\n  "random_rotation": true,\n  "elements": [\n' + ',\n'.join(els) + '\n  ]\n}\n')


def assets():
    """Every file of every layout: {file name: text}, under Standard/Models/. A model keeps the GUID of the shape
    asset it replaced, so the voxel assets that use it keep their reference."""
    out = {}
    for shape, boxes in LAYOUTS.items():
        out[f'{shape}.json'] = wall_model(boxes, shape in SELF_LIT) if shape in WALL else model(boxes, shape in TURNED)
        out[f'{shape}.json.meta'] = META.format(guid(shape))
    for shape, stones in STONES.items():
        out[f'{shape}.json'] = stone_model(stones); out[f'{shape}.json.meta'] = META.format(guid(shape))
    return out


if __name__ == '__main__':
    root = sys.argv[1]; check = '--check' in sys.argv
    base = os.path.join(root, 'Assets/Engine/Resources/VoxelDataPackages/Standard/Models')
    bad = []
    for rel, text in assets().items():
        path = os.path.join(base, rel)
        if check:
            if not os.path.exists(path) or open(path, encoding='utf-8', newline='').read().replace('\r\n', '\n') != text:
                bad.append(rel)
            continue
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, 'w', encoding='utf-8', newline='\n') as f: f.write(text)
    if check:
        print('differs:', bad if bad else 'none'); sys.exit(1 if bad else 0)
    print(len(assets()), 'files ->', base)
