"""The coral plant sprites (V6b, coral session 2026-12-06): one coral kind per colour family, a standing plant (cross)
and a fan (shapes Fan and WallFan, both use the fan tile), plus grey dead twins of all six.
  pink    standing: gorgonian bush (BR2)    fan: sea fan (HD1)
  yellow  standing: finger coral (YF1)      fan: lettuce / plate coral (YL1)
  blue    standing: sea whips (BW1)         fan: elkhorn (BE1)
Every arm is a hand-placed path. kinks() puts small sideways steps into it (the crooked look). The arms are capsules
in a distance field with a lumpy radius and swollen round tips. Plates are masks drawn as layers, back to front. Each
layer is shaded in two tones by a fixed light from the upper left (the gradient of its own distance transform). 128 x
128, drawn at 4x and box-filtered, alpha in 16 steps like flora_shapes.sprite().

Rejected on the way (owner, 2026-12-06; do not retry): pixel-grid fans ("too pixelig"), straight bars and tapering
spokes ("fingers just straight"), random growth (L-system, space colonisation, reaction-diffusion: mush or loops).
Needs numpy and scipy (scipy.ndimage). draw() returns {tile name: RGBA image}."""
import colorsys
import math
import random

import numpy as np
from PIL import Image

from flora_shapes import CORAL_HSV

N = 128
K = 4                                     # supersampling
DEAD_HSV = (30, .10, .84)                 # the dead (grey) twins, D1 warm grey
# In-game review 1 (owner picks 2026-12-06): the living shade sits well below the coral block colour (about 0.7 x the
# block), or the shade melts into the block and the plant reads white on it; the yellow lit side is warmer, or the
# lettuce coral vanishes on sand. The dead twins keep K3 as picked.
LIVING_DARK = .57
LIT_SAT = {'yellow': .70}


def colours(h, s, v, lit_sat=.42, dark_val=.74):
    """Lit and shaded tone of a family (pick K3): a pale lit side, a saturated darker shade."""
    def hsv(h_, s_, v_): return tuple(round(c * 255) for c in colorsys.hsv_to_rgb(h_ / 360, min(1, s_), min(1, v_))) + (255,)
    return hsv(h, s * lit_sat, v), hsv(h, s * 1.3, v * dark_val)


# --- drawing -------------------------------------------------------------------------------------------------------


def kinks(pts, rnd, every=7.0, amp=1.6):
    """Subdivide a path into ~every px steps with a small sideways offset at each step: the crooked look."""
    out = [pts[0]]
    for (ax, ay), (bx, by) in zip(pts, pts[1:]):
        L = math.hypot(bx - ax, by - ay); n = max(1, round(L / every)); nx, ny = -(by - ay) / L, (bx - ax) / L
        for i in range(1, n + 1):
            t = i / n; o = 0 if i == n else rnd.uniform(-amp, amp)
            out.append((ax + (bx - ax) * t + nx * o, ay + (by - ay) * t + ny * o))
    return out


def _lumpy(w, dist, ph, lump): return w * (1 + lump * (.7 * math.sin(dist / 6.5 * 6.283 + ph) + .3 * math.sin(dist / 2.6 * 6.283 + 2 * ph)))


def tree(trunk, limbs, fingers, seed, r, trunk_r, limb_r, lump=.08, every=7.0, amp=1.15):
    """A branching coral: a trunk tapering trunk_r -> limb_r, limbs tapering limb_r -> r, fingers of even radius r with a
    swollen tip. Paths starting on another path's point join it there. Returns [(points, radii)]."""
    rnd = random.Random(seed); arms = []
    for p in trunk: arms.append((kinks(p, rnd, every, 0), 'trunk'))
    for p in limbs: arms.append((kinks(p, rnd, every, amp * .6), 'limb'))
    for p in fingers: arms.append((kinks(p, rnd, every, amp), 'finger'))
    out = []
    for pts, kind in arms:
        n = len(pts); ph = rnd.uniform(0, 6.3); dist = 0; rad = []
        for i in range(n):
            if i: dist += math.hypot(pts[i][0] - pts[i - 1][0], pts[i][1] - pts[i - 1][1])
            if kind == 'trunk': w = trunk_r + (limb_r - trunk_r) * i / max(1, n - 1)
            elif kind == 'limb': w = limb_r + (r - limb_r) * i / max(1, n - 1)
            else: w = r
            rad.append(_lumpy(w, dist, ph, lump))
        if kind == 'finger': rad[-1] *= 1.16; rad[-2] *= 1.07
        out.append((pts, rad))
    return out


def arms_of(paths, r, rnd, tip=1.12, widen=None, amp=1.0, lump=.08):
    """Paths -> [(points, radii)]; widen: (r0, r1) radius from the start to the end instead of an even r."""
    out = []
    for p in paths:
        pts = kinks(p, rnd, 7.0, amp); n = len(pts); ph = rnd.uniform(0, 6.3); dist = 0; rad = []
        for i in range(n):
            if i: dist += math.hypot(pts[i][0] - pts[i - 1][0], pts[i][1] - pts[i - 1][1])
            w = r if widen is None else widen[0] + (widen[1] - widen[0]) * i / max(1, n - 1)
            rad.append(_lumpy(w, dist, ph, lump))
        rad[-1] *= tip
        out.append((pts, rad))
    return out


def capsule_field(arms):
    """The inside mask (4x) of the union of capsules along every path, radius interpolated per segment."""
    S = N * K; D = np.full((S, S), 1e9)
    for pts, rad in arms:
        for j in range(len(pts) - 1):
            (ax, ay), (bx, by) = np.array(pts[j]) * K, np.array(pts[j + 1]) * K; ra, rb = rad[j] * K, rad[j + 1] * K
            rr = max(ra, rb) + 2
            x0, x1 = int(max(0, min(ax, bx) - rr)), int(min(S, max(ax, bx) + rr + 1))
            y0, y1 = int(max(0, min(ay, by) - rr)), int(min(S, max(ay, by) + rr + 1))
            if x0 >= x1 or y0 >= y1: continue
            yy, xx = np.mgrid[y0:y1, x0:x1] + .5
            dx, dy = bx - ax, by - ay; l2 = dx * dx + dy * dy or 1e-9
            t = np.clip(((xx - ax) * dx + (yy - ay) * dy) / l2, 0, 1)
            d = np.hypot(xx - ax - t * dx, yy - ay - t * dy) - (ra + (rb - ra) * t)
            sub = D[y0:y1, x0:x1]; np.minimum(sub, d, out=sub)
    return D < 0


def shade_layers(layers, light, dark, lines=()):
    """layers: inside masks (4x), back to front; each shaded by its own distance field, lit toward the upper left.
    lines: (mask, colour) drawn on top. Box-filtered to 128, alpha in 16 steps."""
    from scipy.ndimage import distance_transform_edt, gaussian_filter
    S = N * K; rgb = np.zeros((S, S, 3)); a = np.zeros((S, S))
    for m in layers:
        dist = gaussian_filter(distance_transform_edt(m), K * .5)
        gy, gx = np.gradient(-dist); lit = (gx * -.6 + gy * -.8) > 0
        col = np.where(lit[..., None], np.array(light[:3]), np.array(dark[:3]))
        rgb[m] = col[m]; a[m] = 1
    for m, c in lines:
        mm = m & (a > 0); rgb[mm] = c[:3]
    im = Image.fromarray(np.dstack([rgb * a[..., None], a * 255]).astype(np.uint8), 'RGBa').resize((N, N), Image.BOX).convert('RGBA')
    px = im.load()
    for y in range(N):
        for x in range(N):
            r_, g, b, al = px[x, y]
            px[x, y] = (r_, g, b, min(255, round(al / 16) * 16) if al < 248 else 255) if al else (0, 0, 0, 0)
    return im


# --- pink: sea fan (HD1, fan) ---------------------------------------------------------------------------------------
# A short thick trunk, two limbs running out low, fingers rising from the limbs, some forking, some short stubs.
FAN_TRUNK = [((64, 131), (64, 121), (63.5, 111))]
FAN_LIMBS = [((63, 113), (54, 108), (44, 104), (34, 101), (24, 99), (15, 95), (9, 88)),
             ((64, 113), (74, 107), (84, 103), (94, 100), (104, 97), (113, 93), (119, 86))]
FAN_FINGERS = [
    ((9, 88), (8, 78), (10, 68), (8, 59)),
    ((15, 95), (19, 86), (18, 76), (21, 66), (19, 56), (21, 47)),
    ((24, 99), (28, 90), (30, 80)),
    ((34, 101), (33, 90), (35, 80), (32, 70), (34, 61)),
    ((34, 61), (29, 52), (30, 42), (27, 34)),
    ((34, 61), (39, 52), (38, 42), (41, 33), (39, 24)),
    ((44, 104), (46, 94), (44, 84), (47, 74)),
    ((47, 74), (50, 64), (48, 54), (51, 44), (49, 34), (52, 24), (50, 16)),
    ((47, 74), (42, 68)),
    ((63, 112), (62, 100), (64, 90), (62, 80), (64, 70)),
    ((64, 70), (60, 60), (62, 50), (60, 40), (62, 30), (60, 20), (62, 11)),
    ((64, 70), (71, 62), (70, 52), (73, 42), (71, 32), (73, 22), (71, 14)),
    ((62, 50), (56, 46)),
    ((74, 107), (77, 97), (75, 87), (78, 77)),
    ((78, 77), (82, 68), (81, 58), (84, 48), (82, 38), (85, 29), (83, 21)),
    ((84, 103), (89, 94), (88, 84), (91, 74)),
    ((91, 74), (95, 64), (93, 54), (96, 45), (94, 36)),
    ((91, 74), (88, 66)),
    ((94, 100), (99, 92), (102, 82), (101, 72), (104, 62), (102, 52), (105, 43)),
    ((104, 97), (110, 88), (112, 78), (111, 68), (114, 59)),
    ((113, 93), (118, 84)),
    ((119, 86), (121, 76), (119, 67))]


def sea_fan(light, dark):  # fingers 1 px thicker than the HD1 pick (review 1: they broke into hatching at 25+ blocks)
    return shade_layers([capsule_field(tree(FAN_TRUNK, FAN_LIMBS, FAN_FINGERS, 1, 4.3, 7.0, 5.3))], light, dark)


# --- pink: gorgonian bush (BR2, standing) -----------------------------------------------------------------------------
BUSH_TRUNK = [((64, 131), (63, 116), (62, 100))]
BUSH_PATHS = [((62, 100), (50, 88), (42, 74), (37, 60), (35, 46)),
              ((42, 74), (49, 61), (50, 49), (48, 37)),
              ((62, 100), (74, 87), (82, 73), (90, 59), (93, 45)),
              ((82, 73), (78, 59), (80, 45), (76, 33)),
              ((62, 100), (63, 85), (61, 70), (64, 55), (62, 40), (64, 25)),
              ((37, 60), (27, 53)),
              ((90, 59), (101, 54), (107, 44)),
              ((50, 88), (37, 92), (25, 86), (19, 75), (20, 64)),
              ((74, 87), (86, 92), (99, 88), (108, 79), (110, 68)),
              ((35, 46), (28, 37), (27, 26)), ((35, 46), (41, 37)), ((93, 45), (99, 35), (98, 24)),
              ((64, 55), (72, 47)), ((19, 75), (11, 68), (10, 58)), ((110, 68), (117, 60), (117, 50))]


def gorgonian(light, dark, r=4.0):
    return shade_layers([capsule_field(tree(BUSH_TRUNK, (), BUSH_PATHS, 1, r, r * 1.45, r * 1.1))], light, dark)


# --- yellow: finger coral (YF1, standing) -----------------------------------------------------------------------------
FINGER_PATHS = [((64, 131), (64, 122), (63, 114)),                                  # a short common base
                ((63, 114), (52, 110), (42, 104), (34, 96), (31, 84), (32, 72)),
                ((63, 114), (56, 102), (51, 90), (52, 76), (50, 62), (52, 52)),
                ((63, 114), (66, 100), (68, 86), (66, 72), (69, 58), (67, 44), (69, 34)),
                ((63, 114), (76, 104), (85, 92), (87, 78), (85, 66)),
                ((63, 114), (80, 110), (94, 104), (102, 94), (104, 82)),
                ((42, 104), (28, 110), (18, 104), (15, 94)),
                ((51, 90), (40, 80), (38, 70))]


def finger_coral(light, dark, seed=3):
    rnd = random.Random(seed)
    arms = arms_of(FINGER_PATHS[:1], 8.0, rnd, tip=1.0, amp=0) + arms_of(FINGER_PATHS[1:], 5.8, rnd, tip=1.1, amp=.7)
    return shade_layers([capsule_field(arms)], light, dark)


# --- yellow: lettuce / plate coral (YL1, fan) -------------------------------------------------------------------------
def plate_mask(cx, cy, R, waves, amp, phase, spread=(-100, 100), squash=1.0):
    """A plate fanning out from (cx, cy): radius R with a ruffled rim (waves bumps across the plate)."""
    S = N * K; yy, xx = np.mgrid[0:S, 0:S] / K
    dx, dy = xx - cx, cy - yy; r = np.hypot(dx, dy * squash); th = np.degrees(np.arctan2(dx, dy))
    t = (th - spread[0]) / (spread[1] - spread[0])
    rim = R * (1 + amp * np.abs(np.sin(t * math.pi * waves + phase)) - amp * .5)
    return (r < rim) & (th > spread[0]) & (th < spread[1]) & (yy < cy + 2)


def lettuce_coral(light, dark):
    """Four ruffled plates stacked from the foot, each in front of the one before; a dark rim band where a plate lies
    over the one behind, so the layers read; curved growth ridges on the two back plates. The back plate spreads to
    the full width at the foot and the foot band is lit (review 1): the four Fan quads cross at the block centre, so
    empty lower corners left diagonal gaps there and a shaded foot a dark square."""
    from scipy.ndimage import binary_erosion
    plates = [plate_mask(64, 128, 66, 7, .12, .4, (-90, 90), .92),
              plate_mask(56, 128, 50, 6, .14, 1.3, (-66, 44), .95),
              plate_mask(74, 128, 40, 5, .16, .2, (-30, 68), .95),
              plate_mask(62, 128, 26, 4, .18, .9, (-62, 62), 1.0)]
    lines = []
    for i in range(1, len(plates)):
        rim = plates[i] & ~binary_erosion(plates[i], iterations=K * 2)
        lines.append((rim & plates[i - 1], dark))
    S = N * K; yy, xx = np.mgrid[0:S, 0:S] / K
    for cx, R0, layer in ((64, 66, 0), (56, 50, 1)):
        r = np.hypot(xx - cx, (128 - yy) * .93)
        for f in (.55, .78):
            ridge = (np.abs(r - R0 * f) < .8) & plates[layer]
            for j in range(layer + 1, len(plates)): ridge &= ~plates[j]
            lines.append((ridge, dark))
    lines.append((yy > 128 - FOOT, light))
    return shade_layers(plates, light, dark, lines)


FOOT = 10                                 # lit foot band of the lettuce coral, px


# --- blue: sea whips (BW1, standing) ----------------------------------------------------------------------------------
WHIP_PATHS = [((60, 131), (58, 112), (52, 92), (48, 72), (46, 52), (48, 32), (46, 14)),
              ((62, 131), (64, 110), (66, 88), (64, 66), (67, 44), (65, 24), (68, 6)),
              ((65, 131), (72, 112), (80, 94), (86, 74), (88, 56), (92, 40)),
              ((58, 128), (46, 116), (36, 100), (30, 82), (28, 64)),
              ((67, 128), (82, 120), (96, 106), (104, 90), (108, 74), (106, 60)),
              ((48, 72), (38, 58), (34, 44)),
              ((86, 74), (96, 62), (100, 50), (98, 38)),
              ((61, 129), (56, 118), (60, 104), (57, 92))]


def sea_whips(light, dark, seed=5):
    rnd = random.Random(seed)
    return shade_layers([capsule_field(arms_of(WHIP_PATHS, 3.0, rnd, tip=1.15, amp=.6, lump=.05))], light, dark)


# --- blue: elkhorn (BE1, fan) -------------------------------------------------------------------------------------------
ELK_PATHS = [((64, 130), (62, 112), (56, 98)),
             ((56, 98), (44, 86), (30, 76), (16, 70)),
             ((56, 98), (52, 80), (44, 62), (36, 46)),
             ((62, 112), (72, 96), (82, 80), (92, 64), (100, 48)),
             ((62, 112), (78, 106), (96, 98), (112, 88)),
             ((44, 62), (52, 46), (56, 30)), ((44, 62), (30, 54), (20, 46)),
             ((82, 80), (76, 62), (72, 44), (70, 26)), ((92, 64), (106, 60), (118, 54))]


def elkhorn(light, dark, seed=7):
    """Flat lobes widening outward with round ends."""
    rnd = random.Random(seed)
    arms = arms_of(ELK_PATHS[:1], 9, rnd, tip=1.0, amp=0) + \
        arms_of(ELK_PATHS[1:5], 0, rnd, tip=1.0, widen=(6.5, 9.5), amp=.6) + \
        arms_of(ELK_PATHS[5:], 0, rnd, tip=1.05, widen=(5.5, 8.0), amp=.6)
    return shade_layers([capsule_field(arms)], light, dark)


KINDS = {'pink': (gorgonian, sea_fan), 'yellow': (finger_coral, lettuce_coral), 'blue': (sea_whips, elkhorn)}


def draw():
    """coral_branch_<family> (standing, cross) and coral_fan_<family> (Fan and WallFan) for every family, then the
    grey dead twins coral_branch_dead_<family> / coral_fan_dead_<family>: {name: RGBA}."""
    t = {}
    for fam, (standing, fan) in KINDS.items():
        c = colours(*CORAL_HSV[fam], lit_sat=LIT_SAT.get(fam, .42), dark_val=LIVING_DARK); t[f'coral_branch_{fam}'] = standing(*c); t[f'coral_fan_{fam}'] = fan(*c)
    dead = colours(*DEAD_HSV)
    for fam, (standing, fan) in KINDS.items():
        t[f'coral_branch_dead_{fam}'] = standing(*dead); t[f'coral_fan_dead_{fam}'] = fan(*dead)
    return t
