"""Plants and stone pieces with a body (mushrooms, bracket fungus, standing corals and coral fans, pointed
rock columns): tapering and leaning boxes in place of a cross of two planes.

A Solid is a stack of rectangular levels joined by four sides each, like a mushroom's cap: rim, slope, flat top. The part
between two levels is one box of the model, narrowed or shifted by its `top`, so its sides lean and meet in shared edges and
nothing is cut out by the tile. A solid stands on the floor (axis 'y') or grows out of the back wall z = 0 towards +Z
(axis 'z', for a voxel with facing Horizontal).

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
CLEAR = 1.4    # texels of the square that stays clear
FACES = ('up', 'down', 'south', 'north', 'west', 'east')


class Solid:
    """levels: (h, a0, a1, b0, b1) in texels, h along the axis, a along x, b along z (axis 'y') or y (axis 'z'), about the
    point `at` = (x, z) on the floor or (x, y) on the wall. first / last: whether the solid has a face at its first and
    last level (a stem in a cap needs none). kind: the name its colours are picked by. lean: (rx, rz) tips a standing
    solid about its floor point, then yaw turns it. skip: the names of sides it does not draw, of a standing one.
    y: the height of its foot point; turns: rotations (origin, axis, degrees) in place of lean and yaw."""

    def __init__(self, kind, at, levels, first=False, last=True, lean=(0, 0), yaw=0, axis='y', skip=(), y=0, turns=None):
        self.kind, self.at, self.levels, self.first, self.last = kind, at, levels, first, last
        self.lean, self.yaw, self.axis, self.skip, self.y, self.turns = lean, yaw, axis, skip, y, turns

    def span(self, n):
        """(a0, a1, b0, b1): the widest the faces of band n get."""
        l, h = self.levels[n], self.levels[n + 1]
        return min(l[1], h[1]), max(l[2], h[2]), min(l[3], h[3]), max(l[4], h[4])


def box(kind, at, w, h0, h1, **k):
    return Solid(kind, at, [(h0, -w / 2, w / 2, -w / 2, w / 2), (h1, -w / 2, w / 2, -w / 2, w / 2)], **k)


def _r(v): return round(v, 3) + 0.0


def faces(s):
    """Per face (key, band, side name, width, height); key names its tile rectangle: A front and back, B left and right, U and
    D the upper and lower side of a wall solid, F the first and L the last level. The side names are those of the standing
    box; bands() lays a wall solid's box down, its up towards +Z and its north up."""
    out = []; upright = s.axis == 'y'
    for n, (l, h) in enumerate(zip(s.levels, s.levels[1:])):
        a0, a1, b0, b1 = s.span(n)
        for i, side, key in ((4, 'south', 'A' if upright else 'D'), (3, 'north', 'A' if upright else 'U'), (2, 'east', 'B'), (1, 'west', 'B')):
            if side not in s.skip: out.append((key, n, side, a1 - a0 if i > 2 else b1 - b0, math.hypot(h[0] - l[0], h[i] - l[i])))
    for used, key, n, l, side in ((s.first, 'F', 0, s.levels[0], 'down'), (s.last, 'L', len(s.levels) - 2, s.levels[-1], 'up')):
        if used: out.append((key, n, side, l[2] - l[1], l[4] - l[3]))
    return out


def bands(s):
    """Per band the box (from, to, top or None, rotations)."""
    x, q = s.at; out = []
    if s.turns is not None: turns = s.turns
    elif s.axis == 'y': turns = [((x, s.y, q), a, v) for a, v in (('x', s.lean[0]), ('z', s.lean[1]), ('y', s.yaw)) if v]
    else: turns = [((x, q, 0), 'x', 90)]
    for l, h in zip(s.levels, s.levels[1:]):
        def rect(v): return (_r(x + v[1]), _r(q + v[3]), _r(x + v[2]), _r(q + v[4])) if s.axis == 'y' else (_r(x + v[1]), _r(-v[4]), _r(x + v[2]), _r(-v[3]))
        lo, hi = rect(l), rect(h); up = s.y if s.axis == 'y' else q
        out.append(((lo[0], _r(up + l[0]), lo[1]), (lo[2], _r(up + h[0]), lo[3]), None if lo == hi else hi, turns))
    return out


def form_of(s):
    """Solids of one kind and form share their rectangles, whatever height they start at."""
    return s.kind, s.axis, tuple((_r(l[0] - s.levels[0][0]), *l[1:]) for l in s.levels)


def rects(solids, scale=None):
    """{(solid, key, band): (u, v, w, h)} in texels: shelves of rectangles, at the largest texel density up to 2 that fits.
    Solids of one kind and form share their rectangles; () is the clear square (_bleed). scale: {(kind, key[, band]): factor or (across, up)} for faces that are
    uniform one way (a stem along its height), so the others get the pixels."""
    scale = scale or {}; items = {}; same = {}
    for i, s in enumerate(solids):
        form = form_of(s)
        first = same.setdefault(form, i)
        for key, n, _, w, h in faces(s):
            k = scale.get((s.kind, key, n), scale.get((s.kind, key), 1))
            items[(first, key, n)] = (h * (k[1] if isinstance(k, tuple) else k), w * (k[0] if isinstance(k, tuple) else k))
    d = 2.0
    while d > .2:
        shelves, place = [], {}
        for h, w, k in sorted([(h * d, w * d, k) for k, (h, w) in items.items()] + [(CLEAR, CLEAR, ())], reverse=True):
            for sh in shelves:
                if sh[1] + w + GAP <= 16 and h <= sh[2]: break
            else:
                sh = [sum(o[2] + GAP for o in shelves) + GAP, GAP, h]; shelves.append(sh)
            place[k] = (_r(sh[1]), _r(sh[0]), _r(w), _r(h)); sh[1] += w + GAP
        if sum(o[2] + GAP for o in shelves) + GAP <= 16 and all(p[0] + p[2] <= 16 for p in place.values()): break
        d -= .01
    return {(i, key, n): place[(same[form_of(s)], key, n)] for i, s in enumerate(solids) for key, n, *_ in faces(s)} | {(): place[()]}


def elements(solids, scale=None):
    """[(from, to, top, rotations, {side: uv})] in the terms of the model JSON; the tile's u runs along +x, +z or (left and
    right of a wall solid) +y, its v up, away from the wall, or along +z (of a wall solid +y) on level faces."""
    R = rects(solids, scale); out = []
    for i, s in enumerate(solids):
        uvs = [{} for _ in s.levels[1:]]
        for key, n, side, _, _ in faces(s):
            u, v, w, h = R[(i, key, n)]; u1, v1 = _r(u + w), _r(v + h)
            if s.axis == 'z' and side == 'up': uv = (u, v1, u1, v)
            elif side in (('south', 'west', 'down') if s.axis == 'y' else ('south', 'east')): uv = (u1, v, u, v1)
            else: uv = (u, v, u1, v1)
            uvs[n][side] = uv
        out += [(*b, uv) for b, uv in zip(bands(s), uvs)]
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
    for f, t, top, turns, uvs in elements(solids, scale):
        for side in FACES:
            if side not in uvs: continue
            uv = uvs[side]; p = _corners(side, f, t)
            if top: p = [(top[0 if q[0] < t[0] else 2], q[1], top[1 if q[2] < t[2] else 3]) if q[1] == t[1] else q for q in p]
            a = [_AUTO[side](q) for q in p]
            lo = [min(q[k] for q in a) for k in (0, 1)]; hi = [max(q[k] for q in a) for k in (0, 1)]
            st = [((q[0] - lo[0]) / (hi[0] - lo[0]), (q[1] - lo[1]) / (hi[1] - lo[1])) for q in a]
            out.append(([tuple(v / 16 for v in turned(q, turns)) for q in p],
                        [((uv[0] + x * (uv[2] - uv[0])) / 16, (uv[1] + y * (uv[3] - uv[1])) / 16) for x, y in st]))
    return out


# --- The tile ------------------------------------------------------------------------------------------------------
class Face:
    """One rectangle of the tile while it is painted: at(p, t) is the place p along the face (0 and 1 its leaning edges) and t
    up it (0 its lower edge). The model's own edges bound the face, so what is painted up to one runs on past it, to the
    side of the rectangle and OVER further."""
    OVER = GAP / 2

    def __init__(self, draw, k, rect, lower, upper, fine):
        self.draw, self.k, self.rect, self.lower, self.upper, self.fine = draw, k, rect, lower, upper, fine

    def at(self, p, t):
        u, v, w, h = self.rect; (l0, l1), (h0, h1) = self.lower, self.upper
        x = u - self.OVER if p == 0 else u + w + self.OVER if p == 1 else u + w * ((l0 + (l1 - l0) * p) * (1 - t) + (h0 + (h1 - h0) * p) * t)
        y = v + h * t + (self.OVER if t == 1 else -self.OVER if t == 0 else 0)
        return x * T * self.k, (16 - y) * T * self.k

    def poly(self, pts, colour): self.draw.polygon([self.at(p, t) for p, t in pts], fill=tuple(colour[:3]) + (255,))

    def fill(self, colour): self.poly([(0, 0), (1, 0), (1, 1), (0, 1)], colour)


def _bleed(im, clear):
    """The colours run on into the gaps, so no smaller mip mixes in something clear; only the middle of the clear square
    stays so, which keeps the tile in the cut-out layer's format."""
    import numpy as np
    a = np.array(im); full = a[..., 3] > 0
    while not full.all():
        for axis, step in ((0, 1), (0, -1), (1, 1), (1, -1)):
            b, on = np.roll(a, step, axis), np.roll(full, step, axis)
            edge = [slice(None)] * 2; edge[axis] = 0 if step == 1 else -1; on[tuple(edge)] = False
            new = on & ~full; a[new] = b[new]; full |= new
    a[..., 3] = 255; u, v, w, h = clear; x, y = round((u + w / 2) * T), round(N - (v + h / 2) * T); a[y - 4:y + 4, x - 4:x + 4, 3] = 0
    return Image.fromarray(a)


def paint(solids, colour, scale=None):
    """The tile: colour(face, solid, key, band) paints every rectangle."""
    k = 4; im = Image.new('RGBA', (N * k, N * k), (0, 0, 0, 0)); d = ImageDraw.Draw(im); done = set()
    R = rects(solids, scale); clear = R.pop(())
    for (i, key, n), rect in R.items():
        if rect in done: continue
        done.add(rect); s = solids[i]
        if key in 'FL': f = Face(d, k, rect, (0, 1), (0, 1), 1)
        else:
            sp = s.span(n); c0, c1, lo, hi = (1, 2, *sp[:2]) if key in 'AUD' else (3, 4, *sp[2:])
            at = lambda l: ((l[c0] - lo) / (hi - lo), (l[c1] - lo) / (hi - lo))
            f = Face(d, k, rect, at(s.levels[n]), at(s.levels[n + 1]), rect[2] / (hi - lo))  # tile texels per texel of the solid, across
        colour(f, s, key, n)
    out = im.convert('RGBa').resize((N, N), Image.BOX).convert('RGBA')
    out.putalpha(out.getchannel('A').point(lambda a: 255 if a >= 128 else 0))
    out.paste((0, 0, 0, 0), mask=out.getchannel('A').point(lambda a: 255 - a))
    return _bleed(out, clear)


# --- The layouts ---------------------------------------------------------------------------------------------------
def _sq(h, w): return h, -w / 2, w / 2, -w / 2, w / 2


def _stem(at, w, h): return Solid('stem', at, [_sq(0, w), _sq(h, w)], last=False)


def _cap(kind, at, *levels): return Solid(kind, at, [_sq(h, w) for h, w in levels], first=True)


def _shelf(at, w, d, t=1.5):
    return Solid('fungus', at, [(0, -w / 2, w / 2, -t / 2, t / 2), (d * .55, -w * .46, w * .46, -t / 2, t / 2),
                                (d, -w * .25, w * .25, -t / 2, t / 2)], axis='z')


# Mushrooms: a square stem into a cap with an underside; red and brown with a thick dark rim, three slim tan ones with a
# painted one. Bracket fungus: three half-round shelves out of the trunk.
def _branch(kind, p, tilt, az, length, w, back=0.0):
    """A straight box from p on, tipped by tilt from upright towards az (0 = +Z, 90 = +X): (solid, the point it ends in).
    back: how far it starts behind p, inside the branch it grows from."""
    t, a = math.radians(tilt), math.radians(az); d = (math.sin(t) * math.sin(a), math.cos(t), math.sin(t) * math.cos(a))
    p = tuple(q - e * back for q, e in zip(p, d)); length += back; h0 = p[1] / d[1]  # the length from the floor to p
    at = (round(p[0] - d[0] * h0, 3), round(p[2] - d[2] * h0, 3)); r = w / 2
    return Solid(kind, at, [(round(h, 3), -r, r, -r, r) for h in (h0, h0 + length)], lean=(tilt, 0), yaw=az), tuple(q + e * length for q, e in zip(p, d))


def _fork(p, tilt, az, length, w, twigs):
    """A coral's branch from p on and its twigs (tilt, az, length, w[, place along the branch, 1 = its end])."""
    stem, end = _branch('coral_stem', p, tilt, az, length, w); out = [stem]
    for t, a, l, tw, *at in twigs:
        q = tuple(x + (y - x) * (at[0] if at else 1) for x, y in zip(p, end)); out.append(_branch('coral_twig', q, t, a, l, tw, w * .5)[0])
    return out


STEMS = ('coral_stem', 'fan_arm')


def _outside(solids, i, h, wall, level=0, kinds=STEMS, at=(1, 2)):
    """How far the corners of solid i lie outside every other branch if it starts at height h; the floor (the wall) hides
    those of a branch too. level, kinds, at: the level whose outline is asked, what hides it, and the points along each side."""
    def frame(s):
        x, q = s.at; turns = bands(s)[0][3]; o = turned((x, s.y, q), turns)
        return o, [tuple(b - a for a, b in zip(o, turned((x + e[0], s.y + e[1], q + e[2]), turns))) for e in ((1, 0, 0), (0, 1, 0), (0, 0, 1))]

    (o, axes), l = frame(solids[i]), solids[i].levels[level]; worst = 0; n = len(at) - 1
    for a in (l[1] + (l[2] - l[1]) * k / n for k in range(n + 1)):
        for b in (l[3] + (l[4] - l[3]) * k / n for k in range(n + 1)):
            c = tuple(o[k] + axes[0][k] * a + axes[1][k] * h + axes[2][k] * b for k in range(3)); out = c[2 if wall else 1] if solids[i].kind in STEMS else 99
            for j, s in enumerate(solids):
                if j == i or out <= 0 or s.kind not in kinds: continue
                p, ax = frame(s); u, v, w = (sum((c[k] - p[k]) * e[k] for k in range(3)) for e in ax); l0, l1 = s.levels
                t = min(1, max(0, (v - l0[0]) / (l1[0] - l0[0]))); e = [m + (n - m) * t for m, n in zip(l0, l1)]
                out = min(out, max(l0[0] - v, v - l1[0], e[1] - u, u - e[2], e[3] - w, w - e[4]))
            worst = max(worst, out)
    return worst


def _rooted(solids, wall=False):
    """Every branch starts where the corners of its open end are hidden, in another branch, the floor or the wall: a
    corner that pokes out of the branch it grows from reads as a splinter. One that does so at any start gets a slimmer end.
    A part without a face at its far end must be closed by the parts that grow out of it."""
    starts = []
    for i, s in enumerate(solids):
        full, best = s.levels[0], None
        for slim in (1, .95, .9, .85, .8, .75, .7):
            s.levels[0] = (full[0], *(v * slim for v in full[1:]))
            out, _, h = min((round(_outside(solids, i, h, wall), 2), abs(h - full[0]), h) for h in (full[0] + k / 20 for k in range(-50, 51))
                            if h < s.levels[1][0] - 1)
            if best is None or out < best[0] - .01: best = out, (round(h, 3), *(round(v * slim, 3) for v in full[1:]))
            if out <= .04: break
        s.levels[0] = full; starts.append(best[1])
    for s, l in zip(solids, starts): s.levels[0] = l
    for i, s in enumerate(solids):
        out = 0 if s.last else _outside(solids, i, s.levels[-1][0], wall, -1, {o.kind for o in solids}, range(9))
        assert out <= .04, ('one can look into the open end of a part', s.kind, i, out)
    return solids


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
for _s in CORALS.values(): _rooted(_s)


class _Plane:
    """A leaning plane that parts of a coral fan lie on: its foot (x, y, z), how far it tips from upright towards yaw
    (0 = +Z, 90 = +X)."""

    def __init__(self, foot, lean, yaw): self.foot, self.lean, self.yaw = foot, lean, yaw

    def part(self, kind, levels, t, roll=0, u=0, v=0, off=0, last=True):
        """A flat box, t thick, of levels (h, width) along roll (from up towards the plane's +x side) from the point (u, v)
        of the plane; off: how far it stands off the plane."""
        x, y, z = self.foot
        turns = [((x + u, y + v, z + off), 'z', -roll), (self.foot, 'x', self.lean), (self.foot, 'y', self.yaw)]
        return Solid(kind, (x + u, z + off), [(_r(h), _r(-w / 2), _r(w / 2), -t / 2, t / 2) for h, w in levels], last=last, y=_r(y + v),
                     turns=[(tuple(_r(k) for k in o), a, d) for o, a, d in turns if d])


def _cup(foot, lean, l, w0, a, b, n, grow=0.0, uneven=1.0, t=1.1, wide=1.15):
    """A part of a funnel, n panels from a to b degrees; grow: how much further out the last one reaches, uneven: the length of every other one."""
    d = (b - a) / (n - 1); out = []
    for i in range(n):
        k = l * (1 + grow * i / (n - 1)); w = 2 * k * math.sin(math.radians(lean)) * math.tan(math.radians(d / 2)) * wide
        out.append(_Plane(foot, lean, a + i * d).part('fan_cup', [(-.6, w0), (k * (uneven if i % 2 else 1), w)], t))
    return out


def _sea(foot, lean, yaw, arms, w, curve, foot_w=None):
    """A sea fan: arms (roll, length, its forks (roll, length)) in one plane that bends with the roll."""
    out = []
    for roll, l, forks in arms:
        f = _Plane(foot, lean, yaw + roll * curve); out.append(f.part('fan_arm', [(-.8, w * (foot_w or (1.1 if abs(roll) < 30 else .7))), (l, w * .9)], w * .85, roll))
        u, v = (l - .7) * math.sin(math.radians(roll)), (l - .7) * math.cos(math.radians(roll))
        for (r, l2), t, off in zip(forks, (w * .62, w * .54), (.12, -.12)): out.append(f.part('fan_twig', [(-.3, w * .8), (l2 + .7, w * .52)], t, r, u, v, off))
    return out


def _ribs(foot, lean, yaw, rows, curve, fold):
    """A closed fan: ribs (roll, length, width) side by side, folded a little against each other."""
    return [_Plane(foot, lean + (fold if i % 2 else -fold), yaw + r * curve).part(f'fan_rib{i % 2}', [(-.4, .7), (l, w)], 1, r) for i, (r, l, w) in enumerate(rows)]


def _lobe(foot, lean, yaw, roll, l, w, round_=False):
    """A rounded leaf of a sea fan."""
    levels = [(-1, w * .15), (l * .52, w * .96), (l * .82, w * .86), (l, w * .46)] if round_ else [(-.5, w * .16), (l * .66, w), (l, w * .55)]
    return _Plane(foot, lean, yaw).part('fan_leaf' if round_ else 'fan_lobe', levels, 1.1, roll)


def _reach(s, level):
    """How far from the wall the four corners of a level lie."""
    return [turned((s.at[0] + a, s.y + level[0], s.at[1] + b), s.turns)[2] for a in level[1:3] for b in level[3:]]


def _walled(solids):
    """What grows out of the wall starts with all of its foot behind it, so cut_at_wall can end every side on it."""
    for s in solids:
        if s.kind == 'fan_twig': continue
        while max(_reach(s, s.levels[0])) > -.05: s.levels[0] = (_r(s.levels[0][0] - .05), *s.levels[0][1:])
    for s in solids:
        for l in s.levels[0 if s.kind == 'fan_twig' else 1:]: assert min(_reach(s, l)) > .05, ('a part of a wall fan lies in the wall', s.kind, l, _reach(s, l))
    return solids


# Coral fans: another shape per colour, and another one again on the wall. Yellow: scrolls and half cups (plate corals);
# pink: a forked sea fan; blue: a ribbed fan on the floor, veined leaves on the wall.
FANS = {
    'CoralFanPink': _rooted(_sea((8, 0, 10.2), 14, 20, [(-48, 4.6, ((-68, 4), (-30, 5))), (0, 5.6, ((-15, 5.8), (15, 6))), (48, 4.6, ((31, 5.2), (69, 3.8)))], 2.4, .8)),
    'CoralFanYellow': _cup((7.9, 0, 8.3), 53, 8.2, 2, 0, 220, 5, .06) + _cup((7.9, .8, 8.3), 26, 9.4, 1.8, 200, 400, 4, .18),
    'CoralFanBlue': _ribs((8.5, 0, 10), 20, 20, [(-69, 7.2, 4.4), (-46, 8.9, 5.5), (-23, 10, 5.8), (0, 10.5, 6), (23, 10.1, 5.9), (46, 8.8, 5.4), (69, 7, 4.3)], .5, 1),
    'CoralWallFanPink': _walled(_rooted(_sea((4.4, 3, .1), 34, 0, [(-16, 5.4, ((-38, 4.2), (4, 5.6))), (22, 7, ((6, 5), (38, 5.6))), (62, 6.2, ((46, 5), (84, 4.4)))], 2.1, -.3, .6), True)),
    'CoralWallFanYellow': _walled(_cup((8.5, 4.6, -.9), 44, 9.9, 1, -60, 60, 5, uneven=.93, t=1, wide=1.08) + _cup((5.2, 1.4, -.9), 52, 6.1, .8, -48, 32, 3, uneven=.93, t=1, wide=1.08)),
    'CoralWallFanBlue': _walled([_lobe((8, 3, -.1), *o) for o in ((30, 0, 8, 12, 7.4, True), (27, -5, -29, 9.8, 6.4, True), (47, 3, 47, 8.4, 5.4), (56, 0, -53, 7.5, 4.8))]),
}


def _ring(levels, sides, yaw=0, at=(8, 8), kind='ring'):
    """A regular polygon of sides (4 or 6) faces whose size and middle change with the height: levels (h, width between two
    opposite faces, dx, dz). Two opposite faces are one Solid each, turned about the point at."""
    k = math.tan(math.pi / sides) / 2; out = []
    for i in range(sides // 2):
        y = i * 360 / sides + yaw; c, d = math.cos(math.radians(y)), math.sin(math.radians(y)); lv = []
        for h, w, dx, dz in levels:
            u, v = dx * c - dz * d, dx * d + dz * c; lv.append((h, u - w * k, u + w * k, v - w / 2, v + w / 2))
        out.append(Solid(f'{kind}{i}/{sides // 2}', at, lv, last=False, yaw=y, skip=('west', 'east')))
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
LAYOUTS.update(FANS)
LAYOUTS.update(COLUMNS)
TURNED = {'MushroomRed', 'MushroomBrown', 'MushroomTan', *CORALS, *COLUMNS, 'CoralFanPink', 'CoralFanYellow', 'CoralFanBlue'}  # random_rotation: a quarter turn picked per column
TILES = {'MushroomRed': 'mushroom_red_body', 'MushroomBrown': 'mushroom_brown_body', 'MushroomTan': 'mushroom_tan_body',
         'BracketFungus': 'bracket_fungus_body'}


FAN_KINDS = ('fan_cup', 'fan_arm', 'fan_twig', 'fan_rib0', 'fan_rib1', 'fan_lobe', 'fan_leaf')


def scale_of(solids):
    """The rectangles of faces that are plain one way take less of the tile (rects())."""
    sc = {('red', 'F'): .4, ('brown', 'F'): .35, ('tan', 'F'): .4, ('stem', 'A'): (.6, .25), ('stem', 'B'): (.6, .25),
          ('red', 'L'): .8, ('brown', 'L'): .5, ('tan', 'L'): .5, ('fungus', 'B'): (1, .4), ('fungus', 'L'): (.4, 1), ('fungus', 'D'): .8,
          ('coral_twig', 'L'): .4, ('coral_stem', 'L'): .3, ('coral_stem', 'A'): (.6, .8), ('coral_stem', 'B'): (.6, .8),
          **{(k, 'L'): .4 if k[:6] in ('fan_ar', 'fan_tw', 'fan_ri') else .5 for k in FAN_KINDS}, **{(k, 'B'): (1, .5) for k in FAN_KINDS}}
    for s in solids:
        if len(s.levels) == 3 and '/' not in s.kind and s.kind not in FAN_KINDS: sc[(s.kind, 'A', 0)] = sc[(s.kind, 'B', 0)] = (.35, .8)  # a cap's rim, the inner part of a shelf's edge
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


def _paint_shelf(f, key, band):
    """Upper and lower side in rings along the shelf's edge, the front in its light tone with a dark lower line."""
    edge = _mix(FUNGUS_L, FUNGUS_D, .6)
    if key in 'UD':
        rings = ((0, FUNGUS_L), (.7, FUNGUS), (2.4, _mix(FUNGUS, FUNGUS_D, .16))) if key == 'U' else ((0, _mix(FUNGUS_D, FUNGUS_L, .25)), (.8, FUNGUS_D))
        u, v, w, h = f.rect
        for inset, c in rings:
            if inset == 0: f.fill(c); continue
            # the ring's distance from the leaning sides is measured across the shelf; the front one ends the upper band only
            def side(t): lo, hi = (f.lower[k] + (f.upper[k] - f.lower[k]) * t for k in (0, 1)); return max(.02, inset * f.fine / w / (hi - lo))
            t = 1 if band == 0 else max(.05, 1 - inset * f.fine / h)
            f.poly([(side(0), 0), (1 - side(0), 0), (1 - side(t), t), (side(t), t)], c)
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
        f.fill(lit); f.poly([(.52, 0), (1, 0), (1, 1), (.6, 1)], dim)
        if not own_rim: f.poly([(0, 0), (1, 0), (1, .16), (0, .16)], rim)
        if s.kind == 'red':
            for p, t, r in ((.24, .55, .95), (.72, .5, 1.15)) if key == 'A' else ((.3, .48, 1.1), (.76, .6, .9)):
                r *= .92 / 10.6; _diamond(f, p, t, r, r * f.rect[2] / f.rect[3], SPOT)


def colour(f, s, key, band):
    if s.kind == 'stem': _paint_stem(f, key)
    elif s.kind == 'fungus': _paint_shelf(f, key, band)
    else: _paint_cap(f, s, key, band)


def coral_colour(tones, paler=False):
    """The colour function of a coral in the three tones of its flat sprite: dark at the foot, pale at the tips, a few
    polyp dots. paler: lifts the pink one off the pink coral block it stands on."""
    lit, mid, sh = (t[:3] for t in tones)
    if paler: lit, mid = _mix(lit, (255, 236, 236), .3), _mix(mid, lit, .35)

    def paint_face(f, s, key, band):
        def g(c): return _mix(c, sh, 0 if key == 'A' else .14)
        if key == 'L': f.fill(_mix(lit, mid, .3) if s.kind == 'coral_twig' else _mix(mid, sh, .05)); return
        if s.kind == 'coral_stem': ramp = ((0, _mix(mid, sh, .62)), (1, _mix(mid, sh, .05)))
        else: ramp = ((0, _mix(mid, sh, .4)), (.35, _mix(mid, lit, .1)), (.8, _mix(mid, lit, .8)), (1, lit))
        f.fill(g(ramp[0][1])); steps = 16
        for i in range(steps):
            m = (i + .5) / steps; (t0, c0), (t1, c1) = next((p, q) for p, q in zip(ramp, ramp[1:]) if p[0] <= m <= q[0])
            f.poly([(0, i / steps), (1, i / steps), (1, 1), (0, 1)], g(_mix(c0, c1, (m - t0) / (t1 - t0))))
        if s.kind == 'coral_twig':
            w, h = f.rect[2], f.rect[3]; r = .24 * f.fine
            for p, t in ((.3, .36), (.7, .56)):
                f.poly([(p + r / w * math.cos(k * math.tau / 6), t + r / h * math.sin(k * math.tau / 6)) for k in range(6)], g(_mix(mid, sh, .45)))
    return paint_face


def fan_colour(tones, paler=False):
    """The colour function of a coral fan: dark at the foot, pale at the rim; veins on the front and back of a leaf.
    paler: as coral_colour."""
    lit, mid, sh = (t[:3] for t in tones)
    if paler: lit, mid = _mix(lit, (255, 236, 236), .3), _mix(mid, lit, .35)
    # tones along the part, 1 = sh, -1 = lit: from, to[, the height the rim starts at, its tone]; one entry per band
    ramps = {'fan_cup': [(.5, -.5, .88, -.85)], 'fan_arm': [(.7, .05)], 'fan_twig': [(.05, -.95)], 'fan_rib0': [(.75, -.25, .86, -.95)],
             'fan_rib1': [(.91, -.09, .86, -.95)], 'fan_lobe': [(.6, .02), (0, -.35, .74, -.9)], 'fan_leaf': [(.6, .1), (.1, -.25), (-.7, -.95)]}

    def paint_face(f, s, key, band):
        def g(v): return _mix(_mix(mid, sh if v > 0 else lit, min(1, abs(v))), sh, .16 if key == 'B' else 0)
        def line(p0, t0, p1, t1, d): f.poly([(p0 - d, t0), (p0 + d, t0), (p1 + d * .7, t1), (p1 - d * .7, t1)], g(-.7))
        if key == 'L': f.fill(g(ramps[s.kind][-1][1]) if s.kind == 'fan_arm' else lit); return  # an arm ends in a fork, not in a tip
        a, b, *rim = ramps[s.kind][band]; steps = 10; f.fill(g(a))
        for i in range(1, steps): f.poly([(0, i / steps), (1, i / steps), (1, 1), (0, 1)], g(a + (b - a) * i / (steps - 1)))
        if rim: f.poly([(0, rim[0]), (1, rim[0]), (1, 1), (0, 1)], g(rim[1]))
        if key == 'A' and s.kind in ('fan_lobe', 'fan_leaf') and band < 2:
            line(.5, 0, .5, (1, .9 if s.kind == 'fan_leaf' else .74)[band], (.065, .05)[band])
            if band == 0:
                for p in (.18, .82): line(.5, .28, p, .95, .055)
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
    for name, solids in FANS.items():
        fam = name.split('Fan')[1]; place = 'coral_wall_fan' if 'Wall' in name else 'coral_fan'
        for dead, tones in (('', coral_shapes.TONES), ('_dead', coral_shapes.DEAD)):
            out[f'{place}{dead}_{fam.lower()}_body'] = paint(solids, fan_colour(tones[fam.lower()], fam == 'Pink' and not dead), scale_of(solids))
    for name, solids in COLUMNS.items(): out[column_tile(name)] = paint(solids, column_colour(name), scale_of(solids))
    return out


# --- Assets --------------------------------------------------------------------------------------------------------
def _n(v): return str(int(v)) if v == int(v) else repr(v)


def _v(p): return '[%s]' % ', '.join(_n(v) for v in p)


def _steps(turns):
    """The rotations of an element as the game reads them: each under 90 degrees, a bigger turn in equal parts."""
    for o, axis, deg in turns:
        deg = (deg + 180) % 360 - 180; n = int(abs(deg) // 90) + 1
        yield from [(o, axis, round(deg / n, 6))] * n


def model(name):
    """The JSON box model of a layout: one box per band of a solid."""
    els = []
    for a, z, top, turns, uvs in elements(LAYOUTS[name], scale_of(LAYOUTS[name])):
        rots = ',\n'.join('        {"origin": %s, "axis": "%s", "angle": %s}' % (_v(o), axis, _n(deg)) for o, axis, deg in _steps(turns))
        look = ',\n'.join('        "%s": {"uv": %s, "texture": "#body"}' % (side, _v(uvs[side])) for side in FACES if side in uvs)
        els.append('    {\n      "from": %s, "to": %s,%s\n%s      "faces": {\n%s\n      }\n    }' % (
            _v(a), _v(z), ' "top": %s,' % _v(top) if top else '', '      "rotation": [\n%s\n      ],\n' % rots if rots else '', look))
    where = 'out of the back wall towards +Z (the authored front)' if LAYOUTS[name][0].axis == 'z' else 'on the block floor'
    if name in CORALS:
        return ('{\n  "comment": "Written by Docs/Tools/solid_shapes.py: a standing coral, its branches and twigs leaning boxes'
                '.",\n  "random_rotation": true,\n  "elements": [\n' + ',\n'.join(els) + '\n  ]\n}\n')
    if name in FANS:
        return ('{\n  "comment": "Written by Docs/Tools/solid_shapes.py: a coral fan, %s.",\n  "%s": true,\n  "elements": [\n' % (
            ('out of the back wall towards +Z (the authored front)', 'cut_at_wall') if 'Wall' in name else ('on the block floor', 'random_rotation'))
                + ',\n'.join(els) + '\n  ]\n}\n')
    what = 'a piece of a rock column' if name in COLUMNS else 'tapering boxes'
    return ('{\n  "comment": "Written by Docs/Tools/solid_shapes.py: %s %s, each box narrowed or '
            'shifted to its top.",\n%s  "elements": [\n' % (what, where, '  "random_rotation": true,\n' if name in TURNED else '') + ',\n'.join(els) + '\n  ]\n}\n')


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
