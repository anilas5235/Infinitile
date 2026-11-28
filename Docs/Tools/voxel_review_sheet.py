"""Review sheets for new voxel tiles (voxel session, 2026-11-28). Every new tile is shown as a patch inside its host
block, at 1x (128 px per block, a block about 8 blocks away on a 1080p screen) and at play distance (32 px ~ 30
blocks, 16 px ~ 60 blocks, box-filtered like the mipmaps), in day light and in cave light (x0.45, a torch a few
blocks away). Needs Pillow.
Usage: python Docs/Tools/voxel_review_sheet.py <project root> <out dir> [<extra tile dir>]
Tiles are looked up in <extra tile dir> (candidates from make_tiles.py), then KenneyDerived, then the Kenney pack.
Writes one PNG per section to <out dir>; edit SECTIONS for a new voxel batch."""
import sys, os, random
from PIL import Image, ImageDraw, ImageFont

ROOT, OUT = sys.argv[1], sys.argv[2]
EXTRA = sys.argv[3] if len(sys.argv) > 3 else None
DIRS = [d for d in (EXTRA, os.path.join(ROOT, 'Assets/Engine/Resources/Artwork/KenneyDerived'),
                    os.path.join(ROOT, 'Assets/Engine/Resources/Artwork/kenney_voxel-pack/PNG/Tiles'),
                    os.path.join(ROOT, 'Assets/Engine/Resources/Artwork/Placeholder')) if d]
os.makedirs(OUT, exist_ok=True)
BG = (34, 34, 40); FG = (230, 230, 230); DIM = (150, 150, 160)
try:
    FONT = ImageFont.truetype('arial.ttf', 15); SMALL = ImageFont.truetype('arial.ttf', 12)
except OSError:
    FONT = SMALL = ImageFont.load_default()
_cache = {}


def tile(name):
    if name not in _cache:
        for d in DIRS:
            p = os.path.join(d, name + '.png')
            if os.path.exists(p):
                _cache[name] = Image.open(p).convert('RGBA'); break
        else:
            raise FileNotFoundError(name)
    return _cache[name]


def at(name, px, light=1.0):
    """The tile at px per block (box filter = what the mipmaps show), times light."""
    im = tile(name)
    if px != im.width: im = im.resize((px, px), Image.BOX)
    if light != 1.0: im = im.point(lambda v: int(v * light)); im.putalpha(255)
    return im


def wall(grid, px, light=1.0):
    """grid: rows of tile names (None = empty); one block per cell, px per block."""
    h, w = len(grid), max(len(r) for r in grid)
    im = Image.new('RGBA', (w * px, h * px), BG + (255,))
    for y, row in enumerate(grid):
        for x, n in enumerate(row):
            if n: im.paste(at(n, px, light), (x * px, y * px))
    return im


def patch(host, new, w=6, h=4, spots=((1, 1), (2, 1), (4, 2))):
    """A host wall with the new block at a few spots (an ore blob or a deposit edge)."""
    g = [[host] * w for _ in range(h)]
    for x, y in spots: g[y][x] = new
    return g


class Sheet:
    def __init__(self, title, width):
        self.parts = []; self.title = title; self.width = width

    def row(self, label, images, note=''):
        self.parts.append((label, images, note))

    def save(self, name):
        pad = 10; lab_w = 190
        heights = [max(im.height for im in ims) + 2 * pad for _, ims, _ in self.parts]
        H = 40 + sum(heights)
        sheet = Image.new('RGB', (self.width, H), BG); d = ImageDraw.Draw(sheet)
        d.text((pad, 10), self.title, fill=FG, font=FONT)
        y = 40
        for (label, ims, note), hh in zip(self.parts, heights):
            d.text((pad, y + pad), label, fill=FG, font=FONT)
            if note:
                for i, line in enumerate(note.split('\n')):
                    d.text((pad, y + pad + 20 + 15 * i), line, fill=DIM, font=SMALL)
            x = lab_w
            for im in ims:
                sheet.paste(im, (x, y + pad), im); x += im.width + pad
            y += hh
        sheet.save(os.path.join(OUT, name))
        print(name, sheet.size)


def tiled(name, n=3, px=64):
    return wall([[name] * n for _ in range(n)], px)


# --- Sections for the V6a batch -------------------------------------------------------------------------------------
ORES = ['coal', 'iron', 'copper', 'gold', 'silver', 'diamond', 'ruby', 'emerald', 'tin', 'lapis', 'sapphire']
STONE_ORE = {'coal': 'stone_coal', 'iron': 'stone_browniron', 'copper': 'stone_iron', 'gold': 'stone_gold',
             'silver': 'stone_silver', 'diamond': 'stone_diamond'}
stone_ore = lambda o: STONE_ORE.get(o, f'stone_{o}')


def ore_sheet():
    s = Sheet('Ores: stone variant in stone | deep variant in deep slate. 1x, then a wall at 32 px (~30 blocks), '
              '16 px (~60 blocks), and 32 px in cave light (x0.45)', 1900)
    for o in ORES:
        a, b = stone_ore(o), f'deepslate_{o}'
        g = [r1 + r2 for r1, r2 in zip(patch('stone', a, 5, 3, ((1, 1), (2, 1), (3, 2))),
                                       patch('deepslate', b, 5, 3, ((1, 0), (1, 1), (3, 1))))]
        s.row(o, [at(a, 128), at(b, 128), wall(g, 32), wall(g, 16), wall(g, 32, .45)], f'{a}\n{b}')
    s.save('1_ores.png')


def ore_lineup():
    s = Sheet('All ores side by side: can you tell them apart? (rows: 48 px day, 24 px day, 24 px cave light)', 1900)
    for host, names in (('stone', [stone_ore(o) for o in ORES]), ('deep slate', [f'deepslate_{o}' for o in ORES])):
        for px, light, lab in ((48, 1, 'day 48'), (24, 1, 'day 24'), (24, .45, 'cave 24')):
            g = [[n for n in names for _ in (0,)]]
            spaced = [[c for n in names for c in (n, None)]]
            s.row(f'{host} {lab}', [wall(spaced, px, light)], ' '.join(o[:3] for o in ORES) if px == 48 else '')
    s.save('2_ore_lineup.png')


def rock_sheet():
    s = Sheet('Rocks: tile 1x | 3x3 at 64 px (repeats?) | patch in its host at 32 px | at 16 px | cave light', 1900)
    rows = [
        ('deepslate', 'stone', 'deep slate (DEC-281) under stone'),
        ('tuff', 'deepslate', 'tuff blob in deep slate (y < 64)'),
        ('tuff', 'stone', 'tuff next to stone (y 64..72)'),
        ('calcite', 'basalt', 'calcite shell in basalt shell'),
        ('basalt', 'deepslate', 'basalt shell in deep slate'),
        ('basalt', 'stone', 'basalt shell in stone'),
        ('rock_salt', 'stone', 'rock salt ore in stone (Desert, Badlands)'),
        ('rock_salt', 'sandstone', 'rock salt next to sandstone'),
        ('obsidian', 'lava', 'obsidian over lava'),
        ('obsidian', 'deepslate', 'obsidian in deep slate'),
    ]
    for new, host, note in rows:
        g = patch(host, new, 6, 4, ((1, 1), (2, 1), (2, 2), (4, 2)))
        s.row(new, [at(new, 128), tiled(new), wall(g, 32), wall(g, 16), wall(g, 32, .45)], note)
    s.save('3_rocks.png')


def rock_family():
    names = ['stone', 'granite', 'diorite', 'andesite', 'marble', 'tuff', 'calcite', 'basalt', 'deepslate', 'obsidian',
             'rock_salt', 'sandstone', 'greystone']
    s = Sheet('Rock family side by side (48 px, 24 px, 24 px cave light): ' + ', '.join(names), 1900)
    spaced = [[c for n in names for c in (n, None)]]
    for px, light in ((96, 1), (48, 1), (24, 1), (24, .45)):
        s.row(f'{px} px x{light}', [wall(spaced, px, light)])
    s.save('4_rock_family.png')


def geode_sheet():
    s = Sheet('Geodes: crystal lining, calcite, basalt in deep slate (cross-section). Tile 1x | 3x3 | cut at 32 px | '
              'at 16 px | cave light', 1900)
    for c in ('amethyst', 'quartz', 'citrine', 'celestine'):
        n = f'crystal_{c}'; R = 5
        g = []
        for y in range(-R - 1, R + 2):
            row = []
            for x in range(-R - 3, R + 4):
                d = (x * x + y * y) ** .5
                row.append(None if d < 2.2 else n if d < 3.2 else 'calcite' if d < 4.2 else 'basalt' if d < 5.2 else 'deepslate')
            g.append(row)
        s.row(c, [at(n, 128), tiled(n), wall(g, 32), wall(g, 16), wall(g, 32, .45)], n)
    s.save('5_geodes.png')


ore_sheet(); ore_lineup(); rock_sheet(); rock_family(); geode_sheet()
