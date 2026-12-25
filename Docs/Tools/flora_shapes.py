"""The cross-plant sprites (grass, flowers, mushrooms, rocks, wheat, sea plants), drawn from plain geometric shapes in
the block style: straight-edged triangles, regular polygons, bars, squares and strap leaves, each split into a lit
left and a shaded right half. 128 x 128, drawn at 4x and box-filtered, alpha in 16 steps like the Kenney sprites.

draw() returns {tile name: RGBA image}. The biome-tinted tiles (*_tint) come out grey; make_tint_tiles.py scales their
grey to the tint mean, make_tiles.py writes the others as they are."""
import math
import random

from PIL import Image, ImageDraw

N = 128

# --- drawing -------------------------------------------------------------------------------------------------------


def sprite(shapes, h=N):
    """[(kind, data, colour)], 'poly' points or 'ell' (cx, cy, rx, ry); 4x supersampled, box-filtered, 16 alpha steps.
    A fully transparent colour cuts a hole into what is drawn before it. h: the canvas height."""
    k = 4; im = Image.new('RGBA', (N * k, h * k), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    for kind, data, col in shapes:
        if kind == 'poly': d.polygon([(x * k, y * k) for x, y in data], fill=col)
        else:
            cx, cy, rx, ry = data; d.ellipse([(cx - rx) * k, (cy - ry) * k, (cx + rx) * k, (cy + ry) * k], fill=col)
    out = im.convert('RGBa').resize((N, h), Image.BOX).convert('RGBA'); px = out.load()
    for y in range(h):
        for x in range(N):
            r, g, b, a = px[x, y]
            px[x, y] = (r, g, b, min(255, round(a / 16) * 16) if a < 248 else 255) if a else (0, 0, 0, 0)
    return out


def sprite_tall(shapes):
    """A plant on the tall cross (two blocks high, one voxel): drawn on a 128 x 256 canvas and squeezed to 128 x 128,
    the quads stretch it back."""
    return sprite(shapes, 2 * N).resize((N, N), Image.BOX)


def shade_base(im, f0=.86, reach=.45):
    """The plant a little darker towards the ground: RGB times f0 at the bottom row, easing to 1 at reach (a share of
    the tile height from the bottom), so it grows out of shade like a clump of grass."""
    out = im.copy(); px = out.load(); h = im.height
    for y in range(h):
        t = min(1.0, (h - 1 - y) / (reach * h)); f = f0 + (1 - f0) * t * t * (3 - 2 * t)
        if f >= 1: continue
        for x in range(im.width):
            r, g, b, a = px[x, y]
            if a: px[x, y] = (round(r * f), round(g * f), round(b * f), a)
    return out


def sprite_wrap(shapes):
    """A column plant: every shape drawn also one tile up and down, so the tile repeats seamlessly in y."""
    out = []
    for kind, data, col in shapes:
        for oy in (-N, 0, N): out.append((kind, [(x, y + oy) for x, y in data], col))
    return sprite(out)


def sh(c, f): return tuple(min(255, round(v * f)) for v in c[:3]) + (255,)


def grey(v): return (v, v, v, 255)


def facet_tri(tip, bl, br, light, dark):
    """A triangle split from its tip to the middle of its base: left lit, right shaded."""
    m = ((bl[0] + br[0]) / 2, (bl[1] + br[1]) / 2)
    return [('poly', [tip, bl, m], light), ('poly', [tip, m, br], dark)]


def blade(x, top, w, lean, light, dark, base=N + 1):
    return facet_tri((x + lean, top), (x - w / 2, base), (x + w / 2, base), light, dark)


def bar(x0, y0, x1, y1, w, col):
    dx, dy = x1 - x0, y1 - y0; l = math.hypot(dx, dy); nx, ny = -dy / l * w / 2, dx / l * w / 2
    return [('poly', [(x0 - nx, y0 - ny), (x1 - nx, y1 - ny), (x1 + nx, y1 + ny), (x0 + nx, y0 + ny)], col)]


def leafy(pts, widths, light, dark):
    """A blade along the polyline pts with a width per point (0 = pointed); left half lit, right half shaded."""
    n = len(pts); nor = []
    for i in range(n):
        a, b = pts[max(0, i - 1)], pts[min(n - 1, i + 1)]
        dx, dy = b[0] - a[0], b[1] - a[1]; l = math.hypot(dx, dy); nor.append((-dy / l, dx / l))
    L = [(p[0] - nx * w / 2, p[1] - ny * w / 2) for p, (nx, ny), w in zip(pts, nor, widths)]
    R = [(p[0] + nx * w / 2, p[1] + ny * w / 2) for p, (nx, ny), w in zip(pts, nor, widths)]
    s = []
    for i in range(n - 1):
        s += [('poly', [L[i], L[i + 1], pts[i + 1], pts[i]], light), ('poly', [pts[i], pts[i + 1], R[i + 1], R[i]], dark)]
    return s


def pblade(pts, w0, light, dark, w1=0.0):
    """leafy() with the width falling evenly from w0 at the base to w1 at the tip."""
    n = len(pts); return leafy(pts, [w0 + (w1 - w0) * i / (n - 1) for i in range(n)], light, dark)


def facet_bar(x0, y0, x1, y1, w, light, dark):
    return pblade([(x0, y0), (x1, y1)], w, light, dark, w)


def stem(pts, w, light, dark): return leafy(pts, [w] * len(pts), light, dark)


def strap(x0, base, x1, ymid, x2, top, w, light, dark):
    """A broad strap leaf: base, a bend, then a short point instead of a long spike."""
    dx, dy = x2 - x1, top - ymid; l = math.hypot(dx, dy); ux, uy = dx / l, dy / l
    neck = (x2 - ux * w * .9, top - uy * w * .9)
    return leafy([(x0, base), (x1, ymid), neck, (x2, top)], [w, w * .9, w * .75, 0], light, dark)


def sleaf(x, y, side, l, w, light, dark, rise=.6):
    """A strap leaf from a stem point (x, y) out to side (-1 / 1)."""
    return strap(x, y, x + side * l * .35, y - l * rise * .2, x + side * l, y - l * rise, w, light, dark)


def leaf_tri(x, y, side, l, w, light, dark):
    """A triangle leaf on a stem at (x, y), pointing up and out to side (-1 / 1)."""
    return facet_tri((x + side * l, y - l * .7), (x, y - w / 2), (x, y + w / 2), light, dark)


def sq(cx, cy, r, light, dark):
    """A square stood on its corner, the left half lit."""
    return [('poly', [(cx, cy - r), (cx, cy + r), (cx - r, cy)], light), ('poly', [(cx, cy - r), (cx + r, cy), (cx, cy + r)], dark)]


def ngon(cx, cy, r, n, rot=-90):
    return [(cx + r * math.cos(math.radians(rot + 360 * i / n)), cy + r * math.sin(math.radians(rot + 360 * i / n))) for i in range(n)]


def clip_left(pts, cx):
    """The part of the convex polygon pts left of x = cx."""
    out = []
    for i in range(len(pts)):
        a, b = pts[i], pts[(i + 1) % len(pts)]
        ia, ib = a[0] <= cx, b[0] <= cx
        if ia: out.append(a)
        if ia != ib:
            t = (cx - a[0]) / (b[0] - a[0]); out.append((cx, a[1] + t * (b[1] - a[1])))
    return out


def gon(cx, cy, r, n, light, dark, rot=-90):
    """A regular n-gon, its left half lit."""
    p = ngon(cx, cy, r, n, rot); return [('poly', p, dark), ('poly', clip_left(p, cx), light)]


def hex_ear(x, top, l, w, light, dark):
    """A tall hexagon (an ear of grain or a seed head), its left half lit."""
    p = [(x, top), (x + w / 2, top + w * .7), (x + w / 2, top + l - w * .7), (x, top + l), (x - w / 2, top + l - w * .7), (x - w / 2, top + w * .7)]
    return [('poly', p, dark), ('poly', clip_left(p, x), light)]


def grain_ear(x, top, r, light, dark):
    """An ear of six hexagon grains in three pairs (the lobed outline of the Kenney wheat); top = its top edge, r = the
    grain radius."""
    dx, dy = r * .95, r * 1.55; s = []
    for i in range(3):
        for sd in (-1, 1): s += gon(x + sd * dx, top + r + i * dy, r, 6, light, dark)
    return s


def mush(x, base, w, h, sw, shh, f, cap, spots=(), cone=False):
    """A mushroom: a two-tone stem, a trapezoid (or cone) cap with a lit, a mid and a shaded part, square spots."""
    c, cl, cd = cap; s = []
    s += [('poly', [(x - sw / 2, base), (x - sw / 2, base - shh), (x, base - shh), (x, base)], sh(WHITE_STEM, f)),
          ('poly', [(x, base), (x, base - shh), (x + sw / 2, base - shh), (x + sw / 2, base)], sh(WHITE_STEM_D, f))]
    y0 = base - shh; top = y0 - h
    if cone:
        s += [('poly', [(x - w / 2, y0), (x, top), (x, y0)], sh(cl, f)), ('poly', [(x, top), (x + w / 2, y0), (x, y0)], sh(cd, f)),
              ('poly', [(x - w / 2, y0), (x + w / 2, y0), (x + w / 2 - 2, y0 + 4), (x - w / 2 + 2, y0 + 4)], sh(cd, f * .85))]
    else:
        s += [('poly', [(x - w / 2, y0), (x - w * .3, top), (x + w * .3, top), (x + w / 2, y0)], sh(cd, f)),
              ('poly', [(x - w / 2, y0), (x - w * .3, top), (x + w * .05, top), (x - w * .05, y0)], sh(cl, f)),
              ('poly', [(x - w * .05, y0), (x + w * .05, top), (x + w * .3, top), (x + w * .38, y0 - h * .4), (x + w * .1, y0)], sh(c, f)),
              ('poly', [(x - w / 2, y0), (x + w / 2, y0), (x + w / 2 - 3, y0 + 5), (x - w / 2 + 3, y0 + 5)], sh(cd, f * .85))]
    for dx, dy, r in spots:
        cx, cy, rr = x + w * dx, y0 - h * dy, w * r
        s.append(('poly', [(cx, cy - rr), (cx + rr, cy), (cx, cy + rr), (cx - rr, cy)], sh(SPOT, f)))
    return s


# --- colours -------------------------------------------------------------------------------------------------------
G = {'l': grey(222), 'm': grey(210), 'd': grey(198), 'b': grey(188)}  # tinted plants, low contrast: the biome colours
STEM, STEM_D = (46, 168, 88, 255), (32, 126, 66, 255)
CAP, CAP_L, CAP_D = (228, 92, 44, 255), (246, 132, 76, 255), (180, 64, 30, 255)
SPOT = (252, 234, 214, 255); WHITE_STEM, WHITE_STEM_D = (240, 230, 212, 255), (204, 192, 174, 255)
ROCK, ROCK_L, ROCK_D = (150, 162, 168, 255), (186, 196, 200, 255), (114, 124, 130, 255)
WOOD, WOOD_L, WOOD_D = (158, 106, 60, 255), (190, 138, 86, 255), (118, 78, 44, 255)
MOSS, MOSS_L = (52, 170, 92, 255), (90, 200, 118, 255)
BROWN, BROWN_L, BROWN_D = (170, 120, 66, 255), (198, 150, 94, 255), (124, 86, 48, 255)
YC = ((252, 212, 64, 255), (224, 164, 40, 255))
PETAL_WHITE = ((250, 250, 244, 255), (206, 210, 208, 255))
BLUE_L, BLUE_D = (124, 156, 248, 255), (66, 92, 196, 255); BLUE_EYE = ((222, 230, 252, 255), (176, 190, 236, 255))
WG, WG_L, WG_D = (104, 178, 72, 255), (140, 204, 96, 255), (76, 138, 54, 255)
YG_L, YG_D = (204, 214, 112, 255), (128, 146, 56, 255)
WH_L, WH_D = (248, 216, 124, 255), (190, 148, 58, 255)


# --- plants --------------------------------------------------------------------------------------------------------
def _straps(spec, h, light, dark):
    """Strap blades (x0, x1, x2, mid, top, w) on a canvas h high; mid and top are given for a 128 high canvas."""
    s = []; B = h + 1; k = h / N
    for x0, x1, x2, mid, top, w in spec: s += strap(x0, B, x1, B - (N - mid) * k, x2, B - (N - top) * k, w, light, dark)
    return s


_THIN_BACK = ((24, 20, 10, 84, 62, 10), (104, 108, 118, 80, 58, 10))
_THIN_FRONT = ((44, 40, 30, 72, 34, 12), (66, 66, 70, 62, 20, 12), (88, 92, 102, 74, 40, 12), (58, 56, 48, 100, 78, 10))
_THIN_OUTER = ((12, 6, -2, 104, 92, 9), (116, 122, 130, 104, 90, 9))  # fill the block width


def _grass(): return shade_base(sprite(_straps(_THIN_BACK + _THIN_OUTER, N, G['d'], G['b']) + _straps(_THIN_FRONT, N, G['l'], G['m'])))


def _tall_grass():  # one voxel on the tall cross
    s = []; B = 2 * N + 1
    for x0, x1, x2, mid, top, w in ((20, 16, 6, 130, 80, 12), (108, 112, 122, 120, 72, 12), (64, 60, 52, 120, 52, 12),
                                   (14, 8, 0, 226, 200, 10), (114, 120, 128, 226, 196, 10), (30, 26, 16, 214, 178, 10),
                                   (98, 102, 112, 214, 174, 10)):  # three tall back blades, four short ones round the base
        s += strap(x0, B, x1, mid, x2, top, w, G['d'], G['b'])
    for x0, x1, x2, mid, top, w in ((38, 34, 22, 110, 40, 14), (62, 64, 70, 90, 14, 14), (86, 90, 104, 104, 32, 14),
                                   (50, 46, 36, 170, 118, 12), (78, 82, 92, 176, 128, 12)):
        s += strap(x0, B, x1, mid, x2, top, w, G['l'], G['m'])
    return shade_base(sprite_tall(s), reach=.3)


def _swamp_grass():  # sedge straps arching outward, two rush stems with blunt dark tips
    s = []
    for x0, x1, x2, mid, top, w in ((52, 40, 14, 64, 74, 11), (76, 88, 116, 62, 72, 11)): s += strap(x0, N + 1, x1, mid, x2, top, w, G['d'], G['b'])
    for x, top in ((50, 16), (80, 24)):
        s += facet_bar(x, N + 1, x, top + 14, 5, G['m'], G['d'])
        s += [('poly', [(x - 3, top), (x + 3, top), (x + 3, top + 16), (x - 3, top + 16)], grey(round(G['b'][0] * .8)))]
    for x0, x1, x2, mid, top, w in ((60, 46, 24, 66, 54, 12), (68, 82, 104, 62, 50, 12), (64, 62, 70, 52, 28, 11), (40, 30, 10, 94, 100, 10),
                                   (88, 98, 118, 94, 98, 10)):
        s += strap(x0, N + 1, x1, mid, x2, top, w, G['l'], G['m'])
    return shade_base(sprite(s))


def _cattail(x, top):
    b = G['b'][0]
    return facet_bar(x, top, x, top + 8, 2, G['b'], G['b']) + [
        ('poly', [(x - 6, top + 8), (x, top + 8), (x, top + 34), (x - 6, top + 34)], grey(round(b * .62))),
        ('poly', [(x, top + 8), (x + 6, top + 8), (x + 6, top + 34), (x, top + 34)], grey(round(b * .5)))]


def _reeds():  # straight stems with dark cattail heads, strap leaves with short points
    s = []
    for x0, x1, x2, mid, top, w in ((24, 20, 12, 84, 46, 10), (104, 108, 116, 80, 42, 10)): s += strap(x0, N + 1, x1, mid, x2, top, w, G['d'], G['b'])
    for x, top in ((40, 12), (64, 6), (88, 18)): s += facet_bar(x, N + 1, x, top + 34, 5, G['m'], G['d']) + _cattail(x, top)
    for x0, x1, x2, mid, top, w in ((52, 48, 40, 80, 32, 10), (76, 80, 88, 84, 42, 10), (32, 28, 20, 100, 66, 10), (96, 100, 108, 100, 70, 10)):
        s += strap(x0, N + 1, x1, mid, x2, top, w, G['l'], G['m'])
    return shade_base(sprite(s))


# The leaves of the tall reeds' top: (stem x, foot y, side, length, how far the tip leans out, width, back)
_TALL_REED_LEAVES = ((40, 126, -1, 86, 21, 9.5, True), (88, 106, 1, 72, 21, 9.5, True), (64, 118, -1, 84, 14, 9.5, False),
                     (64, 88, 1, 48, 13, 9, False), (40, 95, -1, 37, 11, 8, False), (88, 126, 1, 62, 13, 9, False))


# The strap leaves above the water, on a canvas two blocks high whose foot is the block below the top
_TALL_REED_STRAPS = ((40, 254, -1, 186, 26, 10.5, True), (88, 250, 1, 162, 26, 10.5, True), (64, 254, -1, 166, 16, 10.5, False),
                     (64, 230, 1, 158, 15, 10, False), (40, 212, -1, 92, 18, 10, False), (88, 198, 1, 88, 17, 10, False))


def _reed_leaves(spec):
    """{back: shapes}: leaves that part from their stem and lean out."""
    leaves = {True: [], False: []}
    for x, y, side, l, out, w, back in spec:
        leaves[back] += leafy([(x, y), (x + side * out * .14, y - l * .16), (x + side * out * .56, y - l * .58),
                               (x + side * out * .84, y - l * .87), (x + side * out, y - l)], [1, w * .8, w, w * .8, 0],
                              G['d' if back else 'l'], G['b' if back else 'm'])
    return leaves


def _tall_reed_straps():
    """The dry form of the lower part, on a cross two blocks high: the stems in the lower block and long strap leaves from its foot
    over the joint into the top. The first 6 px above the joint repeat the top's own foot, stems and leaves: ending on the joint, the
    stems left a hairline gap close up, and running on alone they cut the feet of the top's leaves. Each half is shaded like the part it stands in or in front of, so no step shows. Squeezed to
    128 x 128, the quads stretch it back."""
    leaves = _reed_leaves(_TALL_REED_STRAPS)
    im = sprite(leaves[True] + [q for x in (40, 64, 88) for q in facet_bar(x, 2 * N + 8, x, N, 7, G['m'], G['d'])] + leaves[False], 2 * N)
    foot = (0, N - 6, N, N); im.paste(sprite(leaves[True] + _tall_reed_top() + leaves[False], 2 * N).crop(foot), foot)
    out = Image.new('RGBA', im.size)
    out.paste(shade_base(im.crop((0, 0, N, N)), .93, .6), (0, 0)); out.paste(shade_base(im.crop((0, N, N, 2 * N)), .93, math.inf), (0, N))
    return out.resize((N, N), Image.BOX)


def _tall_reed_top():
    """The shapes of the top part, on a canvas one block high."""
    leaves = _reed_leaves(_TALL_REED_LEAVES)
    heads = ((40, 12), (64, 4), (88, 18)); s = leaves[True]
    for x, t in heads: s += leafy([(x, N + 8), (x, 118), (x, 92), (x, t + 34)], [7, 7, 5, 5], G['m'], G['d'])
    for x, t in heads: s += _cattail(x, t)
    return s + leaves[False]


def _tall_reeds(top):
    """The short reed grown tall, on its three stems. The lower part repeats in y: bare stems, 7 px wide because the leaves still
    wrap them, as cattails look under water. In the top the leaves part from the stems one above the other and fan up
    beside the cattails, and the stems thin to the short reed's 5 px. The lower part is evenly a little darker, the top eases
    to that tone at its foot."""
    if not top:
        return shade_base(sprite([q for x in (40, 64, 88) for q in facet_bar(x, N + 8, x, -8, 7, G['m'], G['d'])]), .93, math.inf)
    return shade_base(sprite(_tall_reed_top()), .93, .6)


def _dry_grass():  # thin strap blades and three seed stalks with small hexagon heads
    s = []
    for x0, x1, x2, mid, top, w in ((24, 20, 10, 100, 76, 9), (104, 108, 118, 96, 72, 9)): s += strap(x0, N + 1, x1, mid, x2, top, w, G['d'], G['b'])
    for x, top in ((40, 18), (72, 10), (98, 26)):
        s += stem([(x, N + 1), (x + 2, top + 40), (x, top + 18)], 3, G['m'], G['d']) + hex_ear(x, top, 22, 9, G['l'], G['m'])
    for x0, x1, x2, mid, top, w in ((36, 32, 20, 92, 58, 10), (58, 58, 62, 84, 46, 10), (84, 88, 100, 90, 56, 10), (52, 48, 38, 108, 90, 9)):
        s += strap(x0, N + 1, x1, mid, x2, top, w, G['l'], G['m'])
    return shade_base(sprite(s))


def blunt(x, y, ang, l, w, light, dark):
    """A short leaflet from (x, y) along ang (degrees, 0 = up) with a cut, blunt end."""
    a = math.radians(ang); ux, uy = math.sin(a), -math.cos(a)
    return leafy([(x, y), (x + ux * l * .55, y + uy * l * .55), (x + ux * l, y + uy * l)], [w * .7, w, w * .6], light, dark)


def _fern():  # three fronds, blunt leaflets in pairs, smaller towards the tip
    s = []
    for x0, ang, length, tn in ((64, -38, 84, ('d', 'b')), (64, 40, 86, ('d', 'b')), (64, -4, 108, ('l', 'm'))):
        a = math.radians(ang); ux, uy = math.sin(a), -math.cos(a); lt, dk = G[tn[0]], G[tn[1]]
        s += facet_bar(x0, N, x0 + ux * length, N + uy * length, 4, lt, dk)
        for i in range(5):
            t = .22 + i * .16; cx, cy = x0 + ux * length * t, N + uy * length * t; ll = 26 * (1 - t * .6)
            for side in (-1, 1): s += blunt(cx, cy, ang + side * 62, ll, ll * .5, lt, dk)
        s += blunt(x0 + ux * length, N + uy * length, ang, 12, 8, lt, dk)
    return sprite(s)


def _dead_grass():  # brown thin straps like the green grass, the same low contrast
    c = lambda k: sh(BROWN_L, G[k][0] / 222)
    return shade_base(sprite(_straps(_THIN_BACK, N, c('d'), c('b')) + _straps(_THIN_FRONT, N, c('l'), c('m'))))


def _dead_bush():
    s = []
    segs = [(64, N, 60, 96, 9), (60, 96, 38, 66, 7), (60, 96, 84, 58, 7), (38, 66, 22, 50, 5), (38, 66, 46, 38, 5),
            (84, 58, 104, 44, 5), (84, 58, 78, 30, 5), (62, 112, 92, 96, 5), (92, 96, 108, 82, 4), (46, 38, 40, 22, 3),
            (78, 30, 86, 16, 3), (22, 50, 12, 40, 3)]
    for x0, y0, x1, y1, w in segs:
        s += bar(x0, y0, x1, y1, w, WOOD_D) + bar(x0 - w * .2, y0, x1 - w * .2, y1, w * .55, WOOD_L)
    return sprite(s)


_PEBBLE = [('poly', [(84, N), (92, 104), (110, 98), (120, N)], ROCK_D), ('poly', [(84, N), (92, 104), (104, 100), (100, N)], ROCK)]
_BOULDER = [('poly', [(8, N), (20, 84), (52, 64), (82, 72), (98, 104), (96, N)], ROCK_D),
            ('poly', [(8, N), (20, 84), (52, 64), (58, 96), (44, N)], ROCK), ('poly', [(20, 84), (52, 64), (82, 72), (58, 96)], ROCK_L)]


def _rock(): return sprite(_PEBBLE + _BOULDER)


def _rock_moss():  # the rock with a moss cap that ends in the zigzag lip of the grass block
    return sprite(_PEBBLE + _BOULDER + [
        ('poly', [(20, 84), (52, 64), (58, 96), (50, 90), (44, 98), (36, 90), (28, 98), (22, 92), (16, 100), (14, 94)], MOSS_L),
        ('poly', [(52, 64), (82, 72), (88, 86), (82, 82), (76, 90), (70, 84), (64, 92), (58, 96)], MOSS),
        ('poly', [(92, 104), (110, 98), (114, 108), (108, 104), (102, 110), (96, 106), (90, 112)], MOSS)])


def _leaf_pair(y, l, w): return sleaf(64, y, -1, l, w, STEM, STEM_D, .5) + sleaf(64, y, 1, l, w, STEM, STEM_D, .5)


def _poppy():  # centred for the cross: a straight stem, a hexagon with a dark square centre, a pair of low leaves
    s = _leaf_pair(118, 32, 10) + stem([(64, N + 1), (64, 36)], 5, STEM, STEM_D)
    return sprite(s + gon(64, 34, 23, 6, (238, 74, 58, 255), (190, 40, 36, 255), 0) + gon(64, 34, 9, 4, (70, 40, 46, 255), (40, 24, 30, 255), 0))


def _daisy():  # two thin stems, octagons with a yellow pentagon, a low rosette of short leaves
    s = []
    for side, l, rise in ((-1, 30, .35), (1, 30, .35), (-1, 22, .8), (1, 22, .8)): s += sleaf(64, N + 1, side, l, 12, STEM, STEM_D, rise)
    s += stem([(60, N + 1), (50, 96), (38, 50)], 4, STEM, STEM_D) + stem([(68, N + 1), (80, 104), (92, 68)], 4, STEM, STEM_D)
    s += gon(38, 48, 19, 8, *PETAL_WHITE, -90 + 22.5) + gon(38, 48, 7, 5, *YC)
    s += gon(92, 66, 16, 8, *PETAL_WHITE, -90 + 22.5) + gon(92, 66, 6, 5, *YC)
    return sprite(s)


def _cornflower():  # centred for the cross: a straight stem, a pentagon with a pale square centre, two broad leaves
    s = _leaf_pair(112, 38, 15) + stem([(64, N + 1), (64, 44)], 5, STEM, STEM_D)
    return sprite(s + gon(64, 42, 21, 5, BLUE_L, BLUE_D) + gon(64, 44, 7, 4, *BLUE_EYE, 0))


def _sunflower():  # thick straight stem, three alternating leaves, a big heptagon, a brown hexagon
    s = stem([(64, N + 1), (64, 40)], 8, STEM, STEM_D)
    for y, side, l, w in ((112, -1, 34, 14), (96, 1, 32, 13), (78, -1, 26, 11)): s += sleaf(64 + side * 3, y, side, l, w, STEM, STEM_D, .45)
    s += gon(64, 34, 26, 7, (255, 220, 84, 255), (226, 166, 32, 255)) + gon(64, 34, 12, 6, (156, 100, 44, 255), (116, 72, 30, 255), 0)
    return sprite(s)


_RED_SPOTS = ((-.24, .45, .07), (.0, .66, .065), (.24, .45, .07))


def _mushrooms():
    red = (CAP, CAP_L, CAP_D)
    brown = ((150, 100, 60, 255), (186, 134, 86, 255), (110, 72, 42, 255))
    tan = ((214, 190, 150, 255), (238, 218, 180, 255), (174, 150, 112, 255))
    return {'mushroom_red': sprite(mush(64, N, 84, 40, 22, 54, 1.0, red, _RED_SPOTS)),  # single and centred for the cross
            'mushroom_brown': sprite(mush(64, N, 100, 20, 20, 40, 1.0, brown)),
            'mushroom_tan': sprite(mush(32, N, 28, 16, 7, 44, .84, tan) + mush(96, N, 26, 14, 7, 34, .84, tan)
                                   + mush(64, N, 38, 22, 9, 62, 1.0, tan))}


_WHEAT_X = (24, 52, 78, 104); _WHEAT_SIDE = (-1, -1, 1, 1); _WHEAT_LEAF = (1, .68, .68, 1)  # outward, the inner ones shorter


def _wheat_foot_leaf(x, side, l, light, dark):
    return sleaf(x, N + 1, side, l * _WHEAT_LEAF[_WHEAT_X.index(x)], 9, light, dark, rise=1.1)


def _wheat():
    """One plant through four stages: the same four stems in every stage (after the Kenney wheat), tallest at the
    ends, each with a leaf at its foot; ears of hexagon grain pairs."""
    out = {}
    s = []  # stage 1: four sprouts, heights in the order of the grown stems
    for x, sd, h in zip(_WHEAT_X, _WHEAT_SIDE, (34, 20, 28, 32)):
        s += strap(x, N + 1, x - sd * 2, N - h * .45, x - sd * 9, N - h * .8, 8, WG_L, WG)
        s += strap(x, N + 1, x + sd * 2, N - h * .5, x + sd * 7, N - h, 8, WG_L, WG)
    out['wheat_stage1'] = sprite(s)
    s = []  # stage 2: young stems, a second leaf higher up, a leaf tip on top
    for x, sd, top in zip(_WHEAT_X, _WHEAT_SIDE, (74, 100, 86, 74)):
        s += _wheat_foot_leaf(x, sd, 24, WG_L, WG)
        s += stem([(x, N + 1), (x, top + 10)], 4.5, WG_L, WG) + sleaf(x, top + 30, -sd, 16, 7, WG_L, WG)
        s += strap(x, top + 12, x, top + 6, x + sd * 2, top - 4, 6, WG_L, WG)
    out['wheat_stage2'] = sprite(s)
    s = []  # stage 3: green ears
    for x, sd, top in zip(_WHEAT_X, _WHEAT_SIDE, (42, 77, 59, 42)):
        r = 3.1 * 1.5
        s += _wheat_foot_leaf(x, sd, 24, WG_L, WG) + stem([(x, N + 1), (x, top + 3 * r)], 4.5, WG_L, WG) + grain_ear(x, top, r, YG_L, YG_D)
    out['wheat_stage3'] = sprite(s)
    s = []  # stage 4: ripe, a small leaf on two stems
    for i, (x, sd, top) in enumerate(zip(_WHEAT_X, _WHEAT_SIDE, (6, 43, 24, 6))):
        r = 3.7 * 1.5; s += _wheat_foot_leaf(x, sd, 22, WH_L, WH_D) + stem([(x, N + 1), (x, top + 3 * r)], 4.5, WH_L, WH_D)
        if i in (0, 2): s += sleaf(x, top + 62 + i * 6, -1 if i == 0 else 1, 14, 6, WH_L, WH_D)
        s += grain_ear(x, top, r, WH_L, WH_D)
    out['wheat_stage4'] = sprite(s)
    return out


def _ribbons(back, front):
    """Seagrass ribbons [(centre line from the base up, width)], narrowing a little, pointed; the back ones darker."""
    sg_l, sg_d = (96, 178, 118, 255), (46, 114, 72, 255); bk_l, bk_d = sh(sg_d, .92), sh(sg_d, .72)
    s = []
    for group, (lt, dk) in ((back, (bk_l, bk_d)), (front, (sg_l, sg_d))):
        for pts, w in group: s += leafy(pts, [w * (1 - .2 * i / max(1, len(pts) - 2)) for i in range(len(pts) - 1)] + [0], lt, dk)
    return s


def _wave(x, base, top, amp, bends, phase=0, n=10):
    """A ribbon centre line from (x, base) up to top, gently waving: bends half waves of +-amp."""
    return [(x + (amp * math.sin(math.pi * bends * i / n + phase) if i else 0), base + (top - base) * i / n) for i in range(n + 1)]


# Seagrass blades per stage (x, top, amp, bends, phase, width), back then front; thin like real seagrass. Stage 4 is
# drawn on a 256 high canvas for the tall cross.
_PI = math.pi
_SEAGRASS = (
    ([(34, 92, 3, 1, 0, 10), (94, 96, 3, 1, _PI, 10)],
     [(50, 80, 3, 1, _PI, 12), (72, 84, 3, 1, 0, 12), (62, 100, 2, 1, 0, 10), (80, 104, 2, 1, _PI, 10)]),
    ([(22, 60, 4, 1.5, 0, 11), (104, 64, 4, 1.5, _PI, 11)],
     [(40, 42, 4, 1.5, _PI, 13), (62, 34, 4, 1.5, 0, 13), (84, 46, 4, 1.5, _PI, 13), (50, 80, 3, 1, 0, 11), (30, 70, 3, 1, _PI, 11),
      (96, 76, 3, 1, 0, 11)]),
    ([(18, 20, 5, 1.5, 0, 12), (70, 18, 5, 1.5, _PI, 12), (108, 24, 5, 1.5, 0, 12)],
     [(32, 8, 5, 1.5, _PI, 14), (54, 22, 5, 1.5, 0, 14), (88, 6, 5, 1.5, _PI, 14), (100, 52, 4, 1, 0, 12), (42, 40, 4, 1.5, 0, 12),
      (78, 34, 4, 1.5, _PI, 12)]),
    ([(18, 70, 7, 2.5, 0, 14), (68, 44, 7, 2.5, _PI, 14), (108, 64, 7, 2.5, 0, 14)],
     [(32, 24, 8, 2.5, _PI, 16), (54, 50, 7, 2.5, 0, 16), (88, 14, 8, 2.5, _PI, 16), (100, 120, 6, 1.5, 0, 14), (44, 140, 6, 1.5, _PI, 14),
      (76, 130, 6, 1.5, 0, 12), (24, 90, 6, 2, _PI, 14), (112, 100, 6, 2, _PI, 14)]))


def _seagrass_stages():
    """The four seagrass stages: (stage 1, stage 2, full block, stage 4 on the tall cross)."""
    out = []
    for i, (back, front) in enumerate(_SEAGRASS):
        base = 2 * N + 1 if i == 3 else N + 1
        rb = lambda g: [(_wave(x, base, top, a, bd, ph), w * .5) for x, top, a, bd, ph, w in g]
        s = _ribbons(rb(back), rb(front))
        out.append(sprite_tall(s) if i == 3 else sprite(s))
    return tuple(out)


_KST, _KST_D = (96, 102, 50, 255), (58, 66, 32, 255)
_KBL, _KBL_D, _KBU, _KBU_D = (198, 182, 78, 255), (136, 122, 42, 255), (182, 164, 70, 255), (124, 110, 40, 255)
_KSEG = ((6, -20), (14, -14), (16, -2), (12, 12)); _KCROWN = ((2, -14), (6, -12), (8, -6))


def _kblade(x, y, side, segs, w):
    """A strap blade of straight segments [(dx, dy) per segment, side +1], a short point at the end, a hexagon bladder."""
    pts = [(x, y)]
    for dx, dy in segs: pts.append((pts[-1][0] + side * dx, pts[-1][1] + dy))
    ws = [w * .55] + [w] * (len(pts) - 3) + [w * .8, 0]
    return leafy(pts, ws, _KBL, _KBL_D) + gon(x, y, 4.2, 6, _KBU, _KBU_D, 0)


def _kelp(top):
    """A stem of straight segments with a blade at each node, sides in turn; the body repeats in y. The top tile also
    draws the blades of the body below that reach up into it, then a crown of four short blades."""
    stem = [(63, N + 8), (66, 96), (60, 64), (63, 40)] if top else [(63, N + 8), (66, 96), (60, 64), (66, 32), (63, -8)]
    s = []
    for a, b in zip(stem, stem[1:]): s += facet_bar(*a, *b, 6, _KST, _KST_D)
    for (x, y), sd in zip(((66, 96), (60, 64), (66, 32), (63, 0)), (1, -1, 1, -1)):
        for nx, ny in [(x, y)] + ([(x, y + N)] if top else []):
            if top and ny < 40: continue
            s += _kblade(nx, ny, sd, _KSEG, 13)
    if top:
        for sd, sc in ((-1, 1.0), (1, 1.0), (1, .5), (-1, .5)):
            s += _kblade(63, 42, sd, [(dx * sc, dy) for dx, dy in _KCROWN], 11)
    return sprite(s) if top else sprite_wrap(s)


# Coral families (hue, saturation, value) of the coral blocks in make_tiles.py; the coral plant tones in
# coral_shapes.py are offsets from these, so a recolour moves blocks and plants together.
CORAL_HSV = {'pink': (346, .48, 1.0), 'yellow': (46, .70, 1.0), 'blue': (222, .55, .95)}


# Hanging moss (DEC-781...784): one strand cut into three voxels. The base hangs under the leaf block, the body repeats
# in y, the tip ends the strand. Three lumpy ropes of moss ("Bartmoos-Zotteln"): a wavy core with octagon lobes left
# and right in turn, every lobe split along the rope's centre (left lit, right shaded), hanging straight from the leaf
# (no clump at the top); in the tip the lobes pack by their own size, so each rope narrows to a lumpy point at its own
# depth.
HM_SAGE = (136, 163, 101, 255)   # hsv(86, .38, .64)
# (x, width, sway, phase, tip depth, back) per rope; a back rope is a little darker
HM_ROPES = ((18, 15, 3, 0.4, 94, False), (50, 13, 2, 2.0, 62, True), (80, 15, 3, 3.3, 100, False),
            (110, 13, 3, 4.8, 74, True))


def _hm_rope(x0, w0, sway, ph, depth, back, seed, step=8, pack0=16):
    """One rope on the strand canvas (base 0..128, body 128..384, tip from 384): its sway and width repeat every 128 px."""
    tip0, end = 3 * N, 3 * N + depth
    f = .93 if back else 1.0
    lit, dark = sh(HM_SAGE, 1.03 * f), sh(HM_SAGE, .88 * f)
    cx = lambda y: x0 + sway * math.sin(2 * math.pi * y / N + ph)

    def width(y):  # thick and thin in turn
        return w0 * (1 + .18 * math.sin(4 * math.pi * y / N + ph * 2))

    def lobe(y, r, side, taper, w):
        poly = ngon(cx(y) + side * w * .22 * taper, y, r, 8, 22.5 + 10 * side)
        return [('poly', poly, dark), ('poly', clip_left(poly, cx(y)), lit)]

    ys = list(range(-8, end + 1, 8))
    s = leafy([(cx(y), y) for y in ys], [width(y) * (1 - .55 * max(0, y - tip0) / depth) * .6 for y in ys], lit, dark)
    rnd = random.Random(seed * 50 + x0)
    per = [(j * step + rnd.uniform(-2, 2), rnd.uniform(.8, 1.2)) for j in range(N // step)]
    for p in range(4):  # the lobes repeat every 128 px down to a little into the tip
        for j, (ty, sc) in enumerate(per):
            y = p * N + ty
            if y > end - 4 or y > tip0 + pack0: break
            if y < 2: continue
            taper = 1 - .5 * max(0, y - tip0) / depth; w = width(y)
            s += lobe(y, w * .5 * sc * taper, -1 if j % 2 else 1, taper, w)
    y, j = tip0 + pack0 + step, 0
    while True:  # the tip: lobes packed by their own size, the last one ends the rope
        taper = 1 - .5 * max(0, y - tip0) / depth; w = width(y)
        r = w * .5 * rnd.uniform(.9, 1.1) * taper
        if y + r > end: break
        s += lobe(y, r, -1 if j % 2 else 1, taper, w)
        y += max(3.0, r * .75); j += 1
    return s


def _hanging_moss(seed=4):
    """{'hanging_moss_base', 'hanging_moss', 'hanging_moss_tip'}: the strand drawn once on a 128 x 512 canvas (base,
    body, body, tip) and cropped, so base -> body -> body -> tip and base -> tip join without seams."""
    s = []
    for rope in sorted(HM_ROPES, key=lambda r: not r[5]): s += _hm_rope(*rope, seed)
    c = sprite(s, 4 * N)
    return {'hanging_moss_base': c.crop((0, 0, N, N)), 'hanging_moss': c.crop((0, 2 * N, N, 3 * N)),
            'hanging_moss_tip': c.crop((0, 3 * N, N, 4 * N))}


# Hanging roots (DEC-1105): one strand cut into three voxels like the hanging moss. W3: a strong root in the middle and
# a thin one on each side go on from piece to piece; two fine ones end in the base; in the tip every root narrows to a
# point at its own depth, with a few side roots. (Rejected: five even roots all the way down read as a bead curtain,
# roots that cross each other as a net or a chain, straight stubs at the hold as icicles.)
ROOT_BROWN = ((170, 124, 80, 255), (122, 86, 54, 255))  # tree-root brown, between the oak trunk and the dead bush
# (x, width, sway ((amplitude, waves per block, phase), ...), end depth in the tip, side roots (piece b / m / t, y in the
# piece, side, length), back); whole waves, so the body repeats. The strong root stands on the axis of the crossed quads
# and sways less than half its width: seen from the front the two quads mirror each other, and a wider sway opens eyes
# between them like a chain. The fine roots end at a depth in the base instead.
HR_ROOTS = ((64, 9, ((1.9, 1, 3.2), (.9, 2, 2)), 122, (('t', 10, 1, 54), ('t', 40, -1, 40), ('m', 48, -1, 25), ('b', 70, -1, 36)), False),
            (30, 4.6, ((3, 1, .6), (1.2, 2, 1)), 88, (('t', 26, -1, 34), ('b', 40, -1, 28)), True),
            (97, 4.8, ((2.8, 1, 4.6), (1.2, 2, 0)), 100, (('t', 34, 1, 30), ('m', 92, 1, 26)), True))
HR_FINE = ((46, 4.2, ((3, .8, 1.2),), 70, (), True), (80, 4.6, ((3, .7, 4),), 92, (('b', 40, 1, 22),), True))


def _hr_root(x, w, sway, end, kids, back, fine):
    """One root on the strand canvas (base 0..128, body 128..384, tip from 384); a back root is darker."""
    t0 = 0 if fine else 3 * N
    y1 = t0 + end; lit, dark = (sh(c, .86) if back else c for c in ROOT_BROWN)
    cx = lambda y: x + sum(a * math.sin(2 * math.pi * k * y / N + p) for a, k, p in sway)

    def width(y):  # a little wider at the hold, narrowing over its last piece
        return w * (1 + .3 * max(0, 1 - max(y, 0) / 26)) * (1 - (1 - 1.4 / w) * max(0, (y - t0) / end) ** 1.25)

    s = []
    for piece, ky, side, l in kids:
        out, bend = ((.52, .30), (.40, .52), (.30, .10))[(ky + l) % 3]  # how far out it goes, and how bent
        for o in {'b': (0,), 'm': (1, 2), 't': (3,)}[piece]:
            y = o * N + ky; px = cx(y)
            s += pblade([(px + side * l * out * (t + bend * t * (1 - t)), y + l * t) for t in (0, .25, .5, .75, 1)],
                        max(2.4, width(y) * .5), dark, lit, 1.0)
    ys = list(range(-4, y1, 4)) + [y1]
    return s + leafy([(cx(y), y) for y in ys], [width(y) for y in ys], dark, lit)  # drawn downwards, so the lit half is the left one


def _hanging_roots():
    """{'hanging_roots_base', 'hanging_roots', 'hanging_roots_tip'}, cropped from one strand like the hanging moss."""
    roots = [(r, False) for r in HR_ROOTS] + [(r, True) for r in HR_FINE]; s = []
    for r, fine in sorted(roots, key=lambda e: not e[0][5]): s += _hr_root(*r, fine)
    c = sprite(s, 4 * N)
    return {'hanging_roots_base': c.crop((0, 0, N, N)), 'hanging_roots': c.crop((0, 2 * N, N, 3 * N)),
            'hanging_roots_tip': c.crop((0, 3 * N, N, 4 * N))}


def draw():
    """Every cross-plant tile: {name: RGBA}; names ending in _tint are grey (biome tinted)."""
    t = {'grass4_tint': _grass(), 'grass3_tint': _tall_grass(), 'grass1_tint': _swamp_grass(),
         'reeds_tint': _reeds(), 'reeds_tall_tint': _tall_reeds(False), 'reeds_tall_top_tint': _tall_reeds(True), 'reeds_tall_straps_tint': _tall_reed_straps(),
         'grass_tan_tint': _dry_grass(), 'grass2_tint': _fern(),
         'grass_brown': _dead_grass(), 'dead_bush': _dead_bush(), 'rock': _rock(), 'rock_moss': _rock_moss(),
         'flowers_red': _poppy(), 'flowers_white': _daisy(), 'flowers_blue': _cornflower(), 'flowers_yellow': _sunflower(),
         'kelp': _kelp(False), 'kelp_top': _kelp(True)}
    t.update(_hanging_moss()); t.update(_hanging_roots())
    t['seagrass_stage1'], t['seagrass_stage2'], t['seagrass'], t['seagrass_tall'] = _seagrass_stages()
    t.update(_mushrooms()); t.update(_wheat())
    return t
