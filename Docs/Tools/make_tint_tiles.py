"""Generator of the biome-tinted grass and plant tiles (DEC-122) in Assets/Engine/Resources/Artwork/KenneyDerived:
greyscale versions of Kenney Voxel Pack tiles (CC0) whose tinted pixels have a linear mean of exactly TINT_GREY_MEAN, so
the shader's biome colour (Biome.GrassColor / FoliageColor) is the mean colour the tinted part shows before light.
Side tiles keep their dirt or stone and get an overlay tile (Voxel.biomeTintMask): alpha 255 where the side is tinted,
its grey there, so the shader reads the alpha as the mask and a block icon draws the overlay tinted over the side.
Needs Pillow.
Usage: python Docs/Tools/make_tint_tiles.py <project root> <out dir> [--preview <palette.json>]
Writes the tiles to <out dir>; copy them into KenneyDerived. With --preview it also writes _palette.png: one row per
biome, today's tiles next to the grey tiles tinted with the palette's colours."""
import sys, os, colorsys, json
from PIL import Image, ImageChops, ImageDraw, ImageFilter

# Linear-light mean of the tinted pixels of every tint tile; VoxelShaderCommon.hlsl TINT_GREY_MEAN must match.
TINT_GREY_MEAN = 0.70

GREEN = lambda h, s, v: 90 <= h <= 175 and s > .25
ANY = lambda h, s, v: True


def lin(c):
    c /= 255
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def srgb(l):
    l = max(0.0, min(1.0, l))
    return round(255 * (12.92 * l if l <= 0.0031308 else 1.055 * l ** (1 / 2.4) - 0.055))


def luminance(r, g, b):
    return 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b)


def selected(im, mask):
    """The visible pixels of im the mask picks."""
    px = im.load(); sel = []
    for y in range(im.height):
        for x in range(im.width):
            r, g, b, a = px[x, y]
            if a == 0: continue
            h, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
            if mask(h * 360, s, v): sel.append((x, y))
    return sel


def scale(im, sel):
    """(k, mean) that bring the selected pixels' mean to TINT_GREY_MEAN: grey = k * luminance / mean * TINT_GREY_MEAN."""
    px = im.load()
    mean = sum(luminance(*px[x, y][:3]) for x, y in sel) / len(sel)
    # Light pixels clip at white, which pulls the mean under TINT_GREY_MEAN; scale the rest up until it holds again
    # (k stays 1 for a tile without clipping).
    ratio = [luminance(*px[x, y][:3]) / mean * TINT_GREY_MEAN for x, y in sel]
    clipped_mean = lambda k: sum(min(1.0, k * q) for q in ratio) / len(ratio)
    k = 1.0
    if clipped_mean(1.0) < TINT_GREY_MEAN - 1e-3:
        lo, hi = 1.0, 2.0
        for _ in range(40):
            k = (lo + hi) / 2
            lo, hi = (k, hi) if clipped_mean(k) < TINT_GREY_MEAN else (lo, k)
        k = hi
    return k, mean


def grey(im, mask, like=None):
    """The tile with every masked opaque pixel turned grey (relative luminance kept, mean scaled to TINT_GREY_MEAN)
    and its overlay: the grey pixels with alpha 255, every other pixel the mean grey with alpha 0. like: take the scale of
    this tile instead, so the parts of one plant join without a step."""
    px = im.load(); sel = selected(im, mask)
    k, mean = scale(im, sel) if like is None else scale(like, selected(like, mask))
    out = im.copy(); opx = out.load()
    g = srgb(TINT_GREY_MEAN)
    m = Image.new('RGBA', im.size, (g, g, g, 0)); mpx = m.load()
    for x, y in sel:
        r, g, b, a = px[x, y]
        v = srgb(k * luminance(r, g, b) / mean * TINT_GREY_MEAN)
        opx[x, y] = (v, v, v, a)
        mpx[x, y] = (v, v, v, 255)
    return out, m


def soft_edge(side, band):
    """The grass side and its mask with a soft edge: the mask reaches one pixel into the earth at 0.6 strength. Small mip levels
    average the grey grass edge with the earth but tint it only by the mask's share, which leaves a pale line under the grass. At
    full strength that pixel is a dark line close up. The earth under it is a little lighter for the same reason."""
    a = band.getchannel('A'); ring = ImageChops.subtract(a.filter(ImageFilter.MaxFilter(3)), a)
    side, mask = side.copy(), band.copy(); mask.putalpha(ImageChops.add(a, ring.point(lambda v: round(v * .6))))
    side.paste(side.point(lambda c: min(255, round(c * 1.15))), mask=ring)
    return side, mask


def tiles(root):
    k = os.path.join(root, 'Assets/Engine/Resources/Artwork/kenney_voxel-pack/PNG/Tiles')
    load = lambda n: Image.open(os.path.join(k, n + '.png')).convert('RGBA')
    t = {}
    t['grass_top_tint'], _ = grey(load('grass_top'), ANY)  # Grass tops
    t['dirt_grass_tint'], t['dirt_grass_tint_overlay'] = soft_edge(*grey(load('dirt_grass'), GREEN))  # Grass sides
    # The grass-like plants are drawn grey from geometric shapes (flora_shapes.py): GrassF (grass4), GrassFTall (grass3,
    # one voxel on the tall cross), GrassFSwamp (grass1), Fern (grass2), GrassFDry (grass_tan), Reeds, ReedsTall, ReedsTallTop.
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    # The parts of the tall reeds take the short reed's scale.
    import flora_shapes
    plants = flora_shapes.draw(); like = dict.fromkeys(('reeds_tall_tint', 'reeds_tall_top_tint', 'reeds_tall_straps_tint'), 'reeds_tint')
    for name, im in plants.items():
        if name.endswith('_tint'): t[name], _ = grey(im, ANY, plants[like[name]] if name in like else None)
    return t


def tint(im, mask, colour):
    """What the shader shows (before light): tinted pixels × colour / TINT_GREY_MEAN in linear light."""
    out = im.copy(); px = out.load(); mpx = mask.load() if mask else None
    cl = [lin(c) for c in colour]
    for y in range(out.height):
        for x in range(out.width):
            r, g, b, a = px[x, y]
            if a == 0 or (mpx and mpx[x, y][3] < 128): continue
            px[x, y] = tuple(srgb(lin(c) * cl[i] / TINT_GREY_MEAN) for i, c in enumerate((r, g, b))) + (a,)
    return out


def preview(root, t, palette, path):
    k = os.path.join(root, 'Assets/Engine/Resources/Artwork')
    load = lambda n: Image.open(os.path.join(k, n + '.png')).convert('RGBA')
    hexc = lambda s: tuple(int(s[i:i + 2], 16) for i in (1, 3, 5))
    cell, pad, label = 64, 6, 120
    rows = palette['biomes']
    cols = 4 + 1 + 5
    sheet = Image.new('RGBA', (label + cols * (cell + pad) + 60, 30 + len(rows) * (cell + pad)), (58, 62, 70, 255))
    d = ImageDraw.Draw(sheet)
    d.text((label, 8), 'today', fill=(230, 230, 230)); d.text((label + 5 * (cell + pad), 8), 'proposed (grass | plants)', fill=(230, 230, 230))
    for i, b in enumerate(rows):
        y = 30 + i * (cell + pad)
        d.text((6, y + 4), b['name'], fill=(240, 240, 240))
        d.text((6, y + 20), b['grass'], fill=(200, 200, 200)); d.text((6, y + 34), b['plants'], fill=(200, 200, 200))
        today = [load(n) if n else None for n in b['today']]
        g, p = hexc(b['grass']), hexc(b['plants'])
        new = [tint(t['grass_top_tint'], None, g),
               tint(t[b.get('side', 'dirt_grass') + '_tint'], t[b.get('side', 'dirt_grass') + '_tint_overlay'], g),
               tint(t[b['tuft'] + '_tint'], None, p), tint(t['grass3_tint'], None, p), tint(t['grass2_tint'], None, p)]
        for j, im in enumerate(today + [None] + new):
            if im is None: continue
            x = label + j * (cell + pad)
            sheet.alpha_composite(im.resize((cell, cell), Image.NEAREST), (x, y))
        d.rectangle([label + 4 * (cell + pad) + 8, y + 8, label + 4 * (cell + pad) + 28, y + 28], fill=g)
        d.rectangle([label + 4 * (cell + pad) + 8, y + 36, label + 4 * (cell + pad) + 28, y + 56], fill=p)
    sheet.save(path)


if __name__ == '__main__':
    root, out = sys.argv[1], sys.argv[2]
    os.makedirs(out, exist_ok=True)
    t = tiles(root)
    for name, im in t.items():
        # An opaque tile goes out as RGB, so the importer compresses it like the other solid tiles (DXT1)
        if im.getextrema()[3][0] == 255: im = im.convert('RGB')
        im.save(os.path.join(out, name + '.png'))
    if '--preview' in sys.argv:
        with open(sys.argv[sys.argv.index('--preview') + 1]) as f: palette = json.load(f)
        preview(root, t, palette, os.path.join(out, '_palette.png'))
