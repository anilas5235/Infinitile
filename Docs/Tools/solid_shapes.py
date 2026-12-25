"""Plants and stone pieces with a body (mushrooms, bracket fungus, standing corals, pointed rock
columns): tapering and leaning boxes in place of a cross of two planes.

A Solid is a stack of rectangular levels joined by four sides each, like a mushroom's cap: rim, slope, flat top. A model
element is a box with rectangular faces only, so every side is a rectangle as wide as the solid at its widest, leaned
about its lower edge, and the tile cuts the slanted edges out of it (as the loose stones do). A solid stands on the
floor (axis 'y') or grows out of the back wall z = 0 towards +Z (axis 'z', for a voxel with facing Horizontal).

Every face of a solid has its own rectangle in the tile, packed here; opposite upright sides share one. paint() draws
the tile from a colour function. The voxel keeps its flat sprite as `all`, the inventory icon; the faces take the
texture slot "#body".

    python Docs/Tools/solid_shapes.py <project root>              writes the JSON box model of every layout
    python Docs/Tools/solid_shapes.py <project root> --check      fails if a written model differs"""
import math
import os
import sys

from PIL import Image, ImageDraw

N, T = 128, 8  # tile size in px, px per texel (16 texels per block)
GAP = .6       # texels between two rectangles of the tile
FACES = ('up', 'down', 'south', 'north', 'west', 'east')


class Solid:
    """levels: (h, a0, a1, b0, b1) in texels, h along the axis, a along x, b along z (axis 'y') or y (axis 'z'), about the
    point `at` = (x, z) on the floor or (x, y) on the wall. first / last: whether the solid has a face at its first and
    last level (a stem in a cap needs none). kind: the name its colours are picked by. lean: (rx, rz) tips a standing
    solid about its floor point, then yaw turns it. plate: a wall solid of one thickness; its upper and lower side are one
    face each, cut out along all levels. tight: the faces of a band are only as wide as that band (one that does not taper
    then needs nothing cut out of it)."""

    def __init__(self, kind, at, levels, first=False, last=True, lean=(0, 0), yaw=0, axis='y', plate=False, tight=False, skip=()):
        self.kind, self.at, self.levels, self.first, self.last = kind, at, levels, first, last
        self.lean, self.yaw, self.axis, self.plate, self.tight = lean, yaw, axis, plate, tight
        self.skip = skip
        self.a0, self.a1 = min(l[1] for l in levels), max(l[2] for l in levels)
        self.b0, self.b1 = min(l[3] for l in levels), max(l[4] for l in levels)

    def span(self, n):
        """(a0, a1, b0, b1) of the faces of band n."""
        if not self.tight: return self.a0, self.a1, self.b0, self.b1
        l, h = self.levels[n], self.levels[n + 1]
        return min(l[1], h[1]), max(l[2], h[2]), min(l[3], h[3]), max(l[4], h[4])


def box(kind, at, w, h0, h1, **k):
    return Solid(kind, at, [(h0, -w / 2, w / 2, -w / 2, w / 2), (h1, -w / 2, w / 2, -w / 2, w / 2)], **k)


def _r(v): return round(v, 3) + 0.0


def faces(s):
    """Per face (key, band, side name, from, to, rotations, width, height); key names its tile rectangle: A front and back,
    B left and right, U and D the upper and lower side of a wall solid, F the first and L the last level."""
    x, q = s.at; out = []; upright = s.axis == 'y'
    whole = [((x, 0, q), a, v) for a, v in (('x', s.lean[0]), ('z', s.lean[1]), ('y', s.yaw)) if v] if upright else []
    for n, (l, h) in enumerate(zip(s.levels, s.levels[1:])):
        sa0, sa1, sb0, sb1 = s.span(n)
        for i, sides in ((4, ('south', 'A') if upright else ('up', 'U')), (3, ('north', 'A') if upright else ('down', 'D')),
                         (2, ('east', 'B')), (1, ('west', 'B'))):
            side, key = sides
            if side in s.skip: continue
            if s.plate and key in 'UD':
                if n: continue
                rise = s.levels[-1][0] - l[0]
            else: rise = h[0] - l[0]
            d = h[i] - l[i]; run = math.hypot(rise, d); top = _r(l[0] + run)
            deg = _r(math.degrees(math.atan2(d, rise)))
            if i > 2: lo, hi, w = _r(x + sa0), _r(x + sa1), sa1 - sa0; p = _r(q + l[i])
            else: lo, hi, w = _r(q + sb0), _r(q + sb1), sb1 - sb0; p = _r(x + l[i])
            if upright:
                f, t = ((lo, l[0], p), (hi, top, p)) if i > 2 else ((p, l[0], lo), (p, top, hi))
                turn = ((x, l[0], p), 'x', deg) if i > 2 else ((p, l[0], q), 'z', -deg)
            else:
                f, t = ((lo, p, l[0]), (hi, p, top)) if i > 2 else ((p, lo, l[0]), (p, hi, top))
                turn = ((x, p, l[0]), 'x', -deg) if i > 2 else ((p, q, l[0]), 'y', deg)
            out.append((key, n, side, f, t, ([turn] if deg else []) + whole, w, run))
    for used, key, l, side in ((s.first, 'F', s.levels[0], 'down' if upright else 'north'), (s.last, 'L', s.levels[-1], 'up' if upright else 'south')):
        if not used: continue
        a0, a1, b0, b1 = _r(x + l[1]), _r(x + l[2]), _r(q + l[3]), _r(q + l[4])
        f, t = ((a0, l[0], b0), (a1, l[0], b1)) if upright else ((a0, b0, l[0]), (a1, b1, l[0]))
        out.append((key, 0, side, f, t, whole, l[2] - l[1], l[4] - l[3]))
    return out


def form_of(s):
    """Solids of one kind and form share their rectangles, whatever height they start at."""
    return s.kind, s.axis, tuple((_r(l[0] - s.levels[0][0]), *l[1:]) for l in s.levels)


def rects(solids, scale=None):
    """{(solid, key, band): (u, v, w, h)} in texels: shelves of rectangles, at the largest texel density up to 2 that fits.
    Solids of one kind and form share their rectangles. scale: {(kind, key[, band]): factor or (across, up)} for faces that are
    uniform one way (a stem along its height), so the slanted edges get the pixels."""
    scale = scale or {}; items = {}; same = {}
    for i, s in enumerate(solids):
        form = form_of(s)
        first = same.setdefault(form, i)
        for key, n, _, _, _, _, w, h in faces(s):
            k = scale.get((s.kind, key, n), scale.get((s.kind, key), 1))
            items[(first, key, n)] = (h * (k[1] if isinstance(k, tuple) else k), w * (k[0] if isinstance(k, tuple) else k))
    d = 2.0
    while d > .2:
        shelves, place = [], {}
        for (h, w), k in sorted(((v, k) for k, v in items.items()), reverse=True):
            h, w = h * d, w * d
            for sh in shelves:
                if sh[1] + w + GAP <= 16 and h <= sh[2]: break
            else:
                sh = [sum(o[2] + GAP for o in shelves) + GAP, GAP, h]; shelves.append(sh)
            place[k] = (_r(sh[1]), _r(sh[0]), _r(w), _r(h)); sh[1] += w + GAP
        if sum(o[2] + GAP for o in shelves) + GAP <= 16 and all(p[0] + p[2] <= 16 for p in place.values()): break
        d -= .01
    return {(i, key, n): place[(same[form_of(s)], key, n)] for i, s in enumerate(solids) for key, n, *_ in faces(s)}


def elements(solids, scale=None):
    """[(side, from, to, rotations, uv, tile turn)] in the terms of the model JSON; the tile's u runs along +x, +z or
    (left and right of a wall solid) +y, its v up, away from the wall, or along +z on level faces."""
    R = rects(solids, scale); out = []
    for i, s in enumerate(solids):
        for key, n, side, f, t, turns, _, _ in faces(s):
            u, v, w, h = R[(i, key, n)]; a, b = (u, v), (_r(u + w), _r(v + h))
            turn = 0
            if s.axis == 'z' and side in ('west', 'east'): turn = 270 if side == 'west' else 90; uv = (*a, *b) if side == 'west' else (b[0], a[1], a[0], b[1])
            elif side in ('south', 'west', 'down'): uv = (b[0], a[1], a[0], b[1])
            else: uv = (*a, *b)
            out.append((side, f, t, turns, uv, turn))
    return out


# --- What VoxelModel.Bake makes of an element ----------------------------------------------------------------------
def _corners(side, f, t):
    return {'up': [(f[0], t[1], f[2]), (f[0], t[1], t[2]), (t[0], t[1], f[2]), (t[0], t[1], t[2])],
            'down': [(f[0], f[1], f[2]), (t[0], f[1], f[2]), (f[0], f[1], t[2]), (t[0], f[1], t[2])],
            'south': [(f[0], f[1], t[2]), (t[0], f[1], t[2]), (f[0], t[1], t[2]), (t[0], t[1], t[2])],
            'north': [(f[0], f[1], f[2]), (f[0], t[1], f[2]), (t[0], f[1], f[2]), (t[0], t[1], f[2])],
            'west': [(f[0], f[1], f[2]), (f[0], f[1], t[2]), (f[0], t[1], f[2]), (f[0], t[1], t[2])],
            'east': [(t[0], f[1], f[2]), (t[0], t[1], f[2]), (t[0], f[1], t[2]), (t[0], t[1], t[2])]}[side]


_AUTO = {'up': lambda p: (p[0], p[2]), 'down': lambda p: (-p[0], p[2]), 'south': lambda p: (-p[0], p[1]),
         'north': lambda p: (p[0], p[1]), 'west': lambda p: (-p[2], p[1]), 'east': lambda p: (p[2], p[1])}


def turned(p, rotations):
    for o, axis, deg in rotations:
        c, s = math.cos(math.radians(deg)), math.sin(math.radians(deg)); x, y, z = (p[k] - o[k] for k in range(3))
        if axis == 'x': y, z = y * c - z * s, y * s + z * c
        elif axis == 'y': x, z = x * c + z * s, -x * s + z * c
        else: x, y = x * c - y * s, x * s + y * c
        p = (x + o[0], y + o[1], z + o[2])
    return p


def quads(solids, scale=None):
    """The baked quads: ([p00, p01, p02, p03], [uv ...]) in blocks and tiles."""
    out = []
    for side, f, t, turns, uv, turn in elements(solids, scale):
        p = _corners(side, f, t); a = [_AUTO[side](q) for q in p]
        lo = [min(q[k] for q in a) for k in (0, 1)]; hi = [max(q[k] for q in a) for k in (0, 1)]
        st = [((q[0] - lo[0]) / (hi[0] - lo[0]), (q[1] - lo[1]) / (hi[1] - lo[1])) for q in a]
        st = [{0: (x, y), 90: (1 - y, x), 180: (1 - x, 1 - y), 270: (y, 1 - x)}[turn] for x, y in st]
        out.append(([tuple(v / 16 for v in turned(q, turns)) for q in p],
                    [((uv[0] + x * (uv[2] - uv[0])) / 16, (uv[1] + y * (uv[3] - uv[1])) / 16) for x, y in st]))
    return out


# --- The tile ------------------------------------------------------------------------------------------------------
class Face:
    """One rectangle of the tile while it is painted: at(p, t) is the place p along the face's slanted outline (0 and 1 its cut
    edges) and t up it (0 its lower edge); fill() covers it, poly() draws a shape in those terms. lower and upper may be
    lists of the outline's (left, right, t) for a plate."""

    def __init__(self, draw, k, rect, lower, upper, over, top_over):
        self.draw, self.k, self.rect, self.lower, self.upper, self.over, self.top_over = draw, k, rect, lower, upper, over, top_over
        self.fine = 1.0; self.plate = None  # [(t, left, right)] of a plate's outline

    def outline(self, colour, inset=0.0):
        """A plate's outline filled, drawn in by inset texels on its three free sides (the wall side stays)."""
        inset *= self.fine; u, v, w, h = self.rect; o = self.over - inset; pts = [(a, b, t) for t, a, b in self.plate]; top = pts[-1][2] - max(0, inset) / h
        q = [(u + a * w - o, v + min(t, top) * h) for a, _, t in pts] + [(u + b * w + o, v + min(t, top) * h) for _, b, t in reversed(pts)]
        self.draw.polygon([(x * T * self.k, (16 - y) * T * self.k) for x, y in q], fill=tuple(colour[:3]) + (255,))

    def at(self, p, t, over=None):
        over = self.over if over is None else over
        u, v, w, h = self.rect; (l0, l1), (h0, h1) = self.lower, self.upper
        x = (l0 + (l1 - l0) * p) * (1 - t) + (h0 + (h1 - h0) * p) * t
        x = u + x * w + (-over if p == 0 else over if p == 1 else 0)
        y = v + h * t + (self.top_over if t == 1 else -self.top_over if t == 0 else 0)
        return x * T * self.k, (16 - y) * T * self.k

    def poly(self, pts, colour, over=None):
        self.draw.polygon([self.at(p, t, over) for p, t in pts], fill=tuple(colour[:3]) + (255,))

    def fill(self, colour, over=None): self.poly([(0, 0), (1, 0), (1, 1), (0, 1)], colour, over)


def paint(solids, colour, scale=None):
    """The tile: colour(face, solid, key, band) paints every rectangle. The front and back reach a little over their slanted
    edges and the other sides stop a little short of them, so one side owns every edge; else the cut-outs of both
    alternate there as a dotted line, or a slit shows the ground."""
    k = 4; im = Image.new('RGBA', (N * k, N * k), (0, 0, 0, 0)); d = ImageDraw.Draw(im); done = set()
    for (i, key, n), rect in rects(solids, scale).items():
        if rect in done: continue
        done.add(rect); s = solids[i]
        if key in 'FL': f = Face(d, k, rect, (0, 1), (0, 1), .15, .15)
        else:
            sp = s.span(n); c0, c1, lo, hi = (1, 2, *sp[:2]) if key in 'AUD' else (3, 4, *sp[2:])
            at = lambda l: ((l[c0] - lo) / (hi - lo), (l[c1] - lo) / (hi - lo))
            fine = rect[2] / (hi - lo)  # tile texels per texel of the solid, across
            f = Face(d, k, rect, at(s.levels[n]), at(s.levels[n + 1]), (.1 if key in 'AUD' else .06) * min(1, fine), .1); f.fine = fine
        if s.plate and key in 'UD':
            deep = s.levels[-1][0] - s.levels[0][0]
            f.plate = [((l[0] - s.levels[0][0]) / deep, *at(l)) for l in s.levels]
        colour(f, s, key, n)
    out = im.convert('RGBa').resize((N, N), Image.BOX).convert('RGBA')
    out.putalpha(out.getchannel('A').point(lambda a: 255 if a >= 128 else 0))
    return out


# --- The layouts ---------------------------------------------------------------------------------------------------
def _sq(h, w): return h, -w / 2, w / 2, -w / 2, w / 2


def _stem(at, w, h): return Solid('stem', at, [_sq(0, w), _sq(h, w)], last=False)


def _cap(kind, at, *levels): return Solid(kind, at, [_sq(h, w) for h, w in levels], first=True)


def _shelf(at, w, d, t=1.5):
    return Solid('fungus', at, [(0, -w / 2, w / 2, -t / 2, t / 2), (d * .55, -w * .46, w * .46, -t / 2, t / 2),
                                (d, -w * .25, w * .25, -t / 2, t / 2)], axis='z', plate=True)


# Mushrooms: a square stem into a cap with an underside; red and brown with a thick dark rim, three slim tan ones with a
# painted one. Bracket fungus: three half-round shelves out of the trunk.
def _branch(kind, p, tilt, az, length, w, back=0.0):
    """A straight box from p on, tipped by tilt from upright towards az (0 = +Z, 90 = +X): (solid, the point it ends in).
    back: how far it starts behind p, inside the branch it grows from. Only twigs have an end face."""
    t, a = math.radians(tilt), math.radians(az); d = (math.sin(t) * math.sin(a), math.cos(t), math.sin(t) * math.cos(a))
    p = tuple(q - e * back for q, e in zip(p, d)); length += back; h0 = p[1] / d[1]  # the length from the floor to p
    at = (round(p[0] - d[0] * h0, 3), round(p[2] - d[2] * h0, 3)); r = w / 2
    return Solid(kind, at, [(round(h, 3), -r, r, -r, r) for h in (h0, h0 + length)], last=kind == 'coral_twig', lean=(tilt, 0),
                 yaw=az, tight=True), tuple(q + e * length for q, e in zip(p, d))


def _fork(p, tilt, az, length, w, twigs):
    """A coral's branch from p on and its twigs (tilt, az, length, w[, place along the branch, 1 = its end])."""
    stem, end = _branch('coral_stem', p, tilt, az, length, w); out = [stem]
    for t, a, l, tw, *at in twigs:
        q = tuple(x + (y - x) * (at[0] if at else 1) for x, y in zip(p, end)); out.append(_branch('coral_twig', q, t, a, l, tw, w * .5)[0])
    return out


# Standing corals: every branch leaves one foot at a slant, forks, and turns pale at its tips. Upright posts and clubs, or
# straight prisms out of one point, read as cactus and crystal.
CORALS = {
    'CoralBranchPink': _fork((8, -.4, 8), 6, 40, 6.4, 2.7, [(20, 220, 5.8, 2.2), (30, 50, 5.4, 2.2)]) + sum(
        [_fork((8, 0, 8), t, a, l, 2.5, [(t - 30, a - 42, u, 2.1), (t - 6, a + 46, v, 2.1)])
         for t, a, l, u, v in ((46, 95, 5.6, 5.4, 4), (50, 215, 5.4, 4.6, 4.2), (46, 335, 5.6, 5.2, 4))], []),
    'CoralBranchYellow': _fork((8.3, -.4, 8), 12, 40, 7, 2.6, [(4, 200, 6.2, 2), (42, 60, 5.4, 1.9), (40, 250, 4.6, 1.9, .55)])
    + _fork((7.6, -.2, 8.4), 44, 300, 6, 2.4, [(14, 310, 5.2, 1.9), (60, 330, 3.4, 1.8)])
    + _fork((8, -.2, 7.8), 44, 175, 5.8, 2.4, [(16, 160, 4.8, 1.9), (62, 200, 3.2, 1.8)])
    + _fork((8.6, -.2, 8.6), 52, 70, 5.4, 2.4, [(20, 60, 3.6, 1.9), (66, 45, 3, 1.8)]),
    'CoralBranchBlue': _fork((8, -.4, 8), 6, 30, 7.4, 3, [(14, 120, 6.2, 2.3), (44, 300, 4.6, 2.1)]) + sum(
        [_fork((7.8, y, 8), t, a, l, 2.6, [(8, a, u, 2.2), (54, a + s, 2.8, 1.9)])
         for y, t, a, l, u, s in ((1, 60, 85, 5.6, 6, 35), (.8, 62, 205, 5.8, 4.8, -40), (1.6, 56, 325, 5.4, 4, 35))], []),
}
def _ring(levels, sides, yaw=0, at=(8, 8), kind='ring'):
    """A regular polygon of sides (4 or 6) faces whose size and middle change with the height: levels (h, width between two
    opposite faces, dx, dz). Two opposite faces are one Solid each, turned about the point at."""
    k = math.tan(math.pi / sides) / 2; out = []
    for i in range(sides // 2):
        y = i * 360 / sides + yaw; c, d = math.cos(math.radians(y)), math.sin(math.radians(y)); lv = []
        for h, w, dx, dz in levels:
            u, v = dx * c - dz * d, dx * d + dz * c; lv.append((h, u - w * k, u + w * k, v - w / 2, v + w / 2))
        out.append(Solid(f'{kind}{i}/{sides // 2}', at, lv, last=False, yaw=y, tight=True, skip=('west', 'east')))
    return out


def _icicle(levels, second=None):
    """An ice piece: a slim six-sided cone and, grown to its side, a thinner one of four sides."""
    return _ring(levels, 6) + (_ring(second, 4, 30, (10, 6.6), 'side') if second else [])


# Pointed rock columns: a column of n blocks is Tip | Frustum, Tip | Base, Frustum, Tip | Base, n - 3 middles, Frustum, Tip
# (DEC-892), so a piece has to end in the size and place the next one starts with. Bent and uneven after real stalagmites and
# lava drips; straight tapers read as obelisks, equal bulges at equal spacing as a turned table leg. The foot is widest on
# the floor. The upside-down variant hangs.
COLUMNS = {
    'PointedDripstoneBase': _ring([(0, 11.4, 0, 0), (6, 8.2, -1.1, .7), (16, 7, 0, 0)], 4, 20),
    'PointedDripstone': _ring([(0, 7, 0, 0), (6, 8.6, 1.7, -1.1), (16, 7, 0, 0)], 4, 20),
    'PointedDripstoneFrustum': _ring([(0, 7, 0, 0), (7, 6.6, -1.3, .8), (16, 4.2, .8, -.5)], 4, 20),
    'PointedDripstoneTip': _ring([(0, 4.2, .8, -.5), (10, 2.9, -.3, .4), (16, .01, -.1, .1)], 4, 20),
    'PointedBasaltBase': _ring([(0, 11, 0, 0), (5, 9, 1, -.5), (16, 6.4, 0, 0)], 4, 15),
    'PointedBasalt': _ring([(0, 6.4, 0, 0), (9, 7.2, -1.6, 1), (16, 6.4, 0, 0)], 4, 15),
    'PointedBasaltFrustum': _ring([(0, 6.4, 0, 0), (6, 6.4, 1.2, -.7), (16, 3.8, .2, .5)], 4, 15),
    'PointedBasaltTip': _ring([(0, 3.8, .2, .5), (11, 3, -.6, .1), (16, .01, -.4, 0)], 4, 15),
    'IcicleBase': _icicle([(0, 7.4, 0, 0), (16, 5, 0, 0)], [(0, 4.6, .2, -.2), (16, 2.4, .3, -.3)]),
    'Icicle': _icicle([(0, 5, 0, 0), (16, 5, 0, 0)], [(0, 2.4, .3, -.3), (16, 2.4, .3, -.3)]),
    'IcicleFrustum': _icicle([(0, 5, 0, 0), (16, 3.2, .3, -.2)], [(0, 2.4, .3, -.3), (9, .01, .2, -.1)]),
    'IcicleTip': _icicle([(0, 3.2, .3, -.2), (16, .01, -.2, .2)]),
}


def _check_joints():
    """Every piece of a column starts with the outline the one under it ends in."""
    for f in ('PointedDripstone', 'PointedBasalt', 'Icicle'):
        for low, high in (('Base', ''), ('Base', 'Frustum'), ('', ''), ('', 'Frustum'), ('Frustum', 'Tip')):
            a = {s.kind: s.levels[-1] for s in COLUMNS[f + low]}; b = {s.kind: s.levels[0] for s in COLUMNS[f + high]}
            for kind, l in b.items(): assert all(abs(p - q) < 1e-6 for p, q in zip(a[kind][1:], l[1:])), (f, low, high, kind)


_check_joints()
# light, middle and dark side of a column, from the mean colours of the tiles dripstone, basalt and ice
COLUMN_TONES = {'PointedDripstone': ((168, 138, 126), (151, 124, 113), (134, 110, 100)),
                'PointedBasalt': ((90, 92, 102), (75, 77, 85), (60, 62, 68)), 'Icicle': ((210, 250, 255), (190, 248, 255), (165, 215, 231))}


LAYOUTS = {
    'MushroomRed': [_stem((8, 8), 2.75, 6.6), _cap('red', (8, 8), (5.6, 10), (6.9, 10.6), (11.6, 6))],
    'MushroomBrown': [_stem((8, 8), 2.75, 5.4), _cap('brown', (8, 8), (4.6, 11.2), (5.8, 12), (8, 7))],
    'MushroomTan': [_stem((9.2, 7), 1.6, 8.4), _cap('tan', (9.2, 7), (7.7, 5.4), (10.6, 2.6)),
                    _stem((4.6, 9.6), 1.3, 5.6), _cap('tan', (4.6, 9.6), (5, 4.2), (7.2, 2)),
                    _stem((10.6, 12.4), 1.2, 4), _cap('tan', (10.6, 12.4), (3.5, 3.8), (5.4, 1.8))],
    'BracketFungus': [_shelf((6.8, 11.6), 7.6, 4.8), _shelf((9.6, 7.2), 9, 5.6), _shelf((5.6, 3), 6, 3.8)],
}
LAYOUTS.update(CORALS)
LAYOUTS.update(COLUMNS)
TURNED = {'MushroomRed', 'MushroomBrown', 'MushroomTan', *CORALS, *COLUMNS}  # random_rotation: a quarter turn picked per column
TILES = {'MushroomRed': 'mushroom_red_body', 'MushroomBrown': 'mushroom_brown_body', 'MushroomTan': 'mushroom_tan_body',
         'BracketFungus': 'bracket_fungus_body'}


def scale_of(solids):
    """The rectangles of faces that are plain one way take less of the tile (rects())."""
    sc = {('red', 'F'): .4, ('brown', 'F'): .35, ('tan', 'F'): .4, ('stem', 'A'): (.6, .25), ('stem', 'B'): (.6, .25),
          ('red', 'L'): .8, ('brown', 'L'): .5, ('tan', 'L'): .5, ('fungus', 'B'): (1, .4), ('fungus', 'L'): (.4, 1), ('fungus', 'D'): .8,
          ('coral_twig', 'L'): .4, ('coral_stem', 'A'): (.6, .8), ('coral_stem', 'B'): (.6, .8)}
    for s in solids:
        if len(s.levels) == 3 and '/' not in s.kind: sc[(s.kind, 'A', 0)] = sc[(s.kind, 'B', 0)] = (.35, .8)  # a cap's rim, the inner part of a shelf's edge
    return sc


# --- Colours: those of the flat sprites (flora_shapes.py, make_tiles.bracket_fungus) --------------------------------
STEM, STEM_D, SPOT = (240, 230, 212), (204, 192, 174), (252, 234, 214)
CAPS = {'red': ((228, 92, 44), (246, 132, 76), (180, 64, 30)), 'brown': ((150, 100, 60), (186, 134, 86), (110, 72, 42)),
        'tan': ((214, 190, 150), (238, 218, 180), (174, 150, 112))}  # middle, light, dark
FUNGUS, FUNGUS_L, FUNGUS_D = (168, 132, 93), (224, 201, 157), (112, 78, 50)


def _mix(a, b, t): return tuple(round(p + (q - p) * t) for p, q in zip(a, b))


def _diamond(f, p, t, a, b, colour): f.poly([(p - a, t), (p, t - b), (p + a, t), (p, t + b)], colour)


def _paint_stem(f, key):
    f.fill(STEM if key == 'A' else STEM_D)
    f.poly([(.5, 0), (1, 0), (1, 1), (.5, 1)], _mix(STEM, STEM_D, .45 if key == 'A' else .8))


def _paint_shelf(f, key):
    edge = _mix(FUNGUS_L, FUNGUS_D, .6)
    if key == 'U': f.outline(FUNGUS_L); f.outline(FUNGUS, .7); f.outline(_mix(FUNGUS, FUNGUS_D, .16), 2.4)
    elif key == 'D': f.outline(_mix(FUNGUS_D, FUNGUS_L, .25)); f.outline(FUNGUS_D, .8)
    elif key == 'L': f.fill(FUNGUS_L); f.poly([(0, 0), (1, 0), (1, .34), (0, .34)], edge)
    else: f.fill(FUNGUS_L); f.poly([(0, 0), (.34, 0), (.34, 1), (0, 1)], edge)


def _paint_cap(f, s, key, band):
    c, light, dark = CAPS[s.kind]; rim = _mix(dark, (60, 20, 10), .2); own_rim = len(s.levels) == 3
    if key == 'B': rim = _mix(rim, (0, 0, 0), .12)
    if key == 'F':  # the underside: a paler square inside the rim
        f.fill(dark if s.kind == 'tan' else _mix(dark, (60, 30, 20), .25))
        f.poly([(.12, .12), (.88, .12), (.88, .88), (.12, .88)], _mix(dark, STEM_D, .45))
    elif key == 'L':
        f.fill(light); f.poly([(.55, 0), (1, 0), (1, 1), (.75, 1)], _mix(light, c, .55))
        if s.kind == 'red': _diamond(f, .45, .5, .2, .2, SPOT)
    elif own_rim and band == 0: f.fill(rim)
    else:
        lit, dim = (_mix(light, c, .35), c) if key == 'A' else (_mix(c, dark, .35), _mix(c, dark, .7))
        if key == 'B': f.fill(c, .1); f.over = -.12  # its edges in the front's colour: the pixels that alternate there show no dots
        f.fill(lit); f.poly([(.52, 0), (1, 0), (1, 1), (.6, 1)], dim)
        if not own_rim: f.over = .06 if key == 'B' else .1; f.poly([(0, 0), (1, 0), (1, .16), (0, .16)], rim)
        if s.kind == 'red':
            for p, t, r in ((.24, .55, .95), (.72, .5, 1.15)) if key == 'A' else ((.3, .48, 1.1), (.76, .6, .9)):
                r *= .92 / 10.6; _diamond(f, p, t, r, r * f.rect[2] / f.rect[3], SPOT)


def colour(f, s, key, band):
    if s.kind == 'stem': _paint_stem(f, key)
    elif s.kind == 'fungus': _paint_shelf(f, key)
    else: _paint_cap(f, s, key, band)


def coral_colour(tones, paler=False):
    """The colour function of a coral in the three tones of its flat sprite: dark at the foot, pale at the tips, a few
    polyp dots. paler: lifts the pink one off the pink coral block it stands on."""
    lit, mid, sh = (t[:3] for t in tones)
    if paler: lit, mid = _mix(lit, (255, 236, 236), .3), _mix(mid, lit, .35)

    def paint_face(f, s, key, band):
        def g(c): return _mix(c, sh, 0 if key == 'A' else .14)
        if key == 'L': f.fill(_mix(lit, mid, .3)); return
        if s.kind == 'coral_stem': ramp = ((0, _mix(mid, sh, .62)), (1, _mix(mid, sh, .05)))
        else: ramp = ((0, _mix(mid, sh, .4)), (.35, _mix(mid, lit, .1)), (.8, _mix(mid, lit, .8)), (1, lit))
        f.fill(g(ramp[0][1]), .1); steps = 16
        for i in range(steps):
            m = (i + .5) / steps; (t0, c0), (t1, c1) = next((p, q) for p, q in zip(ramp, ramp[1:]) if p[0] <= m <= q[0])
            f.poly([(0, i / steps), (1, i / steps), (1, 1), (0, 1)], g(_mix(c0, c1, (m - t0) / (t1 - t0))))
        if s.kind == 'coral_twig':
            w, h = f.rect[2], f.rect[3]; r = .24 * f.fine
            for p, t in ((.3, .36), (.7, .56)):
                f.poly([(p + r / w * math.cos(k * math.tau / 6), t + r / h * math.sin(k * math.tau / 6)) for k in range(6)], g(_mix(mid, sh, .45)))
    return paint_face


def column_colour(name):
    """The colour function of a piece of a rock column: plain sides whose tone turns with them; an icicle whitens at its point."""
    family = next(f for f in COLUMN_TONES if name.startswith(f)); lit, mid, sh = COLUMN_TONES[family]

    def paint_face(f, s, key, band):
        i, m = s.kind[4:].split('/'); t = int(i) / (int(m) - 1)
        c = _mix(lit, mid, t * 2) if t < .5 else _mix(mid, sh, t * 1.6 - .8)
        if s.kind.startswith('side'): c = _mix(c, sh, .22)
        l, h = s.levels[band], s.levels[band + 1]
        if h[2] - h[1] > l[2] - l[1] + .3: c = _mix(c, sh, .15)  # the lower half of a bulge
        f.fill(c)
        if name == 'IcicleTip':
            for k in range(8): f.poly([(0, .2 + k / 10), (1, .2 + k / 10), (1, 1), (0, 1)], _mix(c, (255, 255, 255), .07 * (k + 1)))
    return paint_face


def column_tile(name):
    """PointedDripstoneBase -> pointed_dripstone_base_body, the flat sprite's name with _body."""
    return ''.join('_' + c.lower() if c.isupper() else c for c in name)[1:] + '_body'


def draw():
    """{tile name: RGBA image} of every layout, for make_tiles.py. A dead coral has the shape of the living one."""
    import coral_shapes
    out = {TILES[n]: paint(solids, colour, scale_of(solids)) for n, solids in LAYOUTS.items() if n in TILES}
    for name, solids in CORALS.items():
        fam = name[len('CoralBranch'):].lower()
        out[f'coral_branch_{fam}_body'] = paint(solids, coral_colour(coral_shapes.TONES[fam], fam == 'pink'), scale_of(solids))
        out[f'coral_branch_dead_{fam}_body'] = paint(solids, coral_colour(coral_shapes.DEAD[fam]), scale_of(solids))
    for name, solids in COLUMNS.items(): out[column_tile(name)] = paint(solids, column_colour(name), scale_of(solids))
    return out


# --- Assets --------------------------------------------------------------------------------------------------------
def _n(v): return str(int(v)) if v == int(v) else repr(v)


def _v(p): return '[%s]' % ', '.join(_n(v) for v in p)


def model(name):
    """The JSON box model of a layout: one plane per face."""
    els = []
    for side, a, z, turns, uv, turn in elements(LAYOUTS[name], scale_of(LAYOUTS[name])):
        rots = ',\n'.join('        {"origin": %s, "axis": "%s", "angle": %s}' % (_v(o), axis, _n(deg)) for o, axis, deg in turns)
        els.append('    {\n      "from": %s, "to": %s,\n%s      "faces": {"%s": {"uv": %s%s, "texture": "#body"}}\n    }' % (
            _v(a), _v(z), '      "rotation": [\n%s\n      ],\n' % rots if rots else '', side, _v(uv), ', "rotation": %d' % turn if turn else ''))
    where = 'out of the back wall towards +Z (the authored front)' if LAYOUTS[name][0].axis == 'z' else 'on the block floor'
    if name in CORALS:
        return ('{\n  "comment": "Written by Docs/Tools/solid_shapes.py: a standing coral, its branches and twigs leaning boxes; every '
                'face is one plane.",\n  "random_rotation": true,\n  "elements": [\n' + ',\n'.join(els) + '\n  ]\n}\n')
    what = 'a piece of a rock column' if name in COLUMNS else 'tapering boxes'
    return ('{\n  "comment": "Written by Docs/Tools/solid_shapes.py: %s %s; every face is one plane, its slanted edges cut '
            'out by the tile.",\n%s  "elements": [\n' % (what, where, '  "random_rotation": true,\n' if name in TURNED else '') + ',\n'.join(els) + '\n  ]\n}\n')


def assets():
    """{file name: text} under Standard/Models/."""
    import box_shapes
    out = {}
    for name in LAYOUTS:
        out[name + '.json'] = model(name); out[name + '.json.meta'] = box_shapes.META.format(box_shapes.guid(name))
    return out


if __name__ == '__main__':
    base = os.path.join(sys.argv[1], 'Assets/Engine/Resources/VoxelDataPackages/Standard/Models'); bad = []
    for name, text in assets().items():
        path = os.path.join(base, name)
        if '--check' in sys.argv:
            if not os.path.exists(path) or open(path, encoding='utf-8', newline='').read().replace('\r\n', '\n') != text: bad.append(name)
        else:
            with open(path, 'w', encoding='utf-8', newline='\n') as out: out.write(text)
    if '--check' in sys.argv: print('differs:', bad or 'none'); sys.exit(1 if bad else 0)
    print(len(assets()), 'files ->', base)
