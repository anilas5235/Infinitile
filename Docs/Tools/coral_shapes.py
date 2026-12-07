"""The coral plant sprites (V6b, coral redesign 2026-12-07): one coral per colour family, a standing plant (cross)
and a fan (shapes Fan and WallFan, both use the fan tile), plus grey dead twins of all six.
  pink    standing: bulb pillars (S1)        fan: finger fan (F1)
  yellow  standing: pillars (S0, "YSaR")    fan: lobed fingers from one foot (Y12)
  blue    standing: candelabra (S3)          fan: off-centre candelabra (B7)
The owner's brief: not realistic; they have to look good in a reef and give the illusion of a detailed reef.

How a tile is drawn:
  - A design is placed on a 16 x 16 grid (cell = 8 px) from fat lines and discs in cell coordinates; lone cells are
    dropped. The grid mask is scaled to 4x, blurred and cut at one half, so the outline is round, not stepped.
  - Two depth layers: the back layer x BACK_DARK, the front layer with a 1 px shade rim where it lies over the back.
  - Three tones (lit, mid, shade) by the direction of each layer's smoothed distance field, lit from the upper left.
  - A few small polyp dots on the front layer.
  - Fans keep their art in the lower ~75 % of the tile with a broad foot, so the four tilted Fan quads read as a
    filled rosette from above and do not reach far past the block edge. The four quads repeat one tile turned by
    90 degrees, so a fan must not be mirror-symmetric and should fan out from its foot: upright pillars or a
    symmetric candelabra read as a regular grid or snowflake from above (owner, 2026-12-07, Y4 and B4).
  - Box-filtered to 128, alpha cut at one half (cut-out).

Colours (owner pick C1): pink dark, yellow light, blue pale, so the families differ in value, not only in hue. Each
tone is an offset from the family's coral block colour (flora_shapes.CORAL_HSV), so recolouring a block family moves
its plants along. The dead twins are a warm grey per family (pick DE: yellow 1.0, pink 0.87, blue 0.78 of the grey's
value).

Rejected on the way (owner, 2026-12-06/07; do not retry): pixel-grid fans ("too pixelig"), straight bars and spokes,
random growth (L-system, space colonisation, reaction-diffusion), thin realistic species (gorgonian, sea fan, finger,
lettuce, whips, elkhorn, staghorn, palm, table, net or holey fans), fattened and gridded thin shapes, lobe, fork,
shelf, frill and hook fans, upright pillar fans (Y4, Y7, Y8: a grid from above), the symmetric low candelabra fan
(B4), and tracing any resource pack. Round sheets: the coral-redesign notes.
Needs numpy and scipy (scipy.ndimage). draw() returns {tile name: RGBA image}."""
import colorsys
import math
import random

import numpy as np
from PIL import Image

from flora_shapes import CORAL_HSV

N = 128
K = 4                                     # supersampling
G = 16                                    # design grid, cells per side
BACK_DARK = .80                           # the back depth layer


def _hsv(h, s, v): return tuple(round(c * 255) for c in colorsys.hsv_to_rgb(h / 360 % 1, min(1, s), min(1, v))) + (255,)


# (lit, mid, shade) per family, pick C1, as (hue, saturation, value) offsets from the family's CORAL_HSV
TONE_OFFSETS = {'pink': ((4, -.02, -.10), (-1, .12, -.26), (-7, .22, -.47)),
                'yellow': ((4, -.28, 0), (-1, 0, -.04), (-9, .12, -.28)),
                'blue': ((-19, -.27, .03), (-10, -.09, -.07), (0, .07, -.30))}
TONES = {f: tuple(_hsv(CORAL_HSV[f][0] + dh, CORAL_HSV[f][1] + ds, CORAL_HSV[f][2] + dv) for dh, ds, dv in offs)
         for f, offs in TONE_OFFSETS.items()}
DEAD_ECHO = {'yellow': 1.0, 'pink': .87, 'blue': .78}
DEAD = {f: (_hsv(30, .05, .80 * e), _hsv(28, .08, .66 * e), _hsv(26, .12, .50 * e)) for f, e in DEAD_ECHO.items()}


# --- design primitives, cell coordinates (x right, y down, 0..16) -------------------------------------------------
def L(*pts, r=.75, r1=None): return ('line', list(pts), r, r if r1 is None else r1)
def D(x, y, r): return ('disc', (x, y), r)
def cat(*lists): return [p for l in lists for p in l]


def bulb(x, top, lean=0.0, base=15.2, r=.95, head=1.6):
    """A pillar with a round head wider than its stalk."""
    return [L((x, base), (x + lean * .6, (base + top) / 2 + 1), (x + lean, top + head * .6), r=r), D(x + lean, top + head * .4, head)]


def radial(ang, length, r=.95, foot=(8, 15.4), tip=1.05):
    """A finger from the foot at ang degrees from upright, slightly bowed, with a round tip."""
    a = math.radians(ang); ex, ey = foot[0] + length * math.sin(a), foot[1] - length * math.cos(a)
    return [L(foot, ((foot[0] + ex) / 2, (foot[1] + ey) / 2 + .3), (ex, ey), r=r), D(ex, ey, r * tip)]


def finger(foot, ang, length, r=1.15, bend=0.0, knob=1.25):
    """A fat finger from foot at ang degrees from upright (+ = right), its middle pushed sideways by bend, knob tip."""
    a = math.radians(ang); ex, ey = foot[0] + length * math.sin(a), foot[1] - length * math.cos(a)
    mx, my = (foot[0] + ex) / 2 + bend * math.cos(a), (foot[1] + ey) / 2 + bend * math.sin(a)
    return [L(foot, (mx, my), (ex, ey), r=r), D(ex, ey, r * knob)]


def arm(pts, r=1.0, tip=1.06):
    """A bent arm along pts with a round tip."""
    return [L(*pts, r=r), D(*pts[-1], r * tip)]


BASE = [L((3, 15.5), (13, 15.5), r=1.0)]          # the broad foot
FOOT_L = [L((2.0, 15.5), (9.5, 15.6), r=1.05)]     # two off-centre feet: broad, but not symmetric
FOOT_R = [L((5.5, 15.6), (13.8, 15.4), r=1.05)]
FC = (7.6, 15.4)                                  # the yellow fan's single foot, a bit left of the middle

# Each family: (standing design, fan design); a design is its depth layers back to front, each a list of primitives.
DESIGNS = {
    'pink': (
        [cat(BASE, bulb(3.4, 5.6, -.6), bulb(9.6, 2.2, .3), bulb(13.4, 7.4, .5)),                          # S1
         cat(bulb(6.4, 4.2, -.3), bulb(11.2, 8.8, .2), bulb(2.0, 10.6, -.4, head=1.3))],
        [cat(BASE, radial(-68, 7.6), radial(-24, 9.6), radial(22, 9.2), radial(66, 7.4)),                   # F1
         cat(radial(-46, 6.8), radial(0, 7.4), radial(44, 6.6))]),
    'yellow': (
        [[L((2.5, 15.4), (13.5, 15.4), r=1.1), L((4, 15), (3, 7), r=1.05), D(3, 7, 1.1),                    # S0
          L((10.4, 15), (10.6, 3.4), r=1.05), D(10.6, 3.4, 1.1)],
         [L((6.8, 15), (6.8, 1.8), r=1.05), D(6.8, 1.8, 1.1), L((13.4, 15), (13.6, 8.6), r=1.0), D(13.6, 8.6, 1.05)]],
        [cat([L((4.0, 15.5), (11.6, 15.5), r=1.15)], finger(FC, -48, 5.6, r=1.2, knob=1.8),                # Y12
             finger(FC, -10, 8.8, r=1.15, bend=-.6, knob=1.7), finger(FC, 36, 7.0, r=1.2, bend=.5, knob=1.9)),
         cat(finger(FC, -30, 9.4, r=1.0, bend=.5, knob=1.6), finger(FC, 14, 11.0, r=1.0, bend=-.4, knob=1.7),
             finger(FC, 56, 4.4, r=1.0, knob=1.5))]),
    'blue': (
        [cat([L((8, 16), (8, 12.6), r=1.3)], [L((8, 12.8), (4.6, 12.0), (3.6, 10.6), (3.4, 4.6), r=1.0), D(3.4, 4.6, 1.05)],  # S3
             [L((8, 12.8), (11.4, 12.0), (12.4, 10.6), (12.6, 3.4), r=1.0), D(12.6, 3.4, 1.05)]),
         cat([L((8, 13), (8, 1.8), r=1.05), D(8, 1.8, 1.1)], [L((3.6, 10.2), (1.4, 9.6), (1.2, 7.6), r=.85), D(1.2, 7.6, .9)],
             [L((12.6, 9.4), (14.8, 8.8), (14.8, 6.6), r=.85), D(14.8, 6.6, .9)])],
        [cat(FOOT_L, FOOT_R, [L((6.6, 16), (6.8, 13.2), r=1.35)],                                          # B7
             arm([(6.8, 13.4), (4.2, 12.6), (2.8, 11.0), (2.4, 6.8)]), arm([(6.8, 13.4), (10.2, 12.8), (12.0, 11.4), (12.6, 5.2)]),
             arm([(12.0, 11.4), (14.4, 10.6), (14.8, 8.6)], r=.85)),
         cat(arm([(6.8, 13.4), (7.2, 9.0), (6.6, 4.4)]), arm([(4.0, 12.8), (4.8, 10.6)], r=.9),
             arm([(9.4, 13.4), (9.8, 11.0), (9.2, 8.8)], r=.9))]),
}


# --- drawing -------------------------------------------------------------------------------------------------------
def _seg(px, py, a, b):
    (ax, ay), (bx, by) = a, b; dx, dy = bx - ax, by - ay; l2 = dx * dx + dy * dy or 1e-9
    t = np.clip(((px - ax) * dx + (py - ay) * dy) / l2, 0, 1)
    return np.hypot(px - ax - t * dx, py - ay - t * dy), t


def raster(prims):
    """The grid cells (G x G) whose centre lies inside a primitive; lines taper from r0 to r1 along their points."""
    c = np.arange(G) + .5; py, px = np.meshgrid(c, c, indexing='ij'); m = np.zeros((G, G), bool)
    for p in prims:
        if p[0] == 'line':
            pts, r0, r1 = p[1], p[2], p[3]; n = len(pts) - 1
            for i in range(n):
                d, t = _seg(px, py, pts[i], pts[i + 1]); m |= d < r0 + (r1 - r0) * (i + t) / n
        else: m |= np.hypot(px - p[1][0], py - p[1][1]) < p[2]
    return m


def tidy(m):
    """Drop lone cells: a cell with no 4-neighbour in the design."""
    p = np.pad(m, 1); n = p[:-2, 1:-1].astype(int) + p[2:, 1:-1] + p[1:-1, :-2] + p[1:-1, 2:]
    return m & (n > 0)


def masks(layers):
    """Layer masks at 4x: the grid cells scaled up, rounded (blurred and cut at one half)."""
    from scipy.ndimage import gaussian_filter
    S = N * K
    return [gaussian_filter(np.kron(tidy(raster(l)), np.ones((S // G, S // G))).astype(float), S / G * .45) > .5 for l in layers]


def polyps(m, seed, n=9):
    """A few small round dots on a mask, evenly spread, kept 4 px inside the edge."""
    from scipy.ndimage import binary_erosion
    S = N * K; ys, xs = np.nonzero(binary_erosion(m, iterations=K * 4))
    if not len(xs): return np.zeros_like(m)
    rnd = random.Random(seed); pts = []
    for _ in range(600):
        if len(pts) >= n: break
        i = rnd.randrange(len(xs)); p = (xs[i], ys[i])
        if all(math.hypot(p[0] - q[0], p[1] - q[1]) > K * 13 for q in pts): pts.append(p)
    yy, xx = np.mgrid[0:S, 0:S]; out = np.zeros_like(m)
    for x, y in pts: out |= np.hypot(xx - x, yy - y) < K * 1.6
    return out


def shade(layers, tones):
    """Depth layers (4x masks, back to front) in three tones; back layers darker, front layer rimmed and dotted."""
    from scipy.ndimage import distance_transform_edt, gaussian_filter, binary_erosion
    S = N * K; rgb = np.zeros((S, S, 3)); a = np.zeros((S, S)); pal = np.array([t[:3] for t in tones], float)
    nl = len(layers)
    for li, m in enumerate(layers):
        dist = gaussian_filter(distance_transform_edt(m), K * 2.5)
        gy, gx = np.gradient(-dist); d = (gx * -.6 + gy * -.8) / (np.hypot(gx, gy) + 1e-9)
        idx = np.where(d > .30, 0, np.where(d < -.42, 2, 1))
        if a.any():
            rim = m & ~binary_erosion(m, iterations=K) & (a > 0); idx = np.where(rim, 2, idx)
        col = pal[idx] * (BACK_DARK if li < nl - 1 and nl > 1 else 1.0)
        rgb[m] = col[m]; a[m] = 1
        if li == nl - 1:
            pm = polyps(m, 7 + li) & m; rgb[pm] = pal[2] * .92
    im = Image.fromarray(np.dstack([np.clip(rgb, 0, 255) * a[..., None], a * 255]).astype(np.uint8), 'RGBa').resize((N, N), Image.BOX).convert('RGBA')
    arr = np.array(im); keep = arr[..., 3] >= 128; arr[..., 3] = np.where(keep, 255, 0); arr[~keep] = 0
    return Image.fromarray(arr, 'RGBA')


def draw():
    """coral_branch_<family> (standing, cross) and coral_fan_<family> (Fan and WallFan) for every family, then the
    grey dead twins coral_branch_dead_<family> / coral_fan_dead_<family>: {name: RGBA}."""
    t = {}
    for fam, (standing, fan) in DESIGNS.items():
        t[f'coral_branch_{fam}'] = shade(masks(standing), TONES[fam]); t[f'coral_fan_{fam}'] = shade(masks(fan), TONES[fam])
    for fam, (standing, fan) in DESIGNS.items():
        t[f'coral_branch_dead_{fam}'] = shade(masks(standing), DEAD[fam]); t[f'coral_fan_dead_{fam}'] = shade(masks(fan), DEAD[fam])
    return t
