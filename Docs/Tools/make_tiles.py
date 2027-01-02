"""Generator of the tiles in Assets/Engine/Resources/Artwork/KenneyDerived (batches of 2026-11-10): HSV recolours of
Kenney Voxel Pack tiles (CC0) plus moss composites, 128x128, and the plant, coral and box-model tiles drawn by
flora_shapes.py, coral_shapes.py and box_shapes.py (imported from this folder). Needs Pillow, numpy and scipy (scipy
for coral_shapes).
Usage: python Docs/Tools/make_tiles.py <project root> <out dir>
Writes every tile and a contact sheet (_sheet.png) to <out dir>; copy the tiles you want into KenneyDerived. The opaque
leaves_* tiles are generated but not in the project (the leaf voxels use the *_transparent ones)."""
import sys, os, colorsys, random, math
from collections import Counter
from PIL import Image, ImageDraw, ImageFilter, ImageChops
import make_tint_tiles

ROOT, OUT = sys.argv[1], sys.argv[2]
K = os.path.join(ROOT, 'Assets/Engine/Resources/Artwork/kenney_voxel-pack/PNG/Tiles')
os.makedirs(OUT, exist_ok=True)


def load(name):
    return Image.open(os.path.join(K, name + '.png')).convert('RGBA')


def recolour(im, mask, hue=None, sat=1.0, val=1.0, hue_shift=0.0, sat_abs=None):
    """Map every pixel whose HSV passes mask(h°, s, v): hue set (or shifted), saturation and value scaled."""
    out = im.copy(); px = out.load(); cache = {}
    for y in range(out.height):
        for x in range(out.width):
            r, g, b, a = px[x, y]
            if a == 0: continue
            key = (r, g, b)
            if key not in cache:
                h, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
                if mask(h * 360, s, v):
                    nh = (hue / 360 if hue is not None else h) + hue_shift / 360
                    nr, ng, nb = colorsys.hsv_to_rgb(nh % 1, min(1, s * sat) if sat_abs is None else sat_abs, min(1, v * val))
                    cache[key] = (round(nr * 255), round(ng * 255), round(nb * 255))
                else:
                    cache[key] = key
            px[x, y] = cache[key] + (a,)
    return out


ALL = lambda h, s, v: True
GREEN = lambda h, s, v: 90 <= h <= 175 and s > .25
WHITE = lambda h, s, v: s < .22 and v > .8

tiles = {}

# --- Grass: the grass tops, sides and green plants are grey tint tiles (DEC-122, Docs/Tools/make_tint_tiles.py); the
# biome colours them. Only the litter and other non-grass recolours stay here. ------------------------------------
# Needle litter (podzol) for the Taiga forest floor.
tiles['litter_top'] = recolour(load('grass_top'), GREEN, 26, .80, .58)
tiles['dirt_litter'] = recolour(load('dirt_grass'), GREEN, 26, .80, .58)

# --- Earth and stone ------------------------------------------------------------------------------------------------
# Mud, sandstone and red sandstone: see "Loose ground revisited" below.


SS = 4  # supersampling of the shape layers


def _wrap_dist(n, ax, ay, bx, by):
    dx = abs(ax - bx); dy = abs(ay - by)
    return math.hypot(min(dx, n - dx), min(dy, n - dy))


def _largest_gap(covered):
    """The longest run of False in a cyclic list."""
    if all(covered): return 0
    k = covered.index(False); best = run = 0
    for c in covered[k:] + covered[:k]:
        run = 0 if c else run + 1; best = max(best, run)
    return best


def spread(rnd, n, radii, tries=800):
    """Centres for shapes of the given radii on the wrapping tile, chosen so that the tiled pattern shows no repeat
    grid (owner 2026-11-25: the green details repeated along visible axes): of `tries` random layouts without big
    overlaps, the one whose longest empty lane across the tile - along x, along y and along both diagonals - is
    shortest."""
    best, best_score = None, 1e9
    for _ in range(tries):
        pts = []
        for r in radii:
            for _ in range(200):
                x, y = rnd.uniform(0, n), rnd.uniform(0, n)
                if all(_wrap_dist(n, x, y, px, py) >= (r + pr) * .8 for (px, py), pr in zip(pts, radii)):
                    pts.append((x, y)); break
            else:
                break
        if len(pts) < len(radii): continue
        score = 0
        for proj, ext in ((lambda x, y: x, 1.0), (lambda x, y: y, 1.0), (lambda x, y: x + y, 1.414), (lambda x, y: x - y, 1.414)):
            covered = [False] * n
            for (x, y), r in zip(pts, radii):
                c, e = proj(x, y), r * .7 * ext
                for u in range(int(c - e), int(c + e) + 1): covered[u % n] = True
            score = max(score, _largest_gap(covered))
        if score < best_score: best, best_score = pts, score
    return best


def _mask(n, polys, dx=0.0, dy=0.0):
    """Supersampled mask of the union of the polygons, shifted by (dx, dy) px and drawn at every wrap offset."""
    m = Image.new('L', (n * SS, n * SS), 0); d = ImageDraw.Draw(m)
    for pts in polys:
        for ox in (-n, 0, n):
            for oy in (-n, 0, n):
                d.polygon([((x + ox + dx) * SS, (y + oy + dy) * SS) for x, y in pts], fill=255)
    return m


def flat_shapes(base, shapes, light=None, shadow=None):
    """Kenney style: flat shapes drawn in order over the base, each a union of polygons in one colour. light = (f, h):
    a top band h px high in the shape colour times f (the Kenney brick and gravel bevel); shadow = (f, dx, dy): the
    ground under the shape, shifted down-right, times f (the Kenney gravel shadow). Seamless: every shape wraps."""
    n = base.width
    img = base.convert('RGBA').resize((n * SS, n * SS), Image.NEAREST)
    for polys, col in shapes:
        m = _mask(n, polys)
        if shadow:
            f, sx, sy = shadow
            dark = img.point(lambda v, f=f: int(v * f)); dark.putalpha(255)
            img = Image.composite(dark, img, ImageChops.subtract(_mask(n, polys, sx, sy), m))
        if light:
            f, h = light
            img.paste(tuple(min(255, int(c * f)) for c in col[:3]) + (255,), mask=m)
            m = ImageChops.darker(m, _mask(n, polys, 0, h))
        img.paste(col, mask=m)
    return img.resize((n, n), Image.BOX)



def _soft_mask(n, polys, dx=0.0, dy=0.0):
    """Antialiased 0..1 mask (numpy) of the wrapping polygons."""
    import numpy as np
    return np.asarray(_mask(n, polys, dx, dy).resize((n, n), Image.BOX)).astype(float) / 255


def shade(img, m, f):
    """Multiply the tile by f where the mask m is set, keeping its texture (the Kenney squares stay visible)."""
    import numpy as np
    a = np.asarray(img.convert('RGBA')).astype(float)
    a[..., :3] = np.clip(a[..., :3] * (1 + (f - 1) * m[..., None]), 0, 255)
    return Image.fromarray(a.astype(np.uint8), 'RGBA')


def speckle(base, seed, count, colours, rmin, rmax, sides=(4, 6), even=False, centres=None):
    """Base tile with small flat polygons (pebbles, grains) in the given colours; seamless (patches wrap). With `even`
    the centres come from spread(), so the flecks do not line up in rows when the tile repeats; `centres` sets them by
    hand (count of them), for a tile whose large walls still show lines."""
    n = base.width; ss = 4
    layer = Image.new('RGBA', (n * ss, n * ss), (0, 0, 0, 0)); d = ImageDraw.Draw(layer)
    rnd = random.Random(seed)
    even = even or centres is not None
    radii = [rnd.uniform(rmin, rmax) for _ in range(count)] if even else None
    if even and centres is None: centres = spread(rnd, n, radii)
    for i in range(count):
        if even: (cx, cy), r = centres[i], radii[i]
        else: cx, cy = rnd.uniform(0, n), rnd.uniform(0, n); r = rnd.uniform(rmin, rmax)
        k = rnd.randint(*sides); a0 = rnd.uniform(0, math.tau)
        pts = [(cx + r * rnd.uniform(.75, 1.1) * math.cos(a0 + j * math.tau / k),
                cy + r * rnd.uniform(.75, 1.1) * math.sin(a0 + j * math.tau / k)) for j in range(k)]
        col = colours[i % len(colours)]
        for ox in (-n, 0, n):
            for oy in (-n, 0, n):
                d.polygon([((x + ox) * ss, (y + oy) * ss) for x, y in pts], fill=col)
    layer = layer.resize((n, n), Image.LANCZOS)
    return Image.alpha_composite(base, layer)


def veins(base, seed, count, colour, width):
    """Base tile with thin wandering veins (marble); seamless (veins wrap)."""
    n = base.width; ss = 4
    layer = Image.new('RGBA', (n * ss, n * ss), (0, 0, 0, 0)); d = ImageDraw.Draw(layer)
    rnd = random.Random(seed)
    for i in range(count):
        x, y = rnd.uniform(0, n), rnd.uniform(0, n); a = rnd.uniform(0, math.tau); pts = [(x, y)]
        for j in range(rnd.randint(8, 14)):
            a += rnd.uniform(-.6, .6); x += 7 * math.cos(a); y += 7 * math.sin(a); pts.append((x, y))
        for ox in (-n, 0, n):
            for oy in (-n, 0, n):
                d.line([((px + ox) * ss, (py + oy) * ss) for px, py in pts], fill=colour, width=width * ss)
    layer = layer.resize((n, n), Image.LANCZOS)
    return Image.alpha_composite(base, layer)


def tone(im, f, alpha=255):
    """The tile's mean colour scaled by f: a Kenney-style shape colour a few percent off the base."""
    r, g, b = [sum(c) / len(c) for c in zip(*[im.getpixel((x, y))[:3] for y in range(im.height) for x in range(im.width)])]
    return (min(255, int(r * f)), min(255, int(g * f)), min(255, int(b * f)), alpha)


def blots(base, seed, count, factors, rmin, rmax, sides=(4, 4)):
    """Kenney style: a few large flat shapes a few percent lighter or darker than the base (speckle with tones)."""
    return speckle(base, seed, count, [tone(base, f) for f in factors], rmin, rmax, sides)


# --- Ground and rock variety (batch 2026-11-24, WorldGen v2 V4, DEC-190) --------------------------------------------
# Simplified 2026-11-25: the first batch (many small grains in black, white and orange, thin veins) was far more
# detailed than the Kenney tiles. Owner rule: no detail smaller than in the Kenney tiles, whose smallest squares are
# about 6 px across (radius 4.5). Every tile is a recoloured Kenney tile plus flat shapes of Kenney size; moss and
# leaves are at least twice that.
# Round 7 (owner 2026-11-25: moss and litter too detailed and not organic, coarse dirt too detailed): every one is a
# recoloured Kenney tile plus a few flat shapes of the size of that tile's own big details. Round 8 (owner: blend
# with the neighbouring dirt and grass): fewer shapes, and all of them stay inside the tile, so a block's edge is plain
# base colour and runs into the dirt or grass next to it.


def inside(rnd, n, radii, pad=5, tries=300):
    """Centres for shapes of the given radii that stay `pad` px inside the tile edges (no shape crosses the border);
    of `tries` random layouts without overlaps, the one whose closest pair of shapes is furthest apart."""
    best, best_gap = None, -1e9
    for _ in range(tries):
        pts = []
        for r in radii:
            for _ in range(100):
                x, y = rnd.uniform(r + pad, n - r - pad), rnd.uniform(r + pad, n - r - pad)
                if all(math.hypot(x - px, y - py) >= r + pr + 6 for (px, py), pr in zip(pts, radii)):
                    pts.append((x, y)); break
            else:
                break
        if len(pts) < len(radii): continue
        gap = min([math.hypot(x1 - x2, y1 - y2) - r1 - r2 for i, ((x1, y1), r1) in enumerate(zip(pts, radii))
                   for (x2, y2), r2 in zip(pts[i + 1:], radii[i + 1:])] or [0])
        if gap > best_gap: best, best_gap = pts, gap
    return best


def _lin(c):
    c /= 255
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def _srgb(l):
    l = max(0.0, min(1.0, l))
    return round(255 * (12.92 * l if l <= 0.0031308 else 1.055 * l ** (1 / 2.4) - 0.055))


def tint_grey(im, grey_mean=0.70):
    """The tile in grey for a biome tint: relative luminance kept, linear mean scaled to grey_mean (TINT_GREY_MEAN,
    as Docs/Tools/make_tint_tiles.py does), so the shader's biome colour is the mean colour the tile shows."""
    px = im.load(); w, h = im.size
    lum = lambda r, g, b: 0.2126 * _lin(r) + 0.7152 * _lin(g) + 0.0722 * _lin(b)
    lums = [lum(*px[x, y][:3]) for y in range(h) for x in range(w)]
    # the scale that gives grey_mean after the bright texels clip at 1 (a plain mean / grey_mean scale ends low)
    lo, hi = 0.0, 4.0 * grey_mean / (sum(lums) / len(lums))
    for _ in range(40):
        k = (lo + hi) / 2
        if sum(min(1.0, l * k) for l in lums) / len(lums) < grey_mean: lo = k
        else: hi = k
    out = im.copy(); opx = out.load()
    for y in range(h):
        for x in range(w):
            v = _srgb(lums[x + y * w] * k); opx[x, y] = (v, v, v, px[x, y][3])
    return out


def mean_colour(im):
    """The linear-light mean colour of a tile, as sRGB 0..1 (for a biome tint colour)."""
    px = im.load(); w, h = im.size; n = w * h
    return tuple(round(_srgb(sum(_lin(px[x, y][i]) for y in range(h) for x in range(w)) / n) / 255, 3) for i in range(3))


def inner_shapes(base, seed, count, rmin, rmax, colours, sides, jitter=(.8, 1.0)):
    """A few flat polygons of radius rmin..rmax, kept inside the tile edges (inside())."""
    rnd = random.Random(seed); radii = [rnd.uniform(rmin, rmax) for _ in range(count)]; shapes = []
    for i, ((x, y), r) in enumerate(zip(inside(rnd, base.width, radii), radii)):
        k = rnd.randint(*sides); a0 = rnd.uniform(0, math.tau)
        pts = [(x + r * rnd.uniform(*jitter) * math.cos(a0 + j * math.tau / k), y + r * rnd.uniform(*jitter) * math.sin(a0 + j * math.tau / k))
               for j in range(k)]
        shapes.append(([pts], colours[i % len(colours)]))
    return flat_shapes(base, shapes)


# Coarse dirt: the Kenney dirt only a touch darker (so it runs into the dirt next to it), with five flat grey
# pebbles the size of the dirt's big squares.
tiles['coarse_dirt'] = inner_shapes(recolour(load('dirt'), ALL, None, .97, .96), 31, 5, 11, 15,
                                    [(148, 134, 118, 255), (124, 110, 96, 255), (164, 150, 132, 255)], (4, 4), (1.0, 1.0))
# Moss: the Kenney leaves (denser, darker triangles than the grass) in olive, so it does not read as grass, with a few
# moss cushions of pebble size in a lighter and a darker olive; its dirt side with the moss fringe in the same olive
# (fixed colour, no tint).
tiles['moss_top'] = inner_shapes(recolour(load('leaves'), ALL, 74, .66, .78), 37, 5, 11, 15,
                                 [(146, 166, 72, 255), (100, 120, 52, 255)], (6, 8))
tiles['dirt_moss'] = recolour(load('dirt_grass'), GREEN, 74, .66, .66)
# MossBlock side (MB4, voxel session 2026-12-22; moss on cave walls and ceilings): the moss_top base turned a quarter
# with its five cushions laid out by another seed (6: no three cushions in a column) and drawn halfway to the base's
# mean colour (119, 135, 65), so a big wall seen face on shows no dot lattice (MB2, full contrast, did in game); top
# and bottom of the block are moss_top.
tiles['moss_block_side'] = inner_shapes(recolour(load('leaves'), ALL, 74, .66, .78).rotate(90), 6, 5, 11, 15,
                                        [(132, 150, 68, 255), (110, 128, 58, 255)], (6, 8))
# Leaf litter (DEC-206): tinted per biome like grass (Biome.LitterColor, tint layer 3). The tile is the Kenney leaves in
# the Jungle look picked by the owner (L1: dark green with olive, dark and ochre fallen leaves of pebble size), turned grey
# with a linear mean of TINT_GREY_MEAN, so the biome colour is its mean; the side is a copy of the grass side tint tile
# (a texture carries one tint word, so Grass and LitterLeaves cannot share it) with the grass overlay as its mask, so
# the fringe takes the litter colour (Litter is the Taiga needle litter, untinted).
_leaf_litter = inner_shapes(recolour(load('leaves'), ALL, 100, .62, .52), 43, 5, 11, 15,
                            [(118, 140, 52, 255), (88, 104, 40, 255), (140, 128, 60, 255)], (3, 5), (.75, 1.0))
tiles['leaf_litter_top_tint'] = tint_grey(_leaf_litter)
tiles['dirt_litter_tint'], _ = make_tint_tiles.soft_edge(*make_tint_tiles.grey(load('dirt_grass'), make_tint_tiles.GREEN))
print('Jungle LitterColor (mean of the L1 tile):', mean_colour(_leaf_litter))
# Rock types: granite pale pink-grey (tour round 7: a saturated red read as Badlands terracotta), diorite light grey,
# andesite mid grey, each with Kenney-size squares in clear lighter and darker tones (the ±12 % round was too plain);
# marble see below. Round 9 (owner 2026-11-25: they must work together with std:Stone):
# all four are the Kenney stone tile - faintly warm (granite, with pink flecks), and in its own cool hue lighter
# (diorite) or darker (andesite) - with about a dozen evenly spread flecks instead of 22 random ones (those lined up in rows).
_granite = recolour(load('stone'), ALL, 16, sat_abs=.07, val=1.0)
tiles['granite'] = speckle(_granite, 44, 12, [(196, 138, 124, 255), tone(_granite, .74), tone(_granite, 1.18)], 4.5, 9, (4, 4), True)
_diorite = recolour(load('stone'), ALL, None, .40, 1.15)
tiles['diorite'] = speckle(_diorite, 53, 12, [tone(_diorite, .72), tone(_diorite, .86)], 4.5, 9, (4, 4), True)
_andesite = recolour(load('stone'), ALL, None, .60, .84)
tiles['andesite'] = speckle(_andesite, 59, 12, [tone(_andesite, 1.26), tone(_andesite, .80)], 4.5, 9, (4, 4), True)
# Marble (round 9, owner: the wavy snow bands read as sand, veins rejected): the Kenney stone tile nearly white in the
# stone's own hue, with six soft grey patches a few percent darker so it is a little more than plain white stone.
# Fewer flecks than the stone (owner): the stone's lighter squares take the base colour, its darker ones keep about
# half their contrast.
_marble = recolour(recolour(recolour(load('stone'), lambda h, s, v: v > .665, 184, sat_abs=.035, val=1.306),
                            lambda h, s, v: v < .63, 184, sat_abs=.035, val=1.415),
                   lambda h, s, v: .63 <= v <= .665, 184, sat_abs=.035, val=1.36)
tiles['marble'] = speckle(_marble, 71, 6, [tone(_marble, .93), tone(_marble, .95)], 12, 18, (5, 7), True)

# Clay: soft blue-grey clay for swamp, lake and sea floors (the coloured Badlands ones are the Terracotta* voxels).
tiles['clay_grey'] = recolour(load('dirt'), ALL, 208, sat_abs=.14, val=1.02)
# Peat: dark brown-black swamp ground (the recoloured Kenney dirt, no streaks).
tiles['peat'] = recolour(load('dirt'), ALL, 18, .55, .30)


COBBLE_K = 48  # outline vertices of a cobble


def _cobble_profile(rnd, r):
    """Radius per outline direction of a fresh cobble: a rounded square (superellipse) squashed and turned, with a
    slight wobble."""
    asp = rnd.uniform(.75, 1.0); ang = rnd.uniform(0, math.pi); pw = rnd.uniform(2.4, 3.2)
    w2, p2, w3, p3 = rnd.uniform(0, .06), rnd.uniform(0, math.tau), rnd.uniform(0, .05), rnd.uniform(0, math.tau)
    out = []
    for j in range(COBBLE_K):
        t = j * math.tau / COBBLE_K; c, s_ = math.cos(t - ang), math.sin(t - ang)
        out.append(r * (abs(c) ** pw + abs(s_ / asp) ** pw) ** (-1 / pw) * (1 + w2 * math.sin(2 * t + p2) + w3 * math.sin(3 * t + p3)))
    return out


def _cobble_outline(cx, cy, radii, grow=0.0):
    return [(cx + (r + grow) * math.cos(j * math.tau / COBBLE_K), cy + (r + grow) * math.sin(j * math.tau / COBBLE_K))
            for j, r in enumerate(radii)]


def cobble(seed, sizes, fill, gap=5, cap=1.25, smooth=.5, tries=300, steps=40, joint=.82, tones=(.96, 1.0, 1.03),
           light=(1.05, 3)):
    """Kenney-style cobblestone (redesigned 2026-11-25, owner: no Voronoi; like the newer Minecraft cobblestone):
    rounded stones of clearly different sizes. The `sizes` are placed one by one, biggest first, each at the free
    spot that touches its neighbours most, at least `gap` px apart; stones of radius `fill` then go into the holes
    until none fits. Last, every stone grows outline point by outline point towards its neighbours, at most `cap`
    times its first radius and smoothed each step, so the joints close to about `gap` px but the stones stay round;
    drawn on the Kenney stone tile (round 7, owner: more like the stone): the joints darken it by `joint`, every stone
    shades it by one of `tones` and gets a light top band (`light` = factor, px), so the stone's own squares stay
    visible. Seamless: every stone and test wraps."""
    import numpy as np
    n = 128; K = COBBLE_K; rnd = random.Random(seed); stones = []; occ = np.zeros((n, n), bool)

    def raster(pts):
        m = Image.new('L', (n, n), 0); d = ImageDraw.Draw(m)
        for ox in (-n, 0, n):
            for oy in (-n, 0, n):
                d.polygon([(x + ox, y + oy) for x, y in pts], fill=1)
        return np.asarray(m).astype(bool)

    def place(r):
        nonlocal occ
        best, best_touch = None, -1
        for _ in range(tries):
            cx, cy, radii = rnd.uniform(0, n), rnd.uniform(0, n), _cobble_profile(rnd, r)
            if (raster(_cobble_outline(cx, cy, radii, gap)) & occ).any(): continue
            touch = (raster(_cobble_outline(cx, cy, radii, gap + 4)) & occ).sum()
            if touch > best_touch: best, best_touch = (cx, cy, np.array(radii)), touch
        if best is None: return False
        stones.append(best); occ |= raster(_cobble_outline(*best)); return True

    for r in sizes: place(r)
    while place(rnd.uniform(*fill)): pass
    first = [st[2].copy() for st in stones]
    disc = [(dx, dy) for dy in range(-gap, gap + 1) for dx in range(-gap, gap + 1) if dx * dx + dy * dy <= gap * gap]
    for _ in range(steps):
        masks = [raster(_cobble_outline(*st)) for st in stones]; grown = False
        for i, (cx, cy, radii) in enumerate(stones):
            others = np.zeros((n, n), bool)
            for j, m in enumerate(masks):
                if j != i: others |= m
            block = others.copy()
            for dx, dy in disc: block |= np.roll(np.roll(others, dy, 0), dx, 1)
            free = lambda k, r: not block[int(cy + r * math.sin(k * math.tau / K)) % n, int(cx + r * math.cos(k * math.tau / K)) % n]
            new = radii.copy()
            for k in range(K):
                if radii[k] + .5 <= first[i][k] * cap and free(k, radii[k] + .5): new[k] = radii[k] + .5; grown = True
            new = (1 - smooth) * new + smooth / 2 * (np.roll(new, 1) + np.roll(new, -1))
            for k in range(K):
                if not free(k, new[k]): new[k] = min(new[k], radii[k])
            stones[i] = (cx, cy, new)
        if not grown: break
    rnd_tone = random.Random(seed); outlines = [[_cobble_outline(cx, cy, radii)] for cx, cy, radii in stones]
    img = shade(load('stone'), 1 - np.clip(sum(_soft_mask(n, o) for o in outlines), 0, 1), joint)
    for o in outlines:
        m = _soft_mask(n, o)
        img = shade(img, m, rnd_tone.choice(tones))
        img = shade(img, np.clip(m - _soft_mask(n, o, 0, light[1]), 0, 1), light[0])
    return img


# Round 7 (owner: should look more like the stone): five big stones, then radius 11-14 ones in the holes.
tiles['cobblestone'] = cobble(81, (27, 24, 20, 17, 15), (11, 14))

# --- Loose ground revisited (voxel session, owner 2026-11-28) --------------------------------------------------------
def _components(im, field, diagonal=True):
    """Pixel lists of the shapes on a Kenney tile: connected pixels that are not the field colour (wrapping)."""
    p = im.convert('RGB').load(); n = im.width; seen = set(); out = []
    steps = [(dx, dy) for dx in (-1, 0, 1) for dy in (-1, 0, 1) if (dx or dy) and (diagonal or not (dx and dy))]
    for y in range(n):
        for x in range(n):
            if p[x, y] == field or (x, y) in seen: continue
            st = [(x, y)]; seen.add((x, y)); pts = []
            while st:
                a, b = st.pop(); pts.append((a, b))
                for dx, dy in steps:
                    q = ((a + dx) % n, (b + dy) % n)
                    if q not in seen and p[q] != field: seen.add(q); st.append(q)
            out.append(pts)
    return out


def _scaled(im, col):
    """The tile with its mean colour moved to col, every pixel keeping its ratio to the mean (the shapes stay)."""
    a = [c for c in tone(im, 1.0)[:3]]; o = im.copy(); po = o.load()
    for y in range(o.height):
        for x in range(o.width):
            *c, al = po[x, y]; po[x, y] = tuple(min(255, round(v * t / m)) for v, t, m in zip(c, col, a)) + (al,)
    return o


# Gravel (owner picks R2 + V2: "gravel, not stone gravel", finer, "half dense as it looks less busy"; in game still a
# bit busy, so G1 tones + 40 % fewer pebbles): the Kenney gravel squares at half size (the tile shrunk to 64 and laid
# 2x2), ground towards the stone and 35 % of the way to the pebbles. Each kept square gets one of three tones (grey,
# brown-grey, beige moved towards the stone, then 55 % of the way to the ground's own pebble tone, then half way to that
# tone); 40 % of the squares are dropped and leave plain ground. The pebbles' shadow edges (Kenney pixels darker than
# the field) are a shade of the ground at half Kenney's depth, so the pebbles do not pop (owner pick C). Replaces the
# Kenney gravel_stone (stone's colour). Fix 2026-11-29 (owner, after PR #96: "a bit too dark, more in the stone
# direction", pick G2): the finished tile's mean colour moved 60 % of the way to the Kenney stone mean, every pixel
# keeping its ratio to the mean (brightness 127 -> 145; cobblestone 149, stone 157).
def gravel(calm=.5, keep=.6, shadow=.5, to_stone=.6):
    g = load('gravel_stone').convert('RGB'); n = g.width; field, top = (137, 164, 166), (161, 194, 196)
    k = Image.new('RGB', (n, n)); half = g.resize((n // 2, n // 2), Image.NEAREST)
    for a in (0, n // 2):
        for b in (0, n // 2): k.paste(half, (a, b))
    kp = k.load()
    lerp = lambda a, b, t: tuple(round(x + (y - x) * t) for x, y in zip(a, b))
    ground = tuple(round(v * .84) for v in lerp((104, 99, 92), field, .75)); own = tuple(round(v * 1.14) for v in ground)
    pal = [lerp(own, lerp(c, field, .45), .55) for c in ((148, 145, 140), (146, 130, 112), (176, 168, 153))]
    ground = lerp(ground, own, .35); pal = [lerp(c, own, calm) for c in pal]
    rnd = random.Random(3); kept = random.Random(11); o = Image.new('RGBA', k.size); op = o.load()
    for y in range(k.height):
        for x in range(k.width): op[x, y] = tuple(round(c * v / m) for c, v, m in zip(ground, kp[x, y], field)) + (255,)
    for pts in _components(k, field):
        c = rnd.choices(pal, (4, 3, 2))[0]
        if kept.random() > keep:
            for x, y in pts: op[x, y] = ground + (255,)
            continue
        for x, y in pts:
            if sum(kp[x, y]) < sum(field):
                op[x, y] = tuple(round(gc * (1 - (1 - v / m) * shadow)) for gc, v, m in zip(ground, kp[x, y], field)) + (255,)
            else: op[x, y] = tuple(min(255, round(cc * v / m)) for cc, v, m in zip(c, kp[x, y], top)) + (255,)
    return _scaled(o, lerp(tone(o, 1.0)[:3], tone(load('stone'), 1.0)[:3], to_stone))


tiles['gravel'] = gravel()


# Sand (owner pick S2 with small grains: the Kenney sand waves read as water): the waves at half strength, and the
# red-sand squares at half size (2x2), half of them kept, as brightness steps x1.6 on the sand. Colour unchanged.
def calm_grains(name, waves=.5, grains=1.6, keep=.5, seed=5, dark_to=None):
    """The Kenney tile `name` with its waves at `waves` strength round the mean colour, and the red-sand squares at
    half size (2x2), `keep` of them kept, as brightness steps x`grains`. With `dark_to`, the darker grains blend
    toward that colour instead of darkening."""
    import numpy as np
    s = np.asarray(load(name).convert('RGB')).astype(float); m = s.reshape(-1, 3).mean(0); n = s.shape[0]
    r = np.asarray(load('redsand').convert('RGB')).astype(float).sum(2) / sum((187, 94, 68))
    half = np.asarray(Image.fromarray(((r - .9) * 1000).clip(0, 255).astype(np.uint8)).resize((n // 2, n // 2), Image.BOX))
    small = np.tile(half.astype(float) / 1000 + .9, (2, 2)); mark = np.abs(small - 1) > .004
    lab = -np.ones((n, n), int); k = 0
    for y in range(n):
        for x in range(n):
            if mark[y, x] and lab[y, x] < 0:
                st = [(x, y)]; lab[y, x] = k
                while st:
                    a, b = st.pop()
                    for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                        q = ((a + dx) % n, (b + dy) % n)
                        if mark[q[1], q[0]] and lab[q[1], q[0]] < 0: lab[q[1], q[0]] = k; st.append(q)
                k += 1
    rnd = random.Random(seed); kp = np.array([rnd.random() < keep for _ in range(k)] + [False])
    small = np.where(kp[lab], small, 1.0)
    g = ((small - 1) * grains)[..., None]
    out = (m + (s - m) * waves) * (1 + np.maximum(g, 0))
    if dark_to is None: out = out * (1 + np.minimum(g, 0))
    else: out = out + (np.array(dark_to, float) - out) * np.minimum(1, -np.minimum(g, 0) * 6)
    return Image.fromarray(out.clip(0, 255).round().astype(np.uint8)).convert('RGBA')


tiles['sand'] = calm_grains('sand')


# Sandstone and red sandstone (owner picks 2026-11-28): one material with its own top, as Minecraft's sandstone (a
# TopBottomSides voxel, not a DEC-203 combination). Side (pick SC2, 10 % grains): the Kenney stone squares at full
# strength with a hint of the new sand's grains (its waves divided out), a little darker than the sand above (value
# x.92, saturation x1.08 of the old sandstone tile and of the Kenney red sand stone). Top and bottom: smoother (squares
# .30, grains .45) and 5 % lighter. The side's top edge shows the top as a bedding strip (pick S3): about 11 px, its
# lower edge in flat 8-px steps of -3..+3 px (wrapping), softened by a 5-px fade.
def sandstone(col, seed=4, h=11, fade=5):
    import numpy as np
    st = np.asarray(load('stone').convert('RGB')).astype(float); stone_r = (st / st.reshape(-1, 3).mean(0)).mean(2)
    sd = np.asarray(tiles['sand'].convert('RGB')).astype(float); kb = np.asarray(load('sand').convert('RGB')).astype(float)
    m = kb.reshape(-1, 3).mean(0); grain_r = (sd / (m + (kb - m) * .5)).mean(2)
    img = lambda c, r: (np.array(c) * r[..., None]).clip(0, 255).round().astype(np.uint8)
    side = img(col, stone_r * grain_r ** .10).astype(float)
    top = img(tuple(min(255, round(c * 1.05)) for c in col), stone_r ** .30 * grain_r ** .45)
    n = side.shape[0]; rnd = random.Random(seed); k = n // 8
    hs = [h + rnd.choice((-3, -1, 0, 2, 3)) for _ in range(k)]
    hs = [round((hs[i - 1] + 2 * hs[i] + hs[(i + 1) % k]) / 4) for i in range(k)]
    rows = np.arange(n); t = top.astype(float)
    for x in range(n):
        w = np.clip((hs[x // 8] + fade - rows) / fade, 0, 1)[:, None]
        side[:, x] = t[:, x] * w + side[:, x] * (1 - w)
    as_img = lambda a: Image.fromarray(np.asarray(a).round().astype(np.uint8)).convert('RGBA')
    return as_img(top), as_img(side)


tiles['sandstone_top'], tiles['sandstone'] = sandstone((204, 181, 135))
tiles['sandstone_red_top'], tiles['sandstone_red'] = sandstone((167, 85, 53))

# Mud (owner pick U3, 2026-11-28): the old Kenney-dirt mud moved halfway to Minecraft's mud, a dark grey-brown.
tiles['mud'] = _scaled(recolour(load('dirt'), ALL, 12, sat_abs=.22, val=1.0), (66, 56, 54))

def spread_tones(im, k):
    """The tile's tones pushed k times further from its mean colour (k > 1: shapes read clearer, k < 1: calmer)."""
    m = tone(im, 1.0)[:3]; o = im.copy(); po = o.load()
    for y in range(o.height):
        for x in range(o.width):
            *c, a = po[x, y]; po[x, y] = tuple(max(0, min(255, round(mm + (v - mm) * k))) for v, mm in zip(c, m)) + (a,)
    return o


# Terracotta (owner 2026-11-28: the coloured clays are baked clay, as in Minecraft; pick T2): the Kenney stone squares
# calmed to .35 in the old clay colours (mean of the old redstone recolour), with 14 small dots, no hexagons. The soft
# grey clay_grey stays clay.
TERRACOTTA = {'orange': (24, 1.05, 1.12), 'yellow': (44, .85, 1.18), 'white': (30, .16, 1.30), 'brown': (18, .85, .62)}
for n, (h, s, v) in TERRACOTTA.items():
    mean = tone(recolour(load('redstone'), ALL, h, s, v), 1.0)[:3]
    hh, ss, _ = colorsys.rgb_to_hsv(*(c / 255 for c in mean))
    _st = _scaled(recolour(load('stone'), ALL, hh * 360, sat_abs=ss, val=1.0), mean)
    tiles[f'terracotta_{n}'] = speckle(spread_tones(_st, .35), 61, 14, [tone(_st, .90), tone(_st, 1.07)], 2, 3.5, (4, 4), True)

# --- Deep rock, ores and geodes (WorldGen v2 V6a, 2026-11-28) ------------------------------------------------------
# Owner picks: Minecraft's deep slate layer with deep ore variants, tuff, rock salt, the Earth-like MC ore set (copper =
# the Kenney green iron tile, new lapis, tin, sapphire, ruby and emerald in stone) and rare geodes with four crystal
# kinds in a calcite and basalt shell. Every tile is a recoloured Kenney stone tile with Kenney-size flat shapes; the
# ores are the Kenney ore shapes cut out of their tile and laid on the new rock.


def ore_on(ore, base, new_base, face=None):
    """The Kenney ore tile `ore` (shapes on the rock tile `base`) moved onto `new_base`: the pixels that differ from the
    rock are the ore; those in the rock's own hue and darker (the shapes' shaded sides) are re-shaded from `new_base`
    at the same spot by the same factor, the others (the faces) are kept, or recoloured by `face`."""
    o = load(ore); b = load(base); n = new_base.convert('RGBA').copy()
    po, pb, pn = o.load(), b.load(), n.load()
    faces = Image.new('RGBA', o.size, (0, 0, 0, 0)); pf = faces.load()
    for y in range(o.height):
        for x in range(o.width):
            co, cb = po[x, y], pb[x, y]
            if sum(abs(co[i] - cb[i]) for i in range(3)) <= 10: continue
            ho, so, vo = colorsys.rgb_to_hsv(*[c / 255 for c in co[:3]])
            hb, sb, vb = colorsys.rgb_to_hsv(*[c / 255 for c in cb[:3]])
            dh = min(abs(ho - hb), 1 - abs(ho - hb)) * 360
            if dh < 15 and abs(so - sb) < .07 and vo <= vb + .01:
                f = vo / max(vb, 1e-3)
                pn[x, y] = tuple(min(255, round(c * f)) for c in pn[x, y][:3]) + (255,)
            else:
                pf[x, y] = co
    if face: faces = face(faces)
    return Image.alpha_composite(n, faces)


# Deep slate on the greystone tile (hexagons, so it feels unlike the square stone), neutral dark grey (owner 2026-11-28:
# the first blue-grey stone recolour read teal in cave light).
_deepslate = recolour(load('greystone'), ALL, 240, sat_abs=.04, val=.54)
tiles['deepslate'] = speckle(_deepslate, 91, 8, [tone(_deepslate, .74), tone(_deepslate, 1.18)], 5, 9, (4, 4), True)
# Obsidian (where lava meets water, the volcano crater rim and the cone nests). Redrawn 2026-12-16 (owner in-game: the
# first near-black purple, stone val .20 sat .45 with lighter purple shapes, was "too violet"; pick OB1V50, notes
# obsidian-redraw): near black (mean ~17, basalt ~34; mean dE to basalt 8.0, at val .16 it was 3.3 and read as basalt),
# the Kenney stone squares pushed 2x so they still show, five medium facets with a light grey top rim (the Kenney bevel,
# a glassy edge), then the base and facets turned to the old hue at half its saturation; the grey rims stay grey.
def _facets(base, seed, count, rmin, rmax, cols, rim):
    """Flat facets kept inside the tile edges (inside()), each with a light top rim (flat_shapes light band)."""
    rnd = random.Random(seed); rad = [rnd.uniform(rmin, rmax) for _ in range(count)]; sh = []
    for i, ((x, y), r) in enumerate(zip(inside(rnd, base.width, rad, pad=6), rad)):
        k = rnd.randint(4, 5); a0 = rnd.uniform(0, math.tau)
        pts = [(x + r * rnd.uniform(.75, 1.0) * math.cos(a0 + j * math.tau / k),
                y + r * rnd.uniform(.75, 1.0) * math.sin(a0 + j * math.tau / k)) for j in range(k)]
        sh.append(([pts], cols[i % len(cols)]))
    return flat_shapes(base, sh, light=rim)


_obsidian = spread_tones(recolour(load('stone'), ALL, 235, sat_abs=.06, val=.10), 2.0)
_obsidian = _facets(_obsidian, 113, 5, 8, 12, [(30, 30, 34, 255), (24, 24, 28, 255)], (3.0, 3))
tiles['obsidian'] = recolour(_obsidian, lambda h, s, v: v < 50 / 255, 266, sat_abs=.45 * 50 / 100)
_tuff = recolour(load('stone'), ALL, 58, sat_abs=.13, val=.80)
tiles['tuff'] = speckle(_tuff, 97, 12, [tone(_tuff, .76), tone(_tuff, 1.20), (150, 146, 120, 255)], 4.5, 9, (4, 6), True)
_calcite = recolour(load('stone'), ALL, 48, sat_abs=.05, val=1.40)
tiles['calcite'] = speckle(_calcite, 101, 8, [tone(_calcite, .90), tone(_calcite, .94)], 6, 11, (4, 4), True)
# Basalt (voxel review 2026-11-28, owner: dark, then H3 columns + flecks): blue-black, darker than the deep slate, on
# the greystone hexagons like the deep slate (basalt cools into hexagonal columns), with the hexagons' tones pushed 1.6x
# apart from the mean so the columns read against the slate, and six small flecks. The value keeps the brightness
# of the first dark basalt (stone tile, val .26); the dark grey (236, .07, .40) matched the slate and hid the geode shell.
def darken_field(im, f):
    """The greystone field (the joints between the hexagons, colour sum 353) times f, so the columns stand apart."""
    gp = load('greystone').convert('RGB').load(); o = im.copy(); po = o.load()
    for y in range(o.height):
        for x in range(o.width):
            if abs(sum(gp[x, y]) - 353) <= 4: *c, a = po[x, y]; po[x, y] = tuple(round(v * f) for v in c) + (a,)
    return o


# Owner pick B2 (in game, 2026-11-28): the joints .74, darker than both column tones; the flecks follow the new mean.
# The tile itself is made after the crystals below, as its fix needs the greystone hexagons.
_salt = recolour(load('stone'), ALL, 6, sat_abs=.14, val=1.32)
tiles['rock_salt'] = inner_shapes(_salt, 107, 6, 9, 14, [(246, 232, 228, 255), (222, 196, 190, 255), (236, 214, 206, 255)], (4, 4), (1.0, 1.0))
# Crystals (voxel review 2026-11-28). Round 1: the first tile (gem-coloured stone with small triangles) read as stone;
# the owner picked E5, the greystone hexagons as a crystal cluster with three facets and glints. Round 3 (in game it
# looked out of place next to the other rocks): E5's idea with simpler shapes on S2's ground - the Kenney stone tile in
# the gem colour with the six largest greystone hexagons as crystals, each with three flat facets cut from its centre
# (lit upper left, mid side, shaded lower right) and a small light glint near the lit corner. The colours are the
# reviewed ones. Quartz cool white: the warm white matched calcite.
CRYSTAL = {'amethyst': (276, .55, .634), 'quartz': (215, .10, .9345), 'citrine': (42, .70, .8237), 'celestine': (198, .40, .8514)}


def _hexagons():
    """The greystone hexagons (every tone but the field's) as pixel lists with their centre, labelled on a 3x3 tiling
    so the ones cut by the tile edge stay whole; only those reaching into the middle tile are kept."""
    g = load('greystone').convert('RGB'); n = g.width; px = g.load()
    field = [[abs(sum(px[x % n, y % n]) - (103 + 124 + 126)) <= 4 for x in range(3 * n)] for y in range(3 * n)]
    seen = [[False] * (3 * n) for _ in range(3 * n)]; out = []
    for y0 in range(3 * n):
        for x0 in range(3 * n):
            if field[y0][x0] or seen[y0][x0]: continue
            stack = [(x0, y0)]; seen[y0][x0] = True; pts = []
            while stack:
                x, y = stack.pop(); pts.append((x, y))
                for x2, y2 in ((x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1)):
                    if 0 <= x2 < 3 * n and 0 <= y2 < 3 * n and not seen[y2][x2] and not field[y2][x2]:
                        seen[y2][x2] = True; stack.append((x2, y2))
            if any(n <= x < 2 * n and n <= y < 2 * n for x, y in pts):
                out.append((pts, sum(x for x, _ in pts) / len(pts), sum(y for _, y in pts) / len(pts)))
    return out, n


# Fix 2026-11-29 (owner, after PR #96): the six crystals read as a regular grid when the tile repeats, and crystals cut
# by the tile edge joined into lines across blocks. Now every block is one cluster that stays 3 px off the edge (pick
# C2 with less overlap plus three small crystals towards the edges): the greystone hexagons moved to new centres,
# the big one in the middle, four around it, three small ones (scaled down) near the edges; each crystal's tones +-7 %.
CLUSTER = [(7, 64, 15, .58), (7, 112, 62, .64), (7, 18, 111, .52),  # (size rank, centre x, centre y[, scale])
           (4, 36, 40), (7, 92, 38), (6, 94, 92), (5, 36, 94), (0, 64, 66)]


def crystal(h, sa, bv, hexes, n, layout=CLUSTER, jitter=.07, seed=5, pad=3):
    c = lambda s, v: tuple(round(q * 255) for q in colorsys.hsv_to_rgb(h / 360, min(1, s), min(1, v))) + (255,)
    # the ground: the Kenney stone tile scaled to the gem colour at bv * .90 (its squares keep their relative tones)
    stone = recolour(load('stone'), ALL, h, sat_abs=sa, val=1.0); m = tone(stone, 1.0)[:3]; g = c(sa, bv * .90)[:3]
    im = stone.copy(); p = im.load()
    for y in range(n):
        for x in range(n):
            q = p[x, y]; p[x, y] = tuple(min(255, round(t * v / mm)) for t, v, mm in zip(g, q[:3], m)) + (255,)
    # the hexagons whose centre lies in the tile, largest first; drawn in layout order (later ones in front)
    inside = sorted((hh for hh in hexes if n <= hh[1] < 2 * n and n <= hh[2] < 2 * n), key=lambda hh: -len(hh[0]))
    rnd = random.Random(seed)
    for item in layout:
        rank, nx, ny = item[:3]; sc = item[3] if len(item) > 3 else 1.0
        pts, cx, cy = inside[rank]; k = 1 + rnd.uniform(-jitter, jitter)
        moved = sorted({(round(nx + (x - cx) * sc), round(ny + (y - cy) * sc)) for x, y in pts})
        assert all(pad <= x < n - pad and pad <= y < n - pad for x, y in moved), item
        lit, side, dark, glint = c(sa * .80, bv * 1.22 * k), c(sa, bv * 1.06 * k), c(sa * 1.05, bv * .97 * k), c(sa * .35, bv * 1.6)
        for x, y in moved:
            a = math.degrees(math.atan2(y - ny, x - nx)) % 360  # 0 = right, 90 = down
            p[x, y] = lit if 150 <= a < 290 else dark if (a >= 330 or a < 110) else side
        r = math.sqrt(len(moved) / math.pi)
        if r > 9:  # glint: a 4 px light square near the lit corner
            gx, gy = int(nx - r * .45), int(ny - r * .45)
            for y in range(gy - 2, gy + 2):
                for x in range(gx - 2, gx + 2): p[x, y] = glint
    return im


_hexes, _hn = _hexagons()
for n, (h, sa, bv) in CRYSTAL.items():
    tiles[f'crystal_{n}'] = crystal(h, sa, bv, _hexes, _hn)


def per_hexagon(im, hexes, n, lo, hi, seed):
    """Every greystone hexagon of the tile times its own random factor in [lo, hi] (seamless across the edge)."""
    o = im.copy(); po = o.load(); rnd = random.Random(seed); f = {}
    for pts, cx, cy in hexes:
        k = f.setdefault((round(cx) % n, round(cy) % n), rnd.uniform(lo, hi))
        for x, y in pts:
            if n <= x < 2 * n and n <= y < 2 * n:
                *c, a = po[x - n, y - n]; po[x - n, y - n] = tuple(min(255, round(v * k)) for v in c) + (a,)
    return o


# Basalt (see above). Fix 2026-11-29 (owner, after PR #96: the columns read as a regular lattice when the tile repeats;
# pick B3): the tones pushed 1.3x apart instead of 1.6x, and each column times its own factor in [.82, 1.18].
_basalt = darken_field(per_hexagon(spread_tones(recolour(load('greystone'), ALL, 220, sat_abs=.14, val=.3465), 1.3),
                                   _hexes, _hn, .82, 1.18, 7), .74)
tiles['basalt'] = speckle(_basalt, 103, 6, [tone(_basalt, .70), tone(_basalt, 1.30)], 4.5, 8, (5, 6), True)

# Ore shapes: copper is the Kenney green iron tile (patina); tin the silver shards in pale blue-grey, lapis the diamond
# gems in deep blue, sapphire the ruby shards in bright blue; ruby and emerald come off their greystone and red stone.
ORES = {
    'coal': ('stone_coal', 'stone', None),
    'iron': ('stone_browniron', 'stone', None),
    'copper': ('stone_iron', 'stone', None),
    'gold': ('stone_gold', 'stone', None),
    'silver': ('stone_silver', 'stone', None),
    'diamond': ('stone_diamond', 'stone', None),
    'ruby': ('greystone_ruby', 'greystone', None),
    'emerald': ('redstone_emerald', 'redstone', None),
    # Tin = cassiterite (voxel review 2026-11-28, owner): dark brown shards; the pale blue-grey vanished on stone.
    'tin': ('stone_silver', 'stone', lambda im: recolour(im, ALL, 20, sat_abs=.45, val=.42)),
    'lapis': ('stone_diamond', 'stone', lambda im: recolour(im, ALL, 228, sat_abs=.78, val=.66)),
    'sapphire': ('greystone_ruby', 'greystone', lambda im: recolour(im, ALL, 214, sat_abs=.80, val=1.0)),
}
for n in ('tin', 'lapis', 'sapphire', 'ruby', 'emerald'):
    tiles[f'stone_{n}'] = ore_on(*ORES[n][:2], load('stone'), ORES[n][2])
# Emerald in red sandstone (fix 2026-11-29): the Kenney redstone_emerald gems on the new sandstone_red tile; the
# Kenney tile kept the old red stone and showed as a lighter square in the new red sandstone.
tiles['sandstone_red_emerald'] = ore_on(*ORES['emerald'][:2], tiles['sandstone_red'], ORES['emerald'][2])
# On the dark slate (voxel review 2026-11-28): coal near-black and grey (the half-dark coal, val .50, vanished), lapis
# lighter in the same hue (the navy one vanished).
DEEP_FACE = {'coal': lambda im: recolour(im, ALL, None, 0.0, .25),
             'lapis': lambda im: recolour(im, ALL, 228, sat_abs=.78, val=.90),
             'tin': lambda im: recolour(im, ALL, 22, sat_abs=.45, val=.78)}  # cassiterite, lighter brown
for n, (ore, base, face) in ORES.items():
    tiles[f'deepslate_{n}'] = ore_on(ore, base, tiles['deepslate'], DEEP_FACE.get(n, face))


# --- Strata (WorldGen v2 V6g batch 1, voxel session 2026-11-29) ----------------------------------------------------
# Layered rocks seen as large walls in caves, canyons and cliffs, next to stone, grey stone, granite, marble, deep
# slate, tuff, the terracottas, sandstone and rock salt. Owner picks from the review sheets (Docs/Tools/
# voxel_review_sheet.py, batch v6g): Limestone L1, Gypsum G5 (round 2: the glassy selenite blades were rejected),
# Laterite T1, PetrifiedWood P1, and twelve fossil voxels (round 3: the first fossil specks on one FossilLimestone
# were too small; now two big and two medium fossils per host rock, never mixed on one voxel, simple flat shapes).
def stone_in(hue, sat, val, calm):
    """The Kenney stone tile in one colour, its squares' contrast scaled by `calm`."""
    return spread_tones(recolour(load('stone'), ALL, hue, sat_abs=sat, val=val), calm)


# Limestone (L1): warm pale cream-grey, the stone squares calmed to .6, ten small dark pores.
_limestone = stone_in(44, .12, 1.20, .60)
tiles['limestone'] = speckle(_limestone, 211, 10, [tone(_limestone, .80), tone(_limestone, .848)], 2.6, 3.8, (5, 6), True)
# Gypsum (G5, "chicken-wire" nodular gypsum): near-white stone with six soft grey rounded nodules a few percent darker.
_gypsum = stone_in(36, .04, 1.36, .45)
tiles['gypsum'] = inner_shapes(_gypsum, 263, 6, 9, 14, [tone(_gypsum, .90), tone(_gypsum, .93)], (7, 9), (.8, 1.0))
# Laterite (T1): rust red-brown with twelve dark round iron nodules.
_laterite = stone_in(12, .58, .78, .80)
tiles['laterite'] = speckle(_laterite, 233, 12, [(66, 34, 26, 255), (88, 44, 30, 255)], 3.0, 4.8, (7, 8), True)
# Petrified wood (P1): the one strata rock on the Kenney trunk, cool stone grey with four rust patches; its top keeps
# the trunk rings in pale grey (a log turned to stone, away from the grey-brown acacia log).
tiles['petrified_wood_side'] = inner_shapes(spread_tones(recolour(load('trunk_side'), ALL, 210, sat_abs=.05, val=.86), .9),
                                            251, 4, 6, 10, [(150, 92, 60, 255), (128, 80, 56, 255)], (4, 6), (.7, 1.0))
tiles['petrified_wood_top'] = recolour(load('trunk_top'), ALL, 30, sat_abs=.12, val=.95)
# Chalk (CE, spec v1.18: the Ocean stack, marine clay over chalk, and the old-sea province): a soft white sediment, so
# the SandStone layering in chalk white; the layering sets it apart from the other whites (calcite, gypsum, marble,
# white terracotta). The flint nodules of real chalk cliffs were tried and dropped (owner: keep it simple).
tiles['chalk_top'], tiles['chalk'] = sandstone((236, 234, 224), seed=9, h=9)
# Kaolin (KE, the Jungle stack under the laterite): the clay (dirt) tile in a rose-white, with five soft pink and ochre
# iron stains spread evenly (the mottled zone under laterite); the rose base sets it apart from the other whites.
_kaolin = spread_tones(recolour(load('dirt'), ALL, 14, sat_abs=.10, val=1.38), .75)
_kaolin = speckle(_kaolin, 317, 8, [tone(_kaolin, .93), tone(_kaolin, .96)], 4, 7, (6, 8), True)
_kaolin_mean = _kaolin.convert('RGB').resize((1, 1), Image.BOX).getpixel((0, 0))
tiles['kaolin'] = speckle(_kaolin, 523, 5, [tuple(round(m + (c - m) * .70) for m, c in zip(_kaolin_mean, col)) + (255,)
                                            for col in ((230, 184, 170), (232, 206, 156))], 11, 15, (7, 9), True)


class FossilPen:
    """Flat fossil shapes drawn at 4x around a centre, turned by `rot`, then box-filtered back (Kenney flat style).
    poly() with a shadow colour first lays the shape 2 px down-right in it, like the Kenney ores' shaded side."""
    SS = 4

    def __init__(self, base):
        self.n = base.width
        self.img = base.convert('RGBA').resize((self.n * self.SS, self.n * self.SS), Image.NEAREST)
        self.d = ImageDraw.Draw(self.img)

    def at(self, cx, cy, rot=0.0):
        self.cx, self.cy, self.c, self.s = cx, cy, math.cos(rot), math.sin(rot); return self

    def p(self, x, y):
        return ((self.cx + x * self.c - y * self.s) * self.SS, (self.cy + x * self.s + y * self.c) * self.SS)

    def poly(self, pts, col, shadow=None):
        if shadow: self.d.polygon([(a + 2.0 * self.SS, b + 2.0 * self.SS) for a, b in (self.p(*q) for q in pts)], fill=shadow)
        self.d.polygon([self.p(*q) for q in pts], fill=col)

    def ellipse_pts(self, ex, ey, rx, ry, k=40, a0=0, a1=math.tau):
        return [(ex + rx * math.cos(a0 + (a1 - a0) * j / k), ey + ry * math.sin(a0 + (a1 - a0) * j / k)) for j in range(k + 1)]

    def line(self, pts, col, w):
        self.d.line([self.p(*q) for q in pts], fill=col, width=max(1, int(w * self.SS)), joint='curve')

    def done(self):
        return self.img.resize((self.n, self.n), Image.BOX)


FW = 2.6  # groove width in px


def _circ(pen, x, y, rx, ry=None, k=40):
    return pen.ellipse_pts(x, y, rx, rx if ry is None else ry, k)


# The shapes, in local px around (0, 0), R = their size; L = fossil colour, D = grooves, S = shaded side.
def f_ammonite(pen, R, L, D, S):
    pen.poly(_circ(pen, 0, 0, R), L, S); pen.line(_circ(pen, 0, 0, R), D, FW)
    pen.line([(R * (0.95 - 0.80 * t) * math.cos(t * 2.2 * math.tau), R * (0.95 - 0.80 * t) * math.sin(t * 2.2 * math.tau))
              for t in [i / 150 for i in range(151)]], D, FW)
    for j in range(10):  # ribs on the outer whorl
        a = j * math.tau / 10; pen.line([(R * .66 * math.cos(a), R * .66 * math.sin(a)), (R * .94 * math.cos(a), R * .94 * math.sin(a))], D, 1.8)


def f_trilobite(pen, R, L, D, S):
    w, h = R * .68, R
    body = _circ(pen, 0, 0, w, h); pen.poly(body, L, S); pen.line(body, D, FW)
    pen.line(pen.ellipse_pts(0, -h * .40, w * .98, h * .30, 20, 0, math.pi), D, FW)  # head shield
    for sx in (-1, 1): pen.line([(sx * w * .28, -h * .40), (sx * w * .28, h * .78)], D, FW)  # axis lobe
    for k in range(4):  # body segments
        y = h * (.02 + .19 * k); ww = w * math.sqrt(max(0, 1 - (y / h) ** 2)) * .96; pen.line([(-ww, y), (ww, y)], D, 2.0)


def f_brachiopod(pen, R, L, D, S):
    fan = [(R * math.cos(-math.pi / 2 + 1.15 * (j / 12 - .5) * 2), R * .40 + R * math.sin(-math.pi / 2 + 1.15 * (j / 12 - .5) * 2)) for j in range(13)]
    hinge = [(R * .30, R * .40), (0, R * .62), (-R * .30, R * .40)]
    pen.poly(fan + hinge, L, S); pen.line(fan + hinge + [fan[0]], D, 2.0)
    for j in (3, 6, 9): ex, ey = fan[j]; pen.line([(0, R * .52), (ex * .88, R * .52 + (ey - R * .52) * .88)], D, 1.8)


def f_belemnite(pen, R, L, D, S):
    """A belemnite guard: a long bullet, round at one end and pointed at the other, with a centre line."""
    w = R * .20
    pts = [(R * .85, 0), (R * .30, -w)] + [(-R * .70 + w * math.cos(a), w * math.sin(a)) for a in [-math.pi / 2 - j * math.pi / 12 for j in range(13)]] + [(R * .30, w)]
    pen.poly(pts, L, S); pen.line(pts + [pts[0]], D, 2.0); pen.line([(-R * .62, 0), (R * .55, 0)], D, 1.6)


def f_fern(pen, R, L, D, S):
    """A fern frond as a dark carbon imprint: a curved stem with alternating leaflets shrinking towards the tip."""
    stem = [(-R * .12 + R * .22 * math.sin(t * 1.3), R - 2 * R * t) for t in [i / 20 for i in range(21)]]
    pen.line(stem, D, FW)
    for i in range(2, 19, 3):
        x, y = stem[i]; t = i / 20; size = R * (.55 - .38 * t)
        for side in (-1, 1):
            tip = (x + side * size, y - size * .40); mx, my = (x + tip[0]) / 2, (y + tip[1]) / 2
            nx, ny = -(tip[1] - y), tip[0] - x; ln = math.hypot(nx, ny) or 1; wd = size * .26
            pen.poly([(x, y), (mx + nx / ln * wd, my + ny / ln * wd), tip, (mx - nx / ln * wd, my - ny / ln * wd)], D)


def f_fish(pen, R, L, D, S):
    body = [(R * .78 * math.cos(a), R * .30 * math.sin(a) * (1 - .25 * math.cos(a))) for a in [j * math.tau / 36 for j in range(37)]]
    tail = [(-R * .70, 0), (-R, -R * .30), (-R * .88, 0), (-R, R * .30)]
    pen.poly(tail, L, S); pen.poly(body, L, S); pen.line(body, D, 2.0); pen.line(tail + [tail[0]], D, 2.0)
    pen.line([(-R * .66, 0), (R * .44, 0)], D, 2.2)  # spine
    for k in range(5):  # ribs
        x = -R * .46 + k * R * .17; hh = R * .22 * math.sqrt(max(0, 1 - (x / (R * .78)) ** 2))
        pen.line([(x + R * .05, -hh), (x, 0), (x + R * .05, hh)], D, 1.8)
    pen.line([(R * .48, -R * .22), (R * .42, 0), (R * .48, R * .22)], D, 2.0)  # gill line
    pen.poly(_circ(pen, R * .60, -R * .05, R * .05, k=10), D)


def f_bone(pen, R, L, D, S):
    sh = R * .17; ends = [(ex * R * .70, ey * R * .15) for ex in (-1, 1) for ey in (-1, 1)]
    for shadow in (S, None):
        pen.poly([(-R * .62, -sh), (R * .62, -sh), (R * .62, sh), (-R * .62, sh)], L, shadow)
        for x, y in ends: pen.poly(_circ(pen, x, y, R * .21, k=16), L, shadow)


def f_tooth(pen, R, L, D, S):
    """A shark tooth: a flat triangle blade over a darker root."""
    blade = [(-R * .50, R * .42), (0, -R * .85), (R * .50, R * .42)]
    pen.poly([(-R * .55, R * .40), (R * .55, R * .40), (R * .40, R * .62), (-R * .40, R * .62)], D, S)
    pen.poly(blade, L, S); pen.line(blade + [blade[0]], D, 1.8)


def f_horn_coral(pen, R, L, D, S):
    """A horn coral: a curved cone from a narrow tip to a wide cup, three growth rings."""
    pl, pr, rings = [], [], []
    for i in range(17):
        t = i / 16; cx = -R * .55 + R * t + R * .25 * math.sin(t * math.pi); cy = R * .70 - R * 1.25 * t
        wd = R * (.07 + .38 * t ** 1.2); a = math.atan2(-1.25, 1.0 + .25 * math.pi * math.cos(t * math.pi)) + math.pi / 2
        l, r = (cx + wd * math.cos(a), cy + wd * math.sin(a)), (cx - wd * math.cos(a), cy - wd * math.sin(a))
        pl.append(l); pr.append(r); rings.append((l, r))
    pen.poly(pl + pr[::-1], L, S); pen.line(pl + pr[::-1] + [pl[0]], D, FW)
    for i in (5, 9, 13): pen.line(list(rings[i]), D, 2.0)
    (ax, ay), (bx, by) = rings[-1]; cx, cy = (ax + bx) / 2, (ay + by) / 2; rr = math.hypot(ax - bx, ay - by) / 2
    cup = _circ(pen, cx, cy, rr, rr * .55, 28); pen.poly(cup, tuple(int(c * .90) for c in L[:3]) + (255,)); pen.line(cup, D, 2.0)


def f_urchin(pen, R, L, D, S):
    """A sea urchin seen from above: a round test with five petals."""
    pen.poly(_circ(pen, 0, 0, R), L, S); pen.line(_circ(pen, 0, 0, R), D, FW)
    for j in range(5):
        a = -math.pi / 2 + j * math.tau / 5; ca, sa = math.cos(a), math.sin(a)
        side = lambda t, s: (R * (.12 + .50 * t) * ca - s * sa * R * .16 * math.sin(math.pi * t), R * (.12 + .50 * t) * sa + s * ca * R * .16 * math.sin(math.pi * t))
        pen.line([side(i / 10, 1) for i in range(11)] + [side(i / 10, -1) for i in range(10, -1, -1)], D, 2.0)


def f_crinoid(pen, R, L, D, S):
    """A piece of crinoid stem: a short column of stacked discs."""
    w, h = R * .24, R * .60; box = [(-w, -h), (w, -h), (w, h), (-w, h)]
    pen.poly(box, L, S); pen.line(box + [box[0]], D, 2.0)
    for i in (1, 2, 3): y = -h + 2 * h * i / 4; pen.line([(-w, y), (w, y)], D, 1.8)


def f_snail(pen, R, L, D, S):
    """A high-spired snail: a cone of three whorls over a round mouth."""
    out = [(0, -R * .85), (R * .42, R * .30), (R * .30, R * .62), (-R * .10, R * .70), (-R * .42, R * .40)]
    pen.poly(out, L, S); pen.line(out + [out[0]], D, 2.0)
    for y, x0, x1 in ((-R * .30, -R * .17, R * .22), (R * .12, -R * .32, R * .36)): pen.line([(x0, y + R * .08), (x1, y - R * .06)], D, 1.8)
    pen.poly(_circ(pen, R * .12, R * .45, R * .16, R * .12, 12), D)


def fossil_big(base, draw, seed, cl, R, rot=None):
    """One big fossil near the tile centre."""
    rnd = random.Random(seed); n = base.width
    pen = FossilPen(base).at(n / 2 + rnd.uniform(-4, 4), n / 2 + rnd.uniform(-4, 4), rnd.uniform(-.5, .5) if rot is None else rot)
    draw(pen, R, *cl); return pen.done()


def fossil_medium(base, draw, seed, cl, count, R):
    """`count` medium fossils of one kind, turned at random, kept inside the tile edges."""
    rnd = random.Random(seed); n = base.width; pen = FossilPen(base)
    for x, y in inside(rnd, n, [R] * count, pad=3):
        pen.at(x, y, rnd.uniform(0, math.tau)); draw(pen, R, *cl)
    return pen.done()


def fossil_colours(base, light, dark, shadow=.86, sat=None):
    """Fossil, groove and shaded-side colours from the host's mean colour (sat < 1: a paler, calcite-like fossil)."""
    l = tone(base, light)
    if sat is not None:
        h, s_, v = colorsys.rgb_to_hsv(*(c / 255 for c in l[:3]))
        l = tuple(round(c * 255) for c in colorsys.hsv_to_rgb(h, s_ * sat, v)) + (255,)
    return l, tone(base, dark), tone(base, shadow)


_lim, _sst, _st = tiles['limestone'], tiles['sandstone'], load('stone')
_fl, _fs, _ft = fossil_colours(_lim, 1.10, .74), fossil_colours(_sst, 1.12, .70), fossil_colours(_st, 1.24, .74, .84, sat=.45)
tiles['fossil_limestone_ammonite'] = fossil_big(_lim, f_ammonite, 1, _fl, 42)
tiles['fossil_limestone_trilobite'] = fossil_big(_lim, f_trilobite, 2, _fl, 44)
tiles['fossil_limestone_brachiopod'] = fossil_medium(_lim, f_brachiopod, 3, _fl, 3, 23)
tiles['fossil_limestone_belemnite'] = fossil_medium(_lim, f_belemnite, 10, _fl, 3, 26)
# Sandstone fossils on the sandstone side (its top stays the plain sandstone top): the fern a dark carbon imprint, bones
# and teeth pale ivory.
tiles['fossil_sandstone_fern'] = fossil_big(_sst, f_fern, 4, (tone(_sst, .74), tone(_sst, .62), tone(_sst, .86)), 46, rot=.55)
tiles['fossil_sandstone_fish'] = fossil_big(_sst, f_fish, 5, _fs, 50, rot=-.2)
tiles['fossil_sandstone_bone'] = fossil_medium(_sst, f_bone, 6, ((230, 214, 182, 255), tone(_sst, .70), tone(_sst, .84)), 3, 25)
tiles['fossil_sandstone_tooth'] = fossil_medium(_sst, f_tooth, 11, ((214, 206, 190, 255), tone(_sst, .66), tone(_sst, .84)), 3, 23)
# Stone fossils pale calcite grey on the blue-grey stone.
tiles['fossil_stone_coral'] = fossil_big(_st, f_horn_coral, 7, _ft, 46, rot=0)
tiles['fossil_stone_urchin'] = fossil_big(_st, f_urchin, 8, _ft, 38)
tiles['fossil_stone_crinoid'] = fossil_medium(_st, f_crinoid, 9, _ft, 3, 28)
tiles['fossil_stone_snail'] = fossil_medium(_st, f_snail, 12, _ft, 3, 22)


# --- Recent-history soils and a small find (WorldGen v2 V6g G4, voxel session 2026-12-01) -------------------------
# Owner picks from the review sheets (voxel_review_sheet.py --batch v6g-g4): Loess LO1, Till TI7 (round 2), BogOak BO1.
# Loess (LO1): wind-blown silt 2-20 blocks under the Plains/Forest soil; the Kenney dirt (the soil above it) in a
# yellow-buff, squares calmed to .8, plain, so it reads as a fine soil, not as sand (grains) or terracotta (stone squares).
tiles['loess'] = spread_tones(recolour(load('dirt'), ALL, 41, sat_abs=.40, val=1.00), .80)


def mixed_stones(base, seed, sizes, cols, sides, jitter=(.8, 1.0), light=None, shadow=None, pad=4):
    """inner_shapes with mixed sizes: sizes = [(count, rmin, rmax), ...], all kept `pad` px inside the tile edges
    (unsorted glacial till); colours in turn, light/shadow as in flat_shapes."""
    rnd = random.Random(seed)
    radii = [rnd.uniform(a, b) for c, a, b in sizes for _ in range(c)]
    shapes = []
    for i, ((x, y), r) in enumerate(zip(inside(rnd, base.width, radii, pad=pad), radii)):
        k = rnd.randint(*sides); a0 = rnd.uniform(0, math.tau)
        pts = [(x + r * rnd.uniform(*jitter) * math.cos(a0 + j * math.tau / k), y + r * rnd.uniform(*jitter) * math.sin(a0 + j * math.tau / k))
               for j in range(k)]
        shapes.append(([pts], cols[i % len(cols)]))
    return flat_shapes(base, shapes, light=light, shadow=shadow)


# Till (TI7, owner round 2): glacial boulder clay under the Plains/Forest/Taiga soil; the Kenney dirt in a grey-brown
# clay with unsorted rounded stones (2 big, 4 middle, 6 small) in a light, a dark and a mid grey, each with the Kenney
# gravel bevel (lighter top edge, ground shadow) so they read as stones at play distance, not as dots.
tiles['till'] = mixed_stones(spread_tones(recolour(load('dirt'), ALL, 30, sat_abs=.16, val=.72), .85), 427,
                             [(2, 12, 14), (4, 7, 9), (6, 4.5, 5.5)],
                             [(170, 166, 156, 255), (92, 90, 88, 255), (150, 148, 142, 255)], (7, 9),
                             light=(1.10, 2), shadow=(.85, 1.5, 2), pad=3)
# Bog oak (BO1): a buried oak trunk preserved in the Swamp peat, on the Kenney trunk like the logs (facing Axis): the side
# blue-black with the grain pushed 1.2x apart, the rings in the same blue-black (mean-colour dE 10.6 to Peat, so a log
# shows in the peat; the warm black-brown BO2 was 4.1 and vanished).
tiles['bog_oak_side'] = spread_tones(recolour(load('trunk_side'), ALL, 220, sat_abs=.10, val=.38), 1.2)
tiles['bog_oak_top'] = recolour(load('trunk_top'), ALL, 220, sat_abs=.08, val=.46)


# --- Raw ore blocks (WorldGen v2 V6g large veins, voxel session 2026-12-02) -----------------------------------------
# Rare raw-ore blocks among the ore points of the large veins: copper in granite, iron in tuff, gold in quartz. Owner
# picks after four rounds (voxel_review_sheet.py --batch v6g-raw-ore): a heap of nuggets drawn like the Kenney ore
# shapes (flat ore colour, a lighter top band, a drop shadow), each metal in its own shapes and spread so the three do
# not look alike. Rejected: packed rounded lumps, nuggets on metal, half-size ore clusters (round 1), lumps in the ore
# colour (round 2), the plain heaps RC6/RC7, RI6/RI8, RG6/RG8 (round 3, combined into the picks).
def raw_ground(col):
    """The dark ground between the nuggets: the Kenney stone tile, squares calmed to .6, its mean moved to col."""
    return _scaled(spread_tones(load('stone'), .6), col)


def ore_faced(base, shapes, body, top, seed, band, shadow=(.62, 2, 3), tones=(.94, 1.0, 1.06)):
    """Shapes drawn like the Kenney ore squares, in order: each in the flat body colour times its own tone, a lighter
    top band `band` x its height (top colour) and a drop shadow (shifted down-right, times shadow[0])."""
    n = base.width; rnd = random.Random(seed)
    img = base.convert('RGBA').resize((n * SS, n * SS), Image.NEAREST)
    for polys in shapes:
        ys = [y for p in polys for _, y in p]; h = (max(ys) - min(ys)) * band
        m = _mask(n, polys); f, sx, sy = shadow
        dark = img.point(lambda v, f=f: int(v * f)); dark.putalpha(255)
        img = Image.composite(dark, img, ImageChops.subtract(_mask(n, polys, sx, sy), m))
        k = rnd.choice(tones)
        img.paste(tuple(min(255, round(c * k)) for c in top) + (255,), mask=m)
        img.paste(tuple(min(255, round(c * k)) for c in body) + (255,), mask=ImageChops.darker(m, _mask(n, polys, 0, h)))
    return img.resize((n, n), Image.BOX)


def ore_sprites(ore):
    """The Kenney ore tile's shapes as sprites (connected pixels that differ from the stone, 20+ px), pixel -> kind:
    ('s', f) shaded side or drop shadow (the stone's hue, darker: re-shade what lies under it by f), ('s', 1.0) the light
    antialias fringe, ('g', f) a grey lower face (copper: drawn as the body colour x .72 x f), ('f', rgb) a face."""
    o, b = load(ore).load(), load('stone').load(); n = 128
    diff = [[sum(abs(o[x, y][i] - b[x, y][i]) for i in range(3)) > 10 for x in range(n)] for y in range(n)]
    seen = [[False] * n for _ in range(n)]; out = []
    for y0 in range(n):
        for x0 in range(n):
            if not diff[y0][x0] or seen[y0][x0]: continue
            st = [(x0, y0)]; seen[y0][x0] = True; pts = []
            while st:
                x, y = st.pop(); pts.append((x, y))
                for x2, y2 in ((x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1)):
                    if 0 <= x2 < n and 0 <= y2 < n and diff[y2][x2] and not seen[y2][x2]: seen[y2][x2] = True; st.append((x2, y2))
            if len(pts) < 20: continue
            x1, y1 = min(p[0] for p in pts), min(p[1] for p in pts); px = {}
            for x, y in pts:
                co, cb = o[x, y], b[x, y]
                ho, so, vo = colorsys.rgb_to_hsv(*[c / 255 for c in co[:3]])
                hb, sb, vb = colorsys.rgb_to_hsv(*[c / 255 for c in cb[:3]])
                dh = min(abs(ho - hb), 1 - abs(ho - hb)) * 360
                if dh < 15 and abs(so - sb) < .07 and vo <= vb + .01: px[(x - x1, y - y1)] = ('s', vo / max(vb, 1e-3))
                elif dh < 25 and abs(so - sb) < .12 and vo > vb: px[(x - x1, y - y1)] = ('s', 1.0)
                elif so < .25: px[(x - x1, y - y1)] = ('g', vo / max(vb, 1e-3))
                else: px[(x - x1, y - y1)] = ('f', co[:3])
            out.append(px)
    return out


def _sprite_scaled(sp, k):
    if k == 1: return sp
    w = max(x for x, _ in sp) + 1; h = max(y for _, y in sp) + 1; out = {}
    for y in range(int(h * k)):
        for x in range(int(w * k)):
            q = sp.get((int(x / k), int(y / k)))
            if q: out[(x, y)] = q
    return out


def stamp_sprite(base, sp, cx, cy, body):
    """Draw a sprite centred at (cx, cy) on the wrapping tile (in place)."""
    p = base.load(); n = base.width
    w = max(x for x, _ in sp) + 1; h = max(y for _, y in sp) + 1
    for (x, y), (k, v) in sp.items():
        X, Y = int(cx - w / 2 + x) % n, int(cy - h / 2 + y) % n
        if k == 'f': p[X, Y] = v + (255,)
        elif k == 'g': p[X, Y] = tuple(round(c * .72 * v) for c in body) + (255,)
        else: p[X, Y] = tuple(min(255, round(c * v)) for c in p[X, Y][:3]) + (255,)


def ore_square(rnd, x, y, r, lo=5, hi=35, squash=True):
    """A square turned lo..hi degrees (squashed sideways by .85-1.0 unless squash is off), like the Kenney ore shapes."""
    a = math.radians(rnd.uniform(lo, hi)); k = rnd.uniform(.85, 1.0) if squash else 1.0
    return [[(x + r * k * math.cos(a + j * math.pi / 2), y + r * math.sin(a + j * math.pi / 2)) for j in range(4)]]


def ore_nugget(rnd, x, y, r):
    """A near-upright square with cut corners (an octagon), turned at most 8 degrees."""
    a = math.radians(rnd.uniform(-8, 8)); c = .62
    pts = [(1, c), (c, 1), (-c, 1), (-1, c), (-1, -c), (-c, -1), (c, -1), (1, -c)]
    return [[(x + r * (u * math.cos(a) - v * math.sin(a)), y + r * (u * math.sin(a) + v * math.cos(a))) for u, v in pts]]


def ore_heap(ground, body, top, accent, count, rmin, rmax, seed, kind, band):
    """A heap of `count` nuggets of radius rmin..rmax, biggest first, at spread() spots; kind(i, rnd, x, y, r) gives
    ('poly', polys), drawn with ore_faced, or ('sprite', sprite), stamped over them; then two accent nuggets inside the
    edges."""
    rnd = random.Random(seed)
    radii = sorted((rnd.uniform(rmin, rmax) for _ in range(count)), reverse=True)
    pts = spread(rnd, 128, [r * .8 for r in radii], tries=200)
    polys, sps = [], []
    for i, ((x, y), r) in enumerate(zip(pts, radii)):
        k, v = kind(i, rnd, x, y, r)
        if k == 'poly': polys.append(v)
        else: sps.append((v, x, y))
    img = ore_faced(raw_ground(ground), polys, body, top, seed, band)
    for sp, x, y in sps: stamp_sprite(img, sp, x, y, body)
    return inner_shapes(img, seed + 1, 2, 4.5, 6, [accent], (6, 8))


# RawCopper (RC9: RC6 + RC7): 24 nuggets r 7-16 in the copper ore's green on a dark green ground, every other one a
# turned square, the rest the copper ore's own wedge sprites (scaled .75-1.25), two copper-orange metal accents.
_cu_sprites = ore_sprites('stone_iron')


def _cu_kind(i, rnd, x, y, r):
    if i % 2 == 0: return 'poly', ore_square(rnd, x, y, r)
    sp = rnd.choice(_cu_sprites); half = max(max(q for q, _ in sp), max(q for _, q in sp)) / 2
    return 'sprite', _sprite_scaled(sp, max(.75, min(1.25, round(r / half * 4) / 4)))


tiles['raw_copper'] = ore_heap((22, 92, 76), (39, 174, 140), (66, 196, 160), (214, 128, 84), 24, 7, 16, 714, _cu_kind, .45)
# RawIron (RI9: RI8's shapes in RI6's colours): 22 small (r 5-9) and 6 big (r 11-16) squares turned 15-35 degrees, a step
# lighter than the iron ore's tan (its own tones matched the oak log, dE 1.1), on a brown ground, two steel-grey accents.
_rnd = random.Random(714)
_radii = sorted([_rnd.uniform(5, 9) for _ in range(22)] + [_rnd.uniform(11, 16) for _ in range(6)], reverse=True)
_pts = spread(_rnd, 128, [q * .8 for q in _radii], tries=200)
tiles['raw_iron'] = inner_shapes(ore_faced(raw_ground((146, 102, 64)), [ore_square(_rnd, x, y, q, 15, 35, False) for (x, y), q in zip(_pts, _radii)],
                                           (214, 164, 112), (236, 198, 152), 714, .40), 715, 2, 4.5, 6, [(96, 98, 108)], (6, 8))
# RawGold (RG10: RG6 + RG8): 24 nuggets r 7-16 in the gold ore's yellow on a dark gold ground, every other one a turned
# square, the rest cut-corner nuggets, two white quartz accents (its vein filler).
tiles['raw_gold'] = ore_heap((168, 120, 16), (255, 196, 0), (255, 222, 110), (232, 234, 240), 24, 7, 16, 720,
                             lambda i, rnd, x, y, r: ('poly', ore_square(rnd, x, y, r) if i % 2 == 0 else ore_nugget(rnd, x, y, r)), .45)


# --- Leaves (opaque and cutout) and trunks -------------------------------------------------------------------------
LEAVES = {'jungle': (112, 1.10, .84), 'acacia': (74, .82, .92), 'swamp': (96, .66, .62), 'birch': (92, .80, 1.06),
          # autumn leaves (V6b, DEC-517; owner picks AR1, AB1, AL1): red-orange broadleaf, golden birch, golden larch;
          # the red-orange redrawn darker and calmer as AR3 (owner, 2026-12-08: AR1 "a bit too vibrant")
          'autumn': (12, 1.00, .92),'birch_gold': (50, 1.15, 1.32), 'larch': (36, 1.10, 1.12),
          # cherry blossom (V6b S4, DEC-722; owner pick CL1): pale pink, far from LeavesAutumn and the coral pinks
          'cherry': (335, .44, 1.44)}
for n, (h, s, v) in LEAVES.items():
    tiles[f'leaves_{n}'] = recolour(load('leaves'), GREEN, h, s, v)
    tiles[f'leaves_{n}_transparent'] = recolour(load('leaves_transparent'), GREEN, h, s, v)
tiles['trunk_jungle_side'] = recolour(load('trunk_side'), ALL, 14, 1.10, .80)
tiles['trunk_jungle_top'] = recolour(load('trunk_top'), ALL, 20, 1.05, .92)
tiles['trunk_acacia_side'] = recolour(load('trunk_side'), ALL, 28, .30, .82)
tiles['trunk_acacia_top'] = recolour(load('trunk_top'), ALL, 14, 1.15, .95)

# --- Plants (cutout sprites) ---------------------------------------------------------------------------------------
# The cross plants (grass, flowers, mushrooms, rocks, wheat, sea plants and hanging moss) are drawn from
# geometric shapes in Docs/Tools/flora_shapes.py; the biome-tinted ones (*_tint) go through make_tint_tiles.py.
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flora_shapes
tiles.update({k: v for k, v in flora_shapes.draw().items() if not k.endswith('_tint')})
# Swamp (round 2): its own bush leaves (yellow moss green, lighter than the willow's leaves_swamp).
tiles['leaves_bush_swamp_transparent'] = recolour(load('leaves_transparent'), GREEN, 72, .92, .90)



def torch():
    """Torch (2026-11-17, third look after the owner's notes): the front view of the Torch shape, one 2/16 stick standing
    in the block centre, 10/16 high; its top texels glow. The shape's quads sample exactly this rectangle (the top face
    the two glowing rows), so the tile is also the flat inventory icon. Flat colours on the 16-texel grid (8 px per
    texel): our plank wood in two tones, a charred band, a tip from the lava palette, pale yellow on top."""
    n = 128; t = 8
    im = Image.new('RGBA', (n, n), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    texel = lambda col, row, rgb: d.rectangle([col * t, row * t, col * t + t - 1, row * t + t - 1], fill=rgb + (255,))
    rows = {  # texel row from the top: (left texel, right texel) of the stick, columns 7 and 8
        6: ((255, 222, 120), (255, 240, 176)),  # pale yellow top
        7: ((255, 149, 19), (255, 222, 120)),   # yellow-orange
        8: ((232, 106, 23), (255, 149, 19)),    # lava orange
        9: ((92, 62, 40), (110, 74, 46)),       # charred band
    }
    for row in range(10, 16): rows[row] = ((170, 116, 61), (196, 134, 71))  # plank wood: dark and light side
    rows[12] = ((170, 116, 61), (208, 142, 74))  # one lighter grain texel
    for row, (left, right) in rows.items():
        texel(7, row, left)
        texel(8, row, right)
    return im


tiles['torch'] = torch()


# --- Flora for WorldGen v2 V6b (voxel session 2026-12-05, DEC-515...521) -------------------------------------------
# Owner picks from the review sheets (Docs/Tools/voxel_review_sheet.py --batch v6b): coral blocks CB2, autumn leaves
# AR1 / AB1 / AL1 (in LEAVES above), the flat flora vines VN2 (redrawn: VQ), wall moss WM1 (redrawn: WM8), bracket fungus BF2, lichen LI4. The sea
# plants and the hanging moss are cross plants from flora_shapes.py. Flat sprites are drawn at 4x and
# box-filtered like the Kenney sprites (alpha in 16 steps).
N = 128


def hsv(h, s, v, a=255):
    return tuple(round(c * 255) for c in colorsys.hsv_to_rgb((h % 360) / 360, max(0, min(1, s)), max(0, min(1, v)))) + (a,)


def sprite(shapes, wrap_y=False, holes=()):
    """Flat sprite: shapes = [(kind, data, colour)], kind 'poly' (points) or 'ell' (cx, cy, rx, ry); drawn at 4x and
    box-filtered (premultiplied) like the Kenney sprites' soft alpha edge. wrap_y draws every shape also one tile up
    and down, so a column plant tiles seamlessly. holes: ellipses cut out afterwards."""
    k = 4; im = Image.new('RGBA', (N * k, N * k), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    offs = (-N, 0, N) if wrap_y else (0,)
    for kind, data, col in shapes:
        for oy in offs:
            if kind == 'poly':
                d.polygon([(x * k, (y + oy) * k) for x, y in data], fill=col)
            else:
                cx, cy, rx, ry = data
                d.ellipse([(cx - rx) * k, (cy + oy - ry) * k, (cx + rx) * k, (cy + oy + ry) * k], fill=col)
    for cx, cy, rx, ry in holes:
        d.ellipse([(cx - rx) * k, (cy - ry) * k, (cx + rx) * k, (cy + ry) * k], fill=(0, 0, 0, 0))
    out = im.convert('RGBa').resize((N, N), Image.BOX).convert('RGBA')
    px = out.load()  # Kenney alpha comes in 16 steps
    for y in range(N):
        for x in range(N):
            r, g, b, a = px[x, y]
            px[x, y] = (r, g, b, min(255, round(a / 16) * 16) if a < 248 else 255) if a else (0, 0, 0, 0)
    return out


# Coral blocks (CB2, polyp cells): the greystone hexagons in the coral colour, each its own tone, a dark polyp at
# the centre of every large one. Vivid like a reef; the families' colours come from flora_shapes.CORAL_HSV.
def coral_block(h, sat, val):
    hx = per_hexagon(spread_tones(recolour(load('greystone'), ALL, h, sat_abs=sat, val=val), 1.2), _hexes, _hn, .92, 1.08, 11)
    dots = [([[(cx % N + 3.2 * math.cos(j * math.tau / 7), cy % N + 3.2 * math.sin(j * math.tau / 7)) for j in range(7)]], tone(hx, .70))
            for pts, cx, cy in _hexes if len(pts) > 120]
    return flat_shapes(hx, dots)


for _name, (h, s, v) in flora_shapes.CORAL_HSV.items():
    tiles[f'coral_{_name}'] = coral_block(h, min(1, s * 1.25), v * 1.62)
tiles['coral_dead'] = coral_block(30, .06, .80)          # CoralBlockDead, warm grey (D1, coral session 2026-12-06)

# Coral plants (coral redesign 2026-12-07): one coral per family, standing (cross) + fan (Fan/WallFan), and grey
# dead twins; fat rounded designs on a 16 x 16 grid in two depth layers, Docs/Tools/coral_shapes.py (numpy + scipy).
import coral_shapes
tiles.update(coral_shapes.draw())


# --- Flat flora (V6b, cloud forest and more; DEC-518...520): tiles for a quad that lies flat on a block face (shape
# Flat). The owner asked for this kind instead of a mossy log; ivy and an epiphyte were tried and dropped.
def _rgb(c, f=1.0):
    return tuple(min(255, round(v * f)) for v in c[:3]) + (255,)


def _mean(im):
    return tuple(round(c * 255) for c in mean_colour(im)) + (255,)


# Moss and vines redraw (DEC-767/768): few big shapes in the cross plants' block-style language (flora_shapes.py).
# Vines (VQ): two stems of straight 4 px bars that bend at the nodes, a drooping strap leaf (flora_shapes.sleaf,
# 30-36 px) out to alternate sides at every node, and two runners per block in a soft S, bare but for one leaf at their start (they leave one stem going
# down and bend over to the other: left -> right, then lower right -> left), in the jungle crown's colour with low
# contrast (lit x1.06, shaded x0.88, stems x0.74 / x0.64); then the leaves_jungle tile's light and dark laid over every
# pixel at 30 %, so the vine carries the crown's triangles faintly. Tiles up and down, so vines run down a wall.
def _bezier(p0, p1, p2, n):
    return [((1 - t) ** 2 * p0[0] + 2 * (1 - t) * t * p1[0] + t * t * p2[0],
             (1 - t) ** 2 * p0[1] + 2 * (1 - t) * t * p1[1] + t * t * p2[1]) for t in (i / n for i in range(n + 1))]


def vines(seed=8, step=30, stems=(36, 96), strength=.30):
    import numpy as np
    rnd = random.Random(seed); s = []
    jungle = _mean(tiles['leaves_jungle'])
    lit, dark, s1, s2 = _rgb(jungle, 1.06), _rgb(jungle, .88), _rgb(jungle, .74), _rgb(jungle, .64)

    def path(pts, leaf_every, l, w, side0=1):
        for a, b in zip(pts, pts[1:]): s.extend(flora_shapes.facet_bar(*a, *b, 4, s1, s2))
        for i, (x, y) in enumerate(pts[:-1]):
            if i % leaf_every: continue
            side = side0 if (i // leaf_every) % 2 else -side0
            s.extend(flora_shapes.sleaf(x, y, side, rnd.uniform(*l), rnd.uniform(*w), lit if i % 3 else jungle, dark, rise=-.45))
    for j, x0 in enumerate(stems):
        ys = list(range(-step + (j * step) // 2, N + step + 1, step))
        path([(x0 + (4 if (i + j) % 2 else -4), y) for i, y in enumerate(ys)], 1, (30, 36), (12, 14))
    for pts, side0 in ((_bezier((38, 4), (44, 52), (94, 58), 5), 1), (_bezier((94, 68), (88, 118), (38, 124), 5), -1)):
        path(pts, 99, (20, 24), (9, 10), side0)  # runners: one leaf where they leave the stem, bare after
    a = np.asarray(flora_shapes.sprite_wrap(s)).astype(float)
    t = np.asarray(tiles['leaves_jungle'].convert('RGB')).astype(float).mean(axis=2)
    a[..., :3] = np.clip(a[..., :3] * (1 + strength * (t / t.mean() - 1))[..., None], 0, 255)
    return Image.fromarray(a.round().astype('uint8'), 'RGBA')
tiles['vines'] = vines()


# Wall moss (WM8): the outlines of the first wall moss (WM1: four lobed patches, seed 5) filled with the Moss block's top
# tile, with a 4 px rim in its darker olive (as the Moss block's dirt side), so it reads as the same moss; every patch
# stays inside the tile. The small top right patch takes the tile from 40 px lower, so it does not land on one dark
# cushion of moss_top and show as a flat disc.
def _lobed(x, y, r, ph, amp=.16):
    pts = []
    for i in range(24):
        a = i / 24 * math.tau; rr = r * (1 + amp * math.sin(7 * a + ph[0]) + amp / 2 * math.sin(3 * a + ph[1]))
        pts.append((x + rr * math.cos(a), y + rr * math.sin(a)))
    return pts


def wall_moss(seed=5, rim=4, shift={3: (0, 40)}):
    rnd = random.Random(seed); spots = []
    for (x, y, r) in [(44, 46, 34), (88, 84, 30), (30, 96, 18), (96, 30, 16), (44, 46, 14), (88, 84, 12)]:
        spots.append((x, y, r, [rnd.uniform(0, math.tau) for _ in range(3)]))  # WM1's draws; its two light cushions go
    S = 4; q = lambda m: m.resize((N, N), Image.BOX).point(lambda v: (v * 15 // 255) * 17)
    top = tiles['moss_top'].convert('RGBA'); rimc = Image.new('RGBA', (N, N), (100, 120, 52, 255))
    out = Image.new('RGBA', (N, N), (0, 0, 0, 0)); alpha = Image.new('L', (N, N), 0)
    for k, (x, y, r, ph) in enumerate(spots[:4]):
        inner = Image.new('L', (N * S, N * S), 0); outer = Image.new('L', (N * S, N * S), 0)
        ImageDraw.Draw(outer).polygon([(u * S, v * S) for u, v in _lobed(x, y, r, ph)], fill=255)
        ImageDraw.Draw(inner).polygon([(u * S, v * S) for u, v in _lobed(x, y, r - rim, ph)], fill=255)
        patch = Image.composite(ImageChops.offset(top, *shift.get(k, (0, 0))), rimc, q(inner)); a = q(outer)
        out = Image.composite(patch, out, a); alpha = ImageChops.lighter(alpha, a)
    out.putalpha(alpha)
    return out
tiles['wall_moss'] = wall_moss()


# Bracket fungus (BF2): three tinder-fungus shelves in tan with a light rim and a dark underside.
FU, FUL, FUD = hsv(32, .45, .66), hsv(38, .30, .88), hsv(26, .55, .44)
def bracket_fungus():
    sh = []
    for x, y, w, h in ((56, 40, 56, 18), (78, 74, 64, 20), (46, 106, 44, 14)):
        top = [(x - w / 2 + w * i / 20, y - h * math.sin(math.pi * i / 20)) for i in range(21)]
        sh.append(('poly', top + [(x + w / 2, y + 4), (x - w / 2, y + 4)], FU))
        sh.append(('poly', [(x - w / 2, y), (x + w / 2, y), (x + w / 2, y + 5), (x - w / 2, y + 5)], FUL))
        sh.append(('poly', [(x - w / 2 + 4, y + 5), (x + w / 2 - 4, y + 5), (x + w / 2 - 8, y + 9), (x - w / 2 + 8, y + 9)], FUD))
    return sprite(sh)
tiles['bracket_fungus'] = bracket_fungus()


# Lichen (LI4, round 3: in the Kenney stone's language): three small clusters of rotated squares in two grey-greens.
LIG = [hsv(86, .26, .72), hsv(90, .20, .82)]
def lichen():
    rnd = random.Random(4); sh = []
    for cx, cy, n, r in ((36, 38, 5, 11), (92, 54, 4, 9), (52, 96, 5, 12)):
        for i in range(n):
            a = rnd.uniform(0, math.tau); d = 0 if i == 0 else rnd.uniform(r * .9, r * 1.7)
            x, y = cx + d * math.cos(a), cy + d * math.sin(a); s = (r if i == 0 else rnd.uniform(.45, .7) * r)
            rot = rnd.uniform(0, math.pi / 2)
            sh.append(('poly', [(x + s * math.cos(rot + k * math.pi / 2), y + s * math.sin(rot + k * math.pi / 2)) for k in range(4)],
                       LIG[i % 2]))
    return sprite(sh)
tiles['lichen'] = lichen()


# --- Ocean voxels (voxel session 2026-12-09; owner picks for the ocean biomes) --------------------------------------
# Sea pickles (SP2 colours, PK2 texture) and the tube sponge (SG1) are box models (Docs/Tools/box_shapes.py): each
# tile is the front view of the boxes, flat colours on the 16-texel grid like the torch. Sea pickles: olive-green
# colonies with a light edge, two pores and a pale mint tip that glows, one tile per count (1 to 4). Tube sponge: three orange tubes with a few darker pores,
# the cap square above each tube is its top face, a rim round the dark opening.
import box_shapes


def pickle_paint(body, tip):
    """One body tone with a lighter left edge and two darker pores (like the tube sponge), the glowing tip row with a
    lighter centre."""
    (bh, bs_, bv), (th, ts, tv) = body, tip
    def paint(b, i, j):
        if j == b.h - 1: return hsv(th, ts * (.7 if i == 1 else 1), tv)                       # glowing tip
        if i == 0 and j < b.h - 2: return hsv(bh, bs_ * .9, bv * 1.14)                       # light left edge
        if i == 1 and j in (1, b.h - 3) and b.h > 4: return hsv(bh, bs_ * 1.05, bv * .74)    # pores
        return hsv(bh, bs_, bv)
    return paint


for _n in range(1, 5):
    tiles[f'sea_pickle{_n}'] = box_shapes.tile(box_shapes.LAYOUTS[f'SeaPickle{_n}'], pickle_paint((96, .55, .56), (150, .34, 1.0)))


def tube_paint(h, s, v):
    def paint(b, i, j):
        w = b.w
        if j >= b.h:  # cap square: rim round the dark opening
            ci, cj = i, j - b.h
            hole = (1 <= ci <= w - 2 and 1 <= cj <= w - 2) if w > 3 else (ci == 1 and cj == 1)
            return hsv(h, s * 1.1, v * .34) if hole else hsv(h, s * .85, v * 1.14)
        col = (.72, 1.0, 1.0, 1.18)[i] if w == 4 else (.72, 1.0, 1.18)[i]
        pore = i in (1, 2) and 0 < j < b.h - 1 and (i * 5 + j * 3 + b.x0) % 7 == 0
        return hsv(h, s, v * col * (.74 if pore else 1.0))
    return paint


tiles['tube_sponge'] = box_shapes.tile(box_shapes.LAYOUTS['TubeSponge'], tube_paint(22, .70, .86))


def worm_paint(rings, tube=(44, .07, .94), red=(355, .80, .86)):
    """Tube worms: an off-white tube with a shaded left edge, a pale rim, faint growth rows (rings, by tile x) and a
    stained foot; the plume (the lifted box) is deep red at the tube and light on top."""
    th, ts, tv = tube; rh, rs, rv = red
    def paint(b, i, j):
        side = .85 if i == 0 else 1.0
        if b.y0:
            if j == b.h - 1: return hsv(rh, rs * .82, 1.0 if i else .90)
            return hsv(rh, rs, rv * (.72 if j == b.y0 else .88 if i == 0 else 1.0))
        if j == b.h - 1: return hsv(th, ts * .5, .93 if i == 0 else 1.0)
        if j == 0: return hsv(34, .30, .62 * side)
        if j == 1: return hsv(38, .17, .80 * side)
        ring = j in rings.get(b.tx, ())
        return hsv(th, ts * (1.5 if ring else 1), tv * side * (.90 if ring else 1.0))
    return paint


tiles['tube_worm'] = box_shapes.tile(box_shapes.LAYOUTS['TubeWorm'], worm_paint({1: (3,), 4: (4,), 7: (5, 6), 13: (3, 8)}))

# Snow (owner pick SN1, redrawn with the ice): the sand recipe on the Kenney snow, its darker grains a light ice blue.
tiles['snow'] = calm_grains('snow', dark_to=hsv(200, .16, .92)[:3])

# Sponge block (owner pick SG3): Kenney stone in orange-ochre with dark pores.
_sp = recolour(load('stone'), ALL, 33, sat_abs=.66, val=1.24)
tiles['sponge'] = speckle(_sp, 83, 12, [tone(_sp, .66), tone(_sp, .72)], 5, 7.5, (8, 8), True)

# Ice, packed ice and blue ice: one texture, only the colour differs. The Kenney ice's streaks and squares at 60 % on
# the block colour, plus the Kenney glass's soft white glints; no glass frame. The glints keep the same small
# brightness step on every block (set on Ice, scaled by each block's distance to white), so they never pop on the
# darker blues. Packed ice is a frosted blue between Ice and blue ice. Ice draws this tile instead of the Kenney ice.
ICE_HSV = (195, .29, .99)


def glint_ice(h, s, v, streak=.6, glint=1.0):
    import numpy as np
    lum = np.asarray(load('ice').convert('RGB')).astype(float).mean(2)
    g = np.asarray(load('glass').convert('RGBA')).astype(float)
    base = np.array(hsv(h, s, v)[:3], float)
    k = (255 - np.mean(hsv(*ICE_HSV)[:3])) / (255 - base.mean())
    a = np.where(g[..., 3] < 255, g[..., 3] / 255, 0.0)[..., None] * glint * k
    out = base[None, None, :] * (1 + (lum / lum.mean() - 1) * streak)[..., None]
    out = out + (255 - out) * a
    return Image.fromarray(out.clip(0, 255).round().astype(np.uint8)).convert('RGBA')


tiles['ice'] = glint_ice(*ICE_HSV)
tiles['packed_ice'] = glint_ice(200, .36, .90)
tiles['blue_ice'] = glint_ice(204, .55, .90)


# --- Volcano voxels (WorldGen v2 V6v, DEC-540; owner picks 2026-12-11) ----------------------------------------------
# Ash, Sulfur, Black sand, Sulfide and Travertine. Four review rounds (notes v6v-vx-voxels): the sand waves at .25
# still showed as diagonal streaks, so the fine grounds keep them at .10; sulfur on the stone squares "looks like
# sponge"; travertine with pores was "too noisy".
def even_shapes(base, seed, count, rmin, rmax, colours, sides=(4, 4)):
    """speckle(..., even=True) without LANCZOS's light ring: flat polygons at spread() spots, box-filtered by
    flat_shapes()."""
    rnd = random.Random(seed); n = base.width
    radii = [rnd.uniform(rmin, rmax) for _ in range(count)]
    shapes = []
    for i, ((x, y), r) in enumerate(zip(spread(rnd, n, radii), radii)):
        k = rnd.randint(*sides); a0 = rnd.uniform(0, math.tau)
        pts = [(x + r * rnd.uniform(.8, 1.05) * math.cos(a0 + j * math.tau / k),
                y + r * rnd.uniform(.8, 1.05) * math.sin(a0 + j * math.tau / k)) for j in range(k)]
        shapes.append(([pts], colours[i % len(colours)]))
    return flat_shapes(base, shapes)


# Ash (AS1): fine pale grey ground on the sand tile (waves .10, grains 2.4x), between diorite and the whites, with six
# small darker lapilli.
_ash = _scaled(calm_grains('sand', waves=.10, grains=2.4), (190, 187, 183))
tiles['ash'] = even_shapes(_ash, 301, 6, 3.0, 4.5, [tone(_ash, .74), tone(_ash, .82)], (4, 6))
# Black sand (BS1): charcoal on the sand tile (grains 4x), a step lighter than basalt and darker than deep slate, with
# eleven light grey grains (salt and pepper).
_bsand = _scaled(calm_grains('sand', waves=.10, grains=4.0), (52, 51, 54))
tiles['black_sand'] = even_shapes(_bsand, 311, 11, 1.5, 2.5, [tone(_bsand, 1.6), tone(_bsand, 1.45)], (4, 5))
# Sulfur (SU4): the Kenney gravel pebbles in lemon yellow, a granular crust.
tiles['sulfur'] = spread_tones(recolour(load('gravel_stone'), ALL, 56, sat_abs=.55, val=1.30), .8)
# Sulfide (SF1): dark olive-neutral stone (off mud's red-brown) with twelve small brass flecks, every fourth copper:
# the Cu/Au hint of the vent chimneys (no ore voxels in them).
_sulfide = _scaled(recolour(load('stone'), ALL, 44, sat_abs=.12, val=.30), (47, 45, 39))
tiles['sulfide'] = even_shapes(_sulfide, 331, 12, 3, 4.8, [(206, 170, 70, 255), (232, 206, 112, 255), (206, 170, 70, 255),
                                                           (186, 112, 66, 255)], (4, 4))
# Travertine (TR6): warm cream stone, the stone squares at .60, no pores, in the gap between sand, limestone, the white
# terracotta and the sandstones.
tiles['travertine'] = _scaled(spread_tones(recolour(load('stone'), ALL, 36, sat_abs=.16, val=1.38), .60), (222, 206, 186))


# Sinter (SI7, voxel session 2026-12-17, DEC-829; notes sinter-voxel): grey-white geyserite for the geyser cones and
# the geothermal field ground (V6v S4); travertine keeps the pools and terraces. Neutral grey-white at L ~81, in the gap
# between ash (L76) and gypsum/marble (L87), dE ~14 to travertine. The top is the Kenney stone squares in grey-white
# with seven round beads (the knobbly crust); the side is the SandStone layering (laminated sinter) with the same
# beads. Owner: "SI2 + SI3" -> SI7.
def beads(base, seed, count, rmin, rmax, cols, light=(1.05, 2.0), shadow=(.93, 1.5, 1.5)):
    """Round flat knobs (10-gons) with the Kenney bevel (a lighter top band, a soft shadow down-right), kept inside
    the tile edges (inside(), pad 4) so they never join across blocks."""
    rnd = random.Random(seed); radii = [rnd.uniform(rmin, rmax) for _ in range(count)]; sh = []
    for i, ((x, y), r) in enumerate(zip(inside(rnd, base.width, radii, pad=4), radii)):
        a0 = rnd.uniform(0, math.tau)
        pts = [(x + r * rnd.uniform(.92, 1.0) * math.cos(a0 + j * math.tau / 10),
                y + r * rnd.uniform(.92, 1.0) * math.sin(a0 + j * math.tau / 10)) for j in range(10)]
        sh.append(([pts], cols[i % len(cols)]))
    return flat_shapes(base, sh, light=light, shadow=shadow)


_sinter = _scaled(spread_tones(recolour(load('stone'), ALL, 200, sat_abs=.03, val=1.40), .75), (204, 202, 206))
tiles['sinter_top'] = beads(_sinter, 41, 7, 6, 9, [tone(_sinter, 1.05), tone(_sinter, 1.03)])
_sinter_lay = sandstone((199, 197, 201), seed=13, h=10)[1]
tiles['sinter'] = beads(_sinter_lay, 41, 7, 6, 9, [tone(_sinter_lay, 1.05), tone(_sinter_lay, 1.03)])
# Hot-spring voxels (voxel session 2026-12-17, DEC-834/835; notes hot-spring-voxels): the V6v S4b colour springs after
# Grand Prismatic. The two microbial mats are smooth wet films on ash's calm fine ground (the sand tile, waves .10,
# half-size grains) with six round gas bubbles (sinter's beads, smaller, lighter, a deeper shadow): a golden yellow
# (MY2), warmer than sulfur's lemon pebbles, and an orange-red (MO2). The spring floor (TF1) is the same smooth ground in
# mint: DEC-119/738 keep the water one blue, so the turquoise rim is this floor seen through 1-2 blocks of normal water.
def mat_ground(col):
    return _scaled(calm_grains('sand', waves=.10, grains=1.6, seed=5), col)


def mat_bubbles(base, seed):
    return beads(base, seed, 6, 5, 7.5, [tone(base, 1.13), tone(base, 1.09)], light=(1.06, 1.5), shadow=(.86, 1.5, 1.5))


tiles['mat_yellow'] = mat_bubbles(mat_ground((222, 178, 52)), 51)
tiles['mat_orange'] = mat_bubbles(mat_ground((204, 92, 42)), 61)
tiles['spring_floor'] = mat_ground((104, 222, 178))
# --- V6b S4 voxels (voxel session 2026-12-12; owner picks CL1, CK4, LP7, PP1) -------------------------------------
# Cherry leaves are in LEAVES above. Cherry log (CK4): the Kenney trunk in dark plum-brown with 8 lighter lenticel
# dashes 6 px high; its top the Kenney rings with pale pink heartwood (hue 350, the blossom's pink) in the plum rim.
_cherry_bark = recolour(load('trunk_side'), ALL, 345, sat_abs=.30, val=.80)
_rnd = random.Random(73); _lw = [14, 16, 18, 14, 16, 18, 14, 16]
tiles['trunk_cherry_side'] = flat_shapes(_cherry_bark, [
    ([[(x - w / 2, y - 3), (x + w / 2, y - 3), (x + w / 2, y + 3), (x - w / 2, y + 3)]], tone(_cherry_bark, 1.25))
    for (x, y), w in zip(inside(_rnd, 128, [w / 2 for w in _lw], pad=4), _lw)])
tiles['trunk_cherry_top'] = recolour(recolour(load('trunk_top'), lambda h, s, v: v > .65, 350, sat_abs=.30, val=1.10),
                                     lambda h, s, v: v <= .65 and 20 <= h <= 40, 345, sat_abs=.30, val=.80)


# Lily pad (LP7, owner: "look at mc's version"): a lobed dark-green pad with a slit notch to the centre, seven light
# ribs (narrow wedges) and a darker rim to the lower right; the model LilyPad lays it flat on the water.
def lily_pad(cx=64, cy=65, r=58, notch=-1.05, half=.16):
    rim = lambda a: r * (1 + .045 * math.sin(5 * a + .7) + .03 * math.sin(9 * a + 2.1) - .02 * math.sin(3 * a))
    a0, a1 = notch + half, notch + math.tau - half
    outline = [(cx, cy)] + [(cx + rim(a) * math.cos(a), cy + rim(a) * math.sin(a))
                            for a in (a0 + (a1 - a0) * i / 80 for i in range(81))]
    sh = [('poly', [(x + 2.5, y + 2.5) for x, y in outline], hsv(112, .70, .38)), ('poly', outline, hsv(108, .64, .52))]
    for k in range(1, 8):
        a = a0 + (a1 - a0) * k / 8; w = 3.4 / (r * .8)
        sh.append(('poly', [(cx + 3 * math.cos(a), cy + 3 * math.sin(a)),
                            (cx + r * .80 * math.cos(a - w), cy + r * .80 * math.sin(a - w)),
                            (cx + r * .80 * math.cos(a + w), cy + r * .80 * math.sin(a + w))], hsv(100, .58, .62)))
    return sprite(sh)


tiles['lily_pad'] = lily_pad()


# Pink petals (PP1): eight five-petal blossoms in two cherry pinks with a darker centre, close together but inside
# the tile edges; the model Petals lays them flat on the ground.
def inside_gap(rnd, n, radii, pad=3, gap=2, tries=400):
    """inside() with a smaller gap between shapes (a dense ground cover): of `tries` layouts, the one whose closest
    pair is furthest apart."""
    best, best_gap = None, -1e9
    for _ in range(tries):
        pts = []
        for r in radii:
            for _ in range(200):
                x, y = rnd.uniform(r + pad, n - r - pad), rnd.uniform(r + pad, n - r - pad)
                if all(math.hypot(x - px, y - py) >= r + pr + gap for (px, py), pr in zip(pts, radii)):
                    pts.append((x, y)); break
            else:
                break
        if len(pts) < len(radii): continue
        g = min(math.hypot(x1 - x2, y1 - y2) - r1 - r2 for i, ((x1, y1), r1) in enumerate(zip(pts, radii))
                for (x2, y2), r2 in zip(pts[i + 1:], radii[i + 1:]))
        if g > best_gap: best, best_gap = pts, g
    assert best, 'no layout'
    return best


def blossom(x, y, r, ang, petal, centre, k=5):
    """A five-petal blossom of radius r: k round petals and a centre dot (sprite() 'ell' shapes)."""
    sh = [('ell', (x + r * .55 * math.cos(ang + j * math.tau / k), y + r * .55 * math.sin(ang + j * math.tau / k),
                   r * .45, r * .45), petal) for j in range(k)]
    return sh + [('ell', (x, y, r * .26, r * .26), centre)]


def pink_petals():
    rnd = random.Random(81); radii = [16, 14, 15, 13, 16, 14, 15, 13]; sh = []
    for i, ((x, y), r) in enumerate(zip(inside_gap(rnd, 128, radii, pad=3), radii)):
        sh += blossom(x, y, r, rnd.uniform(0, math.tau), hsv(335, .30, 1.0) if i % 2 else hsv(340, .42, .94), hsv(345, .60, .70))
    return sprite(sh)


tiles['pink_petals'] = pink_petals()


# Pine log (PN8, the Pine template set's trunk and branches, DEC-751): Scots-pine bark, the Kenney trunk in a warm
# orange red-brown with five upright bark plates (12 x 20 px; PN2's 18 x 30 were "a little too much") a touch lighter, each with a Kenney-gravel shadow under its
# lower right; the top pale straw rings in a red-brown rim (apart from the oak top).
def bark_plates(seed, count, w, h, cols, pad=6):
    """count upright bark plates (elongated hexagons about w x h px, each a little skewed), inside the tile edges."""
    rnd = random.Random(seed); r = [max(w, h) / 2] * count; out = []
    for i, (x, y) in enumerate(inside(rnd, 128, r, pad=pad)):
        ww, hh = w * rnd.uniform(.8, 1.1) / 2, h * rnd.uniform(.85, 1.1) / 2; k = rnd.uniform(-3, 3)
        out.append(([[(x - ww, y - hh * .55 + k), (x, y - hh), (x + ww, y - hh * .55 - k), (x + ww, y + hh * .55 - k),
                      (x, y + hh), (x - ww, y + hh * .55 + k)]], cols[i % len(cols)]))
    return out


_pine_bark = recolour(load('trunk_side'), ALL, 18, sat_abs=.58, val=1.26)
tiles['trunk_pine_side'] = flat_shapes(_pine_bark, bark_plates(91, 5, 12, 20, [tone(_pine_bark, 1.10), tone(_pine_bark, 1.05)]),
                                       shadow=(.72, 2, 2))
tiles['trunk_pine_top'] = recolour(recolour(load('trunk_top'), lambda h, s, v: v > .65, 45, sat_abs=.28, val=1.22),
                                   lambda h, s, v: v <= .65 and 20 <= h <= 40, 14, sat_abs=.55, val=.90)



# Bleached log (LB5, V6v S4b dead fringe): the bark-less, sun-bleached trunk of the dead trees round the geothermal
# colour-spring fields (Norris: dead lodgepole pines on the white sinter). The Kenney trunk in a weathered silver-grey
# (a breath warm, L ~68: between acacia / petrified wood and sinter / birch) with three long upright checks, Kenney
# rectangles 4 x 34 px with square ends like the grain, in the light gaps between the grain stripes and staggered high /
# low / middle (owner, round 2: LB2's lens-shaped cracks were not right in arrangement, form and size). They stay 12 px
# inside the top and bottom edge, so stacked trunk blocks never join them into one line. The top keeps the trunk rings
# in a pale grey-cream round a mid-grey rim.
def bleached_check(x, y0, y1, w):
    """An upright flat check w px wide from y0 to y1, square ends like the Kenney grain stripes."""
    return [(x - w / 2, y0), (x + w / 2, y0), (x + w / 2, y1), (x - w / 2, y1)]


_bleached = _scaled(recolour(load('trunk_side'), ALL, 36, sat_abs=.07, val=1.25), (170, 165, 155))
tiles['trunk_bleached_side'] = flat_shapes(_bleached, [([bleached_check(x, y0, y1, 4)], tone(_bleached, .68))
                                                       for x, y0, y1 in ((28, 12, 46), (68, 78, 112), (92, 36, 70))])
tiles['trunk_bleached_top'] = recolour(recolour(load('trunk_top'), lambda h, s, v: v > .65, 40, sat_abs=.10, val=1.0),
                                       lambda h, s, v: v <= .65 and 20 <= h <= 40, 34, sat_abs=.06, val=1.18)


# --- V6c mossy and ice cave voxels (voxel session 2026-12-19, DEC-893...896; owner picks from
# voxel_review_sheet.py --batch v6c-mossy-ice). MossCarpet draws moss_top (MC1, no tile of its own). Cross sprites in
# the flora_shapes style: lit left / shaded right halves, 4x box-filtered, alpha in 16 steps.
# Hanging roots: three pieces of one strand, drawn in flora_shapes._hanging_roots() like the hanging moss (DEC-1105).


# Glow-worm threads GW1 (Earth-like, the Waitomo glow-worms): 11 grey-blue silk threads of low contrast hanging from
# the top edge, one or two round blue-green droplets each at irregular heights, most near the lower end. The voxel
# emits light (2, 5, 6) and glows x2 (glow 8). Rejected (agent review): near-white 1 px threads (a barcode / frost
# fringe), evenly spaced square droplets ("coins on a skewer").
def glow_threads(n, seed, lmin, lmax, thread, w=2.4, r=(2.6, 3.4), two=.4):
    rnd = random.Random(seed); s = []; dot, dot_c = (92, 206, 198, 255), (186, 246, 236, 255)
    xs = [8 + (N - 16) * (i + rnd.uniform(.15, .85)) / n for i in range(n)]
    for x in xs:
        l = rnd.uniform(lmin, lmax); lean = rnd.uniform(-1.5, 1.5)
        s += flora_shapes.bar(x, -2, x + lean, l, w, thread)
        drops = [l - rnd.uniform(1, 4)] + ([rnd.uniform(.35, .7) * l] if rnd.random() < two else [])
        for y in drops:
            rr = rnd.uniform(*r); xx = x + lean * y / l
            s += [('poly', flora_shapes.ngon(xx, y, rr, 8), dot),
                  ('poly', flora_shapes.ngon(xx - rr * .25, y - rr * .25, rr * .45, 8), dot_c)]
    return flora_shapes.sprite(s)


tiles['glow_worm_threads'] = glow_threads(11, 3, 40, 118, (112, 132, 142, 255))


# Rooted dirt RF4 (owner pick, round 11, 2026-12-20; DEC-893): CoarseDirt's recipe made warmer and pinker (hue -5,
# saturation x1.06), the Kenney dirt's light squares turned pale root tan (blended by brightness, so they keep their
# soft edge), three pale tan root pieces (about 30 x 11 px, slightly tapered, none level) and two grey CoarseDirt pebbles placed
# in the room between them. Like Minecraft's rooted dirt it draws no root lines: the roots are implied by the warm
# dirt and the pale pieces. Rejected (do not retry): drawn root strands of any kind (lens strands: claw marks;
# branching roots: too detailed; short curved bits: worms; shaded forked roots: branches lying on the dirt; roots under
# the dirt's squares), pale discs with a dark core (washers), RE1's pale pebbles alone (gravel or sand).
RD_TAN = [(214, 170, 120, 255), (188, 144, 98, 255), (226, 184, 134, 255)]


def rd_light_squares(base, dirt, lo=4, hi=22):
    """The dirt's light squares (pixels brighter than its base colour by lo..hi in R+G+B) blended to pale tan."""
    b = sum(max(dirt.convert('RGB').getcolors(N * N))[1])
    out = base.copy(); o = out.load(); d = dirt.convert('RGB').load()
    for y in range(N):
        for x in range(N):
            t = min(1.0, max(0.0, (sum(d[x, y]) - b - lo) / (hi - lo)))
            if t:
                f = sum(d[x, y]) / (b + 60); tan = [min(255, c * f) for c in RD_TAN[0][:3]]
                o[x, y] = tuple(int(c0 + (c1 - c0) * t) for c0, c1 in zip(o[x, y][:3], tan)) + (255,)
    return out


def rd_pieces(base, seed, n, l, w, cols, turn=None):
    """n flat root pieces l x w px, one end a little narrower, in random directions, kept inside the tile; turn maps a
    piece index to a fixed direction in degrees (a level piece lines up into a dashed line along a row of blocks)."""
    rnd = random.Random(seed); shapes = []
    for i, (x, y) in enumerate(inside(rnd, N, [l / 2] * n)):
        a = rnd.uniform(0, math.pi); a = math.radians(turn[i]) if turn and i in turn else a; ux, uy = math.cos(a), math.sin(a); nx, ny = -uy, ux
        h, k = l / 2 * rnd.uniform(.85, 1.1), w / 2
        shapes.append(([[(x - ux * h - nx * k, y - uy * h - ny * k), (x + ux * h - nx * k * .8, y + uy * h - ny * k * .8),
                         (x + ux * h + nx * k * .8, y + uy * h + ny * k * .8), (x - ux * h + nx * k, y - uy * h + ny * k)]],
                       cols[i % len(cols)]))
    return flat_shapes(base, shapes)


def rd_pebble(x, y, r, a, col):
    return ([[(x + r * math.cos(a + k * math.pi / 2), y + r * math.sin(a + k * math.pi / 2)) for k in range(4)]], col)


_rd = rd_light_squares(recolour(recolour(load('dirt'), ALL, None, .97, .96), ALL, None, 1.06, 1.0, hue_shift=-5), load('dirt'))
tiles['rooted_dirt'] = flat_shapes(rd_pieces(_rd, 41, 3, 30, 11, RD_TAN, turn={2: 145}),
                                   [rd_pebble(86, 42, 12, .5, (148, 134, 118, 255)), rd_pebble(22, 62, 11, 1.1, (124, 110, 96, 255))])


# Palm log (PM15W2, V6v S5 island palms, DEC-876): the palm's own wood (DEC-750). Picked in rounds of the owner's look:
# round 4's smooth bark with sagging bevelled rings "read like wooden planks"; round 5 mixed PM2 and PM8 (PM10: the
# Kenney trunk with its grain at .85 and three thin dark leaf-scar rings per block with a saw-tooth fringe); in game
# the owner then asked for the whole voxel brighter, warmer and for the straight lines broken up. So: the bark mean is a
# warm coconut-husk brown (180, 144, 102); each ring (4 px at y 19, 62, 105) is cut at tooth boundaries into three
# pieces, the middle piece 3 px lower or higher and the cuts at another place in each ring (the outer pieces keep one
# height, so a ring meets itself round the block corners); every tooth (16 px wide) has its own length, 4..9 px; a
# small Kenney shadow under each ring. The top (TB, chosen in game so the lean steps of a leaning palm do not read as
# cut stumps) is no tree-ring cut: the Kenney disc in the bark colour 10 % lighter with 14 darker fibre ends, in a
# grey-brown rim; all of it x 1.15, then tinted from the round-6 bark (168, 147, 122) to the warm bark.
def fringe_seg(x0, x1, y, band, tooth_h, tw=16):
    """A ring piece from x0 to x1 (multiples of tw, or the -2 / 130 overhang), band px high from y, with teeth tw px
    wide under it; tooth_h(i) gives the length of tooth i (1..8, the one ending at x = i * tw)."""
    a, b = max(0, x0), min(128, x1)
    pts = [(x0, y), (x1, y), (x1, y + band)]
    for i in range(b // tw, a // tw, -1):
        pts += [(i * tw, y + band), (i * tw - tw / 2, y + band + tooth_h(i))]
    return pts + [(a, y + band), (x0, y + band)]


def tooth_lengths(seed, lo, hi):
    rnd = random.Random(seed); hs = {i: rnd.randint(lo, hi) for i in range(1, 9)}
    return lambda i: hs[i]


def fibre_top(fibre, dots=14, seed=5, dot_f=.86):
    """The Kenney trunk top without tree rings: the rim (v <= .65) in the bark grey-brown, the whole disc in one colour
    `fibre`, and `dots` fibre ends (squares of radius 3..4.5, the disc times dot_f) spread inside it (x, y 22..106)."""
    t = recolour(load('trunk_top'), lambda h, s, v: v <= .65, 30, sat_abs=.22, val=1.0); px = t.load()
    for y in range(128):
        for x in range(128):
            if max(px[x, y][:3]) > .65 * 255: px[x, y] = fibre
    rnd = random.Random(seed); radii = [rnd.uniform(3, 4.5) for _ in range(dots)]
    pts = inside(rnd, 84, radii, pad=2); dot = tuple(int(c * dot_f) for c in fibre[:3]) + (255,)
    return flat_shapes(t, [([[(22 + x + r * math.cos(a0 + j * math.tau / 4), 22 + y + r * math.sin(a0 + j * math.tau / 4))
                              for j in range(4)]], dot)
                           for (x, y), r, a0 in ((pt, r, rnd.uniform(0, 1.6)) for pt, r in zip(pts, radii))])


def scale_rgb(im, f):
    """im with its R, G, B times f (one factor, or one per channel), alpha kept."""
    f = f if isinstance(f, tuple) else (f, f, f)
    ch = im.split()
    return Image.merge('RGBA', [*(c.point(lambda v, k=k: min(255, int(v * k))) for c, k in zip(ch[:3], f)), ch[3]])


_palm_rec = recolour(load('trunk_side'), ALL, 32, sat_abs=.24, val=1.1)
_palm_ref, _palm_col = (168, 147, 122), (180, 144, 102)
_palm_bark = tone(_scaled(spread_tones(_palm_rec, .85), _palm_ref), 1.0)
tiles['trunk_palm_top'] = scale_rgb(scale_rgb(fibre_top(tuple(min(255, int(c * 1.10)) for c in _palm_bark[:3]) + (255,)), 1.15),
                                    tuple(c / r for c, r in zip(_palm_col, _palm_ref)))
_palm = _scaled(spread_tones(_palm_rec, .85), _palm_col)
tiles['trunk_palm_side'] = flat_shapes(_palm, [([fringe_seg(-2, c0, y, 4, tooth_lengths(sd, 4, 9)),
                                                 fringe_seg(c0, c1, y + dy, 4, tooth_lengths(sd, 4, 9)),
                                                 fringe_seg(c1, 130, y, 4, tooth_lengths(sd, 4, 9))], tone(_palm, .74))
                                               for y, (c0, c1), dy, sd in ((19, (48, 96), 3, 11), (62, (16, 64), -3, 12),
                                                                           (105, (80, 112), 3, 13))], shadow=(.80, 0, 2))


# Palm leaves (PL1, DEC-877): the Kenney leaves (opaque, the same triangles as leaves_transparent) in a sunny yellow-
# green (hue 84, between the acacia olive and the birch green, more saturated), with every square hole of the Kenney
# leaves_transparent turned into a long pointed leaflet gap of the same area (6 x as long as wide) at the hole's own
# place, hanging down-left and down-right in turn (+-24 degrees): the strap leaflets of a palm frond. Holes keep the
# Kenney 16-step alpha edge, so the tile goes through the same cut-out pipeline as the other leaves.
def kenney_holes():
    """Centre and area of every square hole of the Kenney leaves_transparent (holes across the edge counted once)."""
    import numpy as np
    from scipy import ndimage
    lab, n = ndimage.label(np.tile(np.asarray(load('leaves_transparent'))[..., 3] < 128, (3, 3)))
    out = []
    for i in range(1, n + 1):
        ys, xs = np.nonzero(lab == i)
        if 128 <= xs.mean() < 256 and 128 <= ys.mean() < 256: out.append((xs.mean() - 128, ys.mean() - 128, len(xs)))
    return out


def leaflet_gaps(aspect=6.0, tilt=24, seed=3):
    """Each Kenney hole as a pointed rhombus of the same area (length / width = aspect), turned tilt degrees off the
    vertical to the left and to the right in turn (+-6 degrees of jitter); every one drawn at the wrap offsets."""
    rnd = random.Random(seed); out = []
    for i, (cx, cy, area) in enumerate(sorted(kenney_holes(), key=lambda h: (h[1], h[0]))):
        L = math.sqrt(area * aspect * 2); w = area * 2 / L   # a rhombus with diagonals L and w has area L * w / 2
        a = math.radians(90 + (tilt if i % 2 else -tilt) + rnd.uniform(-6, 6))
        dx, dy = math.cos(a) * L / 2, math.sin(a) * L / 2; nx, ny = -math.sin(a) * w / 2, math.cos(a) * w / 2
        p = [(cx - dx, cy - dy), (cx + nx, cy + ny), (cx + dx, cy + dy), (cx - nx, cy - ny)]
        out += [[(x + ox, y + oy) for x, y in p] for ox in (-128, 0, 128) for oy in (-128, 0, 128)]
    return out


def cut_out(im, polys):
    """im with the polygons cut out (alpha 0), drawn at 4x and box-filtered, alpha in the Kenney 16 steps."""
    m = Image.new('L', (128 * 4, 128 * 4), 255); d = ImageDraw.Draw(m)
    for p in polys: d.polygon([(x * 4, y * 4) for x, y in p], fill=0)
    m = m.resize((128, 128), Image.BOX).point(lambda a: min(255, round(a / 16) * 16) if a < 248 else 255)
    o = im.copy(); o.putalpha(m)
    return o


tiles['leaves_palm_transparent'] = cut_out(recolour(load('leaves'), GREEN, 84, 1.18, 1.02), leaflet_gaps())


# Karst cave voxels (V6c Cx, DEC-890...892; owner picks DS1 / FL1 / PD1, round 2, 2026-12-20). Minecraft's dripstone as
# the reference (owner, round 1: "hol Inspiration von MC"): a mauve-brown block with a mottle of short horizontal dashes,
# and pointed dripstone as chunky pieces (base, middle, frustum, tip) with ragged outlines; real stalactites are carrot
# shaped. Rejected (do not retry): any new cave block on the plain Kenney stone layout (travertine's), drops with tails,
# bulb-ended drip runs, layered strips, peach or honey flowstone, light tip caps, stepped / boxed cones, smooth regular
# cones, outward one-texel spurs (fishbones), notched tips (pawn foot).
def lab_rgb(L, a, b):
    """An sRGB colour (0-255 ints) from CIE Lab (D65)."""
    fy = (L + 16) / 116; fx, fz = fy + a / 500, fy - b / 200
    inv = lambda t: t ** 3 if t ** 3 > .008856 else (t - 16 / 116) / 7.787
    x, y, z = .95047 * inv(fx), inv(fy), 1.08883 * inv(fz)
    rl, gl, bl = 3.2406 * x - 1.5372 * y - .4986 * z, -.9689 * x + 1.8758 * y + .0415 * z, .0557 * x - .2040 * y + 1.0570 * z
    return tuple(_srgb(c) for c in (rl, gl, bl))


def karst_base(name, col, hue, sat, calm, turn=None):
    """A Kenney tile (optionally turned) recoloured, its tones spread by `calm` and scaled to the mean colour `col`."""
    im = load(name)
    if turn is not None: im = im.transpose(turn)
    return _scaled(spread_tones(recolour(im, ALL, hue, sat_abs=sat, val=1.2), calm), col)


def dashes(base, seed, count, cols, lmin=7, lmax=14, h=4):
    """A mottle of short horizontal dashes (square-ended flat bars, 7-14 px long, 4 px high, each its own length),
    evenly spread and kept 6 px inside the tile edges: Minecraft's dripstone mottle in Kenney flat shapes."""
    rnd = random.Random(seed); lens = [round(rnd.uniform(lmin, lmax)) for _ in range(count)]; sh = []
    for i, ((x, y), l) in enumerate(zip(inside(rnd, base.width, [l / 2 for l in lens], pad=6), lens)):
        x0, y0 = round(x - l / 2), round(y - h / 2)
        sh.append(([[(x0, y0), (x0 + l, y0), (x0 + l, y0 + h), (x0, y0 + h)]], cols[i % len(cols)]))
    return flat_shapes(base, sh)


# Dripstone (DS1): the Kenney stone squares turned by 90 degrees in mauve-brown (Lab 56/9/10) with 16 dashes.
_ds = karst_base('stone', lab_rgb(56, 9, 10), 18, .14, .55, Image.Transpose.ROTATE_90)
tiles['dripstone'] = dashes(_ds, 31, 16, [tone(_ds, 1.10), tone(_ds, .88), tone(_ds, 1.06), tone(_ds, .92)])
def _wave(x, n, parts):
    """Sum of (amplitude, whole periods per tile, phase) sines: seamless across the tile's left and right edges."""
    return sum(a * math.sin(math.tau * k * x / n + ph) for a, k, ph in parts)


def _edge_mask(n, poly):
    """Antialiased 0..1 mask of one polygon touching the tile's top or bottom edge, wrapped sideways only (a vertical
    wrap would paint the top layer over the bottom one)."""
    import numpy as np
    m = Image.new('L', (n * SS, n * SS), 0); d = ImageDraw.Draw(m)
    for ox in (-n, 0, n):
        d.polygon([((x + ox) * SS, y * SS) for x, y in poly], fill=255)
    return np.asarray(m.resize((n, n), Image.BOX)).astype(float) / 255


def flow_layers(base, edges, factors, step=2):
    """Flow bands as broad tonal layers: edges[i](x) is the i-th boundary from the top (each seamless sideways, kept
    >= 3 px inside the tile); layer i lies between boundary i-1 and i and shades the base by factors[i], keeping its
    squares (shade). First and last factor are equal: the layer across a block's upper and lower edge is one layer."""
    n = base.width; xs = list(range(0, n + 1, step)); img = base
    assert len(factors) == len(edges) + 1 and factors[0] == factors[-1]
    ys = [[e(x) for x in xs] for e in edges]
    assert all(3 <= min(e) and max(e) <= n - 3 for e in ys)
    for i, f in enumerate(factors):
        top = [(x, -4) for x in xs] if i == 0 else list(zip(xs, ys[i - 1]))
        bot = [(x, n + 4) for x in xs] if i == len(edges) else list(zip(xs, ys[i]))
        poly = top + bot[::-1]
        img = shade(img, _edge_mask(n, poly) if i in (0, len(edges)) else _soft_mask(n, [poly]), f)
    return img


# Flowstone (FL8, owner pick of the redraw 2026-12-22; owner: "flow bands, lighter beige"; FL1 of #215 read flat and pink in karst
# caves): the redsand squares calmed to .60 in a light beige (Lab 84/4/18; sand dE 4.5, never in karst caves and set
# apart by the bands; travertine 6.2, limestone ~12, calcite ~15)
# with one uneven band set per block, top down: mid tone, a broad dark band (~38 px), a light band (~20 px), mid, a thin
# dark line (~9 px), mid again across the block edge; one gentle wave per block. The factors are scaled by 1/.984 so the
# bands keep the mean colour. The top (flowstone_top) is the same cream with the squares at .85 and no bands (banded
# tops made big floors a striped carpet). Rejected (do not retry): two even dark bands per block (half-block rhythm =
# ripples / corduroy), festoon arcs (sand ripples), stepped 8/16-px edges (sandstone layering), thin flat bands (wood
# grain), horizontal lenses (eyes), b* 14-15 at L 83 (dE 3 from travertine). FL7 (the same bands in cream 82.5/4.5/16,
# a faint peach cast) was the other option.
_fl_col = lab_rgb(84, 4, 18)
tiles['flowstone'] = flow_layers(karst_base('redsand', _fl_col, 36, .16, .60), [
    lambda x: 28 + _wave(x, 128, [(1.5, 1, .4)]),
    lambda x: 66 + _wave(x, 128, [(1.5, 1, .9)]),
    lambda x: 86 + _wave(x, 128, [(1.0, 1, 2.1)]),
    lambda x: 95 + _wave(x, 128, [(.5, 1, 4.0)]),
    lambda x: 104 + _wave(x, 128, [(.5, 1, 4.6)]),
], [1.016, .95, 1.062, 1.016, .965, 1.016])
tiles['flowstone_top'] = karst_base('redsand', _fl_col, 36, .16, .85)


# PointedDripstone (PD1): four cut-out sprite pieces on the Cross model, each its own voxel; a column of n blocks is the
# tip | frustum, tip | base, frustum, tip | base, middle x (n - 3), frustum, tip. A chunky carrot in whole texels:
# foot 14 -> stalk 9 over the base (narrowing early), the stalk with a slight bulge, frustum 9 -> 5, the tip 5 -> 0
# over a full block. Joint widths match so the pieces stack. One-texel notches cut inward only (2-4 rows high, none on
# the two rows at each joint); the tip tapers smoothly. Left of a slightly wavering axis the lit tone, right of it the
# shaded one (both from the Dripstone tile), and a few square flecks. The model turns each column by a quarter turn
# picked per column (random_rotation), so neighbouring columns show mirrored.
PD_TEXEL = 8  # px per texel
PD_PIECES = ['tip', 'frustum', 'middle', 'base']
PD_NOTCH = {'base': 1, 'middle': 1, 'frustum': 1, 'tip': 0}


def pd_carrot(foot=14, stalk=9, tipw=5):
    """Width profiles in texels over y = 0..16 (texels from the piece's bottom), per piece."""
    return {'base': lambda y: foot + (stalk - foot) * (y / 16) ** .6,
            'middle': lambda y: stalk + .4 * math.sin(math.pi * y / 16),
            'frustum': lambda y: stalk + (tipw - stalk) * (y / 16),
            'tip': lambda y: tipw * (1 - y / 16) ** 1.1}


def pd_notches(seed, piece, amp):
    """Edge offsets (left, right) in texels per texel row 0..15 (row 0 at the bottom): notches one texel deep, cut
    inward only (no spurs sticking out, which read as branches or fishbones), each 2-4 rows high, both sides on their
    own, none on the two rows at each joint."""
    rnd = random.Random(f'{seed}{piece}'); out = []
    a = amp * PD_NOTCH[piece]
    for sgn in (1, -1):
        walk, r = [0.0] * 16, rnd.randint(2, 3)
        while r < 13:
            h = rnd.randint(2, 4)
            if rnd.random() < .45:
                for q in range(r, min(14, r + h)): walk[q] = sgn * a
            r += h + rnd.randint(1, 3)
        out.append(walk)
    return out


def pointed_pieces(prof, seed, amp, lit, shade, flecks):
    """The pieces' tiles {piece: RGBA}, a whole-texel outline (see the comment above)."""
    out = {}; T = PD_TEXEL
    for piece in PD_PIECES:
        jl, jr = pd_notches(seed, piece, amp); rnd = random.Random(f'{seed}{piece}f')
        m = Image.new('L', (N, N), 0); d = ImageDraw.Draw(m)
        side = Image.new('L', (N, N), 0); ds_ = ImageDraw.Draw(side)
        rows = []
        for r in range(16):
            w = prof[piece](r * 16 / 15); lx, rx = 8 - w / 2 + jl[r], 8 + w / 2 + jr[r]
            rows.append([math.floor(lx + .5), math.floor(rx + .5), w])
        if piece == 'tip':  # steadily narrower upward
            for i in range(1, 16):
                rows[i][0] = max(rows[i][0], rows[i - 1][0]); rows[i][1] = min(rows[i][1], rows[i - 1][1])
        for i, (lx, rx, w) in enumerate(rows):
            yt = i + .5
            if rx - lx < .3 or w <= .2: continue
            y0 = N - (i + 1) * T; y1 = N - i * T - 1
            d.rectangle([lx * T, y0, rx * T - 1, y1], fill=255)
            ax = (8 + .5 * math.sin(yt * .7 + seed)) * T
            ds_.rectangle([0, y0, ax - 1, y1], fill=255)
        im = Image.composite(Image.new('RGBA', (N, N), lit), Image.new('RGBA', (N, N), shade), side)
        dd = ImageDraw.Draw(im)
        for j in range(flecks.get(piece, 0)):  # short square flecks inside the outline
            for _ in range(50):
                r = rnd.randint(1, 14); lx, rx, _w = rows[r]
                if rx - lx < 5: continue
                l = rnd.choice((2, 2, 3))
                if math.floor(rx) - 1 - l < math.ceil(lx) + 1: continue
                x = rnd.randint(math.ceil(lx) + 1, math.floor(rx) - 1 - l)
                col = tone(Image.new('RGB', (1, 1), lit if x < 8 else shade), rnd.choice((1.10, .86)))
                y0 = (15 - r) * T
                dd.rectangle([x * T, y0, (x + l) * T - 1, y0 + T - 1], fill=col)
                break
        im.putalpha(m)
        out[piece] = im
    return out


_pd = pointed_pieces(pd_carrot(), 5, 1.0, tone(tiles['dripstone'], 1.08), tone(tiles['dripstone'], .86),
                     {'base': 4, 'middle': 2, 'frustum': 2})
tiles['pointed_dripstone_base'] = _pd['base']
tiles['pointed_dripstone'] = _pd['middle']
tiles['pointed_dripstone_frustum'] = _pd['frustum']
tiles['pointed_dripstone_tip'] = _pd['tip']

# Icicle IP1 and PointedBasalt BP1 (V6c Cx mossy and ice voxels, DEC-895): the PointedDripstone scheme (PD1,
# DEC-890...892) above in ice and basalt tones, four pieces each (Base / middle / Frustum / Tip).
for _key, _seed, _t, _lit, _shade in (('icicle', 11, 'ice', 1.06, .86), ('pointed_basalt', 13, 'basalt', 2.75, 1.85)):
    _pp = pointed_pieces(pd_carrot(), _seed, 1.0, tone(tiles[_t], _lit), tone(tiles[_t], _shade),
                         {'base': 4, 'middle': 2, 'frustum': 2})
    for _piece, _im in _pp.items():
        tiles[_key if _piece == 'middle' else f'{_key}_{_piece}'] = _im


# --- Volcanic cave voxels (voxel session 2026-12-22, owner picks V1, V2, V6; notes volcanic-voxels) -----------------
# Magma (pick MA4): the greystone hexagons as dark crust plates (each its own tone, grown 2 px so the gaps are narrow),
# the field between them glowing orange. Glowing basalt (GB25, after eight rounds): near-black basalt (Basalt x .38),
# the greystone hexagons as faint plates, the seams between them glowing round two spots in three tones (yellow,
# orange, dark red). Rejected: free-hand veins (too small, a repeating motif), a seamless crack net (too continuous),
# embers alone ("fits the game, not the look"). Columnar basalt (CB6 + TD): the side is the Kenney stone in the Basalt
# mean with two vertical joints (dark groove, light left bevel) and the two column faces either side of the middle
# joint lit and shaded (a hexagonal prism on its edge); the top one flat hexagon per block, a light rim, the corners in
# the joint tone. Scoria (SC4): the Kenney stone in red-brown with ten big dark pores. Its
# muted red (M2) and the dark scoria of the cinder cones' flanks (E1) share one pore layout (DEC-990, DEC-991).
def two_tone(name, field_sum, field_col, shape_col, k=1.0):
    """A Kenney tile with its field (colour sum field_sum) in one colour and its shapes in another, each keeping its
    own relative tones pushed k times."""
    n = 128; p = load(name).convert('RGB').load()
    fm = [[abs(sum(p[x, y]) - field_sum) <= 4 for x in range(n)] for y in range(n)]
    fv = [sum(p[x, y]) for y in range(n) for x in range(n) if fm[y][x]]; fmean = sum(fv) / len(fv)
    sv = [sum(p[x, y]) for y in range(n) for x in range(n) if not fm[y][x]]; smean = sum(sv) / max(1, len(sv))
    o = Image.new('RGBA', (n, n)); po = o.load()
    for y in range(n):
        for x in range(n):
            f = fm[y][x]; rel = 1 + (sum(p[x, y]) / (fmean if f else smean) - 1) * k
            po[x, y] = tuple(max(0, min(255, round(c * rel))) for c in (field_col if f else shape_col)) + (255,)
    return o


def greystone_plates(grow):
    """Mask of the greystone hexagons grown by `grow` px (worked on a 3x3 tiling, so it stays seamless)."""
    n = 128; p = load('greystone').convert('RGB').load(); m = Image.new('L', (n, n), 0); mp = m.load()
    for y in range(n):
        for x in range(n):
            if abs(sum(p[x, y]) - 353) > 4: mp[x, y] = 255
    big = Image.new('L', (3 * n, 3 * n))
    for a in range(3):
        for b in range(3): big.paste(m, (a * n, b * n))
    return big.filter(ImageFilter.MaxFilter(2 * grow + 1)).crop((n, n, 2 * n, 2 * n))


_mg_plates = per_hexagon(Image.new('RGBA', (128, 128), (104, 34, 18, 255)), _hexes, _hn, .78, 1.22, 9)
tiles['magma'] = Image.composite(_mg_plates, two_tone('greystone', 353, (244, 124, 30), (104, 34, 18), 1.6), greystone_plates(2))

GLOW = [(255, 214, 120, 255), (246, 122, 30, 255), (150, 44, 16, 255)]  # core, orange, rim
_bg = _scaled(tiles['basalt'], (15, 13, 11))  # warm: a self-lit cool grey shows as blue-black squares by lava light


def hot_seams(spots, r):
    """The near-black basalt with the greystone hexagons as faint plates; the seams between them (the field, the plates
    grown 1 px) glow by the distance d to the nearest spot: yellow d < .28 r, orange < .62 r, dark red < r, else dark."""
    plates = greystone_plates(1).load(); o = per_hexagon(_bg, _hexes, _hn, .85, 1.25, 3); po = o.load()
    dark = tone(_bg, .45)
    for y in range(128):
        for x in range(128):
            if plates[x, y]: continue
            d = min(math.hypot(x - a, y - b) for a, b in spots)
            po[x, y] = GLOW[0] if d < r * .28 else GLOW[1] if d < r * .62 else GLOW[2] if d < r else dark
    return o


tiles['basalt_glowing'] = hot_seams([(40, 44), (92, 90)], 36)

_bm = tone(tiles['basalt'], 1.0)[:3]
_cs = _scaled(spread_tones(recolour(load('stone'), ALL, 220, sat_abs=.14, val=1.0), 2.0), _bm)


def column_side(base, joint_x=(0, 62), faces=((3, 62, 1.20), (65, 128, .82)), dark=.45, lit=1.40, w=3):
    """Two column faces (x range times f), then vertical joints: w px times dark, the column left of each lit."""
    o = base.copy(); po = o.load()
    for x0, x1, f in faces:
        for y in range(128):
            for x in range(x0, x1):
                *c, a = po[x, y]; po[x, y] = tuple(min(255, round(v * f)) for v in c) + (a,)
    for x0 in joint_x:
        for y in range(128):
            for x in range(x0, x0 + w):
                *c, a = po[x % 128, y]; po[x % 128, y] = tuple(round(v * dark) for v in c) + (a,)
            *c, a = po[(x0 - 1) % 128, y]; po[(x0 - 1) % 128, y] = tuple(min(255, round(v * lit)) for v in c) + (a,)
    return o


def column_top(col, r=60, field=.52, rim=1.32):
    """One flat-topped hexagon (radius r, squashed to .92 high) filling the block, a light top rim (3 px), the
    corners in the joint tone; inside it the Kenney stone squares at 1.6 times their tones in its colour."""
    o = Image.new('RGBA', (128, 128), tuple(round(c * field) for c in col) + (255,))
    pts = [(64 + r * math.cos(math.radians(a)), 64 + r * .92 * math.sin(math.radians(a))) for a in range(0, 360, 60)]
    o = flat_shapes(o, [([pts], tuple(col) + (255,))], light=(rim, 3))
    st = _scaled(spread_tones(recolour(load('stone'), ALL, 220, sat_abs=.14, val=1.0), 1.6), col)
    m = Image.new('L', (128, 128), 0); ImageDraw.Draw(m).polygon([(x, y + 3) for x, y in pts], fill=255)
    return Image.composite(st, o, m.filter(ImageFilter.MinFilter(9)))


tiles['basalt_columnar'] = column_side(_cs)
tiles['basalt_columnar_top'] = column_top(tuple(round(c * 1.12) for c in _bm))
# One pore per column and per row of a 10x10 grid (jittered): no seed of spread() kept large slopes free of dotted lines.
SCORIA_PORES = [(8, 35), (20, 60), (31, 84), (44, 21), (59, 123), (70, 96), (82, 5), (94, 47), (107, 111), (123, 69)]


def scoria(col, sat):
    """Porous slag: the Kenney stone in one red-brown hue at mean colour col, ten big dark pores."""
    b = _scaled(recolour(load('stone'), ALL, 10, sat_abs=sat, val=1.0), col)
    return speckle(b, 41, 10, [tone(b, .48), tone(b, .58)], 4.5, 7.0, (6, 8), True, SCORIA_PORES)


tiles['scoria'] = scoria((87, 47, 42), .38)
tiles['scoria_dark'] = scoria((57, 50, 48), .16)


def gypsum_crystal(h, s, v, streak, glint, shade):
    """The Kenney ice's diagonal faces and squares, streak times their contrast, on the milky tone (h, s, v), the glass's
    glints on them; shade: the (h, s) the darker faces lean towards, so the tile is not one grey ramp."""
    import numpy as np
    lum = np.asarray(load('ice').convert('RGB')).astype(float).mean(2); rel = (lum / lum.mean() - 1) * streak
    k = np.clip(-rel / -rel.min(), 0, 1)[..., None]
    col = np.array(hsv(h, s, v)[:3], float)[None, None] * (1 - k) + np.array(hsv(*shade, v)[:3], float)[None, None] * k
    out = col * (1 + rel)[..., None]
    g = np.asarray(load('glass').convert('RGBA')).astype(float)[..., 3]
    out += (255 - out) * (np.where(g < 255, g / 255, 0.0)[..., None] * glint)
    return Image.fromarray(out.clip(0, 255).round().astype(np.uint8)).convert('RGBA')


def crystal_cluster(boxes, lit, dark, foot, end):
    """The crystals of a box layout, each one a lit and a dark half, the lowest 12 px half way to foot, the top texel row
    (which is also the end face) in end. Copies (boxes that show another one's rectangle) are not drawn."""
    im = Image.new('RGBA', (128, 128), (0, 0, 0, 0)); p = im.load(); seen = set()
    for b in boxes:
        if b.tx in seen: continue
        seen.add(b.tx); x0, y0, x1, y1 = map(round, box_shapes.rect(b))
        for y in range(y0, y1):
            for x in range(x0, x1):
                c = lit if (x - x0) / (x1 - x0) < .5 else dark
                if y >= 116: c = tuple(round((q + r) / 2) for q, r in zip(c, foot))
                p[x, y] = end if y < y0 + 8 else c
    return im


tiles['gypsum_crystal'] = gypsum_crystal(43, .14, .985, .65, .7, (40, .165))
tiles['gypsum_crystal_cluster'] = crystal_cluster(box_shapes.LAYOUTS['GypsumCrystalCluster'], hsv(42, .135, .97), hsv(37, .20, .88),
                                                  hsv(36, .22, .84), hsv(44, .095, 1.0))


def pointed_cluster(points, lit, dark, tip_lit, tip_dark, foot):
    """The front view of a layout of box_shapes.Point, copies not drawn: every shaft half lit, half dark, its lowest 12 px
    half way to foot, and the point on it half tip_lit, half tip_dark. The point's outline is cut out: its slopes show it.
    Everything reaches 1 px past its outline inside the crystal's own columns, or its faces show slits where they meet."""
    im = Image.new('RGBA', (128, 128), (0, 0, 0, 0)); p = im.load()
    for b in points:
        if b.ty: continue
        x0, w, eave, top = b.tx * 8, b.w * 8, 128 - b.shaft * 8, 128 - b.h * 8; own = {}
        for y in range(math.floor(top), 128):
            for x in range(math.floor(x0), math.ceil(x0 + w)):
                m = min(1, max(0, (x + .5 - x0) / w))
                if y + .5 < eave:
                    if abs(m - .5) > .5 * (y + 1 - top) / (eave - top): continue
                    c = tip_lit if m < .5 else tip_dark
                else:
                    c = lit if m < .5 else dark
                    if y >= 116: c = tuple(round((q + r) / 2) for q, r in zip(c, foot))
                own[x, y] = c[:3] + (255,)
        for y in range(max(0, math.floor(top) - 1), 128):
            for x in range(math.floor(x0), math.ceil(x0 + w)):
                near = [q for q in ((x, y), (x - 1, y), (x + 1, y), (x, y + 1)) if q in own]
                if near: p[x, y] = own[near[0]]
    return im


# The clusters of the geode crystals: the block's hue, wider steps than its tile has, so a cluster stands off its own block.
for _n, _c in {'amethyst': [(272, .50, .90), (277, .60, .62), (270, .30, 1.), (273, .46, .84), (278, .64, .44)],
               'quartz': [(212, .04, 1.), (216, .11, .80), (205, .02, 1.), (214, .07, .92), (218, .15, .63)],
               'citrine': [(45, .62, 1.), (37, .80, .84), (49, .40, 1.), (43, .68, .96), (34, .84, .58)],
               'celestine': [(196, .36, 1.), (203, .54, .82), (191, .20, 1.), (198, .42, .95), (206, .58, .58)]}.items():
    tiles[f'crystal_{_n}_cluster'] = pointed_cluster(box_shapes.LAYOUTS[f'{_n.capitalize()}Cluster'], *(hsv(*c) for c in _c))


# --- Limestone ores (voxel session 2026-12-25, DEC-1086…1088) ------------------------------------------------------
# The eleven ores for karst caves: the ore shapes on the unchanged Limestone tile, so the block vanishes in a limestone
# wall except for its ore. Shapes and colours of the stone versions; silver (S1, its pale tone was as bright as the
# limestone: a near-white band over a steel side) and iron (I1, a deeper rust brown) get their own.
def ore_on_clean(ore, base, new_base, face=None):
    """ore_on() for a ground far from the ore tile's own rock: the soft edge pixels of the shapes are a mix of ore and old
    rock, which would leave a rim of the old rock's colour. Each is split into its share of the nearest flat ore colour
    and mixed again with the new ground."""
    o = load(ore); b = load(base); po, pb = o.load(), b.load(); w, h = o.size
    faces, shade = {}, {}
    for y in range(h):
        for x in range(w):
            co, cb = po[x, y][:3], pb[x, y][:3]
            if sum(abs(p - q) for p, q in zip(co, cb)) <= 10: continue
            ho, so, vo = colorsys.rgb_to_hsv(*[c / 255 for c in co]); hb, sb, vb = colorsys.rgb_to_hsv(*[c / 255 for c in cb])
            if min(abs(ho - hb), 1 - abs(ho - hb)) * 360 < 15 and abs(so - sb) < .07 and vo <= vb + .01: shade[x, y] = vo / max(vb, 1e-3)
            else: faces[x, y] = co
    side = lambda x, y: {shade[q] for q in ((x, y + 1), (x + 1, y), (x - 1, y)) if q in shade}
    for x, y in [(x, y) for x, y in faces if (x, y + 1) not in faces and (x, y + 1) not in shade and side(x, y + 1)]:
        faces[x, y + 1] = po[x, y + 1][:3]  # an edge pixel whose mix of ore and shade happens to match the rock
    flat = {c for c, n in Counter(faces.values()).items() if n >= 40}
    def between(c, p, q):  # c is a mix of the ore's own two tones
        v = [i - j for i, j in zip(p, q)]; k = sum(i * (j - l) for i, j, l in zip(v, c, q)) / sum(i * i for i in v)
        return 0 < k < 1 and sum((l + k * i - j) ** 2 for i, j, l in zip(v, c, q)) < 12
    n = new_base.convert('RGBA').copy(); pn = n.load()
    for (x, y), f in shade.items(): pn[x, y] = tuple(min(255, round(c * f)) for c in pn[x, y][:3]) + (255,)
    pure = Image.new('RGBA', o.size, (0, 0, 0, 0)); pp = pure.load(); share = {}
    for (x, y), c in faces.items():
        near = [(x + i, y + j) for i in range(-2, 3) for j in range(-2, 3)]
        best = (1e9, c, 1.0, 1.0)
        by = {faces[q] for q in near if q in faces and faces[q] in flat}
        for p in {c} if c in flat or any(between(c, p, q) for p in by for q in by if p != q) else by:
            for f in side(x, y) or {1.0}:  # the ground beside the edge, lit or in the shape's shade
                g = [i * f for i in pb[x, y][:3]]; v = [i - j for i, j in zip(p, g)]
                k = max(0, min(1, sum(i * (j - l) for i, j, l in zip(v, c, g)) / (sum(i * i for i in v) or 1)))
                e = sum((l + k * i - j) ** 2 for i, j, l in zip(v, c, g))
                if e < best[0]: best = (e, p, k, f)
        pp[x, y] = best[1] + (255,); share[x, y] = best[2:]
    if face: pure = face(pure)
    pp = pure.load()
    for (x, y), (k, f) in share.items(): pn[x, y] = tuple(round(k * i + (1 - k) * f * j) for i, j in zip(pp[x, y][:3], pn[x, y][:3])) + (255,)
    return n


def two_tones(light, dark):
    """The ore's flat tones in new colours: the lighter band `light`, the lower side `dark`, tones between them mixed."""
    def f(im):
        q = im.copy(); p = q.load(); L = [sum(c[:3]) for c in im.get_flattened_data() if c[3]]; lo, hi = min(L), max(L)
        for y in range(q.height):
            for x in range(q.width):
                if p[x, y][3]:
                    k = (sum(p[x, y][:3]) - lo) / max(1, hi - lo)
                    p[x, y] = tuple(round(k * i + (1 - k) * j) for i, j in zip(light, dark)) + (255,)
        return q
    return f


LIMESTONE_FACE = {'silver': two_tones((226, 236, 242), (134, 154, 170)), 'iron': two_tones((190, 122, 70), (162, 98, 54))}
for n, (ore, base, face) in ORES.items():
    tiles[f'limestone_{n}'] = ore_on_clean(ore, base, tiles['limestone'], LIMESTONE_FACE.get(n, face))


# --- Bodies of the mushrooms, the bracket fungus (DEC-1098…1101), the standing corals (DEC-1102…1104) and the
# pointed rock columns (DEC-1115…1117)
# One tile per voxel with every face of its model (Docs/Tools/solid_shapes.py); the flat sprites stay as inventory icons.
import solid_shapes
tiles.update(solid_shapes.draw())


# --- Loose stones (voxel session 2026-12-25, DEC-1095…1097) --------------------------------------------------------
# std:Rock and std:RockMossy as 3D stones (T1): the sprites' greys and greens, one tile with every side and top of the
# model (box_shapes.STONES). The sprites rock and rock_moss stay as inventory icons.
MOSS_EDGE = [(0, .63), (.22, .8), (.45, .52), (.72, .76), (1, .63)]  # along a side: (place, how far down the bevel)


def loose_stones(stones, mossy):
    """Flat-coloured sides with one broken-off corner each, lighter bevels and tops. Moss hangs from the top over the bevel;
    the smallest stone stays bare. The model's own edges bound every side, so the paint runs on past them and grey (moss
    round the mossy tops) fills the rest: nothing is cut out and no smaller mip mixes in something clear. Only the
    unused upper right corner is clear, which keeps the tile in the cut-out layer's format."""
    F = flora_shapes; mix = lambda a, b, k: tuple(round(i + (j - i) * k) for i, j in zip(a[:3], b[:3])) + (255,)
    s = []; poly = lambda pts, c: s.append(('poly', [(u * 8, 128 - v * 8) for u, v in pts], c)); rim = .2
    box = lambda u0, v0, u1, v1, c: poly([(u0, v0), (u1, v0), (u1, v1), (u0, v1)], c)
    box(0, 0, 16, 14, F.ROCK); box(0, 14, 12, 16, F.ROCK)
    if mossy: box(0, 10.25, 7.35, 16, F.MOSS_L)
    lit, dark = (F.ROCK, mix(F.MOSS, F.MOSS_L, .35)), (F.ROCK_D, mix(F.MOSS, (40, 138, 76), .5))  # stone and moss of a side
    for n, b in enumerate(stones):
        lv = b.levels; moss = mossy and len(lv) > 2; edge = MOSS_EDGE if n % 2 == 0 else [(1 - p, d) for p, d in MOSS_EDGE[::-1]]
        for (u0, v0), i, lo, wide, (base, green), broken in ((b.a, 1, b.x0, b.x1 - b.x0, lit, F.ROCK_D), (b.b, 3, b.z0, b.z1 - b.z0, dark, (92, 100, 108))):
            for k, (l, h) in enumerate(zip(lv, lv[1:])):
                def at(p, t):  # p along the side (0 and 1: its edges), t up the band
                    x = (l[i] + (l[i + 1] - l[i]) * p) * (1 - t) + (h[i] + (h[i + 1] - h[i]) * p) * t
                    return u0 + x - lo, v0 + l[0] - lv[0][0] + (h[0] - l[0]) * t
                past = lambda p, t: (u0 - rim if p == 0 else u0 + wide + rim, at(p, t)[1])  # past that edge, at the same height
                over = [(u, v + rim) for u, v in (past(0, 1), past(1, 1))] if h is lv[-1] else [past(0, 1), past(1, 1)]
                under = [(u, v - rim) for u, v in (past(1, 0), past(0, 0))] if k == 0 else [past(1, 0), past(0, 0)]
                poly(over + under, base if k == 0 else mix(base, F.ROCK_L, .4))
                if k == 0:
                    e, m, up = (1, .45, .85) if (n + (i == 3)) % 2 == 0 else (0, .5, .8)
                    poly([past(e, 0), at(m, 0), at(e, up), past(e, up)], mix(base, broken, .5))
                elif moss: poly(over[::-1] + [past(0, 1 - edge[0][1])] + [at(p, 1 - d) for p, d in edge] + [past(1, 1 - edge[-1][1])], green)
        t = lv[-1]; w, h = t[2] - t[1], t[4] - t[3]; q = lambda p, r: (b.t[0] - rim + (w + 2 * rim) * p, b.t[1] - rim + (h + 2 * rim) * r)
        light, dim = (F.MOSS_L, mix(F.MOSS_L, F.MOSS, .4)) if moss else (F.ROCK_L, mix(F.ROCK_L, F.ROCK, .4))
        poly([q(0, 0), q(1, 0), q(1, 1), q(0, 1)], light); poly([q(.5, 0), q(1, 0), q(1, 1), q(.75, 1)], dim)
    im = F.sprite(s); im.putalpha(im.getchannel('A').point(lambda a: 255 if a >= 128 else 0)); return im


for _n, _m in (('rock_stones', False), ('rock_moss_stones', True)): tiles[_n] = loose_stones(box_shapes.STONES['LooseStones'], _m)


# Soils (DEC-1253…1255): the dirt in three more colours, one fixed colour each and never tinted, so they can be built
# with side by side: wet humus (dark), iron-rich (red), bleached (grey). Every pixel is the colour times its brightness
# against the dirt's mean, so the dirt's shapes stay and all four read as one family. The grass sides are the earth of
# the grass side tint tile in the same colour; they share its mask, dirt_grass_tint_overlay. Rejected: a dark grey
# without brown (purple, melts into mud), an orange red (today's dirt), a darker red (laterite), a stronger red (red
# sandstone), a tan grey (loess).
SOILS = {'dark': ((100.524, 80.827, 67.397), 1.0), 'red': ((148.099, 85.488, 55.351), 1.0),
         'grey': ((168.432, 149.524, 127.865), .9)}


def soil(im, col, k, keep=None):
    """The dirt's shapes in the colour col (k: contrast); the pixels visible in keep stay as they are."""
    lum = lambda c: .299 * c[0] + .587 * c[1] + .114 * c[2]
    px = list(load('dirt').convert('RGB').get_flattened_data()); mean = sum(map(lum, px)) / len(px)
    o = im.convert('RGB'); po = o.load(); pk = keep.load() if keep else None
    for y in range(o.height):
        for x in range(o.width):
            if pk and pk[x, y][3]: continue
            f = 1 + (lum(po[x, y]) / mean - 1) * k; po[x, y] = tuple(max(0, min(255, round(c * f))) for c in col)
    return o


_grass_side, _grass_band = make_tint_tiles.grey(load('dirt_grass'), make_tint_tiles.GREEN)
for n, (col, k) in SOILS.items():
    tiles[f'dirt_{n}'] = soil(load('dirt'), col, k).convert('RGBA')
    side = soil(_grass_side, col, k, _grass_band)
    tiles[f'dirt_{n}_grass_tint'], _ = make_tint_tiles.soft_edge(side.convert('RGBA'), _grass_band)
# Leaf litter on the red soil: the same side again, because a texture carries one tint word (as dirt_litter_tint above).
tiles['dirt_red_litter_tint'] = tiles['dirt_red_grass_tint'].copy()
# The needle litter lies only on the grey soil: its fringe stays, the earth under it is grey.
tiles['dirt_grey_litter'] = soil(tiles['dirt_litter'], *SOILS['grey'], _grass_band).convert('RGBA')
# Moss on the red soil: the first picture of dirt_moss again, with its fringe, on red earth.
tiles['dirt_red_moss'] = soil(recolour(load('dirt_grass'), GREEN, 74, .66, .66), *SOILS['red'], _grass_band).convert('RGBA')
# Planks of the nine woods, in the colour of each log's rings: four boards that lie close together, a dark seam under each,
# one pale joint and one long flat shape per board, as crooked as Kenney's. What made the boards look like bricks, and must
# not come back: joints as strong as the seams, gaps all round a board, rows shifted by half (Kenney's wood_red, recoloured,
# was built and turned down for it).
PLANKS = {'oak': (187, 130, 66), 'birch': (232, 221, 192), 'spruce': (112, 74, 46), 'pine': (229, 194, 124),
          'acacia': (206, 104, 66), 'cherry': (222, 152, 152), 'jungle': (154, 84, 62), 'palm': (190, 158, 122),
          'bog_oak': (69, 69, 74)}


def planks(col):
    """Four lying boards in the colour col."""
    n, s, seam = 128, 8, 5
    im = Image.new('F', (n * s, n * s)); d = ImageDraw.Draw(im)

    def shape(pts, f):
        for o in (-n, 0, n): d.polygon([((x + o) * s, y * s) for x, y in pts], fill=f)

    for r, tone_ in enumerate((1.0, .975, 1.015, .985)): d.rectangle((0, 32 * r * s, n * s, 32 * (r + 1) * s), fill=tone_)
    for r, x, y, w, h, f in ((0, -22, 8, 86, 9, 1.04), (1, 4, 10, 74, 8, .96), (2, 46, 7, 92, 9, 1.04), (3, 40, 10, 82, 8, .96)):
        y += 32 * r; lean = 1.2 if r % 2 else -1.2
        shape([(x, y), (x + w, y + lean), (x + w - 1, y + h + lean), (x + .8, y + h)], f)
    shape([(92, 32), (96, 32), (95.4, 64), (92.6, 64)], .92)
    for r, mid in enumerate((58, 76, 46, 88)):  # the seam, a little higher at mid; level at the tile's edges
        y = 32 * (r + 1); shape([(0, y - seam), (mid, y - seam - 1.8), (n, y - seam), (n, y), (0, y)], .825)
    px = list(im.resize((n, n), Image.BOX).get_flattened_data()); mean = sum(px) / len(px)
    o = Image.new('RGB', (n, n)); o.putdata([tuple(max(0, min(255, round(c * f / mean))) for c in col) for f in px])
    return o.convert('RGBA')


for n, col in PLANKS.items(): tiles[f'planks_{n}'] = planks(col)
# Coarse dirt in the soils: the pebbles of coarse_dirt in tones for each soil, a little lighter than the dark and the red
# one (much lighter ones stand in columns on a large area), darker than the grey one (light ones melt into it).
for n, pebbles in {'dark': [(122, 108, 96, 255), (84, 68, 57, 255), (134, 120, 106, 255)],
                   'red': [(140, 120, 108, 255), (116, 94, 82, 255), (150, 130, 116, 255)],
                   'grey': [(132, 120, 110, 255), (114, 103, 95, 255), (144, 132, 121, 255)]}.items():
    tiles[f'dirt_coarse_{n}'] = inner_shapes(recolour(tiles[f'dirt_{n}'], ALL, None, .97, .96), 31, 5, 11, 15, pebbles, (4, 4), (1.0, 1.0))
# Moss grows on wet ground, where the soil is dark: its sides show the dark soil.
tiles['dirt_moss'] = soil(tiles['dirt_moss'], *SOILS['dark'], _grass_band).convert('RGBA')

for name, im in tiles.items():
    im.save(os.path.join(OUT, name + '.png'))

# --- Contact sheet: new tiles on the dark ground the cutouts are seen against ----------------------------------
names = list(tiles); cols = 9; cell = 136; lab = 14
rows = (len(names) + cols - 1) // cols
sheet = Image.new('RGB', (cols * cell, rows * (cell + lab)), (40, 40, 48)); d = ImageDraw.Draw(sheet)
for i, n in enumerate(names):
    im = tiles[n]; x = (i % cols) * cell + 4; y = (i // cols) * (cell + lab) + 2
    sheet.paste(im, (x, y + (128 - im.height)), im)
    d.text((x, y + 129), n[:22], fill=(225, 225, 225))
sheet.save(os.path.join(OUT, '_sheet.png'))
print(len(tiles), 'tiles ->', OUT)
