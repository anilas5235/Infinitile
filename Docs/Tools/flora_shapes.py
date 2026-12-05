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


def sprite(shapes):
    """[(kind, data, colour)], 'poly' points or 'ell' (cx, cy, rx, ry); 4x supersampled, box-filtered, 16 alpha steps.
    A fully transparent colour cuts a hole into what is drawn before it."""
    k = 4; im = Image.new('RGBA', (N * k, N * k), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    for kind, data, col in shapes:
        if kind == 'poly': d.polygon([(x * k, y * k) for x, y in data], fill=col)
        else:
            cx, cy, rx, ry = data; d.ellipse([(cx - rx) * k, (cy - ry) * k, (cx + rx) * k, (cy + ry) * k], fill=col)
    out = im.convert('RGBa').resize((N, N), Image.BOX).convert('RGBA'); px = out.load()
    for y in range(N):
        for x in range(N):
            r, g, b, a = px[x, y]
            px[x, y] = (r, g, b, min(255, round(a / 16) * 16) if a < 248 else 255) if a else (0, 0, 0, 0)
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
G = {'l': grey(212), 'm': grey(180), 'd': grey(146), 'b': grey(118)}  # tinted plants: the biome colours the grey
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
def _grass():
    s = []
    for b in ((20, N + 1, 16, 84, 6, 60, 14), (104, N + 1, 110, 80, 122, 56, 14)): s += strap(*b, G['d'], G['b'])
    for b in ((40, N + 1, 34, 70, 24, 34, 18), (66, N + 1, 66, 60, 70, 18, 18), (90, N + 1, 94, 74, 106, 40, 18),
              (54, N + 1, 50, 100, 42, 76, 14), (78, N + 1, 82, 102, 90, 82, 14)):
        s += strap(*b, G['l'], G['m'])
    return sprite(s)


def _tall_grass():
    """Two voxels high: drawn on a 128 x 256 canvas, returned as (top, bottom)."""
    s = []; h2 = 2 * N
    for b in ((18, h2 + 1, 14, 120, 4, 78, 16), (110, h2 + 1, 114, 110, 124, 70, 16), (62, h2 + 1, 58, 120, 48, 50, 16)):
        s += strap(*b, G['d'], G['b'])
    for b in ((34, h2 + 1, 30, 110, 16, 40, 20), (60, h2 + 1, 62, 90, 68, 14, 20), (86, h2 + 1, 90, 100, 104, 30, 20),
              (46, h2 + 1, 42, 160, 30, 110, 16), (98, h2 + 1, 100, 150, 114, 120, 16), (72, h2 + 1, 76, 170, 84, 136, 14)):
        s += strap(*b, G['l'], G['m'])
    return sprite(s), sprite([(k, [(x, y - N) for x, y in d], c) for k, d, c in s])


def _swamp_grass():  # sedge arching outward, two rush stems with dark tips
    s = []
    for x0, kink, tip, w in (((54, N + 1), (40, 58), (10, 72), 14), ((74, N + 1), (88, 56), (120, 70), 14)):
        s += pblade([x0, kink, tip], w, G['d'], G['b'])
    for x, top in ((50, 14), (80, 22)):
        s += facet_bar(x, N + 1, x, top + 14, 5, G['m'], G['d']) + blade(x, top, 6, 0, G['b'], G['b'], top + 16)
    for x0, kink, tip, w in (((60, N + 1), (46, 64), (22, 54), 16), ((68, N + 1), (82, 60), (106, 50), 16),
                             ((64, N + 1), (62, 50), (70, 26), 14), ((40, N + 1), (30, 92), (8, 100), 12), ((88, N + 1), (98, 92), (120, 98), 12)):
        s += pblade([x0, kink, tip], w, G['l'], G['m'])
    return sprite(s)


def _reeds():  # straight stems with dark cattail heads, long leaves
    s = []
    for x, top, w, lean in ((22, 44, 10, -12), (104, 40, 10, 12)): s += blade(x, top, w, lean, G['d'], G['b'])
    for x, top in ((40, 10), (64, 4), (88, 16)):
        s += facet_bar(x, N + 1, x, top + 34, 5, G['m'], G['d']) + facet_bar(x, top, x, top + 8, 2, G['b'], G['b'])
        s += [('poly', [(x - 6, top + 8), (x, top + 8), (x, top + 34), (x - 6, top + 34)], grey(104)),
              ('poly', [(x, top + 8), (x + 6, top + 8), (x + 6, top + 34), (x, top + 34)], grey(82))]
    for x, top, w, lean in ((50, 30, 10, -10), (76, 40, 10, 12), (30, 64, 10, -8), (98, 70, 10, 8)): s += blade(x, top, w, lean, G['l'], G['m'])
    return sprite(s)


def _dry_grass():  # strap blades and three seed stalks with small hexagon heads
    s = []
    for b in ((22, N + 1, 18, 100, 8, 74, 10), (106, N + 1, 110, 96, 120, 70, 10)): s += strap(*b, G['d'], G['b'])
    for x, top in ((40, 18), (72, 10), (98, 26)):
        s += stem([(x, N + 1), (x + 2, top + 40), (x, top + 18)], 3, G['m'], G['d']) + hex_ear(x, top, 22, 9, G['l'], G['m'])
    for b in ((34, N + 1, 30, 92, 18, 56, 12), (58, N + 1, 58, 84, 62, 44, 12), (84, N + 1, 88, 90, 100, 54, 12),
              (50, N + 1, 46, 108, 36, 90, 10), (90, N + 1, 94, 110, 106, 94, 10)):
        s += strap(*b, G['l'], G['m'])
    return sprite(s)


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


def _dead_grass():  # brown strap blades like the other grasses, two broken over
    s = []
    for b in ((22, N + 1, 18, 96, 8, 74, 12), (106, N + 1, 110, 92, 120, 70, 12)): s += strap(*b, sh(BROWN_D, .95), sh(BROWN_D, .75))
    for b in ((40, N + 1, 36, 64, 18, 80, 16), (64, N + 1, 64, 58, 70, 34, 16), (88, N + 1, 92, 60, 112, 74, 16),
              (52, N + 1, 48, 100, 38, 84, 12), (78, N + 1, 82, 98, 92, 78, 12)):
        s += strap(*b, BROWN_L, BROWN)
    return sprite(s)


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


def _poppy():  # one tall bent stem, a big hexagon, a dark square centre, two low leaves
    s = sleaf(64, 116, -1, 34, 10, STEM, STEM_D) + sleaf(65, 104, 1, 30, 10, STEM, STEM_D)
    s += stem([(64, N + 1), (66, 80), (58, 34)], 5, STEM, STEM_D)
    s += gon(58, 32, 23, 6, (238, 74, 58, 255), (190, 40, 36, 255), 0) + gon(58, 32, 9, 4, (70, 40, 46, 255), (40, 24, 30, 255), 0)
    return sprite(s)


def _daisy():  # two thin stems, octagons with a yellow pentagon, a low rosette of short leaves
    s = []
    for side, l, rise in ((-1, 30, .35), (1, 30, .35), (-1, 22, .8), (1, 22, .8)): s += sleaf(64, N + 1, side, l, 12, STEM, STEM_D, rise)
    s += stem([(60, N + 1), (50, 96), (38, 50)], 4, STEM, STEM_D) + stem([(68, N + 1), (80, 104), (92, 68)], 4, STEM, STEM_D)
    s += gon(38, 48, 19, 8, *PETAL_WHITE, -90 + 22.5) + gon(38, 48, 7, 5, *YC)
    s += gon(92, 66, 16, 8, *PETAL_WHITE, -90 + 22.5) + gon(92, 66, 6, 5, *YC)
    return sprite(s)


def _cornflower():  # a pentagon with a pale square centre, a smaller one on its own stem, two broad leaves
    s = sleaf(62, 114, -1, 40, 16, STEM, STEM_D, .5) + sleaf(63, 104, 1, 36, 15, STEM, STEM_D, .5)
    s += stem([(60, N + 1), (60, 80), (56, 46)], 5, STEM, STEM_D) + stem([(68, N + 1), (80, 100), (92, 74)], 5, STEM, STEM_D)
    s += gon(94, 70, 12, 5, BLUE_L, BLUE_D, -70) + gon(94, 71, 4, 4, *BLUE_EYE, 0)
    s += gon(56, 44, 20, 5, BLUE_L, BLUE_D) + gon(56, 46, 7, 4, *BLUE_EYE, 0)
    return sprite(s)


def _sunflower():  # thick straight stem, three alternating leaves, a big heptagon, a brown hexagon
    s = stem([(64, N + 1), (64, 40)], 8, STEM, STEM_D)
    for y, side, l, w in ((112, -1, 34, 14), (96, 1, 32, 13), (78, -1, 26, 11)): s += sleaf(64 + side * 3, y, side, l, w, STEM, STEM_D, .45)
    s += gon(64, 34, 26, 7, (255, 220, 84, 255), (226, 166, 32, 255)) + gon(64, 34, 12, 6, (156, 100, 44, 255), (116, 72, 30, 255), 0)
    return sprite(s)


_RED_SPOTS = ((-.22, .45, .07), (.12, .62, .06), (.26, .3, .05))


def _mushrooms():
    red = (CAP, CAP_L, CAP_D)
    brown = ((150, 100, 60, 255), (186, 134, 86, 255), (110, 72, 42, 255))
    tan = ((214, 190, 150, 255), (238, 218, 180, 255), (174, 150, 112, 255))
    return {'mushroom_red': sprite(mush(36, N, 40, 22, 12, 30, .82, red, _RED_SPOTS) + mush(74, N, 72, 34, 20, 48, 1.0, red, _RED_SPOTS)),
            'mushroom_brown': sprite(mush(30, N, 46, 12, 10, 20, .82, brown) + mush(76, N, 86, 18, 18, 34, 1.0, brown)),
            'mushroom_tan': sprite(mush(32, N, 28, 16, 7, 44, .84, tan) + mush(96, N, 26, 14, 7, 34, .84, tan)
                                   + mush(64, N, 38, 22, 9, 62, 1.0, tan))}


def _wheat():
    out = {}
    s = []
    for x in (22, 64, 106):
        s += strap(x, N + 1, x - 3, 118, x - 12, 104, 8, WG_L, WG) + strap(x, N + 1, x + 3, 116, x + 12, 100, 8, WG_L, WG)
    out['wheat_stage1'] = sprite(s)
    s = []
    for x, side, top in ((16, -1, 70), (40, 1, 60), (64, -1, 54), (88, 1, 62), (112, -1, 72)):
        s += strap(x, N + 1, x + side * 2, 96, x + side * 12, top, 12, WG_L, WG)
    for x, side in ((28, 1), (76, -1), (100, 1)): s += strap(x, N + 1, x + side * 6, 112, x + side * 22, 96, 9, WG_L, WG_D)
    out['wheat_stage2'] = sprite(s)
    s = []
    for x, side in ((16, -1), (40, 1), (64, -1), (88, 1), (112, -1)): s += strap(x, N + 1, x + side * 4, 112, x + side * 16, 92, 11, WG_L, WG)
    for x, top, bend in ((22, 34, -3), (46, 22, 2), (70, 28, -2), (94, 20, 3), (114, 38, -2)):
        s += stem([(x, N + 1), (x + bend, top + 50), (x + bend, top + 22)], 4, WG_L, WG) + hex_ear(x + bend, top, 30, 13, YG_L, YG_D)
    out['wheat_stage3'] = sprite(s)
    s = []
    for x, side in ((16, -1), (40, 1), (64, -1), (88, 1), (112, -1)): s += strap(x, N + 1, x + side * 6, 114, x + side * 20, 102, 11, WH_L, WH_D)
    for x, top, bend in ((20, 18, -3), (44, 8, 2), (68, 14, -2), (92, 6, 3), (114, 22, -2)):
        s += stem([(x, N + 1), (x + bend, top + 60), (x + bend, top + 30)], 4, WH_L, WH_D) + hex_ear(x + bend, top, 38, 16, WH_L, WH_D)
    out['wheat_stage4'] = sprite(s)
    return out


def _seagrass():  # tall strap ribbons with a bend or two, swaying in the water
    sg_l, sg_d = (96, 178, 118, 255), (46, 114, 72, 255); bk_l, bk_d = sh(sg_d, .92), sh(sg_d, .72)
    s = []
    for pts, w in (([(18, N + 1), (22, 80), (12, 44), (18, 20)], 12), ([(70, N + 1), (66, 84), (74, 50), (70, 18)], 12),
                   ([(108, N + 1), (112, 82), (104, 48), (110, 24)], 12)):
        s += leafy(pts, [w, w * .95, w * .8, 0], bk_l, bk_d)
    for pts, w in (([(32, N + 1), (28, 90), (38, 52), (32, 8)], 14), ([(54, N + 1), (58, 96), (50, 60), (56, 22)], 14),
                   ([(88, N + 1), (84, 92), (92, 54), (86, 6)], 14), ([(100, N + 1), (104, 104), (98, 76), (104, 52)], 12)):
        s += leafy(pts, [w, w * .95, w * .8, 0], sg_l, sg_d)
    return sprite(s)


def _ribbons(back, front):
    """Seagrass ribbons [(centre line from the base up, width)], narrowing a little, pointed; the back ones darker."""
    sg_l, sg_d = (96, 178, 118, 255), (46, 114, 72, 255); bk_l, bk_d = sh(sg_d, .92), sh(sg_d, .72)
    s = []
    for group, (lt, dk) in ((back, (bk_l, bk_d)), (front, (sg_l, sg_d))):
        for pts, w in group: s += leafy(pts, [w * (1 - .2 * i / max(1, len(pts) - 2)) for i in range(len(pts) - 1)] + [0], lt, dk)
    return s


def _zig(x, base, top, amp, n, phase=1):
    """A ribbon centre line from (x, base) up to top with n bends of +-amp."""
    return [(x + (amp * (1 if (i + phase) % 2 else -1) if 0 < i < n else 0), base + (top - base) * i / n) for i in range(n + 1)]


def _seagrass_stages():
    """Stages 1 and 2 (smaller than the full-block seagrass) and stage 4, two voxels high: (s1, s2, tall top, tall)."""
    b = N + 1
    s1 = sprite(_ribbons([(_zig(34, b, 92, 4, 2), 10), (_zig(94, b, 96, 4, 2, 0), 10)],
                         [(_zig(50, b, 80, 4, 2, 0), 12), (_zig(72, b, 84, 4, 2), 12), (_zig(62, b, 100, 3, 1), 10)]))
    s2 = sprite(_ribbons([(_zig(22, b, 60, 5, 3), 11), (_zig(104, b, 64, 5, 3, 0), 11)],
                         [(_zig(40, b, 42, 5, 3, 0), 13), (_zig(62, b, 34, 5, 3), 13), (_zig(84, b, 46, 5, 3, 0), 13), (_zig(50, b, 80, 4, 2), 11)]))
    b2 = 2 * N + 1
    tall = _ribbons([(_zig(18, b2, 70, 7, 5), 14), (_zig(68, b2, 44, 7, 6, 0), 14), (_zig(108, b2, 64, 7, 5), 14)],
                    [(_zig(32, b2, 24, 8, 6, 0), 16), (_zig(54, b2, 50, 7, 6), 16), (_zig(88, b2, 14, 8, 6), 16),
                     (_zig(100, b2, 120, 6, 4, 0), 14), (_zig(44, b2, 140, 6, 3), 14), (_zig(76, b2, 130, 6, 3, 0), 12)])
    return s1, s2, sprite(tall), sprite([(k, [(x, y - N) for x, y in d], c) for k, d, c in tall])


def _kelp(top_end):  # a stalk with broad slanted hexagon blades in turn, square gas bladders; the body repeats in y
    kp_l, kp_d = (162, 172, 72, 255), (92, 104, 34, 255); blad, blad_d = (206, 188, 80, 255), (164, 144, 52, 255)
    s = facet_bar(62, N + 8, 62, 16 if top_end else -8, 6, kp_l, kp_d)
    for y, side in ((24, 1), (56, -1), (88, 1), (120, -1)):
        if top_end and y < 30: continue
        a = math.radians(side * 50); ux, uy = math.sin(a), -math.cos(a); nx, ny = -uy, ux
        l, w = 46, 20; x0, y0 = 62 + side * 4, y
        p = [(x0 + ux * l * t + nx * w * q, y0 + uy * l * t + ny * w * q) for t, q in ((0, 0), (.3, .5), (.8, .5), (1, 0), (.8, -.5), (.3, -.5))]
        s += [('poly', p, kp_d), ('poly', p[:4], kp_l)] + sq(62 + side * 4, y + 2, 5, blad, blad_d)
    if top_end: s += hex_ear(62, 0, 30, 12, kp_l, kp_d)
    return sprite(s) if top_end else sprite_wrap(s)


def _coral_fan():  # a tall half ellipse with triangle holes between the ribs; drawn on the Fan and WallFan shapes
    cf_l, cf_d = (232, 128, 222, 255), (166, 60, 160, 255)
    rx, ry = 62, 116
    pt = lambda r, a: (64 + rx * r * math.cos(math.radians(a)), N - 2 - ry * r * math.sin(math.radians(a)))
    fan = [(64, N)] + [pt(1, a) for a in range(0, 181, 15)]
    s = [('poly', fan, cf_d), ('poly', clip_left(fan, 64), cf_l)]
    for a in (30, 60, 90, 120, 150):
        for r0, r1, da in ((.2, .52, 8), (.6, .88, 6)):
            s.append(('poly', [pt(r0, a), pt(r1, a - da), pt(r1, a + da)], (0, 0, 0, 0)))
    return sprite(s)


def _coral_branch():  # bar branches with hexagon joints and tips, a hexagon foot half sunk into the block below
    cb_l, cb_d = (252, 172, 112, 255), (196, 88, 42, 255)
    s = []
    for x0, y0, x1, y1, w in ((60, N + 1, 56, 94, 12), (56, 94, 32, 66, 10), (56, 94, 76, 58, 10), (32, 66, 22, 38, 8), (32, 66, 46, 42, 7),
                              (76, 58, 98, 38, 8), (76, 58, 72, 28, 7), (62, 112, 96, 94, 8), (96, 94, 110, 68, 7), (96, 94, 116, 100, 6)):
        s += facet_bar(x0, y0, x1, y1, w, cb_l, cb_d)
    for x, y, r in ((56, 94, 9), (32, 66, 8), (76, 58, 8), (96, 94, 7), (22, 38, 7), (46, 42, 6), (98, 38, 7), (72, 28, 6),
                    (110, 68, 6), (116, 100, 5), (60, N + 4, 14)):
        s += gon(x, y, r, 6, cb_l, cb_d, 0)
    return sprite(s)


def _moss_strand(x, l, light, dark, leaf, clumps, seed, step=9):
    """A hanging strand: a thin stem bending a little every 14 px, small square leaves in turn, hexagon clumps."""
    rnd = random.Random(seed); s = []
    pts = [(x, -1)]; y = -1
    while y < l:
        y = min(l, y + 14); pts.append((x + rnd.choice((-2, 2)), y))
    s += stem(pts, 2.5, light, dark)
    for i, yy in enumerate(range(8, int(l) - 2, step)): s += sq(x + (4 if i % 2 else -4), yy, leaf, light, dark)
    for cy in clumps:
        for dx, dy, r in ((-4, 0, 5), (4, 3, 5), (0, -4, 6), (0, 6, 4)): s += gon(x + dx, cy + dy, r, 6, light, dark, 0)
    return s


def _hanging_moss():  # strands of moss hanging from the block above, a thin dark band where they grow from
    ml, mm, md = (156, 188, 94, 255), (120, 154, 66, 255), (88, 118, 50, 255)
    s = []
    for i, (x, l) in enumerate(((10, 70), (40, 100), (74, 84), (104, 62), (124, 40))):
        s += _moss_strand(x, l, sh(mm, .82), sh(md, .82), 3, (l * .6,), 10 + i)
    for i, (x, l) in enumerate(((24, 92), (56, 120), (88, 106), (116, 74), (2, 52))):
        s += _moss_strand(x, l, ml, mm, 3.5, (l * .35, l * .8), 20 + i)
    s += [('poly', [(-1, -1), (N + 1, -1), (N + 1, 5), (-1, 5)], md)]
    return sprite(s)


def draw():
    """Every cross-plant tile: {name: RGBA}; names ending in _tint are grey (biome tinted)."""
    top, bottom = _tall_grass()
    t = {'grass4_tint': _grass(), 'grass_tall_top_tint': top, 'grass3_tint': bottom, 'grass1_tint': _swamp_grass(),
         'reeds_tint': _reeds(), 'grass_tan_tint': _dry_grass(), 'grass2_tint': _fern(),
         'grass_brown': _dead_grass(), 'dead_bush': _dead_bush(), 'rock': _rock(), 'rock_moss': _rock_moss(),
         'flowers_red': _poppy(), 'flowers_white': _daisy(), 'flowers_blue': _cornflower(), 'flowers_yellow': _sunflower(),
         'seagrass': _seagrass(), 'kelp': _kelp(False), 'kelp_top': _kelp(True), 'coral_fan': _coral_fan(),
         'coral_branch': _coral_branch(), 'hanging_moss': _hanging_moss()}
    t['seagrass_stage1'], t['seagrass_stage2'], t['seagrass_tall_top'], t['seagrass_tall'] = _seagrass_stages()
    t.update(_mushrooms()); t.update(_wheat())
    return t
