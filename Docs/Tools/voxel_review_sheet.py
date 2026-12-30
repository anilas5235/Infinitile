"""Review sheets for new voxel tiles (voxel session, 2026-11-28). Every new tile is shown as a patch inside its host
block, at 1x (128 px per block, a block about 8 blocks away on a 1080p screen) and at play distance (32 px ~ 30
blocks, 16 px ~ 60 blocks, box-filtered like the mipmaps), in day light and in cave light (x0.45, a torch a few
blocks away). Needs Pillow.
Usage: python Docs/Tools/voxel_review_sheet.py <project root> <out dir> [<extra tile dir>] [--batch v6a|v6g|v6g-g4|v6g-raw-ore|v6b|ocean|v6v|v6b-s4|moss-vines|obsidian|sinter|hot-spring|log-bleached|palm|karst|flowstone|v6c-mossy-ice|moss-block|volcanic|tube-worm|scoria-dark|gypsum-crystal|limestone-ore|tall-reeds|loose-stones]
                                         [--pick limestone=<tile>,gypsum=<tile>,...] [--options] [--order FL4,FL5,...]
Tiles are looked up in <extra tile dir> (candidates), then KenneyDerived, then the Kenney pack and the placeholders.
Writes one PNG per section to <out dir>; add a batch's sections below. --pick swaps a voxel's tile in the V6g sheets;
--options adds the candidate sheets (needs the candidate dir with the *_L1, *_G1, ... tiles)."""
import sys, os, random, math
from PIL import Image, ImageDraw, ImageFont

_args = sys.argv[1:]
_opt = lambda k, d=None: _args[_args.index(k) + 1] if k in _args else d
BATCH = _opt('--batch', 'v6a'); PICK_ARG = _opt('--pick', ''); OPTIONS = '--options' in _args
_pos = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or _args[i - 1] not in ('--batch', '--pick', '--order'))]
ROOT, OUT = _pos[0], _pos[1]
EXTRA = _pos[2] if len(_pos) > 2 else None
DIRS = [d for d in (EXTRA, os.path.join(ROOT, 'Assets/Engine/Resources/Artwork/KenneyDerived'),
                    os.path.join(ROOT, 'Assets/Engine/Resources/Artwork/kenney_voxel-pack/PNG/Tiles'),
                    os.path.join(ROOT, 'Docs/Art/kenney-voxel-pack/PNG/Tiles'),  # the tiles the game does not use
                    os.path.join(ROOT, 'Assets/Engine/Resources/Artwork/Placeholder')) if d]
os.makedirs(OUT, exist_ok=True)
BG = (34, 34, 40); FG = (230, 230, 230); DIM = (150, 150, 160)
try:
    FONT = ImageFont.truetype('arial.ttf', 15); SMALL = ImageFont.truetype('arial.ttf', 12)
except OSError:
    FONT = SMALL = ImageFont.load_default()
_cache = {}


def tile(name):
    if name not in _cache and '+' in name:  # 'host+flat': a flat plant lying on the host block's face
        host, over = name.split('+'); _cache[name] = Image.alpha_composite(tile(host), tile(over))
    if name not in _cache and '@' in name:  # 'tile@90': the tile turned by 90 degrees (a log lying on its side)
        base, deg = name.split('@'); _cache[name] = tile(base).rotate(int(deg))
    if name not in _cache and name.endswith('!'):  # 'tile!': the tile mirrored left to right (a sprite seen turned)
        _cache[name] = tile(name[:-1]).transpose(Image.Transpose.FLIP_LEFT_RIGHT)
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


# --- Sections for the V6g strata batch (voxel session, 2026-11-29) --------------------------------------------------
# The strata are seen as large walls in caves, canyons and cliffs (DEC-312), next to Stone, StoneGrey, Granite, Marble,
# DeepSlate, Tuff, the terracottas, SandStone and RockSalt. PICK maps each new voxel to its tile (the shipped names;
# --pick swaps them for candidates while the owner chooses). Owner picks: L1, G5 (round 2), T1, P1; fossils round 3; chalk CE
# (round 2, no flint) and kaolin KE (round 3), the two strata spec v1.18 left to this PR.
PICK = {'limestone': 'limestone', 'gypsum': 'gypsum', 'laterite': 'laterite', 'petrified': 'petrified_wood_side',
        'chalk': 'chalk', 'kaolin': 'kaolin'}
FOSSILS = {h: [f'fossil_{h}_{k}' for k in ks] for h, ks in (('limestone', ('ammonite', 'trilobite', 'brachiopod', 'belemnite')),
                                                           ('sandstone', ('fern', 'fish', 'bone', 'tooth')),
                                                           ('stone', ('coral', 'urchin', 'crinoid', 'snail')))}
PICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv))
NEIGHBOURS = ['stone', 'greystone', 'granite', 'marble', 'deepslate', 'tuff', 'terracotta_orange', 'terracotta_white',
              'terracotta_brown', 'sandstone', 'rock_salt', 'calcite']
GRASS = 'dirt_grass'  # the Kenney grass side (the game tints a grey copy per biome)


def band(host, new, w=5, h=6, top=2, thick=2):
    """A host wall with a flat layer of the new block `thick` high, `top` rows down."""
    return [[new if top <= y < top + thick else host for _ in range(w)] for y in range(h)]


def _hcat(ims, gap):
    w = sum(i.width for i in ims) + gap * (len(ims) - 1)
    out = Image.new('RGBA', (w, max(i.height for i in ims)), BG + (255,)); x = 0
    for i in ims: out.paste(i, (x, 0)); x += i.width + gap
    return out


def candidates_sheet():
    groups = [
        ('Limestone', ['limestone_L1', 'limestone_L2', 'limestone_L3'], ['calcite', 'diorite', 'marble', 'stone'],
         'L1 cream-grey | L2 buff | L3 grey\nmixed up with? calcite, diorite,\nmarble, stone (right)'),
        ('Gypsum', ['gypsum_G1', 'gypsum_G2', 'gypsum_G3'], ['rock_salt', 'terracotta_white', 'calcite'],
         'G1 white, glassy blades\nG2 pink-white | G3 grey + pores\nvs rock salt, white terracotta,\ncalcite'),
        ('Laterite', ['laterite_T1', 'laterite_T2', 'laterite_T3'], ['terracotta_brown', 'terracotta_orange', 'sandstone_red', 'redsand'],
         'T1 rust red | T2 maroon\nT3 rust + ochre mottles\ndark iron nodules on all\nvs terracottas, red sandstone, red sand'),
        ('FossilLimestone', ['fossil_L1_F1', 'fossil_L1_F2', 'fossil_L2_F1', 'fossil_L3_F2'], ['stone_gold', 'stone_coal'],
         'round 1, rejected (too small);\nnow 12 fossil voxels, see\nfossil_sheet'),
        ('PetrifiedWood', ['petrified_P1_side', 'petrified_P2_side', 'petrified_P3_side', 'petrified_P1_top', 'petrified_P2_top', 'petrified_P3_top'],
         ['trunk_side', 'trunk_acacia_side', 'trunk_spruce_side'],
         'side x3, then top (rings) x3\nP1 stone grey | P2 warm grey\nP3 dark; Kenney trunk tile\nvs oak, acacia, spruce logs'),
    ]
    s = Sheet('V6g strata candidates: each option at 1x | 3x3 at 48 px (repeats?) | right: the blocks it may be mixed '
              'up with, at 64 px', 2150)
    for name, opts, risks, note in groups:
        ims = [at(o, 128) for o in opts] + [tiled(o, 3, 48) for o in opts[:3]] + [wall([risks], 64)]
        s.row(name, ims, note)
    s.save('v6g_1_candidates.png')


def neighbour_sheet(options):
    """Every candidate as a 2-block layer in each neighbour rock, at 16 px (~60 blocks), day and cave light."""
    rows = options or [PICK[k] for k in ('limestone', 'gypsum', 'laterite', 'petrified', 'chalk', 'kaolin')] + [FOSSILS['limestone'][0]]
    s = Sheet('V6g strata as a 2-block layer in each neighbour, 16 px per block (~60 blocks away); left day, right cave '
              'light x0.45. Columns: ' + ', '.join(NEIGHBOURS), 2230)
    for new in rows:
        s.row(new, [_hcat([wall(band(h, new), 16) for h in NEIGHBOURS], 4),
                    _hcat([wall(band(h, new), 16, .45) for h in NEIGHBOURS], 4)])
    s.save('v6g_2_neighbours_all.png' if options else 'v6g_2_neighbours.png')


def strata_wall(layers, w=44, h=38, surface=4, tilt=.06, fold=0.0, fold_len=40, wave=.9, seed=1, sky=3,
                bottom='deepslate', bottom_y=34):
    """A mock cliff (G3 does not exist yet): the wall seen face on, `sky` rows of air above a gently curved land top,
    then the layers top down as (tile, thickness) from `surface` rows under it, tilted by `tilt` blocks per column,
    folded by `fold` blocks over `fold_len` columns, each boundary wavy by up to `wave`; deep slate below `bottom_y`.
    The cover above `surface` is filled by _fill_top."""
    rnd = random.Random(seed)
    ph = [rnd.uniform(0, math.tau) for _ in range(len(layers) + 2)]
    land = [sky + round(1.2 * math.sin(x / 9 + ph[0])) for x in range(w)]
    g = [[None] * w for _ in range(h)]
    for x in range(w):
        off = tilt * (x - w / 2) + fold * math.sin(math.tau * x / fold_len); depth = surface; bounds = []
        for i, (t, th) in enumerate(layers):
            bounds.append((depth + off + wave * math.sin(x / 7 + ph[i + 1]), t)); depth += th
        for y in range(land[x], h):
            if y >= bottom_y + round(math.sin(x / 5 + ph[-1])): g[y][x] = bottom; continue
            t = layers[0][0]
            for top, tt in bounds:
                if y - land[x] >= top: t = tt
            g[y][x] = t
    return g, land


def _fill_top(g, land, tops):
    """The soil or sand cover: tops = [(tile, rows)] from the surface down."""
    for x, y0 in enumerate(land):
        y = y0
        for t, n in tops:
            for _ in range(n):
                if y < len(g): g[y][x] = t
                y += 1


def _blobs(g, tile, host, count, length, seed):
    """`count` flat lenses `length` long of the tile (or of one tile of a list per lens) inside the host."""
    rnd = random.Random(seed); h, w = len(g), len(g[0])
    cells = [(x, y) for y in range(h) for x in range(w) if g[y][x] == host]
    for _ in range(count):
        if not cells: break
        x, y = rnd.choice(cells); t = rnd.choice(tile) if isinstance(tile, list) else tile
        for dx in range(length):
            if 0 <= x + dx < w and g[y][x + dx] == host: g[y][x + dx] = t


def stacks():
    L, Gy, La, P = (PICK[k] for k in ('limestone', 'gypsum', 'laterite', 'petrified'))
    F, FS, FT = FOSSILS['limestone'], FOSSILS['sandstone'], FOSSILS['stone']
    out = []
    # Badlands (Q4 a): a terracotta band stack 40-60 deep, then Stone; no skin; petrified logs as small finds (G4a).
    tc = ['terracotta_orange', 'terracotta_white', 'terracotta_yellow', 'terracotta_brown', 'terracotta_orange',
          'sandstone_red', 'terracotta_yellow', 'terracotta_white', 'terracotta_brown', 'terracotta_orange']
    g, land = strata_wall([(t, th) for t, th in zip(tc, (3, 2, 3, 2, 4, 2, 3, 1, 3, 3))] + [('stone', 30)], surface=1,
                          tilt=.10, seed=3)
    _fill_top(g, land, [('redsand', 1)]); _blobs(g, P, 'terracotta_orange', 4, 3, 5); _blobs(g, P, 'terracotta_yellow', 2, 2, 6)
    out.append(('Badlands', g, 'red sand, terracotta stack\n(Q4 a; 40-60 deep in game),\nthen Stone; PetrifiedWood\nlogs 2-3 long'))
    # Desert: a sandstone stack with gypsum seams and a rock-salt bed (G4a), then Stone.
    g, land = strata_wall([('sandstone', 7), (Gy, 2), ('sandstone', 5), ('rock_salt', 3), (Gy, 1), ('sandstone', 4),
                           (Gy, 2), ('stone', 30)], surface=3, tilt=.04, seed=7)
    _fill_top(g, land, [('sand', 3)]); _blobs(g, FS, 'sandstone', 4, 1, 8); _blobs(g, FT, 'stone', 2, 1, 9)
    out.append(('Desert', g, 'sand, sandstone stack with\nGypsum seams + a RockSalt\nbed, then Stone; fossils'))
    # Jungle: laterite 4-10 under the soil, a kaolin lens, then Stone with a limestone bed (old-sea province).
    g, land = strata_wall([(La, 7), ('stone', 6), (L, 8), ('stone', 30)], surface=3, tilt=.05, seed=11)
    _fill_top(g, land, [(GRASS, 1), ('dirt', 2)]); _blobs(g, PICK['kaolin'], La, 2, 5, 12); _blobs(g, F, L, 6, 1, 13)
    out.append(('Jungle (old sea)', g, 'soil, Laterite 4-10 with a\nkaolin lens (Kaolin),\nStone, Limestone bed with\nlimestone fossils'))
    # Savanna: a thin laterite crust, then Stone with granite lenses.
    g, land = strata_wall([(La, 3), ('stone', 40)], surface=2, tilt=.02, seed=17)
    _fill_top(g, land, [(GRASS, 1), ('dirt', 1)]); _blobs(g, 'granite', 'stone', 6, 4, 18)
    out.append(('Savanna', g, 'soil, thin Laterite crust,\nStone with granite lenses'))
    # Plains / Forest in the old-sea province: a limestone bed 6-15 thick at one datum depth with fossil specks.
    g, land = strata_wall([('stone', 6), (L, 11), ('stone', 4), ('tuff', 2), ('stone', 30)], surface=4, tilt=.03, seed=19)
    _fill_top(g, land, [(GRASS, 1), ('dirt', 3)]); _blobs(g, F, L, 6, 1, 20); _blobs(g, FT, 'stone', 3, 1, 21)
    out.append(('Plains (old sea)', g, 'soil, Stone, Limestone bed\nwith limestone fossils, Stone\n(stone fossils), tuff, slate'))
    # Mountain, folded stack (Q4 a): StoneGrey as thick layers between Stone; Limestone where the province is old sea.
    g, land = strata_wall([('greystone', 6), ('stone', 5), (L, 5), ('greystone', 7), ('stone', 4), ('greystone', 6),
                           ('marble', 2), ('stone', 30)], surface=1, tilt=.18, fold=4, fold_len=36, seed=23)
    _fill_top(g, land, [('snow', 1)])
    out.append(('Mountain (folded)', g, 'StoneGrey / Stone folded\n(Q4 a), a Limestone layer\n(old sea), marble'))
    # Ocean (spec v1.18): marine clay over chalk, then Stone; a limestone bed below in the old-sea province.
    g, land = strata_wall([('clay_grey', 5), (PICK['chalk'], 10), ('stone', 4), (L, 5), ('stone', 30)], surface=2, tilt=.03, seed=31)
    _fill_top(g, land, [('sand', 2)]); _blobs(g, F, L, 4, 1, 32)
    out.append(('Ocean (old sea)', g, 'sand floor, marine Clay over\nChalk, Stone, Limestone bed\nwith limestone fossils'))
    return out


def walls_sheet():
    s = Sheet('V6g mock strata walls per biome stack (G3 does not exist yet; a cliff or canyon face): 16 px (~60 blocks) '
              '| 8 px (~120 blocks) | 16 px cave light x0.45.   ' + ', '.join(f'{k}={v}' for k, v in PICK.items()), 1950)
    for name, g, note in stacks():
        s.row(name, [wall(g, 16), wall(g, 8), wall(g, 16, .45)], note)
    s.save('v6g_3_walls.png')


def strata_family():
    names = ['stone', 'greystone', PICK['limestone'], FOSSILS['limestone'][0], 'calcite', 'diorite', 'marble', PICK['gypsum'],
             'rock_salt', PICK['chalk'], PICK['kaolin'], 'terracotta_white', 'sandstone', PICK['laterite'], 'terracotta_brown', 'sandstone_red',
             PICK['petrified'], 'trunk_acacia_side', 'tuff', 'deepslate']
    s = Sheet('Rock family with the strata (52, 26, 13 px, 26 px cave light): ' + ', '.join(names), 2300)
    spaced = [[c for n in names for c in (n, None)]]
    for px, light in ((52, 1), (26, 1), (13, 1), (26, .45)):
        s.row(f'{px} px x{light}', [wall(spaced, px, light)])
    s.save('v6g_4_family.png')


def fossil_sheet():
    s = Sheet('Fossils: 4 voxels per host (2 big, 2 medium). 1x | a wall of the host with the four at 32 px (~30 blocks) '
              '| 16 px (~60 blocks) | 32 px cave light', 2300)
    for host, fs in FOSSILS.items():
        g = [[host] * 10 for _ in range(4)]
        for (x, y), f in zip(((1, 1), (4, 2), (7, 1), (2, 3), (8, 3), (5, 0)), fs + fs[:2]): g[y][x] = f
        s.row(host, [at(f, 128) for f in fs] + [wall(g, 32), wall(g, 16), wall(g, 32, .45)],
              ', '.join(f.split('_')[-1] for f in fs))
    s.save('v6g_5_fossils.png')


# --- Sections for the V6g G4 batch (voxel session, 2026-12-01) -----------------------------------------------------
# The "recent history" soils and a small find: Loess (2-20 blocks under the Plains/Forest soil), Till (under the
# Plains/Forest/Taiga soil) and BogOak (small log blobs in the Swamp peat). G4 does not exist yet, so the profiles are
# mock cliff faces. G4PICK maps each voxel to its tile(s); --pick loess=<tile>,till=<tile>,bogoak=<side tile>,
# bogoak_top=<top tile> swaps them for candidates.
G4PICK = {'loess': 'loess', 'till': 'till', 'bogoak': 'bog_oak_side', 'bogoak_top': 'bog_oak_top'}
G4PICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in G4PICK))
G4_RISKS = {'loess': ['sand', 'sandstone', 'terracotta_yellow', 'kaolin', 'dirt', 'limestone'],
            'till': ['gravel_dirt', 'gravel', 'clay_grey', 'cobblestone', 'coarse_dirt', 'mud', 'andesite'],
            'bogoak': ['peat', 'mud', 'trunk_side', 'trunk_spruce_side', 'petrified_wood_side', 'basalt']}
G4_HOSTS = {'loess': ['dirt', 'sand', 'sandstone', 'terracotta_yellow', 'kaolin', 'limestone', 'stone'],
            'till': ['dirt', 'gravel_dirt', 'gravel', 'clay_grey', 'cobblestone', 'stone'],
            'bogoak': ['peat', 'mud', 'clay_grey', 'dirt']}


def g4_candidates():
    groups = [
        ('Loess', ['loess_LO1', 'loess_LO2', 'loess_LO3'],
         'LO1 buff dirt (plain)\nLO2 + 5 pale lime nodules\nLO3 deeper ochre buff\nright: mixed up with?'),
        ('Till', ['till_TI1', 'till_TI2', 'till_TI3'],
         'TI1 grey-brown clay, round\nstones of mixed size\nTI2 angular, + pink erratic\nTI3 blue-grey clay'),
        ('BogOak', ['bogoak_BO1_side', 'bogoak_BO2_side', 'bogoak_BO3', 'bogoak_BO1_top', 'bogoak_BO2_top'],
         'side x3, then top (rings) x2\nBO1 blue-black log (axis)\nBO2 black-brown log (axis)\nBO3 = BO1 side, plain cube'),
    ]
    s = Sheet('V6g G4 voxel candidates: each option at 1x | 3x3 at 48 px (repeats?) | right: the blocks it may be '
              'mixed up with, at 64 px', 1800)
    for name, opts, note in groups:
        risks = G4_RISKS[name.lower()]
        s.row(name, [at(o, 128) for o in opts] + [tiled(o, 3, 48) for o in opts[:3]] + [wall([risks], 64)],
              note + '\n' + _lines(risks))
    s.save('g4_1_candidates.png')


def _lines(names, k=3):
    """Names k per line, so a note fits the label column."""
    return '\n'.join(', '.join(names[i:i + k]) for i in range(0, len(names), k))


def _log(g, side, top, x, y, length, along=True):
    """A buried log in the wall: `length` blocks lying along x (bark grain turned flat), or seen end-on (rings)."""
    for dx in range(length if along else 1):
        if 0 <= y < len(g) and 0 <= x + dx < len(g[0]): g[y][x + dx] = side + '@90' if along else top


def g4_profiles(loess, till, side, top, cube=False):
    """Mock cliff faces: Plains/Forest soil over loess, Taiga soil over till, Swamp peat with bog oak logs."""
    out = []
    g, land = strata_wall([(loess, 12), ('stone', 40)], h=24, surface=4, tilt=.04, seed=41, bottom_y=22)
    _fill_top(g, land, [(GRASS, 1), ('dirt', 3)])
    out.append(('Plains: loess', g, f'grass, dirt 3, {loess}\n~12 thick, Stone'))
    g, land = strata_wall([(till, 7), ('gravel', 2), (till, 3), ('stone', 40)], h=24, surface=3, tilt=.05, seed=43, bottom_y=22)
    _fill_top(g, land, [('dirt_litter', 1), ('dirt', 2)])
    out.append(('Taiga: till', g, f'litter, dirt 2, {till} 7,\na buried gravel channel,\n{till} 3, Stone'))
    g, land = strata_wall([(loess, 5), (till, 6), ('stone', 40)], h=24, surface=4, tilt=.03, seed=47, bottom_y=22)
    _fill_top(g, land, [(GRASS, 1), ('dirt', 3)])
    out.append(('Forest: loess on till', g, f'grass, dirt 3, {loess} 5,\n{till} 6, Stone'))
    g, land = strata_wall([('peat', 8), ('clay_grey', 4), ('stone', 40)], h=20, surface=1, tilt=.02, seed=53, bottom_y=19)
    _fill_top(g, land, [('mud', 1)])
    for x, y, n, along in ((4, 6, 4, True), (17, 8, 3, True), (28, 6, 1, False), (33, 7, 5, True), (11, 9, 1, False)):
        if cube: _log(g, side, side, x, y, n if along else 1, True)
        else: _log(g, side, top, x, y, n, along)
    for gg in g:  # a cube has no grain turn
        for i, c in enumerate(gg):
            if cube and c == side + '@90': gg[i] = side
    out.append(('Swamp: bog oak in peat', g, f'mud, peat 8 with logs\n({"plain cubes" if cube else "lying along x, two end-on"}),\nclay, Stone'))
    return out


def g4_profiles_sheet(sets):
    s = Sheet('V6g G4 mock cliff faces (G4 does not exist yet): 16 px (~60 blocks) | 8 px (~120 blocks) | 16 px cave '
              'light x0.45 | 32 px crop (~30 blocks)', 2500)
    for tag, args in sets:
        for name, g, note in g4_profiles(*args):
            crop = [row[2:16] for row in g[:14]]
            s.row(f'{tag} {name}', [wall(g, 16), wall(g, 8), wall(g, 16, .45), wall(crop, 32)], note)
    return s


def g4_neighbours(options):
    """Each candidate as a 2-block layer (loess, till) or a lying log (bog oak) in each neighbour block, 32 and 16 px, day
    and cave light."""
    s = Sheet('V6g G4 voxels inside their neighbours: 32 px day | 16 px day | 16 px cave light x0.45', 2620)
    for key, new in options:
        hosts = G4_HOSTS[key]
        if key == 'bogoak':
            side, top = new
            grids = []
            for h in hosts:
                g = [[h] * 6 for _ in range(5)]; _log(g, side, top, 1, 1, 4); _log(g, side, top, 3, 3, 1, False); grids.append(g)
            label = side.replace('_side', '')
        else:
            grids = [band(h, new, 5, 5, 2, 2) for h in hosts]; label = new
        s.row(label, [_hcat([wall(g, 32) for g in grids], 4), _hcat([wall(g, 16) for g in grids], 4),
                      _hcat([wall(g, 16, .45) for g in grids], 4)], _lines(hosts))
    return s


def g4_family():
    p = G4PICK
    names = ['dirt', 'coarse_dirt', 'gravel_dirt', p['loess'], 'sand', 'sandstone', 'terracotta_yellow', 'kaolin',
             'limestone', p['till'], 'gravel', 'clay_grey', 'cobblestone', 'mud', 'peat', p['bogoak'], p['bogoak_top'],
             'trunk_side', 'trunk_spruce_side', 'petrified_wood_side', 'basalt']
    s = Sheet('Soil and wood family with the G4 voxels (52, 26, 13 px, 26 px cave light): ' + ', '.join(names), 2400)
    spaced = [[c for n in names for c in (n, None)]]
    for px, light in ((52, 1), (26, 1), (13, 1), (26, .45)):
        s.row(f'{px} px x{light}', [wall(spaced, px, light)])
    s.save('g4_4_family.png')


# --- Sections for the V6g raw-ore batch (voxel session, 2026-12-02) ------------------------------------------------
# RawCopper, RawIron, RawGold: rare raw-ore blocks (about 2 % of the ore points) inside the large ore veins (§10.6,
# ChunkPasses.Veins): copper ore in a granite filler, iron ore in a tuff filler (deep slate iron where the host is
# deep rock), gold ore in a quartz filler (PR #116). RAWPICK maps each voxel to its tile; --pick raw_copper=<tile>,...
# swaps them for candidates.
RAWPICK = {'raw_copper': 'raw_copper', 'raw_iron': 'raw_iron', 'raw_gold': 'raw_gold'}
RAWPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in RAWPICK))
# per voxel: (filler, ores, host rocks around the vein, blocks it may be mixed up with)
RAW_VEIN = {
    'raw_copper': ('granite', ['stone_iron'], ['stone', 'deepslate'],
                   ['stone_iron', 'granite', 'terracotta_brown', 'terracotta_orange', 'laterite', 'trunk_side', 'sandstone_red']),
    'raw_iron': ('tuff', ['stone_browniron', 'deepslate_iron'], ['stone', 'deepslate'],
                 ['stone_browniron', 'deepslate_iron', 'tuff', 'terracotta_brown', 'trunk_acacia_side', 'granite', 'mud']),
    'raw_gold': ('crystal_quartz', ['stone_gold'], ['stone', 'granite', 'marble'],
                 ['stone_gold', 'crystal_quartz', 'crystal_citrine', 'terracotta_yellow', 'sand', 'sandstone']),
}
RAW_TITLE = {'raw_copper': 'RawCopper', 'raw_iron': 'RawIron', 'raw_gold': 'RawGold'}
# candidate styles by the number in the code (round 1: 1-3; 2: 4-6, linked to the ore's look; 3: 7-8; 4: 9-10)
RAW_STYLE = {1: 'packed lumps', 2: 'nuggets on metal', 3: 'ore bits, half size', 4: 'lumps, ore colour',
             5: 'lumps as ore faces', 6: 'heap of ore squares', 7: 'heap of the ore sprites', 8: 'heap, own drawn shape',
             9: 'combined (see notes)', 10: 'combined, variant'}
_code_no = lambda name: int(''.join(c for c in name.split('_')[-1] if c.isdigit()) or 0)
RAW_ACCENT = {'raw_copper': 'accent: copper metal / patina', 'raw_iron': 'accent: steel grey',
              'raw_gold': 'accent: white quartz'}


def raw_vein(key, raw, host, w=14, h=9, seed=5):
    """A vein seen face on: a band of filler through the host, a third of it ore, two raw blocks among the ore."""
    filler, ores, _, _ = RAW_VEIN[key]; rnd = random.Random(seed)
    g = [[host] * w for _ in range(h)]
    cells = []
    for x in range(w):
        mid = 4 + 1.6 * math.sin(x * .55 + seed)
        for y in range(h):
            if abs(y - mid) <= 1.6: cells.append((x, y))
    for x, y in cells:
        g[y][x] = filler
        if rnd.random() < .33: g[y][x] = ores[1] if len(ores) > 1 and host == 'deepslate' else ores[0]
    for x, y in rnd.sample(cells, 2): g[y][x] = raw
    return g


def raw_candidates(opts):
    s = Sheet('V6g raw-ore candidates: each option at 1x | 3x3 at 48 px (repeats?) | right: the blocks it may be mixed '
              'up with, at 64 px (its ore and filler first, then RAW_VEIN\'s list)', 2150)
    for key, os_ in opts:
        risks = RAW_VEIN[key][3]
        note = '\n'.join(f'{o.split("_")[-1]} {RAW_STYLE.get(_code_no(o), "")}' for o in os_) + '\n' + RAW_ACCENT[key]
        s.row(RAW_TITLE[key], [at(o, 128) for o in os_] + [tiled(o, 3, 48) for o in os_] + [wall([risks[:4], risks[4:]], 64)],
              note)
    s.save('raw_1_candidates.png')


def raw_veins(opts):
    """Each option in a mock vein in each host rock: 32 px day, 16 px day, 16 px cave light."""
    rows = []
    for key, os_ in opts:
        for o in os_:
            grids = [raw_vein(key, o, h, seed=5 + i) for i, h in enumerate(RAW_VEIN[key][2])]
            rows.append((o, [_hcat([wall(g, 32) for g in grids], 6), _hcat([wall(g, 16) for g in grids], 6),
                             _hcat([wall(g, 16, .45) for g in grids], 6)], 'hosts:\n' + _lines(RAW_VEIN[key][2], 2)))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)  # no row wider than the sheet
    s = Sheet('V6g raw ore in its vein (filler band, a third ore, two raw blocks): 32 px day (~30 blocks) | 16 px day '
              '(~60 blocks) | 16 px cave light x0.45', width)
    for r in rows: s.row(*r)
    return s


def raw_family(opts):
    names = []
    for key, os_ in opts:
        filler, ores, _, _ = RAW_VEIN[key]
        names += [filler] + ores + os_ + [None]
    s = Sheet('Raw ore family: filler, ore(s), the raw options, per vein (52, 26, 13 px, 26 px cave light)', 2400)
    spaced = [[c for n in names for c in (n, None)]]
    for px, light in ((52, 1), (26, 1), (13, 1), (26, .45)):
        s.row(f'{px} px x{light}', [wall(spaced, px, light)])
    return s


# --- Sections for the V6b flora batch (voxel session, 2026-12-05) --------------------------------------------------
# Sea flora (seagrass, kelp body and top: water plants, DEC-495/496), three coral blocks for shallow
# warm reefs, and autumn leaves (DEC-501): a red-orange broadleaf on oak, a golden birch, a golden larch among spruce.
# Plants are cut-out sprites, so they are shown against the sea or the sky. V6BPICK maps each voxel to its tile;
# --pick seagrass=<tile>,... swaps them for candidates.
V6BPICK = {'seagrass': 'seagrass', 'kelp': 'kelp', 'kelp_top': 'kelp_top', 'coral_pink': 'coral_pink',
           'coral_yellow': 'coral_yellow', 'coral_blue': 'coral_blue',
           'leaves_autumn': 'leaves_autumn_transparent',
           'leaves_birch_gold': 'leaves_birch_gold_transparent',
           'leaves_larch': 'leaves_larch_transparent', 'vines': 'vines', 'wall_moss': 'wall_moss', 'lichen': 'lichen',
           'bracket_fungus': 'bracket_fungus', 'hanging_moss': 'hanging_moss'}
V6BPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in V6BPICK))
SEA = (46, 104, 150); SKY = (150, 196, 236); WATER_TINT = (38, 120, 168)
V6B_RISKS = {
    'seagrass': ['grass4', 'grass3', 'grass2'], 'kelp': ['grass4', 'leaves_swamp_transparent', 'trunk_jungle_side'],
    'coral_pink': ['kaolin', 'terracotta_orange', 'cotton_red', 'granite'],
    'coral_yellow': ['sand', 'terracotta_yellow', 'crystal_citrine', 'sandstone'],
    'coral_blue': ['cotton_blue', 'crystal_celestine', 'stone_lapis', 'ice'],
    'leaves_autumn': ['leaves_orange_transparent', 'leaves_acacia_transparent', 'leaves_transparent'],
    'leaves_birch_gold': ['leaves_birch_transparent', 'leaves_orange_transparent', 'leaves_acacia_transparent'],
    'leaves_larch': ['leaves_spruce_transparent', 'leaves_orange_transparent', 'leaves_birch_transparent'],
    'vines': ['leaves_jungle_transparent', 'grass2', 'leaves_transparent'],
    'wall_moss': ['moss_top', 'leaves_bush_swamp_transparent', 'leaves_acacia_transparent'],
    'lichen': ['rock_moss', 'calcite', 'terracotta_orange'], 'bracket_fungus': ['mushroom_tan', 'mushroom_brown', 'trunk_side'],

    'hanging_moss': ['grass_tan', 'grass_brown', 'dead_bush']}
# The flat flora lies flat on a block face (shape Flat, facing Horizontal or Full): shown on the hosts it grows on.
FLAT = ('vines', 'wall_moss', 'lichen', 'bracket_fungus')
FLAT_HOSTS = {'vines': ['trunk_jungle_side', 'stone', 'leaves_jungle'], 'wall_moss': ['trunk_jungle_side', 'stone', 'trunk_side'],
              'lichen': ['stone', 'greystone', 'trunk_spruce_side', 'granite'], 'bracket_fungus': ['trunk_side', 'trunk_white_side', 'trunk_spruce_side']}


def scene(grid, px, bg, light=1.0, water=0.0):
    """Blocks and cut-out sprites over a background colour; water > 0 blends the whole view toward the sea tint, a
    rough stand-in for looking through a few blocks of water (the engine draws water plants only from slice S2)."""
    h, w = len(grid), max(len(r) for r in grid)
    im = Image.new('RGBA', (w * px, h * px), bg + (255,))
    for y, row in enumerate(grid):
        for x, n in enumerate(row):
            if n: t = at(n, px); im.paste(t, (x * px, y * px), t)
    if water: im = Image.blend(im, Image.new('RGBA', im.size, WATER_TINT + (255,)), water)
    if light != 1.0: im = im.point(lambda v: int(v * light)); im.putalpha(255)
    return im


def reef(p, w=18):
    """A sea-floor cross-section seen face on: sand floor, a reef of the three coral blocks with seagrass on it, a kelp column of body blocks under its top on the left (kelp grows in cooler water; it stands here
    only to compare)."""
    g = [[None] * w for _ in range(9)]
    for x in range(w): g[8][x] = 'sand'; g[7][x] = 'sand'
    for x, y, k in ((7, 6, 'coral_pink'), (8, 6, 'coral_pink'), (8, 5, 'coral_yellow'), (9, 6, 'coral_yellow'),
                    (10, 6, 'coral_blue'), (11, 6, 'coral_blue'), (11, 5, 'coral_pink'), (13, 6, 'coral_yellow'),
                    (14, 6, 'coral_blue')):
        g[y][x] = p[k]
    for x in (0, 3, 4, 5, 16, 17): g[6][x] = p['seagrass']
    for y in range(2, 7): g[y][1] = p['kelp']
    g[1][1] = p['kelp_top']
    for y in range(3, 7): g[y][2] = p['kelp']
    g[2][2] = p['kelp_top']
    return g


def tree(log, leaves, x0, h=5, base=10):
    """A small tree: a trunk of h blocks standing on row `base`, a leaf blob of 5, 5, 3 and 1 wide around its top."""
    cells = {}
    top = base - h
    for dy, half in ((1, 2), (0, 2), (-1, 1), (-2, 0)):
        for dx in range(-half, half + 1): cells[(x0 + dx, top + dy)] = leaves
    for i in range(h - 1): cells[(x0, base - 1 - i)] = log
    return cells


def forest(trees, w=27):
    g = [[None] * w for _ in range(12)]
    for x in range(w): g[11][x] = 'dirt_grass'
    for log, leaves, x0, h in trees:
        for (x, y), n in tree(log, leaves, x0, h, 11).items():
            if 0 <= x < w and 0 <= y < 11: g[y][x] = n
    return g


def v6b_candidates(opts):
    rows = []
    for key, os_ in opts:
        if not os_: continue
        risks = V6B_RISKS.get(key, [])
        bg = SEA if key in ('seagrass', 'kelp', 'kelp_top') else SKY
        ims = [scene([[o]], 128, bg) for o in os_]
        if key == 'kelp':  # a column of 3 body blocks under the top, the way kelp grows
            ims += [scene([[o.replace('kelp_', 'kelp_top_')], [o], [o], [o]], 48, bg) for o in os_]
        elif key.startswith('leaves'):
            ims += [scene([[o] * 3 for _ in range(3)], 48, bg) for o in os_]
        elif key in FLAT:  # on its hosts: 2 x 2 blocks each, a 3 x 3 repeat of the plain host + plant
            ims += [scene([[f'{h}+{o}'] * 2 for _ in range(2)], 32, bg) for o in os_ for h in FLAT_HOSTS[key][:2]]
        elif key == 'hanging_moss':
            ims += [scene([['leaves_jungle_transparent'] * 3, [o] * 3], 48, bg) for o in os_]
        elif not key.startswith('coral_') or key in ('coral_pink', 'coral_yellow', 'coral_blue'):
            ims += [tiled(o, 3, 48) for o in os_] if key.startswith('coral_') else []
        if risks: ims.append(scene([risks], 64, bg))
        rows.append((key, ims, '\n'.join(o.split('_')[-1] for o in os_) + ('\nright: mixed up with?\n' + _lines(risks, 1) if risks else '')))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6b voxel candidates: each option at 1x | repeats (kelp: a column of 3 bodies under the top; '
              'blocks and leaves: 3x3 at 48 px) | right: the blocks it may be mixed up with, at 64 px', width)
    for r in rows: s.row(*r)
    s.save('v6b_1_candidates.png')


def v6b_reef(sets):
    rows = []
    for tag, p in sets:
        g = reef(p)
        rows.append((f'{tag}', [scene(g, 32, SEA), scene(g, 32, SEA, water=.35), scene(g, 16, SEA, water=.35),
                                scene(g, 8, SEA, water=.35)], 'clear | under water\n(~35 % sea tint)\n32, 32, 16, 8 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6b reef mock-up (sea floor seen face on): seagrass, kelp column, coral blocks; 32 px ~30 '
              'blocks, 16 px ~60, 8 px ~120', width)
    for r in rows: s.row(*r)
    return s


def v6b_forest(sets):
    rows = []
    for tag, p in sets:
        g = forest([('trunk_side', 'leaves_transparent', 2, 6), ('trunk_side', p['leaves_autumn'], 8, 7),
                    ('trunk_white_side', 'leaves_birch_transparent', 13, 6), ('trunk_white_side', p['leaves_birch_gold'], 18, 7),
                    ('trunk_side', 'leaves_orange_transparent', 24, 6)])
        g2 = forest([('trunk_spruce_side', 'leaves_spruce_transparent', 2, 7), ('trunk_spruce_side', p['leaves_larch'], 8, 7),
                     ('trunk_spruce_side', 'leaves_spruce_transparent', 13, 6), ('trunk_spruce_side', p['leaves_larch'], 18, 6),
                     ('trunk_spruce_side', 'leaves_spruce_transparent', 24, 7)])
        rows.append((f'{tag} Forest', [scene(g, 32, SKY), scene(g, 16, SKY), scene(g, 8, SKY)],
                     'oak green | autumn | birch\ngreen | birch gold | old\nLeavesOrange (Kenney)'))
        rows.append((f'{tag} Taiga', [scene(g2, 32, SKY), scene(g2, 16, SKY), scene(g2, 8, SKY)],
                     'spruce | larch | spruce |\nlarch | spruce'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6b colourful forests mock-up: the new leaves next to the shipped ones; 32, 16, 8 px per block', width)
    for r in rows: s.row(*r)
    return s


def cloud_forest(p, w=22):
    """Cloud forest mock-up seen face on: short jungle trees with wall moss, vines and lichen on the trunks,
    hanging moss under the crowns, a rock face with lichen and moss, a trunk with bracket fungus (Forest look, to
    compare)."""
    g = [[None] * w for _ in range(12)]
    for x in range(w): g[11][x] = 'moss_top'
    def put(x, y, n):
        if 0 <= x < w and 0 <= y < 11: g[y][x] = n
    for x0, h in ((3, 7), (10, 6)):
        for dy, half in ((1, 2), (0, 2), (-1, 1)):
            for dx in range(-half, half + 1): put(x0 + dx, 11 - h + dy, 'leaves_jungle_transparent')
        for i in range(h - 1): put(x0, 10 - i, 'trunk_jungle_side')
        for dx in (-2, -1, 1, 2): put(x0 + dx, 13 - h, p['hanging_moss'])
    put(3, 9, f"trunk_jungle_side+{p['wall_moss']}"); put(3, 8, f"trunk_jungle_side+{p['lichen']}"); put(3, 6, f"trunk_jungle_side+{p['vines']}")
    put(10, 9, f"trunk_jungle_side+{p['vines']}"); put(10, 8, f"trunk_jungle_side+{p['vines']}"); put(10, 7, f"trunk_jungle_side+{p['wall_moss']}")
    for y in range(5, 11):
        for x in (14, 15, 16):
            put(x, y, 'stone')
    for x, y, k in ((14, 8, 'lichen'), (16, 9, 'lichen'), (15, 6, 'wall_moss'), (16, 7, 'wall_moss')):
        put(x, y, f"stone+{p[k]}")
    for i in range(6): put(19, 10 - i, 'trunk_side')
    for dy, half in ((0, 2), (-1, 1)):
        for dx in range(-half, half + 1): put(19 + dx, 4 + dy, 'leaves_transparent')
    put(19, 8, f"trunk_side+{p['bracket_fungus']}"); put(19, 9, f"trunk_side+{p['lichen']}")
    return g


def v6b_cloud(sets):
    rows = []
    for tag, p in sets:
        g = cloud_forest(p)
        rows.append((tag, [scene(g, 32, SKY), scene(g, 16, SKY), scene(g, 16, SKY, .45)], '32 px | 16 px | 16 px\ncave light x0.45'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6b flat flora mock-up: jungle trunks with wall moss, lichen and vines, hanging moss under the crowns, '
              'a rock face with lichen and moss, an oak with bracket fungus and lichen', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the ocean batch (voxel session, 2026-12-09) ------------------------------------------------------
# Sea pickles (1 to 4 glowing colonies) and the tube sponge are box models (Docs/Tools/box_shapes.py), shown in 3D on
# the sea floor; packed ice and blue ice are cubes, shown in an iceberg. OCEANPICK maps each voxel to its tile (a
# sea pickle by its count-1 tile, the others follow); --pick sea_pickle=<tile>,... swaps them for candidates.
OCEANPICK = {'sea_pickle': 'sea_pickle1', 'sponge': 'tube_sponge', 'sponge_block': 'sponge', 'packed_ice': 'packed_ice', 'blue_ice': 'blue_ice', 'snow': 'snow'}
OCEANPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in OCEANPICK))
OCEAN_RISKS = {'sea_pickle': ['seagrass', 'kelp', 'cactus_side'], 'sponge': ['coral_branch_yellow', 'coral_branch_pink', 'terracotta_orange'],
               'packed_ice': ['ice', 'snow', 'crystal_celestine', 'crystal_quartz', 'glass'], 'packedcol': ['ice', 'snow', 'crystal_celestine', 'crystal_quartz'], 'blue_ice': ['coral_blue', 'cotton_blue', 'water', 'ice'],
               'snow': ['calcite', 'marble', 'gypsum', 'chalk', 'kaolin', 'terracotta_white', 'diorite'],
               'ice': ['snow', 'glass', 'water', 'crystal_celestine'], 'bluecol': ['crystal_celestine', 'coral_branch_blue', 'coral_blue', 'water']}
DEEP = (22, 58, 92)


sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
_bs = None


def _box():
    global _bs
    if _bs is None:
        import box_shapes
        _bs = box_shapes
    return _bs


def ocean_3d(key, t, px, **kw):
    boxes, name = ocean_model(key, t)
    return _box().render(boxes, tile(name), px, **kw)


def ocean_model(key, t):
    """(boxes or 'cross', tile) of a pick: sea pickles take their count from the tile name."""
    bs = _box()
    if key == 'sea_pickle':
        n = int(t.split('_')[1][-1])
        return ('cross' if t.endswith('SP3') else bs.LAYOUTS[f'SeaPickle{n}']), t
    return bs.LAYOUTS['TubeSponge'], t


def _uw(im, water=.30):
    """Seen through a few blocks of water: blend toward the sea tint, keep the alpha."""
    a = im.getchannel('A')
    out = Image.blend(im, Image.new('RGBA', im.size, WATER_TINT + (255,)), water); out.putalpha(a)
    return out


PICKLE_LIGHT = {1: (2, 3, 3), 2: (2, 5, 4), 3: (3, 6, 5), 4: (4, 8, 6)}  # the assets' lightEmission


def iso_floor(cells, px=96, light=1.0, glow=None, water=.30):
    """An isometric sea floor: cells {(x, z): (ground tile, model or None)}; model = (boxes or 'cross', tile).
    glow: {cell: (r, g, b) emission 0..15}; such a cell's model is drawn at max(light, emission / 15) per channel (a
    sea pickle lit by its own light) while the rest is at light."""
    bs = _box()
    W = max(x for x, _ in cells) + 1; D = max(z for _, z in cells) + 1
    c30, s30 = math.cos(math.pi / 6), math.sin(math.pi / 6)
    cw = int(px * 2 * c30) + 2
    im = Image.new('RGBA', (int((W + D) * c30 * px) + cw, int((W + D) * s30 * px + px * 2.4)), DEEP + (255,))
    for (x, z) in sorted(cells, key=lambda c: c[0] + c[1]):
        ground, model = cells[(x, z)]
        sx = int((x - z) * c30 * px + D * c30 * px - c30 * px); sy = int((x + z) * s30 * px)
        g = bs.render([], tile(ground), px, light, ground=tile(ground))
        im.alpha_composite(g, (sx, sy))
        if model:
            boxes, t = model
            lit = tuple(max(light, e / 15) for e in glow[(x, z)]) if glow and (x, z) in glow else light
            im.alpha_composite(bs.render(boxes, tile(t), px, lit), (sx, sy))
    im = im.crop(_content_box(im))
    return _uw(im, water) if water else im


def _content_box(im, pad=12):
    """The bounding box of what differs from the background, with a margin."""
    from PIL import ImageChops
    bb = ImageChops.difference(im.convert('RGB'), Image.new('RGB', im.size, DEEP)).getbbox() or (0, 0) + im.size
    return max(0, bb[0] - pad), max(0, bb[1] - pad), min(im.width, bb[2] + pad), min(im.height, bb[3] + pad)


def ocean_candidates(opts):
    rows = []
    for key, os_ in opts:
        if not os_: continue
        risks = OCEAN_RISKS.get(key, [])
        if key in ('packed_ice', 'blue_ice') and os_:
            own = os_[0].replace(key + '_', 'ice_')
            if os.path.exists(os.path.join(EXTRA or '', own + '.png')): risks = [own if r == 'ice' else r for r in risks]
        ims = []
        if key == 'sea_pickle':
            for o in os_:
                ims += [scene([[f'sea_pickle{n}_{o}' for n in range(1, 5)]], 64, SEA)]
                ims += [_uw(ocean_3d(key, f'sea_pickle{n}_{o}', 96, ground=tile('sand')), .2) for n in (1, 4)]
        elif key == 'sponge':
            for o in os_:
                if o.startswith('tube_'):
                    ims += [scene([[o]], 128, SEA), _uw(ocean_3d(key, o, 128, ground=tile('sand')), .2)]
                else:
                    ims += [tile(o), _uw(_box().render('cube', tile(o), 96, ground=tile('sand')), .2)]
        else:
            ims += [tile(o) for o in os_] + [tiled(o, 3, 48) for o in os_]
        if risks: ims.append(scene([risks], 64, SEA))
        if key == 'packed_ice':  # also the ice-cave block: a lens in stone and next to the cave whites, day and cave light
            rows.append((key, ims, '\n'.join(o.split('_')[-1] for o in os_) + '\nright: mixed up with?\n' + _lines(risks, 1)))
            ims = []
            for o in os_:
                g = [['stone'] * 6 for _ in range(5)]
                for x, y in ((1, 1), (2, 1), (3, 2), (4, 2), (2, 2)): g[y][x] = o
                ice = o.replace('packed_ice_', 'ice_') if os.path.exists(os.path.join(EXTRA or '', o.replace('packed_ice_', 'ice_') + '.png')) else 'ice'
                n = [[o, o, ice, ice, 'calcite', 'calcite', 'snow', 'snow']] * 2
                ims += [wall(g, 32), wall(g, 32, .45), wall(n, 24, .45)]
            rows.append(('packed_ice (caves)', ims, 'per option: lens in stone day |\ncave light x0.45 | next to Ice,\nCalcite, Snow in cave light'))
            continue
        rows.append((key, ims, '\n'.join(o.split('_')[-1] for o in os_) + ('\nright: mixed up with?\n' + _lines(risks, 1) if risks else '')))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Ocean voxel candidates: tiles (sea pickles 1-4 colonies, flat as in the inventory) | 3D box models on sand, '
              'seen through a little water | ice: 1x and 3x3 at 48 px | right: blocks it may be mixed up with', width)
    for r in rows: s.row(*r)
    s.save('ocean_1_candidates.png')


def iceberg(p, w=20):
    """A frozen-ocean iceberg seen face on: packed ice body, a blue ice core, snow on top, sea ice around it, the water
    line at row 6 (rows below are under water)."""
    g = [[None] * w for _ in range(14)]
    for y in range(6, 14):
        for x in range(w): g[y][x] = 'water'
    for x in range(w):
        if x < 4 or x > 15: g[6][x] = p.get('ice', 'ice')
    prof = {5: (8, 12), 4: (7, 13), 3: (7, 13), 2: (6, 14), 1: (8, 12), 0: (9, 11)}
    for y in range(14):
        a, b = prof.get(y, (6 + max(0, y - 9), 14 - max(0, y - 10)))
        if y > 12: break
        for x in range(a, b + 1): g[y][x] = p['packed_ice']
    for y, xs in ((3, (10,)), (6, (9, 10)), (7, (9, 10, 11)), (8, (10,)), (10, (10, 11))):
        for x in xs: g[y][x] = p['blue_ice']
    for x in range(9, 12): g[0][x] = p.get('snow', 'snow')
    for x in (8, 12): g[1][x] = p.get('snow', 'snow')
    return g


def ocean_iceberg(sets):
    rows = []
    for tag, p in sets:
        g = iceberg(p)
        # under the water line the rows are seen through water
        top = scene(g[:6], 32, SKY); bot = scene(g[6:], 32, SEA, water=.35)
        both = Image.new('RGBA', (top.width, top.height + bot.height)); both.paste(top, (0, 0)); both.paste(bot, (0, top.height))
        small = both.resize((both.width // 2, both.height // 2), Image.BOX)
        rows.append((tag, [both, small, small.resize((small.width // 2, small.height // 2), Image.BOX)],
                     'packed ice body, blue ice core,\nsnow top, sea ice (Ice) around;\n32, 16, 8 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Iceberg mock-up (frozen ocean, face on): 32 px ~30 blocks, 16 px ~60, 8 px ~120', width)
    for r in rows: s.row(*r)
    return s


def ocean_ice_family(p):
    """Ice, packed ice, blue ice and snow side by side: tiles, 3x3, cubes in 3D, an iceberg wall next to sea ice in day
    and cave light, and the snow against the Kenney snow it replaces."""
    kenney = os.path.join(ROOT, 'Assets/Engine/Resources/Artwork/kenney_voxel-pack/PNG/Tiles/snow.png')
    _cache.setdefault('kenney_snow', Image.open(kenney).convert('RGBA'))
    ice = p.get('ice', 'ice')
    fam = [ice, p['packed_ice'], p['blue_ice'], p.get('snow', 'snow')]
    g = [[p.get('snow', 'snow')] * 4 + [ice] * 8]
    for y in range(5):
        g.append([p['packed_ice']] * 2 + [p['blue_ice'] if 1 <= y <= 3 else p['packed_ice']] * 2 + [ice] * 8)
    for y in range(6):
        for x in range(4, 12): g[y][x] = ice if y == 0 or (x + y) % 5 else p['packed_ice']
    rows = [('tiles', [tile(n) for n in fam], 'Ice | PackedIce | BlueIce | Snow'),
            ('3x3', [tiled(n, 3, 48) for n in fam], 'each tiled 3x3 at 48 px'),
            ('cubes', [_box().render('cube', tile(n), 112) for n in fam], 'one block each in 3D'),
            ('wall', [wall(g, 32), wall(g, 16), wall(g, 32, .45)],
             'snow on packed ice, blue\nice core; Ice to the right\nwith packed lumps; 32 px,\n16 px, cave light x0.45'),
            ('snow', [tiled('kenney_snow', 3, 48), tiled(p.get('snow', 'snow'), 3, 48)], 'Kenney snow (old) | new snow')]
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Ice family: Ice next to packed ice, blue ice and the new snow', width)
    for r in rows: s.row(*r)
    return s


def ocean_floor(sets):
    rows = []
    for tag, p in sets:
        sp = p['sea_pickle']; code = sp.split('_')[-1] if '_' in sp[11:] else ''
        pick = lambda n: (f'sea_pickle{n}_{code}' if code else f'sea_pickle{n}')
        cells = {(x, z): ('sand', None) for x in range(5) for z in range(4)}
        for (x, z), n in (((0, 0), 1), ((2, 0), 2), ((4, 1), 3), ((1, 2), 4), ((3, 3), 2)):
            cells[(x, z)] = ('sand', ocean_model('sea_pickle', pick(n)))
        for c in ((3, 1), (0, 3)):
            sg = p['sponge_block'] if c == (0, 3) and 'sponge_block' in p else p['sponge']
            cells[c] = ('sand', ('cube', sg) if not sg.startswith('tube_') else ocean_model('sponge', sg))
        cells[(1, 1)] = ('sand', ('cross', 'seagrass')); cells[(4, 3)] = ('sand', ('cross', 'seagrass_stage2'))
        glow = {c: PICKLE_LIGHT[int(m[1].split('_')[1][-1])] for c, (_, m) in cells.items()
                if m and m[1].startswith('sea_pickle')}
        rows.append((tag, [iso_floor(cells, 72), iso_floor(cells, 72, .30, glow, .35), iso_floor(cells, 36)],
                     'warm floor: pickles 1-4,\nsponges, seagrass | dark:\neach pickle at its own\nlight (1: 3 ... 4: 8) | 36 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Sea floor mock-up (warm ocean, 3D): sea pickles 1-4, sponges, seagrass, seen through water', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the V6v volcano batch (voxel session, 2026-12-11; DEC-540) ---------------------------------------
# Ash (cone ground), Sulfur (fumaroles, geothermal fields), Black sand (young island beaches), Sulfide (vent chimneys
# with copper and gold ore) and Travertine (spring rims, terraces). V6v does not exist yet, so the scenes are mock
# cross-sections. V6VPICK maps each voxel to its tile; --pick ash=<tile>,... swaps them for candidates.
V6VPICK = {'ash': 'ash', 'sulfur': 'sulfur', 'black_sand': 'black_sand', 'sulfide': 'sulfide', 'travertine': 'travertine'}
V6VPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in V6VPICK))
V6V_RISKS = {'ash': ['diorite', 'snow', 'tuff', 'andesite', 'greysand', 'calcite', 'limestone', 'coral_dead', 'till',
                     'trunk_acacia_side'],
             'sulfur': ['sponge', 'terracotta_yellow', 'raw_gold', 'stone_gold', 'crystal_citrine', 'coral_yellow', 'sand'],
             'black_sand': ['basalt', 'deepslate', 'deepslate_coal', 'bog_oak_side', 'mud', 'obsidian', 'gravel'],
             'sulfide': ['deepslate', 'deepslate_iron', 'deepslate_tin', 'mud', 'peat', 'basalt', 'deepslate_gold'],
             'travertine': ['sand', 'sandstone_top', 'limestone', 'calcite', 'chalk', 'kaolin', 'terracotta_white', 'loess',
                            'trunk_white_side']}
V6V_HOSTS = {'ash': ['basalt', 'tuff', 'stone', 'dirt', 'snow', 'gravel'],
             'sulfur': ['basalt', 'tuff', 'stone', 'calcite', 'deepslate'],
             'black_sand': ['sand', 'basalt', 'gravel', 'stone', 'greysand'],
             'sulfide': ['basalt', 'deepslate', 'stone', 'tuff'],
             'travertine': ['stone', 'dirt', 'sand', 'limestone', 'calcite', 'tuff']}
WHITES = ['calcite', 'gypsum', 'terracotta_white', 'marble', 'diorite', 'chalk', 'kaolin', 'snow', 'limestone']


def named(images, names, gap=4):
    """Images side by side with a name under each (so a swatch row needs no list in the label column)."""
    w = sum(i.width for i in images) + gap * (len(images) - 1); h = max(i.height for i in images)
    out = Image.new('RGBA', (w, h + 30), BG + (255,)); d = ImageDraw.Draw(out); x = 0
    for im, n in zip(images, names):
        k = max(4, im.width // 6)  # characters per line; a long name wraps to a second line
        d.text((x + 1, h + 2), n[:k] + ('\n' + n[k:2 * k] if len(n) > k else ''), fill=DIM, font=SMALL)
        out.paste(im, (x, 0)); x += im.width + gap
    return out


def v6v_candidates(opts):
    rows = []
    for key, os_ in opts:
        risks = V6V_RISKS[key]
        rows.append((key, [named([at(o, 128) for o in os_], [o.split('_')[-1] for o in os_], 10),
                           named([at(r, 64) for r in risks], risks)], 'each option at 1x |\nright: mixed up with?'))
        rows.append(('', [named([tiled(o, 3, 128) for o in os_], [o.split('_')[-1] + ' 3x3 at 1x' for o in os_], 10)],
                     'repeats?'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6v voxel candidates: each option at 1x with the blocks it may be mixed up with (64 px), then each '
              'option as a 3x3 at 1x (repeats?)', width)
    for r in rows: s.row(*r)
    s.save('v6v_1_candidates.png')


def v6v_neighbours(options):
    """Every option as a 2-block layer in each host block: 32 px day | 16 px day | 16 px cave light x0.45; ash and
    travertine also inside every white."""
    rows = []
    for key, new in options:
        hosts = V6V_HOSTS[key]
        rows.append((new, [named([wall(band(h, new, 4, 5), 32) for h in hosts], hosts),
                           _hcat([wall(band(h, new, 4, 5), 16) for h in hosts], 4),
                           _hcat([wall(band(h, new, 4, 5), 16, .45) for h in hosts], 4)], _lines(hosts)))
        if key in ('ash', 'travertine'):
            rows.append((new + ' in whites', [named([wall(band(h, new, 4, 5), 32) for h in WHITES], WHITES),
                                              _hcat([wall(band(h, new, 4, 5), 16) for h in WHITES], 4)], _lines(WHITES)))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6v voxels as a 2-block layer inside their host blocks: 32 px day | 16 px day | 16 px cave light x0.45',
              width)
    for r in rows: s.row(*r)
    return s


def _v6v_cone(p, w=34, h=16):
    """A volcano flank face on: basalt and tuff cone, ash ground on the upper cone, sulfur at the crater rim, a basalt
    flow, the forest soil at the foot."""
    g = [[None] * w for _ in range(h)]
    top = [max(2, min(h - 2, round(2 + abs(x - 9) * .75))) for x in range(w)]
    for x in range(w):
        for y in range(top[x], h):
            d = y - top[x]
            g[y][x] = 'tuff' if d > 2 and random.Random(x * 101 + y).random() < .18 else 'basalt'
        if x < 18: g[top[x]][x] = p['ash']; g[min(h - 1, top[x] + 1)][x] = p['ash'] if x < 14 else 'basalt'
        elif x < 25: g[top[x]][x] = p['ash'] if x < 21 else 'basalt'
        else: g[top[x]][x] = GRASS; g[min(h - 1, top[x] + 1)][x] = 'dirt'
    for x in range(7, 12):  # the crater: a dip with sulfur on its walls
        g[top[x]][x] = None
        if x in (7, 11): g[top[x] + 1][x] = p['sulfur']
    g[top[8] + 1][8] = p['sulfur']; g[top[6]][6] = p['sulfur']; g[top[12]][12] = p['sulfur']
    return g


def _v6v_beach(p, w=34, h=12):
    """A young island shore face on: basalt flow into the sea, black sand beach and shallow floor, then normal sand."""
    g = [[None] * w for _ in range(h)]; sea = 5
    for x in range(w):
        t = 3 + x // 3 if x < 18 else 9
        t = min(h - 2, t)
        for y in range(t, h): g[y][x] = 'basalt' if y > t + 1 or x < 6 else p['black_sand']
        if x >= 26: g[t][x] = 'sand'; g[t + 1][x] = 'sand'
        for y in range(sea, t): g[y][x] = 'water'
    return g


def _v6v_vent(p, w=30, h=16, ores=False):
    """A deep-sea vent field face on: basalt floor, sulfide crusts, three chimneys of sulfide; with `ores` the
    deep-slate copper and gold ores in them (their grey host square shows on the sulfide)."""
    g = [['water'] * w for _ in range(h)]
    for x in range(w):
        for y in range(13, h): g[y][x] = 'basalt'
        if 4 <= x <= 25 and x % 3: g[13][x] = p['sulfide']
    ore_at = {(6, 8): 'deepslate_copper', (15, 5): 'deepslate_gold', (16, 10): 'deepslate_copper', (23, 9): 'deepslate_copper'}
    for cx, ht, r in ((6, 7, 1), (15, 10, 2), (23, 5, 1)):
        for y in range(13 - ht, 13):
            for x in range(cx - (r - 1 if y < 13 - ht + 2 else r) + 1, cx + r):
                g[y][x] = ore_at.get((x, y), p['sulfide']) if ores else p['sulfide']
    return g


def _v6v_terraces(p, w=32, h=14):
    """Travertine terraces down a slope face on: stepped travertine body with rims and shallow pools, a hot-spring
    pool at the top with a sulfur crust, grass and stone round them."""
    g = [[None] * w for _ in range(h)]
    for x in range(w):
        t = 2 + (x // 5) * 2
        t = min(h - 3, t)
        for y in range(t, h): g[y][x] = 'stone' if y > t + 3 else (p['travertine'] if x < 26 else 'dirt')
        g[t][x] = GRASS if x >= 26 else p['travertine']
        if x < 26:
            if x % 5 == 4: g[t - 1][x] = p['travertine']  # the rim
            elif x % 5 > 0: g[t][x] = 'water'; g[t + 1][x] = p['travertine']
    g[2][1] = p['sulfur']
    return g


def v6v_scenes(sets):
    rows = []
    for tag, p in sets:
        for name, g, bg, note in (('cone', _v6v_cone(p), SKY, 'ash upper cone,\nsulfur at the crater'),
                                  ('beach', _v6v_beach(p), SKY, 'basalt flow, black\nsand, then sand'),
                                  ('vent', _v6v_vent(p), SEA, 'sulfide chimneys,\nno ore in them'),
                                  ('vent + ores', _v6v_vent(p, ores=True), SEA, 'deep-slate Cu/Au ore\nin the chimneys'),
                                  ('terraces', _v6v_terraces(p), SKY, 'travertine terraces,\npools, sulfur at\nthe spring')):
            rows.append((f'{tag} {name}', [scene(g, 24, bg), scene(g, 12, bg), scene(g, 12, bg, .45)],
                         note + '\n24 | 12 | 12 cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6v mock scenes (V6v does not exist yet): 24 px ~40 blocks | 12 px ~80 | 12 px cave light x0.45', width)
    for r in rows: s.row(*r)
    return s


def v6v_family(p):
    fams = [('pale greys and whites', [p['ash'], 'diorite', 'andesite', 'tuff', 'stone', 'gravel', 'limestone'] + WHITES[:-1]),
            ('darks', [p['black_sand'], p['sulfide'], 'basalt', 'deepslate', 'deepslate_coal', 'obsidian', 'bog_oak_side',
                       'mud', 'peat', 'gravel']),
            ('creams', [p['travertine'], 'sand', 'sandstone_top', 'sandstone', 'loess', 'limestone', 'calcite', 'chalk',
                        'kaolin', 'terracotta_white']),
            ('yellows', [p['sulfur'], 'terracotta_yellow', 'raw_gold', 'crystal_citrine', 'coral_yellow', 'sand'])]
    rows = []
    for name, names in fams:
        rows.append((name, [named([at(n, 40) for n in names], names, 12), named([at(n, 20) for n in names], [''] * len(names), 6),
                            named([at(n, 20, .45) for n in names], [''] * len(names), 6)], ''))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6v voxels in their colour families (new block first): 40 px | 20 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the V6b S4 batch (voxel session, 2026-12-12) -----------------------------------------------------
# Cherry Grove (DEC-722): cherry leaves (cut-out, DEC-118), the cherry log (side + top, facing Axis) and pink petals (a
# flat ground cover); banks (DEC-713): the lily pad (a flat pad on the water surface). The pads and petals turn by a
# quarter turn per column in game (random_rotation), so their top views turn each cell. S4PICK maps each voxel to its
# tile; --pick leaves_cherry=<tile>,... swaps them for candidates. --options reads the <voxel>_<code>.png candidates
# (the log as trunk_cherry_side_<code> + trunk_cherry_top_<code>, or the first top for every side).
S4PICK = {'leaves_cherry': 'leaves_cherry_transparent', 'trunk_cherry_side': 'trunk_cherry_side',
          'trunk_cherry_top': 'trunk_cherry_top', 'lily_pad': 'lily_pad', 'pink_petals': 'pink_petals',
          'trunk_pine_side': 'trunk_pine_side', 'trunk_pine_top': 'trunk_pine_top'}
S4PICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in S4PICK))
S4_RISKS = {'leaves_cherry': ['leaves_autumn_transparent', 'coral_pink', 'coral_branch_pink', 'kaolin', 'leaves_orange_transparent'],
            'trunk_cherry_side': ['trunk_side', 'trunk_white_side', 'trunk_spruce_side', 'trunk_jungle_side', 'trunk_acacia_side',
                                  'bog_oak_side', 'petrified_wood_side'],
            'trunk_pine_side': ['trunk_side', 'trunk_spruce_side', 'trunk_jungle_side', 'trunk_acacia_side', 'trunk_cherry_side',
                                'redstone', 'laterite'],
            'trunk_pine_top': ['trunk_top', 'trunk_spruce_top', 'trunk_jungle_top', 'trunk_acacia_top', 'trunk_cherry_top'],
            'trunk_cherry_top': ['trunk_top', 'trunk_white_top', 'trunk_spruce_top', 'trunk_jungle_top', 'trunk_acacia_top', 'bog_oak_top'],
            'lily_pad': ['wall_moss', 'vines', 'leaves_swamp_transparent'],
            'pink_petals': ['flowers_red', 'coral_fan_pink', 'lichen']}
_RAMP = (0, 90, 180, 270, 90, 0, 270, 180, 180, 270, 0, 90)  # quarter turns per cell, no visible order


def _tinted(name, tint, k=.55):
    """A tile multiplied toward a colour (the in-game water: the ripple tile under the biome water tint)."""
    key = f'_{name}_{tint}'
    if key not in _cache:
        from PIL import ImageChops
        im = tile(name).convert('RGB'); col = Image.new('RGB', im.size, tint)
        _cache[key] = Image.blend(col, ImageChops.multiply(im, col), k).convert('RGBA')
    return key


POND = (52, 112, 170); SWAMP = (70, 96, 64)


def s4_ground(key):
    return {'lily_pad': _tinted('water_ripples', POND), 'pink_petals': 'grass_top'}.get(key)


def s4_turned(ground, over, i):
    deg = _RAMP[i % len(_RAMP)]
    return f'{ground}+{over}' + (f'@{deg}' if deg else '')


def s4_candidates(opts):
    rows = []
    for key, os_ in opts:
        if not os_: continue
        risks = S4_RISKS.get(key, [])
        g = s4_ground(key)
        if g:
            ims = [scene([[f'{g}+{o}']], 128, SKY) for o in os_]
            ims += [scene([[s4_turned(g, o, x + 3 * y + 1) for x in range(3)] for y in range(3)], 48, SKY) for o in os_]
            ims.append(scene([[f'{g}+{r}' if r.endswith(('moss', 'vines', 'lichen', 'red', 'pink')) else r for r in risks]], 64, SKY))
        else:
            ims = [scene([[o]], 128, SKY) for o in os_]
            ims += [scene([[o] * 3 for _ in range(3)], 48, SKY) for o in os_]
            ims.append(scene([risks], 64, SKY))
        named = 'every shipped log' if key.startswith('trunk_cherry') else _lines(risks, 1)
        rows.append((key, ims, '\n'.join(o.split('_')[-1] for o in os_) + '\nright: mixed up with?\n' + named))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6b S4 voxel candidates: each option at 1x | 3x3 at 48 px (pads and petals turned per cell, as in game) | '
              'right: the blocks it may be mixed up with, at 64 px', width)
    for r in rows: s.row(*r)
    s.save('s4_1_candidates.png')


def s4_logs(sets):
    """Every log as a standing trunk (3 sides under a top seen from above) and lying (side turned 90 degrees)."""
    logs = [('oak', 'trunk_side', 'trunk_top'), ('birch', 'trunk_white_side', 'trunk_white_top'),
            ('spruce', 'trunk_spruce_side', 'trunk_spruce_top'), ('jungle', 'trunk_jungle_side', 'trunk_jungle_top'),
            ('acacia', 'trunk_acacia_side', 'trunk_acacia_top'), ('bog oak', 'bog_oak_side', 'bog_oak_top')]
    rows = []
    for tag, p in sets:
        line = [(f'CHERRY {tag}', p['trunk_cherry_side'], p['trunk_cherry_top'])]
        if 'trunk_pine_side' in p: line.append(('pine', p['trunk_pine_side'], p['trunk_pine_top']))
        line += logs
        tops = [[t for _, _, t in line]]; sides = [[s for _, s, _ in line] for _ in range(3)]
        g = tops + [[None] * len(line)] + sides + [[None] * len(line)] + [[f'{s}@90' for _, s, _ in line]]
        rows.append((tag, [scene(g, 64, BG), scene(g, 32, BG), scene(g, 16, BG), scene(g, 16, BG, .45)],
                     'top | 3 sides | lying\ncherry, pine, then oak, birch,\nspruce, jungle, acacia, bog oak\n64 | 32 | 16 | 16 cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6b S4 cherry log next to every log: tops, standing sides, lying side; 64, 32, 16 px, cave light x0.45', width)
    for r in rows: s.row(*r)
    return s


def s4_grove(sets):
    """Cherry Grove face on (cherry trees beside oak, autumn and birch trees) and from above (petals on the grass)."""
    rows = []
    for tag, p in sets:
        g = forest([('trunk_side', 'leaves_transparent', 2, 6), (p['trunk_cherry_side'], p['leaves_cherry'], 8, 6),
                    (p['trunk_cherry_side'], p['leaves_cherry'], 13, 7), ('trunk_side', 'leaves_autumn_transparent', 18, 6),
                    ('trunk_white_side', 'leaves_birch_transparent', 24, 6)])
        top = [[(s4_turned('grass_top', p['pink_petals'], x * 5 + y * 3) if (x * 7 + y * 11) % 5 < 3 else 'grass_top')
                for x in range(14)] for y in range(8)]
        for x in range(4, 8):
            for y in range(2, 5): top[y][x] = p['leaves_cherry']  # a crown seen from above over the petals
        rows.append((f'{tag} face on', [scene(g, 32, SKY), scene(g, 16, SKY), scene(g, 8, SKY)],
                     'oak | cherry | cherry |\nautumn (LeavesAutumn) |\nbirch; 32, 16, 8 px'))
        rows.append((f'{tag} from above', [scene(top, 32, SKY), scene(top, 16, SKY), scene(top, 8, SKY)],
                     'petals on 3 of 5 grass\nblocks, a cherry crown;\n32, 16, 8 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6b S4 Cherry Grove mock-up: cherry trees beside the shipped trees, petals from above', width)
    for r in rows: s.row(*r)
    return s


def s4_pond(sets):
    """A bank seen from above: grass, then calm water with lily pads (a lake and a swamp tint)."""
    rows = []
    for tag, p in sets:
        for wname, tint in (('lake', POND), ('swamp', SWAMP)):
            w = _tinted('water_ripples', tint)
            g = [['grass_top'] * 14 for _ in range(2)] + [[w] * 14 for _ in range(6)]
            for i, (x, y) in enumerate(((2, 3), (3, 3), (3, 4), (6, 2), (9, 4), (10, 4), (10, 5), (11, 3), (5, 6), (12, 6))):
                g[y][x] = s4_turned(w, p['lily_pad'], i)
            rows.append((f'{tag} {wname}', [scene(g, 32, SKY), scene(g, 16, SKY), scene(g, 8, SKY)],
                         f'bank from above, {wname}\nwater tint; 32, 16, 8 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6b S4 lily pads on calm water from above (the pads turn per column, as in game)', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the moss and vines redraw (voxel session, 2026-12-12; DEC-767...769) -----------------------------
# The CloudTree decorations (DEC-763): wall moss on the trunks' wet side and as pads on limbs, vines beside the pad
# rims, hanging moss under pads and limbs (also under the swamp willows). MVPICK maps each voxel to its tile; --pick
# wall_moss=<tile>,... swaps them; --options reads <voxel>_<code>.png candidates and shows the shipped tile ("now")
# first on every row for comparison.
MVPICK = {'wall_moss': 'wall_moss', 'vines': 'vines', 'hanging_moss': 'hanging_moss'}
MVPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in MVPICK))
MV_RISKS = {'wall_moss': ['moss_top', 'dirt_moss', 'leaves_jungle_transparent', 'leaves_bush_swamp_transparent'],
            'vines': ['leaves_jungle_transparent', 'leaves_swamp_transparent', 'leaves_transparent'],
            'hanging_moss': ['lichen', 'leaves_swamp_transparent', 'grass_brown']}


def mv_context(key, o):
    """A candidate where it grows: moss on a trunk column (one cell bare) and as a pad on a log top; vines 3 cells
    down beside a leaf rim (the middle one over a trunk); hanging moss under a row of jungle and swamp leaves."""
    if key == 'wall_moss':
        col = [[f'trunk_jungle_side+{o}', 'trunk_jungle_side'], [f'trunk_jungle_side+{o}', f'trunk_jungle_side+{o}'],
               ['trunk_jungle_side', f'trunk_jungle_side+{o}'], [f'trunk_jungle_side+{o}', f'trunk_jungle_side+{o}']]
        return [scene(col, 48, SKY), scene([[f'trunk_jungle_top+{o}', 'trunk_jungle_top']], 64, SKY)]
    if key == 'vines':
        g = [['leaves_jungle_transparent'] * 3] + [[o, f'trunk_jungle_side+{o}', o] for _ in range(3)]
        return [scene(g, 48, SKY)]
    return [scene([['leaves_jungle_transparent'] * 2 + ['leaves_swamp_transparent'] * 2, [o] * 4], 48, SKY)]


def mv_candidates(opts):
    rows = []
    for key, os_ in opts:
        if not os_: continue
        all_ = [MVPICK[key]] + os_
        host = 'trunk_jungle_side+' if key == 'wall_moss' else ''
        ims = [scene([[host + o]], 128, SKY) for o in all_]
        ims += [im for o in all_ for im in mv_context(key, o)]
        ims.append(scene([MV_RISKS[key]], 64, SKY))
        rows.append((key, ims, 'now, ' + ', '.join(o.split('_')[-1] for o in os_) + ' at 1x;\nthen the same where it\n'
                     'grows (48 px);\nright: mixed up with?\n' + _lines(MV_RISKS[key], 1)))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Moss and vines candidates: the shipped tile ("now") and each option at 1x | where it grows: moss on a '
              'trunk column and as a pad on a log top, vines down a leaf rim, hanging moss under jungle and swamp leaves | '
              'right: mixed up with?, at 64 px', width)
    for r in rows: s.row(*r)
    s.save('mv_1_candidates.png')


def mv_tree(p):
    """A CloudTree seen face on: a trunk with wall moss on its wet side and bracket fungus, a limb, a two-layer pad
    with vines down both rims and hanging moss under the pad and the limb, on a moss floor."""
    w, h = 15, 12
    g = [[None] * w for _ in range(h)]
    for x in range(w): g[11][x] = 'moss_top'
    for y in range(5, 11): g[y][7] = 'trunk_jungle_side'
    for y in (10, 9, 7): g[y][7] = f"trunk_jungle_side+{p['wall_moss']}"
    g[8][7] = f"trunk_jungle_side+{p['bracket_fungus']}"
    for x in (8, 9, 10): g[6][x] = 'trunk_jungle_side@90'
    g[6][9] = f"trunk_jungle_side@90+{p['wall_moss']}"
    for x in range(2, 13):
        for y in (3, 4): g[y][x] = 'leaves_jungle_transparent'
    for x in range(4, 11): g[2][x] = 'leaves_jungle_transparent'
    for x, ys in ((1, (3, 4, 5, 6)), (13, (3, 4, 5)), (3, (5, 6)), (12, (5,))):
        for y in ys: g[y][x] = p['vines']
    for x in (4, 5, 6, 9, 11): g[5][x] = p['hanging_moss']
    g[7][9] = p['hanging_moss']; g[7][10] = p['hanging_moss']
    return g


def mv_scene(sets):
    rows = []
    for tag, p in sets:
        q = {'bracket_fungus': 'bracket_fungus', **p}
        g = mv_tree(q)
        rows.append((tag, [scene(g, 48, SKY), scene(g, 24, SKY), scene(g, 12, SKY), scene(g, 24, SKY, .45)],
                     f"{p['wall_moss'].split('_')[-1]} / {p['vines'].split('_')[-1]} / {p['hanging_moss'].split('_')[-1]}\n"
                     '48 px (~6 blocks away),\n24, 12 px; cave light\nx0.45 at 24 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Moss and vines on a CloudTree, face on (wall moss / vines / hanging moss): trunk with moss on the wet '
              'side and bracket fungus, a limb with a moss pad, vines down the pad rims, hanging moss under pad and limb', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the obsidian redraw (voxel session, 2026-12-16) -------------------------------------------------
# Owner (in-game, V6v S2b): "obsidian too violet" -> near black, little or no violet, a few glassy grey highlights.
# Obsidian sits where lava meets water (caves), at the volcano crater rim and in small nests in the basalt/tuff cone
# (V6v S2b). OBSPICK['obsidian'] is the tile; --pick obsidian=<tile> swaps it. With --options every obsidian_<code>
# in the candidate dir is shown (obsidian_OLD = the violet tile before the redraw, if present).
OBSPICK = {'obsidian': 'obsidian'}
OBSPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in OBSPICK))
OBS_RISKS = ['basalt', 'black_sand', 'deepslate', 'deepslate_coal', 'sulfide', 'bog_oak_side', 'mud', 'peat']
OBS_HOSTS = ['basalt', 'tuff', 'ash', 'deepslate', 'stone', 'black_sand', 'lava']


def obs_candidates(opts):
    rows = [('options', [named([at(o, 128) for o in opts], [o.split('_')[-1] for o in opts], 10),
                         named([at(r, 64) for r in OBS_RISKS], OBS_RISKS)], 'each option at 1x |\nright: mixed up with?'),
            ('', [named([tiled(o, 3, 128) for o in opts], [o.split('_')[-1] + ' 3x3 at 1x' for o in opts], 10)],
             'repeats?')]
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Obsidian candidates: each option at 1x with the dark blocks it may be mixed up with (64 px), then each '
              'option as a 3x3 at 1x (repeats?)', width)
    for r in rows: s.row(*r)
    s.save('obs_1_candidates.png')


def obs_neighbours(opts):
    """Every option as a 2-block layer in each host: 32 px day | 16 px day | 16 px cave light x0.45."""
    rows = [(o, [named([wall(band(h, o, 4, 5), 32) for h in OBS_HOSTS], OBS_HOSTS),
                 _hcat([wall(band(h, o, 4, 5), 16) for h in OBS_HOSTS], 4),
                 _hcat([wall(band(h, o, 4, 5), 16, .45) for h in OBS_HOSTS], 4)], _lines(OBS_HOSTS)) for o in opts]
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Obsidian as a 2-block layer inside its neighbours: 32 px day | 16 px day | 16 px cave light x0.45', width)
    for r in rows: s.row(*r)
    return s


def _obs_cone(o, w=34, h=16):
    """A volcano flank cut face on (V6v S2b): basalt cone, tuff at the foot, ash on the upper cone, obsidian on the
    crater rim and in small nests in the basalt and tuff."""
    g = [[None] * w for _ in range(h)]
    top = [max(2, min(h - 2, round(2 + abs(x - 9) * .75))) for x in range(w)]
    for x in range(w):
        for y in range(top[x], h):
            g[y][x] = 'tuff' if x > 22 or y > 12 else 'basalt'
        g[top[x]][x] = 'ash' if x < 22 else GRASS
    for x in range(7, 12): g[top[x]][x] = None  # the crater
    for x, y in ((6, 3), (12, 3), (7, 4), (11, 4), (8, 5), (9, 5), (10, 5)): g[y][x] = o  # rim and crater floor
    for cx, cy in ((4, 9), (15, 10), (26, 13)):  # nests of 2-4 blocks
        for dx, dy in ((0, 0), (1, 0), (0, 1)): g[cy + dy][cx + dx] = o
    return g


def _obs_cave(o, w=30, h=12):
    """A deep-slate cave with a lava pool and a water pool: obsidian where they touch, a lava fall cooled to a crust."""
    g = [['deepslate'] * w for _ in range(h)]
    for y in range(2, 8):
        for x in range(2, w - 2): g[y][x] = None
    for x in range(4, 14): g[8][x] = 'lava'; g[9][x] = 'lava'
    for x in range(16, 26): g[8][x] = 'water'
    for x in (14, 15): g[8][x] = o; g[9][x] = o
    for x in range(12, 16): g[7][x] = o  # the crust where the lava spilled toward the water
    for x in range(26, 28): g[8][x] = 'stone'
    return g


def obs_scenes(opts):
    rows = []
    for o in opts:
        for name, g, bg in (('cone', _obs_cone(o), SKY), ('cave', _obs_cave(o), (78, 80, 90))):
            light = 1.0 if name == 'cone' else .6  # the cave air a lit grey, so the black crust reads against it
            rows.append((f"{o.split('_')[-1]} {name}", [scene(g, 24, bg, light), scene(g, 12, bg, light), scene(g, 12, bg, .45)],
                         ('crater rim + nests\nin basalt/tuff' if name == 'cone' else 'lava meets water\n(cave light x0.6)')
                         + '\n24 | 12 | 12 cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Obsidian mock scenes: 24 px ~40 blocks | 12 px ~80 | 12 px cave light x0.45', width)
    for r in rows: s.row(*r)
    return s


def obs_family(opts):
    names = OBS_RISKS[:4] + ['tuff', 'ash', 'stone', 'lava']
    rows = [(o.split('_')[-1], [named([at(n, 40) for n in [o] + names], [o.split('_')[-1]] + names, 12),
                                named([at(n, 20) for n in [o] + names], [''] * (len(names) + 1), 6),
                                named([at(n, 20, .45) for n in [o] + names], [''] * (len(names) + 1), 6)], '') for o in opts]
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Obsidian with the darks and the volcano blocks (option first): 40 px | 20 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the Sinter voxel (voxel session, 2026-12-17; DEC-829) -------------------------------------------
# Sinter (geyserite), the grey-white silica crust of the geyser cones and the geothermal field ground (V6v S4).
# Travertine (cream) stays for the hot-spring pools and terraces. Sinter must read apart from travertine, ash, tuff,
# snow and the whites. SINPICK['sinter'] is the tile (SINPICK['sinter_top'] its top); --pick sinter=<tile> swaps it.
# With --options every sinter_<code> in the candidate dir is shown (a sinter_<code>_top is that option's top face).
SINPICK = {'sinter': 'sinter', 'sinter_top': 'sinter_top'}
SINPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in SINPICK))
SIN_RISKS = ['travertine', 'ash', 'tuff', 'basalt', 'snow', 'sulfur', 'gypsum', 'marble', 'diorite', 'calcite', 'chalk',
             'limestone', 'crystal_quartz']
SIN_HOSTS = ['basalt', 'tuff', 'ash', 'travertine', 'stone', 'dirt', 'snow']


def _sin_top(o):
    return o + '_top' if os.path.exists(os.path.join(EXTRA or '', o + '_top.png')) else o


def sin_candidates(opts):
    faces = [n for o in opts for n in ([o, _sin_top(o)] if _sin_top(o) != o else [o])]
    rows = [('options', [named([at(o, 128) for o in faces], [o.split('_', 1)[-1] for o in faces], 10)],
             'each option at 1x\n(_top = its top face)'),
            ('mixed up with?', [named([at(r, 64) for r in SIN_RISKS], SIN_RISKS)], 'the light and volcano\nblocks, 64 px'),
            ('', [named([tiled(o, 3, 128) for o in opts], [o.split('_')[-1] + ' 3x3 at 1x' for o in opts], 10)], 'repeats?')]
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Sinter candidates: each option at 1x, the blocks it may be mixed up with (64 px), then each option as a '
              '3x3 at 1x (repeats?)', width)
    for r in rows: s.row(*r)
    s.save('sin_1_candidates.png')


def sin_neighbours(opts):
    """Every option as a 2-block layer in each host and in every white: 32 px day | 16 px day | 16 px cave x0.45."""
    rows = []
    for o in opts:
        for tag, hosts in (('', SIN_HOSTS), (' in whites', WHITES)):
            rows.append((o.split('_')[-1] + tag, [named([wall(band(h, o, 4, 5), 32) for h in hosts], hosts),
                                                 _hcat([wall(band(h, o, 4, 5), 16) for h in hosts], 4),
                                                 _hcat([wall(band(h, o, 4, 5), 16, .45) for h in hosts], 4)], _lines(hosts)))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Sinter as a 2-block layer inside its neighbours and every white: 32 px day | 16 px day | 16 px cave light x0.45',
              width)
    for r in rows: s.row(*r)
    return s


def _sin_field(o, w=36, h=14):
    """A geothermal field face on (V6v S4): grass and dirt round it, sinter field ground with a calm edge, a geyser
    cone of sinter with its vent, a hot-spring pool on a travertine bed with a travertine rim, travertine terraces
    downhill and sulfur crusts near the spring."""
    g = [[None] * w for _ in range(h)]; ground = 7
    for x in range(w):
        for y in range(ground, h): g[y][x] = 'stone' if y > ground + 3 else 'dirt'
        g[ground][x] = GRASS
    for x in range(3, 32):  # the field ground: sinter 1-2 deep, a calm edge
        g[ground][x] = o
        if 5 <= x <= 29: g[ground + 1][x] = o
    for i, (x0, x1) in enumerate(((5, 15), (6, 14), (7, 13), (8, 12))):  # the cone, 4 high, a vent hole on top
        for x in range(x0, x1 + 1): g[ground - 1 - i][x] = o
    g[ground - 4][10] = g[ground - 3][10] = None
    for x in range(18, 25):  # the pool: water on a travertine bed, a travertine rim
        g[ground][x] = 'water'; g[ground + 1][x] = 'travertine'
    g[ground - 1][17] = g[ground - 1][25] = 'travertine'; g[ground][17] = g[ground][25] = 'travertine'
    for k, x in enumerate(range(26, 32)):  # terraces downhill, step pools with a travertine lip
        y = ground + 1 + k // 3
        for yy in range(ground, y): g[yy][x] = None
        g[y][x] = 'water' if k % 3 else 'travertine'; g[y + 1][x] = 'travertine'
    for x in range(32, w):  # the slope back up to the grass
        g[ground][x] = None; g[ground + 1][x] = GRASS
    g[ground][16] = g[ground - 1][16] = 'sulfur'; g[ground][26] = 'sulfur'
    return g


def _sin_field_top(top, w=24, h=12):
    """The field from above (top faces): grass round it, a sinter patch with a calm edge, a pool with a travertine
    rim, sulfur specks near the spring, the geyser cone's top ring round its vent."""
    rnd = random.Random(7); g = [['grass_top'] * w for _ in range(h)]
    for y in range(h):
        for x in range(w):
            if ((x - 11.5) / 9.5) ** 2 + ((y - 5.5) / 4.6) ** 2 < 1 + .12 * math.sin(x * .9 + y * 1.7): g[y][x] = top
    for y in range(4, 8):
        for x in range(13, 18): g[y][x] = 'travertine' if y in (4, 7) or x in (13, 17) else 'water'
    for x, y in ((12, 5), (12, 6), (18, 6)): g[y][x] = 'sulfur'
    g[5][6] = None  # the vent
    return g


def sin_scenes(opts):
    rows = []
    for o in opts:
        g = _sin_field(o); t = _sin_field_top(_sin_top(o) if OPTIONS else SINPICK['sinter_top'])
        rows.append((f"{o.split('_')[-1]} field", [scene(g, 24, SKY), scene(g, 12, SKY), scene(g, 12, SKY, .45)],
                     'cone + field ground,\ntravertine pool and\nterraces, sulfur\n24 | 12 | 12 cave'))
        rows.append((f"{o.split('_')[-1]} from above", [scene(t, 32, (20, 20, 24)), scene(t, 16, (20, 20, 24)),
                                                        scene(t, 16, (20, 20, 24), .45)],
                     'top faces: field ground\nin grass, pool, vent\n32 | 16 | 16 cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Sinter mock geothermal field (V6v S4): 24 px ~40 blocks | 12 px ~80 | 12 px cave light x0.45', width)
    for r in rows: s.row(*r)
    return s


def sin_family(opts):
    names = SIN_RISKS
    rows = [(o.split('_')[-1], [named([at(n, 40) for n in [o] + names], [o.split('_')[-1]] + names, 12),
                                named([at(n, 20) for n in [o] + names], [''] * (len(names) + 1), 6),
                                named([at(n, 20, .45) for n in [o] + names], [''] * (len(names) + 1), 6)], '') for o in opts]
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Sinter with the light and volcano blocks (option first): 40 px | 20 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the hot-spring voxels (voxel session, 2026-12-17; DEC-834/835) ----------------------------------
# The V6v S4b colour springs after Grand Prismatic: a deep blue centre, a turquoise shallow rim, a yellow and an
# orange-red microbial mat ring that fray outward, on pale sinter. DEC-119/738 keep every water one blue, so the
# turquoise comes from the floor seen through normal water. HSPICK maps each voxel to its tile; --pick swaps them; with
# --options every <voxel>_<code> in the candidate dir is shown, set i = option i of every voxel.
# Water is drawn as the surface shader draws it from above (TransparentVoxel.shader): the biome water colour carrying the
# water tile's light and dark, alpha 0.6 x the tile's alpha, rising toward 0.9 over 8 blocks of depth behind the surface
# (the view ray at ~50 degrees crosses ~1.3 x the depth), blended in linear light. A stand-in; the in-game wall decides.
HSPICK = {'mat_yellow': 'mat_yellow', 'mat_orange': 'mat_orange', 'spring_floor': 'spring_floor'}
HSPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in HSPICK))
HS_RISKS = {'mat_yellow': ['sulfur', 'coral_yellow', 'raw_gold', 'terracotta_yellow', 'crystal_citrine', 'sponge', 'sand'],
            'mat_orange': ['terracotta_orange', 'redsand', 'sandstone_red_top', 'laterite', 'wood_red', 'cotton_red', 'lava'],
            'spring_floor': ['cactus_inside', 'cotton_green', 'coral_blue', 'ice', 'blue_ice', 'grass_top']}
HS_GROUND = ['sinter_top', 'sinter', 'travertine', 'sulfur', 'ash', 'snow']
WATER_RGB = (61, 117, 219)  # Plains' WaterColor (0.24, 0.46, 0.86); the land biomes' waters lie within +-0.08 of it


def _lin_np(a):
    import numpy as np
    a = np.asarray(a, float) / 255
    return np.where(a <= .04045, a / 12.92, ((a + .055) / 1.055) ** 2.4)


def _srgb_np(l):
    import numpy as np
    l = np.clip(l, 0, 1)
    return (np.where(l <= .0031308, l * 12.92, 1.055 * l ** (1 / 2.4) - .055) * 255).round().astype(np.uint8)


def water_over(im, depth, px):
    """im (blocks at px per block) seen from above through water: depth = rows of water depth per block (0 = dry), or
    one number for the whole image. The water tile's light/dark rides on the water colour, per block."""
    import numpy as np
    h, w = im.height // px, im.width // px
    d = np.array(depth, float) if not np.isscalar(depth) else np.full((h, w), float(depth))
    dpx = np.kron(d, np.ones((px, px)))[:im.height, :im.width]
    wt = at('water', px); wrgb = np.asarray(wt.convert('RGB'), float); wa = np.asarray(wt.getchannel('A'), float) / 255
    lum = lambda c: c[..., 0] * .2126 + c[..., 1] * .7152 + c[..., 2] * .0722
    k = lum(_lin_np(wrgb)) / max(lum(_lin_np(wrgb).reshape(-1, 3).mean(0)), 1e-3)
    k = np.tile(k, (h, w))[:im.height, :im.width]; a0 = np.tile(.6 * wa, (h, w))[:im.height, :im.width]
    water = _lin_np(WATER_RGB)[None, None, :] * k[..., None]
    alpha = a0 + (np.maximum(a0, .9) - a0) * np.clip(dpx * 1.3 / 8, 0, 1)
    alpha = np.where(dpx > 0, alpha, 0)[..., None]
    # the bed's sky light: water loses a level every 3 blocks straight down (skyFallRate 3), 0.85 per level
    bed = _lin_np(np.asarray(im.convert('RGB'))) * (.85 ** np.floor(dpx / 3))[..., None]
    out = _srgb_np(alpha * water + (1 - alpha) * bed)
    return Image.fromarray(out).convert('RGBA')


def _hs_code(o):
    return o.rsplit('_', 1)[-1] if o not in HSPICK else 'pick'


def hs_candidates(opts):
    rows = []
    for key, os_ in opts:
        rows.append((key, [named([at(o, 128) for o in os_], [_hs_code(o) for o in os_], 10)], 'each option at 1x'))
        rows.append(('', [named([tiled(o, 3, 64) for o in os_], [_hs_code(o) + ' 3x3' for o in os_], 10)], 'repeats?\n3x3 at 64 px'))
        rows.append(('mixed up with?', [named([at(r, 64) for r in HS_RISKS[key]], HS_RISKS[key])], 'closest by dE\nand by family'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Hot-spring voxel candidates: each option at 1x, a 3x3 at 64 px (repeats?), the blocks it may be mixed up '
              'with', width)
    for r in rows: s.row(*r)
    s.save('hs_1_candidates.png')


def hs_water(floors):
    """Each spring floor dry and under 1, 2, 3 and 6 blocks of water (2x2 blocks at 48 px), next to sinter and
    travertine under the same water (the deep centre's bed) and the water over a deep pool."""
    depths = (0, 1, 2, 3, 6); rows = []
    for f in floors + ['sinter_top', 'travertine']:
        ims = [water_over(wall([[f] * 2] * 2, 48), dd, 48) for dd in depths]
        rows.append((_hs_code(f) if f in floors else f, [named(ims, ['dry' if dd == 0 else f'{dd} deep' for dd in depths], 8)], ''))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Spring floor from above through normal water: dry | 1 | 2 | 3 | 6 deep', width)
    for r in rows: s.row(*r)
    return s


def _hs_ring(p, n=33, seed=3):
    """The colour spring from above: (tiles, water depth) grids. Deep blue centre (r < 3.5, sinter bed 6-10 deep), the
    turquoise rim (spring floor 1-2 deep), the yellow then the orange-red mat ring, both frayed, orange runoff fingers
    out over the sinter, the sinter ground, grass round it."""
    rnd = random.Random(seed); c = (n - 1) / 2
    ph = [rnd.uniform(0, math.tau) for _ in range(6)]
    fingers = [rnd.uniform(0, math.tau) for _ in range(3)]
    g = [['grass_top'] * n for _ in range(n)]; dep = [[0] * n for _ in range(n)]
    for y in range(n):
        for x in range(n):
            dx, dy = x - c, y - c; r = math.hypot(dx, dy); a = math.atan2(dy, dx)
            wob = lambda k, amp: amp * math.sin(k * a + ph[k % 6]) + .5 * amp * math.sin((k + 3) * a + ph[(k + 2) % 6])
            fray = (rnd.random() - .5) * 1.2
            fin = max(0.0, max(math.cos(a - f) for f in fingers) - .985) * 130  # narrow runoff fingers, 0..2
            if r < 3.5 + wob(3, .3): g[y][x] = 'sinter_top'; dep[y][x] = 10 if r < 2 else 6
            elif r < 6.5 + wob(4, .4): g[y][x] = p['spring_floor']; dep[y][x] = 2 if r < 5 else 1
            elif r < 9.5 + wob(5, .6) + .5 * fray: g[y][x] = p['mat_yellow']
            elif r < 12 + wob(3, .5) + fray + fin: g[y][x] = p['mat_orange']
            elif r < 15 + wob(2, .6) + .6 * fray: g[y][x] = 'sinter_top'
    return g, dep


def _hs_section(p, w=33, h=11):
    """The spring cut through its middle, face on: the bowl with water, the turquoise rim's bed, the mats as one-block
    films on the sinter, grass and dirt round it (sides of the blocks)."""
    g = [[None] * w for _ in range(h)]; dep = [[0] * w for _ in range(h)]; top = 4; c = (w - 1) / 2
    for x in range(w):
        for y in range(top, h): g[y][x] = 'stone' if y > top + 3 else 'dirt'
        r = abs(x - c)
        if r > 15: g[top][x] = GRASS; continue
        for y in range(top, top + 2): g[y][x] = 'sinter'
        if r < 3.5:
            for y in range(top, top + 4): g[y][x] = None; dep[y][x] = 3
            g[top + 4][x] = 'sinter'
        elif r < 6.5:
            g[top][x] = None; dep[top][x] = 1; g[top + 1][x] = p['spring_floor']
        elif r < 9.5: g[top][x] = p['mat_yellow']
        elif r < 12.5: g[top][x] = p['mat_orange']
    return g, dep


def _hs_draw(g, dep, px, bg, light=1.0):
    im = scene(g, px, bg)
    im = water_over(im, dep, px)
    if light != 1.0: im = im.point(lambda v: int(v * light)); im.putalpha(255)
    return im


def hs_rings(sets):
    rows = []
    for t, p in sets:
        codes = '/'.join(_hs_code(p[k]) for k in ('spring_floor', 'mat_yellow', 'mat_orange'))
        g, d = _hs_ring(p); sg, sd = _hs_section(p)
        rows.append((f'{t}: {codes}', [_hs_draw(g, d, 16, (20, 20, 24)), _hs_draw(g, d, 8, (20, 20, 24)),
                                       _hs_draw(g, d, 8, (20, 20, 24), .6)],
                     'from above\n16 px ~45 blocks\n| 8 px ~90 | 8 px dusk'))
        rows.append(('', [_hs_draw(sg, sd, 16, SKY), _hs_draw(sg, sd, 8, SKY)], 'cut through the middle\n16 | 8 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Colour spring mock-up (V6v S4b): deep blue centre -> turquoise rim -> yellow mat -> orange-red mat -> '
              'sinter -> grass; set = floor/yellow/orange', width)
    for r in rows: s.row(*r)
    return s


def hs_family(p):
    names = [p['spring_floor'], p['mat_yellow'], p['mat_orange']] + HS_GROUND
    deep = water_over(wall([['sinter_top']], 40), 6, 40)
    lab = [_hs_code(n) if n in p.values() else n for n in names] + ['water (deep)']
    rows = [('day', [named([at(n, 40) for n in names] + [deep], lab, 12)], ''),
            ('20 px', [named([at(n, 20) for n in names] + [deep.resize((20, 20), Image.BOX)], [''] * len(lab), 6)], ''),
            ('cave x0.45', [named([at(n, 20, .45) for n in names], [''] * len(names), 6)], '')]
    for key in ('mat_yellow', 'mat_orange', 'spring_floor'):
        hosts = HS_GROUND + [r for r in HS_RISKS[key] if r not in HS_GROUND][:3]
        rows.append((f'{_hs_code(p[key])} layer', [named([wall(band(hh, p[key], 4, 5), 24) for hh in hosts], hosts)],
                     'a 2-block layer in\nthe ground blocks and\nits 3 closest look-alikes'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Hot-spring voxels with the geothermal ground, snow and the water: 40 px | 20 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the bleached log (voxel session, 2026-12-18; V6v S4b dead fringe) --------------------------------
# std:LogBleached, the bark-less, sun-bleached trunk of the dead trees round the geothermal colour-spring fields
# (Norris: dead lodgepole pines on the white sinter). One top/side log on the Kenney trunk like the other logs. It must
# read as wood, not stone, and apart from birch, petrified wood, sinter and the light rocks. LBPICK['log_bleached'] is
# the side (LBPICK['log_bleached_top'] its top); --pick log_bleached=<tile> swaps it. With --options every
# log_bleached_<code> in the candidate dir is shown (log_bleached_<code>_top is that option's top face).
LBPICK = {'log_bleached': 'trunk_bleached_side', 'log_bleached_top': 'trunk_bleached_top'}  # LB5
LBPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in LBPICK))
LB_RISKS = ['trunk_white_side', 'trunk_white_top', 'trunk_acacia_side', 'trunk_side', 'trunk_pine_side',
            'petrified_wood_side', 'petrified_wood_top', 'sinter', 'sinter_top', 'travertine', 'ash', 'limestone',
            'granite', 'coarse_dirt']
LB_LOGS = [('oak', 'trunk_side', 'trunk_top'), ('birch', 'trunk_white_side', 'trunk_white_top'),
           ('spruce', 'trunk_spruce_side', 'trunk_spruce_top'), ('pine', 'trunk_pine_side', 'trunk_pine_top'),
           ('acacia', 'trunk_acacia_side', 'trunk_acacia_top'), ('cherry', 'trunk_cherry_side', 'trunk_cherry_top'),
           ('petrified', 'petrified_wood_side', 'petrified_wood_top')]


def _lb_top(o):
    return o + '_top' if EXTRA and os.path.exists(os.path.join(EXTRA, o + '_top.png')) else LBPICK['log_bleached_top']


def _lb_code(o):
    return o.split('_')[-1] if o.startswith('log_bleached_') else 'pick'


def lb_candidates(opts):
    rows = [(_lb_code(o), [named([at(o, 128), at(_lb_top(o), 128)], ['side', 'top'], 10),
                           named([tiled(o, 3, 64)], ['side 3x3 at 64 px'])], 'side and top at 1x,\nside 3x3 (repeats?)')
            for o in opts]
    rows.append(('mixed up with?', [named([at(r, 64) for r in LB_RISKS], LB_RISKS)], 'logs, sinter and the\nlight rocks, 64 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Bleached log candidates: side and top at 1x, the side as a 3x3, then the blocks it may be mixed up with',
              width)
    for r in rows: s.row(*r)
    s.save('lb_1_candidates.png')


def lb_logs(opts):
    """Every option next to every log: tops from above, 3 standing sides, a lying side (turned 90 degrees)."""
    rows = []
    for o in opts:
        line = [(_lb_code(o).upper(), o, _lb_top(o))] + LB_LOGS
        g = [[t for _, _, t in line], [None] * len(line)] + [[sd for _, sd, _ in line] for _ in range(3)]
        g += [[None] * len(line), [f'{sd}@90' for _, sd, _ in line]]
        rows.append((_lb_code(o), [scene(g, 48, BG), scene(g, 24, BG), scene(g, 12, BG), scene(g, 12, BG, .45)],
                     'top | 3 sides | lying\noption, oak, birch, spruce,\npine, acacia, cherry,\npetrified wood\n'
                     '48 | 24 | 12 | 12 cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Bleached log next to every log (and petrified wood): tops, standing sides, lying side; 48, 24, 12 px, cave x0.45',
              width)
    for r in rows: s.row(*r)
    return s


def _lb_snag(g, log, x, base, h, stubs):
    """A dead tree: a bare trunk h blocks high on row `base`, with stub branches (dx, height) one block long, lying."""
    for i in range(h): g[base - 1 - i][x] = log
    for dx, hh in stubs: g[base - 1 - hh][x + dx] = log + '@90'


def _lb_fringe(o, w=40, h=14):
    """The dead fringe face on (S4b pick A): the sinter plain on the left, then zone 1 (sinter patches in coarse dirt, no
    plants), zone 2 (coarse dirt and grass, dead grass and bushes, dead trees), zone 3 (grass, dry grass, live pines)."""
    g = [[None] * w for _ in range(h)]; ground = 11
    for x in range(w):
        g[ground][x] = 'sinter' if x < 8 else ('coarse_dirt' if x < 22 else GRASS)
        for y in range(ground + 1, h): g[y][x] = 'dirt'
    for x in (9, 12, 15, 25, 27, 30): g[ground][x] = 'sinter' if x < 16 else 'coarse_dirt'
    for x in (17, 19, 24, 28, 31): g[ground - 1][x] = 'grass_brown'
    for x in (21, 26): g[ground - 1][x] = 'dead_bush'
    for x in (33, 36, 38): g[ground - 1][x] = 'grass_tan'
    _lb_snag(g, o, 18, ground, 8, [(-1, 5), (1, 3)])
    _lb_snag(g, o, 23, ground, 5, [(1, 3)])
    _lb_snag(g, o, 29, ground, 7, [(-1, 4)])
    _lb_snag(g, o, 32, ground, 4, [])
    for x0, hh in ((35, 7), (39, 6)):
        for (x, y), n in tree('trunk_pine_side', 'leaves_transparent', x0, hh, ground).items():
            if 0 <= x < w and 0 <= y < ground: g[y][x] = n
    return g


def _lb_fringe_top(top, w=24, h=12):
    """The fringe from above: sinter plain, coarse dirt with sinter patches, grass, dead-tree tops (single trunks) and
    two live crowns."""
    g = [['grass_top'] * w for _ in range(h)]
    for y in range(h):
        for x in range(w):
            if x < 5 + (y % 3 == 0): g[y][x] = 'sinter_top'
            elif x < 13 + (y * 7 % 3) - 1: g[y][x] = 'sinter_top' if (x * 5 + y * 3) % 11 == 0 and x < 9 else 'coarse_dirt'
    for x, y in ((9, 3), (11, 8), (14, 2), (16, 6), (15, 10), (18, 4)): g[y][x] = top
    for cx, cy in ((21, 3), (21, 9)):
        for y in range(cy - 1, cy + 2):
            for x in range(cx - 1, cx + 2): g[y][x] = 'leaves_transparent'
    return g


def lb_scenes(opts):
    rows = []
    for o in opts:
        g = _lb_fringe(o); t = _lb_fringe_top(_lb_top(o))
        rows.append((f'{_lb_code(o)} fringe', [scene(g, 24, SKY), scene(g, 12, SKY), scene(g, 12, SKY, .45)],
                     'sinter | zone 1 | zone 2\ndead trees | zone 3 live\npines; 24 | 12 | 12 cave'))
        rows.append((f'{_lb_code(o)} from above', [scene(t, 32, BG), scene(t, 16, BG), scene(t, 16, BG, .45)],
                     'trunk tops in coarse dirt,\nsinter, grass; 2 crowns\n32 | 16 | 16 cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Bleached log in a dead fringe mock-up (V6v S4b pick A): 24 px ~40 blocks | 12 px ~80 | 12 px cave light x0.45',
              width)
    for r in rows: s.row(*r)
    return s


def lb_family(opts):
    names = LB_RISKS
    rows = []
    for o in opts:
        first = [o, _lb_top(o)]; lab = [_lb_code(o), 'top'] + names
        rows.append((_lb_code(o), [named([at(n, 40) for n in first + names], lab, 12),
                                   named([at(n, 20) for n in first + names], [''] * len(lab), 6),
                                   named([at(n, 20, .45) for n in first + names], [''] * len(lab), 6)], ''))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Bleached log (side, top) with its look-alikes: 40 px | 20 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the V6c mossy and ice cave voxels (voxel session, 2026-12-19; DEC-893...896) ----------------------
# Moss carpet (a Layer: the top shows the whole tile, the side its bottom two texels), rooted dirt (the root column of a
# rooted tree above a mossy cave), hanging roots and glow-worm threads (hanging from the ceiling on the cross), icicle
# and pointed basalt (drawn pointing up; the #u variant hangs, turned 180 degrees about Z). Tiles in VC_TALL are on the
# tall cross (two blocks). VCPICK holds the shipped tiles; --pick swaps them; --options shows every <key>_<code>.
VCPICK = {'moss_carpet': 'moss_top', 'rooted_dirt': 'rooted_dirt', 'hanging_roots': 'hanging_roots',
          'glow_worm_threads': 'glow_worm_threads', 'icicle': 'icicle', 'pointed_basalt': 'pointed_basalt'}
VCPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in VCPICK))
VC_TALL = {'icicle_IS1'}
VC_POINTED = ('icicle', 'pointed_basalt')
VC_RISKS = {'moss_carpet': ['moss_top', 'litter_top', 'leaves', 'lichen', 'wall_moss', 'dirt_moss'],
            'rooted_dirt': ['dirt', 'coarse_dirt', 'peat', 'mud', 'till', 'loess', 'trunk_side', 'gravel'],
            'hanging_roots': ['hanging_moss', 'hanging_moss_tip', 'dead_bush', 'vines', 'grass_brown', 'reeds_tint'],
            'glow_worm_threads': ['hanging_moss_tip', 'vines', 'sea_pickle4', 'grass_tan_tint'],
            'icicle': ['ice', 'packed_ice', 'blue_ice', 'snow', 'seagrass_tall', 'crystal_quartz'],
            'pointed_basalt': ['basalt', 'obsidian', 'tuff', 'deepslate', 'rock', 'black_sand']}
VC_GLOW = {'glow_worm_threads': ((2, 5, 6), 8)}  # the asset's (lightEmission, glow)
VC_DARK = (14, 14, 18)
VC_WALL = {'hanging_roots': 'stone', 'glow_worm_threads': 'stone', 'icicle': 'packed_ice', 'pointed_basalt': 'basalt'}


def _vc_key(name):
    return next((k for k in sorted(VCPICK, key=len, reverse=True) if name == VCPICK[k] or name.startswith(k + '_')), None)


def _vc_pieces(name):
    """(base, middle, frustum, tip) of a pointed voxel built from four pieces like PointedDripstone (icicle_IP1 ->
    icicle_base_IP1, icicle_IP1, icicle_frustum_IP1, icicle_tip_IP1), or None for a single sprite."""
    k = _vc_key(name)
    if k not in VC_POINTED: return None
    pc = tuple(name.replace(k, k + sfx, 1) for sfx in ('_base', '', '_frustum', '_tip'))
    try:
        for t in pc: tile(t)
    except FileNotFoundError:
        return None
    return pc


def _vc_column(g, x, y, name, n, hang):
    """A pointed voxel n blocks long into grid g: from the ceiling cell y down (hang) or from the floor cell y up.
    Pieces like PointedDripstone: tip | frustum, tip | base, frustum, tip | base, middle x (n - 3), frustum, tip;
    a single sprite is one cell. Odd columns are drawn mirrored (the Cross model's random turn, one per column)."""
    pc = _vc_pieces(name); m = 'm' if x % 2 else ''
    if not pc: g[y][x] = (name, ('u' if hang else 'f') + m); return
    base, mid, fru, tip = pc
    seq = [tip] if n == 1 else [fru, tip] if n == 2 else [base] + [mid] * (n - 3) + [fru, tip]
    for i, t in enumerate(seq): g[y + i if hang else y - i][x] = (t, ('u' if hang else 'f') + m)


def _vc_code(name):
    return name.split('_')[-1] if _vc_key(name) and name.startswith(_vc_key(name) + '_') else 'pick'


def _vc_sprite(name, px, mode):
    """A cross sprite as it stands: tall ones two cells high; mode 'u' = the hanging #u variant (turned 180 degrees)."""
    t = tile(name)
    if name in VC_TALL: t = t.resize((t.width, 2 * t.height), Image.NEAREST)
    if mode.startswith('u'): t = t.rotate(180)
    if mode.endswith('m'): t = t.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
    return t.resize((px, px * t.height // t.width), Image.BOX)


def vc_scene(grid, px, light=1.0, glow=None, bg=VC_DARK, back=None, rows=None, back_f=.55):
    """A cave face on. Cells: a tile name, ('layer', tile) = a 2-texel layer on the floor (its side: the tile's bottom
    rows), (tile, 'u') = a pointed sprite hanging (tall: down into the cell below), (tile, 'f') = standing (tall: up
    into the cell above). back: the rock tile seen behind open and sprite cells in `rows` (y0, y1) (the cave's far
    wall, x0.55). light: the ambient; glow {key: (emission rgb, glow)}: those cells give block light that falls by 1
    per block (Manhattan), smoothed between cell centres like the vertex light, and are drawn x (1 + glow / 8), like
    the engine's calc_glow()."""
    import numpy as np
    h, w = len(grid), max(len(r) for r in grid)
    base = Image.new('RGBA', (w * px, h * px), bg + (255,))
    gl = lambda c: glow.get(_vc_key(c)) if glow and isinstance(c, str) else None
    emit = [(x, y, gl(c)[0]) for y, r in enumerate(grid) for x, c in enumerate(r) if gl(c)]
    L = np.full((h, w, 3), float(light))
    for y in range(h):
        for x in range(w):
            c = grid[y][x]
            if isinstance(c, str) and tile(c).getextrema()[3][0] == 255: continue  # block light shows on open cells only
            for ex, ey, e in emit:
                d = abs(ex - x) + abs(ey - y)
                L[y, x] = np.maximum(L[y, x], [(v - d) / 15 for v in e])
    y0, y1 = rows if rows else (0, h)
    glowing = []
    for y, row in enumerate(grid):
        for x, c in enumerate(row):
            name = c[1] if isinstance(c, tuple) and c[0] == 'layer' else c[0] if isinstance(c, tuple) else c
            opaque = isinstance(c, str) and tile(c).getextrema()[3][0] == 255
            if back and y0 <= y < y1 and not opaque:
                t = at(back, px).point(lambda v: int(v * back_f)); t.putalpha(255); base.alpha_composite(t, (x * px, y * px))
            if not c: continue
            if isinstance(c, tuple) and c[0] == 'layer':
                t = at(c[1], px); k = max(1, px // 8); t = t.crop((0, px - k, px, px)); pos = (x * px, y * px + px - k)
            elif isinstance(c, tuple):
                t = _vc_sprite(c[0], px, c[1]); pos = (x * px, y * px + px - t.height if c[1].startswith('f') else y * px)
            else:
                t = at(c, px); pos = (x * px, y * px)
            if gl(name): glowing.append((t, pos, [min(1.0, v) * (1 + gl(name)[1] / 8) for v in L[y, x]]))
            else: glowing.append((t, pos, None))
    # light: the scene times the smooth light map; glowing sprites on top, at their cell's light x glow
    later = Image.new('RGBA', base.size, (0, 0, 0, 0))
    for t, pos, f in glowing:
        if f is None: later.alpha_composite(t, pos)
    base.alpha_composite(later)
    if (L != 1.0).any():
        big = np.stack([np.asarray(Image.fromarray(L[..., i].astype(np.float32), 'F').resize(base.size, Image.BILINEAR))
                        for i in range(3)], -1)
        a = np.asarray(base).astype(float); a[..., :3] = np.clip(a[..., :3] * big, 0, 255)
        base = Image.fromarray(a.astype(np.uint8), 'RGBA')
    for t, pos, f in glowing:
        if f is None: continue
        r_, g_, b_, a_ = t.split()
        base.alpha_composite(Image.merge('RGBA', [ch.point(lambda v, k=k: min(255, int(v * k))) for ch, k in
                                                  zip((r_, g_, b_), f)] + [a_]), pos)
    return base


def _vc_mossy(p, w=18, h=12):
    """A mossy cave under a rooted tree: surface grass and dirt with an oak, the root column of rooted dirt down to the
    cave ceiling, hanging roots under it, glow-worm threads on the ceiling, a moss carpet over the stone floor with moss,
    mud and clay patches, mushrooms and a fern."""
    g = [[None] * w for _ in range(h)]
    for x in range(w):
        g[2][x] = GRASS; g[3][x] = 'dirt'
        for y in range(4, h): g[y][x] = 'stone'
    g[0][5] = g[1][5] = 'trunk_side'
    for x in range(4, 7): g[0][x] = 'leaves_transparent'
    g[0][5] = 'trunk_side'
    for y in range(3, 6): g[y][5] = p['rooted_dirt']
    g[5][4] = g[5][6] = p['rooted_dirt']
    for y in range(6, 10):
        for x in range(1, w - 1): g[y][x] = None
    for x in (4, 5, 6): g[6][x] = p['hanging_roots']
    for x in (9, 10, 12, 14, 15): g[6][x] = p['glow_worm_threads']
    for x in range(1, w - 1):
        g[9][x] = ('layer', p['moss_carpet']) if x not in (8, 9, 12) else None
        g[10][x] = 'moss_top' if x in (3, 4) else 'mud' if x in (13, 14) else 'clay_grey' if x in (8, 9) else 'stone'
    g[9][12] = 'mushroom_brown'; g[9][2] = 'grass2'
    return g


def _vc_ice(p, w=18, h=9):
    """A shallow ice cave: snow and stone above, packed ice and ice crusts, icicles hanging from the ceiling (tall ones
    two blocks down), a few standing on the ice floor."""
    g = [[None] * w for _ in range(h)]
    for x in range(w):
        g[0][x] = 'snow'
        for y in range(1, h): g[y][x] = 'stone'
    for y in range(3, 7):
        for x in range(1, w - 1): g[y][x] = None
    for x in range(1, w - 1):
        g[2][x] = 'packed_ice' if x % 5 else 'ice'; g[7][x] = 'ice' if x % 4 else 'packed_ice'
    for x, n in ((2, 2), (3, 1), (5, 3), (8, 2), (9, 1), (11, 2), (13, 3), (14, 1)): _vc_column(g, x, 3, p['icicle'], n, True)
    for x, n in ((4, 1), (10, 2), (15, 1)): _vc_column(g, x, 6, p['icicle'], n, False)
    return g


def _vc_volcanic(p, w=18, h=9):
    """A volcanic cave: basalt and tuff, pointed basalt hanging from the ceiling, a few standing on the floor."""
    g = [[None] * w for _ in range(h)]
    for x in range(w):
        for y in range(h): g[y][x] = 'tuff' if (x * 7 + y * 5) % 23 == 0 else 'basalt'
    for y in range(2, 7):
        for x in range(1, w - 1): g[y][x] = None
    for x, n in ((2, 1), (3, 2), (5, 1), (6, 2), (8, 3), (10, 1), (11, 2), (13, 1), (15, 2)):
        _vc_column(g, x, 2, p['pointed_basalt'], n, True)
    for x, n in ((4, 1), (9, 2), (14, 1)): _vc_column(g, x, 6, p['pointed_basalt'], n, False)
    g[1][7] = g[7][12] = 'obsidian'
    return g


def vc_candidates(opts):
    rows = []
    for key, os_ in opts:
        if not os_: continue
        sprite_ = key not in ('moss_carpet', 'rooted_dirt')
        if sprite_:
            pointed = key in VC_POINTED

            def hang(o):
                if not pointed: return [[o]]
                g = [[None] for _ in range(4)]; _vc_column(g, 0, 0, o, 4, True)
                return g[:1] + ([[None]] if o in VC_TALL else []) if not _vc_pieces(o) else g

            def label(o):
                if _vc_pieces(o): return _vc_code(o) + ' 4 pieces, #u'
                return _vc_code(o) + (' one voxel, 2 high' if o in VC_TALL else ' one voxel')
            wall_ = dict(back=VC_WALL[key], back_f=.8 if key == 'pointed_basalt' else .55)
            ims = [named([vc_scene(hang(o), 96, **wall_) for o in os_], [label(o) for o in os_], 10)]
            if pointed:
                def stand(o):
                    g = [[None], [None], [None]]; _vc_column(g, 0, 2, o, 3, False); return g
                ims.append(named([vc_scene(stand(o), 64, **wall_) for o in os_ if _vc_pieces(o)],
                                 ['standing 3 high'] * sum(1 for o in os_ if _vc_pieces(o)), 6))
        else:
            ims = [named([at(o, 128) for o in os_], [_vc_code(o) for o in os_], 10),
                   named([tiled(o, 3, 48) for o in os_], ['3x3'] * len(os_), 10)]
        ims.append(named([at(r, 48) for r in VC_RISKS[key]], VC_RISKS[key]))
        rows.append((key, ims, 'each option at 1x' + (' (hanging\nas the #u variant; tall =\n2 blocks)' if sprite_ else
                                                       ',\nthen 3x3 (repeats?)') + '\nright: mixed up with?'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6c mossy + ice cave voxels: candidates at 1x (sprites as they hang, on their cave wall at x0.55, basalt x0.8), the blocks '
              'as 3x3, then the existing tiles they could be mixed up with (48 px)', width)
    for r in rows: s.row(*r)
    s.save('vc_1_candidates.png')


def vc_caves(tag, p):
    rows = []
    for name, g, back, rows_, note in (('mossy', _vc_mossy(p), 'stone', (6, 10), 'rooted tree, root column,\nhanging roots, glow-worm\nthreads, moss carpet'),
                                ('ice', _vc_ice(p), 'packed_ice', (3, 7), 'icicles hanging and\nstanding on ice'),
                                ('volcanic', _vc_volcanic(p), 'basalt', (2, 7), 'pointed basalt hanging\nand standing')):
        kw = dict(glow=VC_GLOW, back=back, rows=rows_, back_f=.8 if name == 'volcanic' else .55)
        ims = [vc_scene(g, 40, 1.0, **kw), vc_scene(g, 20, 1.0, **kw), vc_scene(g, 40, .45, **kw)]
        if name == 'mossy': ims.append(vc_scene(g, 40, .06, **kw))
        rows.append((name, ims, note + '\n40 | 20 px lit |\n40 cave x0.45' +
                     (' |\n40 dark: glow-worm\nlight only (6, falls\n1 per block)' if name == 'mossy' else '')))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet(f'V6c caves face on, {tag}: 40 px ~25 blocks away, 20 px ~50, cave light x0.45, the mossy cave dark (only '
              'the glow-worm threads light it); open cells show the far wall at x0.55', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the V6c karst cave voxels (voxel session, 2026-12-19; DEC-890...892) -----------------------------
# Karst caves (DEC-575/577/579): Limestone walls, Flowstone floor sheets and wall patches, Dripstone as the speleothem
# base block (columns, stalagmite/stalactite pairs), PointedDripstone tips in clusters on ceiling ledges and floors.
# The PointedDripstone pieces are authored pointing up (base on the floor); the #u variant (top/bottom toggle, RotZ180)
# hangs from a ceiling, shown here as the sprite turned by 180 degrees. The pieces are cut-out sprites on the Cross
# model; a column of n blocks is the tip alone, frustum + tip, base + frustum + tip, or base, middle x (n - 3), frustum, tip
# (Minecraft's pieces). KAPICK maps each voxel to its tile; --pick dripstone=<tile>,... swaps them. With --options set i
# shows option i of every voxel: dripstone_DS<i>, flowstone_FL<i> (+ _top), pointed_dripstone[_tip|_frustum|_base]_PD<i>
# (a set without a frustum tile uses the middle in its place).
KAPICK = {'dripstone': 'dripstone', 'flowstone': 'flowstone', 'flowstone_top': 'flowstone',
          'pointed_tip': 'pointed_dripstone_tip', 'pointed_frustum': 'pointed_dripstone_frustum',
          'pointed': 'pointed_dripstone', 'pointed_base': 'pointed_dripstone_base'}
KAPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in KAPICK))
KA_RISKS = ['limestone', 'travertine', 'calcite', 'chalk', 'sinter', 'gypsum', 'ash', 'granite', 'till', 'tuff', 'loess',
            'sandstone', 'sand', 'rock_salt', 'terracotta_white', 'petrified_wood_top', 'stone', 'gravel']
KA_HOSTS = ['limestone', 'travertine', 'calcite', 'stone', 'deepslate', 'granite', 'tuff']
KA_CAVE = (52, 50, 56)  # cave air: dim, so the sprites read against it


def _ka_has(name):
    return any(os.path.exists(os.path.join(d, name + '.png')) for d in DIRS)


def ka_sets():
    """[(label, pick dict)]: the picks, or with --options option i of every voxel together (the recommended first)."""
    if not OPTIONS: return [('pick', dict(KAPICK))]
    sets = []
    for i in range(1, 10):  # a voxel with fewer options shows its option 1 in the later sets
        if not any(_ka_has(n) for n in (f'dripstone_DS{i}', f'flowstone_FL{i}', f'pointed_dripstone_PD{i}')): break
        ds = f'dripstone_DS{i}' if _ka_has(f'dripstone_DS{i}') else 'dripstone_DS1'
        fl = f'flowstone_FL{i}' if _ka_has(f'flowstone_FL{i}') else 'flowstone_FL1'
        pd = i if _ka_has(f'pointed_dripstone_PD{i}') else 1
        sets.append((f'set {i}', {'dripstone': ds, 'flowstone': fl,
                                  'flowstone_top': fl + '_top' if _ka_has(fl + '_top') else fl,
                                  'pointed_tip': f'pointed_dripstone_tip_PD{pd}', 'pointed': f'pointed_dripstone_PD{pd}',
                                  'pointed_frustum': f'pointed_dripstone_frustum_PD{pd}'
                                  if _ka_has(f'pointed_dripstone_frustum_PD{pd}') else f'pointed_dripstone_PD{pd}',
                                  'pointed_base': f'pointed_dripstone_base_PD{pd}'}))
    return sets


def ka_column(n):
    """The piece keys of a PointedDripstone column n blocks long, from its root (floor or ceiling) to its point."""
    if n <= 1: return ['pointed_tip']
    if n == 2: return ['pointed_frustum', 'pointed_tip']
    return ['pointed_base'] + ['pointed'] * (n - 3) + ['pointed_frustum', 'pointed_tip']


def ka_iso_column(p, pieces, px=64, hang=False, ground=None):
    """An isometric view of a PointedDripstone column (piece keys from the bottom, ka_column) standing on
    a ground block; hang=True turns the picture upside down (the #u variant seen from below, under a ceiling block)."""
    bs = _box(); n = len(pieces)
    c30 = math.cos(math.pi / 6); W = int(px * 2 * c30) + 2; H = int(px * (n + 1 + 2.2)) + 2
    im = Image.new('RGBA', (W, H), KA_CAVE + (255,)); y0 = H - int(px * 2.2) - 1
    if ground: im.alpha_composite(bs.render('cube', tile(ground), px), (0, y0 + px))
    for k, key in enumerate(pieces):
        im.alpha_composite(bs.render('cross', tile(p[key]), px), (0, y0 - k * px))
    return im.rotate(180) if hang else im


def ka_candidates(sets):
    rows = []
    for t, p in sets:
        ds, fl, ft = p['dripstone'], p['flowstone'], p['flowstone_top']
        code = lambda n: n.rsplit('_', 1)[-1]
        blocks = [at(ds, 128), at(fl, 128)] + ([at(ft, 128)] if ft != fl else [])
        names = [f'Dripstone {code(ds)}', f'Flowstone {code(fl)}'] + (['  its top'] if ft != fl else [])
        rows.append((t, [named(blocks, names, 10), named([tiled(ds, 3, 64), tiled(fl, 3, 64)], ['3x3', '3x3'], 10)],
                     'blocks at 1x,\nthen 3x3 at 64 px\n(repeats?)'))
        up = [p[k] for k in ka_column(5)][::-1]
        col = wall([[n] for n in up], 64); hang = wall([[n + '@180'] for n in up[::-1]], 64)
        keys = ['pointed_base', 'pointed', 'pointed_frustum', 'pointed_tip']
        sprites = named([at(p[k], 128) for k in keys], ['base', 'middle', 'frustum', 'tip'], 10)
        iso = [ka_iso_column(p, ka_column(5), 64, ground=ds), ka_iso_column(p, ka_column(3), 64, ground=ds),
               ka_iso_column(p, ka_column(2), 64, ground=ds), ka_iso_column(p, ka_column(1), 64, ground=ds),
               ka_iso_column(p, ka_column(4), 64, True, ground=ds)]
        rows.append((f'  Pointed {code(p["pointed"])}', [sprites, named([col, hang], ['up', 'hanging'], 10),
                     named(iso, ['5 high', '3 high', '2 high', 'tip', 'hanging 4'], 10)],
                     'Cross model (2 quads)\npieces at 1x | as a\ncolumn | 3D, the hanging\none seen from below'))
    rows.append(('mixed up with?', [named([at(r, 56) for r in KA_RISKS], KA_RISKS)], 'the light cave rocks\nand the browns, 56 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Karst cave voxels: Dripstone, Flowstone (blocks, 1x and 3x3) and PointedDripstone (base / middle / frustum / tip, '
              'up and hanging); set i = option i of every voxel', width)
    for r in rows: s.row(*r)
    return s


def vc_floor(sets):
    """The mossy floor from above: moss carpet over stone with moss blocks, mud, clay and stone gaps."""
    rows = []
    for tag, p in sets:
        g = [[p['moss_carpet']] * 14 for _ in range(8)]
        for x, y, t in ((3, 2, 'moss_top'), (4, 2, 'moss_top'), (4, 3, 'moss_top'), (9, 5, 'mud'), (10, 5, 'mud'),
                        (10, 6, 'clay_grey'), (0, 7, 'stone'), (1, 7, 'stone'), (13, 0, 'stone'), (7, 0, 'dirt')):
            g[y][x] = t
        rows.append((f'{tag} floor', [scene(g, 32, VC_DARK), scene(g, 16, VC_DARK), scene(g, 32, VC_DARK, .45)],
                     'from above: carpet with\nmoss block, mud, clay,\nstone, dirt; 32 | 16 | cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Moss carpet from above, next to the Moss block (3 cells top left), mud, clay, stone and dirt', width)
    for r in rows: s.row(*r)
    return s


def ka_neighbours(sets):
    """Dripstone as a 2-block layer in the cave rocks, Flowstone as a 2-block sheet on them (and on Dripstone):
    32 px day | 16 px day | 16 px cave light x0.45."""
    rows = []
    for t, p in sets:
        for key, hosts in (('dripstone', KA_HOSTS), ('flowstone', KA_HOSTS[:3] + [p['dripstone']] + KA_HOSTS[3:6])):
            o = p[key]; tag = ''
            rows.append((f"{o.rsplit('_', 1)[-1]}{tag}", [named([wall(band(h, o, 4, 5), 32) for h in hosts], hosts),
                                                          _hcat([wall(band(h, o, 4, 5), 16) for h in hosts], 4),
                                                          _hcat([wall(band(h, o, 4, 5), 16, .45) for h in hosts], 4)],
                         _lines(hosts)))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Dripstone and Flowstone as a 2-block layer next to the cave rocks they meet: 32 px day | 16 px day | '
              '16 px cave light x0.45', width)
    for r in rows: s.row(*r)
    return s


def _ka_hall(p, w=34, h=16):
    """A karst hall face on: Limestone round it, a Flowstone floor sheet (its top face up) and two wall patches, a
    Dripstone column (stacked shrinking discs, radius 2 at the foot and the root), a stalagmite and stalactite pair of
    Dripstone cones with tips, PointedDripstone fringes on the ceiling ledges and tips on the floor, a calcite rim. A
    third of the pointed columns is shown mirrored: in game a column turns by a hash of its place (random_rotation)."""
    L, D, F = 'limestone', p['dripstone'], p['flowstone']
    tip, base = p['pointed_tip'], p['pointed_base']
    col = lambda n, x=0: [p[k] + ('!' if (x * 7) % 3 == 1 else '') for k in ka_column(n)]  # some columns turned
    hang = lambda n: n + '@180'  # 'tile!@180': the mirrored tile turned
    g = [[L] * w for _ in range(h)]
    ceil = [3 if x < 12 else 2 if x < 22 else 4 for x in range(w)]  # ceiling ledges: the ceiling's lowest solid row
    floor = [12 if x < 9 else 13 if x < 26 else 12 for x in range(w)]  # the floor's top solid row
    for x in range(1, w - 1):
        for y in range(ceil[x] + 1, floor[x]): g[y][x] = None
    for y in range(4, 12): g[y][0] = L; g[y][w - 1] = L
    for x in range(3, 28):  # a flowstone sheet lying on the floor over the middle (the floor rises by one)
        floor[x] -= 1; g[floor[x]][x] = F
    for y in (6, 7, 8): g[y][w - 2] = F
    g[5][1] = g[6][1] = F
    for x in range(5, 9): g[ceil[x]][x] = F
    # the column at x 14..18: stacked discs, radius 2 at the foot, 1 over the lower and upper thirds, 0 at the waist
    top, bot = ceil[16] + 1, floor[16] - 1
    for y in range(top, bot + 1):
        d = min(y - top, bot - y)
        r = (2 if y == bot else 1) if d == 0 else 1 if d <= 2 else 0
        for x in range(16 - r, 17 + r): g[y][x] = D
    # a stalagmite (a Dripstone stump with tips) and a stalactite above it
    for x in (22, 23, 24): g[floor[x] - 1][x] = D
    g[floor[23] - 2][23] = D
    for k, pc in enumerate(col(3)): g[floor[23] - 3 - k][23] = pc
    g[floor[22] - 2][22] = tip; g[floor[24] - 2][24] = p['pointed_frustum']; g[floor[24] - 3][24] = tip
    g[ceil[23] + 1][23] = D; g[ceil[23] + 2][23] = hang(p['pointed_frustum']); g[ceil[23] + 3][23] = hang(tip)
    # fringes of pointed columns under the ceiling ledges (1-4 long), shorter ones on the floor
    for x, n in ((2, 2), (3, 1), (4, 4), (6, 1), (7, 3), (9, 1), (11, 2), (13, 1), (19, 3), (20, 1), (26, 1), (27, 4),
                 (28, 1), (30, 2), (31, 1)):
        for k, pc in enumerate(col(n, x)): g[ceil[x] + 1 + k][x] = hang(pc)
    for x, n in ((2, 1), (4, 2), (6, 1), (10, 1), (12, 3), (20, 1), (27, 1), (29, 2), (31, 1)):
        for k, pc in enumerate(col(n, x + 1)): g[floor[x] - 1 - k][x] = pc
    g[floor[8]][8] = 'calcite'; g[floor[8] - 1][8] = 'calcite'
    return g


def ka_hall(sets):
    rows = []
    for t, p in sets:
        g = _ka_hall(p)
        rows.append((t, [scene(g, 40, KA_CAVE), scene(g, 16, KA_CAVE)], 'face on: day light\n40 px | 16 px\n(2D: sprites face on)'))
        rows.append(('', [scene(g, 40, KA_CAVE, .45), scene(g, 16, KA_CAVE, .45)], 'cave light x0.45\n40 px | 16 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Mock karst hall: Limestone, Flowstone floor sheet and wall patches, a Dripstone column and cones, '
              'PointedDripstone fringes and floor tips, a calcite rim (40 px ~25 blocks | 16 px ~60)', width)
    for r in rows: s.row(*r)
    return s


def ka_family(sets):
    rows = []
    for t, p in sets:
        for key in ('dripstone', 'flowstone'):
            o = p[key]; names = [o] + KA_RISKS; lab = [o.rsplit('_', 1)[-1]] + KA_RISKS
            rows.append((f"{t} {key[:5]}", [named([at(n, 40) for n in names], lab, 12),
                                             named([at(n, 20) for n in names], [''] * len(names), 6),
                                             named([at(n, 20, .45) for n in names], [''] * len(names), 6)], ''))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Dripstone and Flowstone with their look-alikes (option first): 40 px | 20 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the Flowstone redraw (voxel session, 2026-12-22; owner: flow bands, lighter beige) --------------
# Flowstone covers most karst cave floors and many walls (V6c C3), next to Limestone, Calcite and the Dripstone
# ceilings. With --options every flowstone_<code> tile in the candidate dir is one set (in the order the codes are
# given by --order, the recommended first; flowstone_<code>_top is its top, if there is one), and the shipped tile
# ('flowstone', FL1 since #215) is shown as "now".
# Without --options the shipped tile alone (after the redraw: the pick). The other karst voxels stay the shipped ones.
FL_RISKS = ['limestone', 'calcite', 'travertine', 'sand', 'sandstone_top', 'chalk', 'sinter', 'gypsum',
            'terracotta_white', 'loess', 'dripstone']
FL_HOSTS = ['limestone', 'calcite', 'dripstone', 'travertine', 'stone', 'deepslate']


def fl_sets():
    """[(label, pick dict)]: the karst picks with Flowstone swapped for each candidate, then the shipped tile."""
    if not OPTIONS: return [('pick', dict(KAPICK))]
    order = [c for c in (_opt('--order', '') or '').split(',') if c]
    files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.startswith('flowstone_FL') and f.endswith('.png')
                   and not f.endswith('_top.png'))
    codes = order + [f.rsplit('_', 1)[-1] for f in files if f.rsplit('_', 1)[-1] not in order]
    top = lambda c: f'flowstone_{c}_top' if _ka_has(f'flowstone_{c}_top') else f'flowstone_{c}'
    sets = [(c, dict(KAPICK, flowstone=f'flowstone_{c}', flowstone_top=top(c))) for c in codes]
    return sets + [('now FL1', dict(KAPICK))]


def fl_candidates(sets):
    rows = []
    for t, p in sets:
        f, ft = p['flowstone'], p['flowstone_top']
        rows.append((t, [named([at(f, 128)] + ([at(ft, 128)] if ft != f else []) + [tiled(f, 3, 64), _hcat([tiled(f, 3, 64)], 0).point(lambda v: int(v * .45)),
                                tiled(f, 6, 16)], ['1x'] + (['its top'] if ft != f else []) +
                               ['3x3, 64 px', '3x3, cave x0.45', '6x6, 16 px'], 10),
                         named([wall([['limestone', f, 'calcite'], [f, f, 'limestone']], 48),
                                wall([['limestone', f, 'calcite'], [f, f, 'limestone']], 48, .45)],
                               ['with limestone, calcite', 'cave light'], 10)],
                     'block at 1x | 3x3 (repeats?)\n| cave light | far away\n| next to limestone and\ncalcite, day and cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Flowstone redraw: flow bands, lighter beige. Options (recommended first), then the shipped tile (now FL1)',
              width)
    for r in rows: s.row(*r)
    return s


def fl_neighbours(sets):
    """Flowstone as a 2-block layer in the blocks it meets in karst caves: 32 px day | 16 px day | 16 px cave x0.45."""
    rows = []
    for t, p in sets:
        o = p['flowstone']
        rows.append((t, [named([wall(band(h, o, 4, 5), 32) for h in FL_HOSTS], FL_HOSTS),
                         _hcat([wall(band(h, o, 4, 5), 16) for h in FL_HOSTS], 4),
                         _hcat([wall(band(h, o, 4, 5), 16, .45) for h in FL_HOSTS], 4)], _lines(FL_HOSTS)))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Flowstone as a 2-block layer next to the rocks it meets: 32 px day | 16 px day | 16 px cave light x0.45',
              width)
    for r in rows: s.row(*r)
    return s


def fl_floor(sets):
    """A karst floor from above: a Flowstone sheet with Limestone and Calcite gaps and a calcite rim."""
    rows = []
    for t, p in sets:
        F = p['flowstone_top']; g = [[F] * 14 for _ in range(8)]
        for x, y, b in ((0, 0, 'limestone'), (1, 0, 'limestone'), (0, 1, 'limestone'), (12, 6, 'limestone'),
                        (13, 6, 'limestone'), (13, 7, 'limestone'), (6, 3, 'calcite'), (7, 3, 'calcite'),
                        (8, 3, 'calcite'), (8, 4, 'calcite'), (3, 7, 'limestone'), (11, 1, 'calcite')):
            g[y][x] = b
        rows.append((t, [scene(g, 32, KA_CAVE), scene(g, 16, KA_CAVE), scene(g, 32, KA_CAVE, .45)],
                     'from above: 32 px | 16 px\n| 32 px cave light'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Karst floor from above: Flowstone sheet (its top tile) with Limestone and Calcite gaps',
              width)
    for r in rows: s.row(*r)
    return s


def fl_family(sets):
    rows = []
    for t, p in sets:
        o = p['flowstone']; names = [o] + FL_RISKS; lab = [t] + FL_RISKS
        rows.append((t, [named([at(n, 40) for n in names], lab, 12), named([at(n, 20) for n in names], [''] * len(names), 6),
                         named([at(n, 20, .45) for n in names], [''] * len(names), 6)], ''))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Flowstone with its look-alikes (option first): 40 px | 20 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the palm voxels (voxel session, 2026-12-19; V6v S5 island palms, DEC-739 A) ---------------------
# std:LogPalm (the palm's own trunk, DEC-750: a ringed grey-brown Kenney trunk) and std:LeavesPalm (cut-out fronds in
# the Leaves* family). PAPICK maps each to its tile; --pick log_palm=<tile>,leaves_palm=<tile> swaps them. With
# --options every log_palm_<code> (its top log_palm_<code>_top) and leaves_palm_<code> in the candidate dir is shown,
# and option i of the log goes with option i of the leaves (the recommended pair first).
PAPICK = {'log_palm': 'trunk_palm_side', 'log_palm_top': 'trunk_palm_top', 'leaves_palm': 'leaves_palm_transparent'}
PAPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in PAPICK))
PA_LOG_RISKS = ['trunk_acacia_side', 'trunk_side', 'trunk_pine_side', 'trunk_bleached_side', 'petrified_wood_side',
                'till', 'tuff', 'mushroom_brown', 'sandstone', 'sand']
PA_LEAF_RISKS = ['leaves_birch_transparent', 'leaves_jungle_transparent', 'leaves_acacia_transparent',
                 'leaves_transparent', 'leaves_bush_swamp_transparent', 'vines']
PA_LOGS = [('oak', 'trunk_side', 'trunk_top'), ('birch', 'trunk_white_side', 'trunk_white_top'),
           ('jungle', 'trunk_jungle_side', 'trunk_jungle_top'), ('acacia', 'trunk_acacia_side', 'trunk_acacia_top'),
           ('pine', 'trunk_pine_side', 'trunk_pine_top'), ('bleached', 'trunk_bleached_side', 'trunk_bleached_top')]


def _pa_code(o):
    return o.split('_')[-1] if o.startswith(('log_palm_', 'leaves_palm_')) else 'pick'


def _pa_top(o):
    return o + '_top' if EXTRA and os.path.exists(os.path.join(EXTRA, o + '_top.png')) else PAPICK['log_palm_top']


def pa_candidates(logs, leaves):
    rows = [(f'log {_pa_code(o)}', [named([at(o, 128), at(_pa_top(o), 128)], ['side', 'top'], 10),
                                    named([tiled(o, 3, 64)], ['side 3x3 at 64 px']),
                                    named([scene([[o]] * 8, 24, SKY)], ['8 high'])], 'side and top at 1x,\nside 3x3, a stack')
            for o in logs]
    rows.append(('log mixed up with?', [named([at(r, 64) for r in PA_LOG_RISKS], PA_LOG_RISKS)], 'closest by colour,\n64 px'))
    rows += [(f'leaves {_pa_code(o)}', [named([scene([[o]], 128, SKY)], ['1x on sky']),
                                        named([scene([[o] * 3 for _ in range(3)], 64, SKY)], ['3x3 at 64 px']),
                                        named([scene([[o] * 3 for _ in range(3)], 64, (200, 186, 140))], ['3x3 on sand'])],
              'on sky and on sand\n(cut-out: holes\nshow what is behind)') for o in leaves]
    rows.append(('leaves mixed up with?', [named([scene([[r]], 64, SKY) for r in PA_LEAF_RISKS], PA_LEAF_RISKS)],
                 'the other leaves,\n64 px on sky'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Palm candidates: LogPalm side/top at 1x, 3x3, a stack | LeavesPalm on sky and sand | the blocks each may be '
              'mixed up with', width)
    for r in rows: s.row(*r)
    s.save('pa_1_candidates.png')


def pa_logs(opts):
    """Every log option next to every log: tops from above, 3 standing sides, a lying side (turned 90 degrees)."""
    rows = []
    for o in opts:
        line = [(_pa_code(o).upper(), o, _pa_top(o))] + PA_LOGS
        g = [[t for _, _, t in line], [None] * len(line)] + [[sd for _, sd, _ in line] for _ in range(3)]
        g += [[None] * len(line), [f'{sd}@90' for _, sd, _ in line]]
        rows.append((_pa_code(o), [scene(g, 48, BG), scene(g, 24, BG), scene(g, 12, BG), scene(g, 12, BG, .45)],
                     'top | 3 sides | lying\noption, oak, birch, jungle,\nacacia, pine, bleached\n48 | 24 | 12 | 12 cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Palm log next to every log: tops, standing sides, lying side; 48, 24, 12 px, cave x0.45', width)
    for r in rows: s.row(*r)
    return s


def _pa_palm(g, log, leaves, x0, base, h):
    """A palm face on: a trunk h high on row `base` and a crown of fronds: leaves above the trunk top and two arms out
    to each side that droop at their ends."""
    w = len(g[0])
    for i in range(h): g[base - 1 - i][x0] = log
    t = base - h
    for dx, dy in ((-1, -1), (0, -1), (1, -1), (-2, 0), (-1, 0), (1, 0), (2, 0), (-3, 0), (3, 0), (-4, 1), (4, 1), (-4, 2),
                   (4, 2), (0, -2)):
        if 0 <= x0 + dx < w and 0 <= t + dy < len(g): g[t + dy][x0 + dx] = leaves


_cache['_sea'] = Image.new('RGBA', (128, 128), SEA + (255,))  # open water as a flat sea colour


def _pa_island(p, ground='sand', w=34, h=14):
    """An island face on: sea at both ends, a sand (or black sand) beach rising to a low rise, three palms."""
    g = [[None] * w for _ in range(h)]; base = 10
    for x in range(w):
        top = base + (1 if x < 6 or x >= w - 6 else 0)
        for y in range(top, h): g[y][x] = ground if y < top + 2 else 'sandstone'
        if x < 4 or x >= w - 4:
            for y in range(base, top + 1): g[y][x] = '_sea'
    _pa_palm(g, p['log_palm'], p['leaves_palm'], 9, base, 7)
    _pa_palm(g, p['log_palm'], p['leaves_palm'], 17, base, 5)
    _pa_palm(g, p['log_palm'], p['leaves_palm'], 25, base, 8)
    return g


def _pa_above(p, w=24, h=12):
    """The island from above: sand, three crowns (fronds lying over the sand, so the leaf gaps show it), two young
    palms showing their trunk tops."""
    g = [['sand'] * w for _ in range(h)]
    for x in range(w):
        for y in range(h):
            if x < 2 or y < 1 or x >= w - 2 or y >= h - 1: g[y][x] = '_sea'
    for cx, cy in ((6, 4), (12, 7), (18, 4)):
        for dx, dy in ((0, 0), (1, 0), (-1, 0), (0, 1), (0, -1), (2, 0), (-2, 0), (0, 2), (0, -2), (1, 1), (-1, -1),
                       (3, 1), (-3, -1), (1, -3), (-1, 3)):
            if 0 <= cx + dx < w and 0 <= cy + dy < h: g[cy + dy][cx + dx] = f"{g[cy + dy][cx + dx]}+{p['leaves_palm']}"
    for x, y in ((9, 2), (15, 9)): g[y][x] = p['log_palm_top']
    return g


def pa_scenes(sets):
    rows = []
    for tag, p in sets:
        rows.append((f'{tag} island', [scene(_pa_island(p), 24, SKY), scene(_pa_island(p), 12, SKY),
                                       scene(_pa_island(p, 'black_sand'), 12, SKY)],
                     'sand beach, palms 5-8\nhigh; 24 | 12 px |\n12 px on black sand'))
        rows.append((f'{tag} from above', [scene(_pa_above(p), 32, BG), scene(_pa_above(p), 16, BG)],
                     '3 crowns, 2 trunk tops\n32 | 16 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Palms on an island mock-up (V6v S5 atoll islets and warm beaches): 24 px ~40 blocks | 12 px ~80', width)
    for r in rows: s.row(*r)
    return s


def vc_family(p):
    rows = []
    for key in VCPICK:
        o = p[key]; names = [o] + VC_RISKS[key]; lab = [_vc_code(o)] + VC_RISKS[key]
        if key in VC_POINTED:  # the sprite as it hangs (pieces: a 2-block column), then its look-alikes
            g = [[None], [None]]; _vc_column(g, 0, 0, o, 2, True)
            ims = [named([vc_scene(g, 40, bg=(60, 60, 68))] + [at(n, 40) for n in names[1:]], lab, 12),
                   named([vc_scene(g, 20, .45, bg=(60, 60, 68))] + [at(n, 20, .45) for n in names[1:]], [''] * len(lab), 6)]
        else:
            ims = [named([at(n, 40) for n in names], lab, 12), named([at(n, 20, .45) for n in names], [''] * len(lab), 6)]
        rows.append((key, ims, '40 px | 20 px cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6c mossy + ice voxels with their look-alikes: 40 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


def pa_family(p):
    log = [p['log_palm'], p['log_palm_top']] + PA_LOG_RISKS
    leaf = [p['leaves_palm']] + PA_LEAF_RISKS
    rows = [('log', [named([at(n, 40) for n in log], [_pa_code(p['log_palm']), 'top'] + PA_LOG_RISKS, 12),
                     named([at(n, 20) for n in log], [''] * len(log), 6), named([at(n, 20, .45) for n in log], [''] * len(log), 6)], ''),
            ('leaves', [named([scene([[n]], 40, SKY) for n in leaf], [_pa_code(p['leaves_palm'])] + PA_LEAF_RISKS, 12),
                        named([scene([[n]], 20, SKY) for n in leaf], [''] * len(leaf), 6),
                        named([scene([[n]], 20, SKY, .45) for n in leaf], [''] * len(leaf), 6)], '')]
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Palm log and leaves with their look-alikes: 40 px | 20 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the MossBlock voxel (voxel session, 2026-12-22) ------------------------------------------------
# A full moss block for cave walls and ceilings (V6c C3; owner pick MB4, after MB2 showed a dot lattice in game): moss_top on top and bottom, and on the sides either moss_top
# too (moss_block_MB<i>: one tile on every face) or a varied side tile (moss_block_side_MB<i>). MBPICK holds the shipped
# side tile; --pick side=<tile> swaps it; --options shows every candidate in the extra tile dir.
MBPICK = {'side': 'moss_block_side'}
MBPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in MBPICK))
MB_RISKS = ['moss_top', 'wall_moss', 'rock_moss', 'dirt_moss', 'lichen', 'litter_top', 'leaves', 'grass_top']
MB_CAVE = (40, 40, 46)


def _mb_code(side):
    return side.split('_')[-1] if side.startswith('moss_block') else 'moss_top'


def _mb_iso(cells, px, light=1.0, bg=MB_CAVE):
    """Blocks seen isometrically from +x +z above: cells {(x, y, z): (top tile, side tile)}; the faces in view (top,
    +x, +z) are drawn unless a block covers them, top x1.0, +x x0.80, +z x0.90 (the face light), times light."""
    c30, s30 = math.cos(math.pi / 6), math.sin(math.pi / 6)
    X = max(c[0] for c in cells) + 1; Y = max(c[1] for c in cells) + 1; Z = max(c[2] for c in cells) + 1
    W = int((X + Z) * c30 * px) + 4; H = int((X + Z) * s30 * px + Y * px) + 4
    im = Image.new('RGBA', (W, H), bg + (255,))
    ox, oy = Z * c30 * px + 2, Y * px + 2
    proj = lambda p: (ox + (p[0] - p[2]) * c30 * px, oy + (p[0] + p[2]) * s30 * px - p[1] * px)

    def face(p3, img, shade):
        (ax, ay), (bx, by), (cx, cy) = proj(p3[0]), proj(p3[1]), proj(p3[2])
        n = img.width; e1, e2 = (bx - ax, by - ay), (cx - ax, cy - ay)
        det = e1[0] * e2[1] - e1[1] * e2[0]
        i11, i12, i21, i22 = e2[1] / det, -e2[0] / det, -e1[1] / det, e1[0] / det
        # uv: A (0, 0) bottom left, B (0, 1) top left, C (1, 0) bottom right -> texture u = a.. along C, v = up along B
        ka = (n * i21, n * i22); kb = (-n * i11, -n * i12)
        coef = (ka[0], ka[1], n - ka[0] * ax - ka[1] * ay, kb[0], kb[1], 2 * n - kb[0] * ax - kb[1] * ay)
        wrap = Image.new('RGB', (3 * n, 3 * n))  # the tile 3x3, sampled in the middle: no black seam at the face edges
        for i in range(9): wrap.paste(img.convert('RGB'), (i % 3 * n, i // 3 * n))
        f = wrap.transform(im.size, Image.AFFINE, coef, Image.NEAREST)
        f = f.point(lambda v: int(v * shade * light)).convert('RGBA')
        m = Image.new('L', im.size, 0)
        ImageDraw.Draw(m).polygon([(ax, ay), (bx, by), proj(p3[3]), (cx, cy)], fill=255, outline=255)
        f.putalpha(m); im.alpha_composite(f)

    for (x, y, z) in sorted(cells, key=lambda c: (c[0] + c[1] + c[2], c[1])):
        top, side = cells[(x, y, z)]
        t, s = at(top, 128), at(side, 128)
        if (x, y + 1, z) not in cells:
            face([(x, y + 1, z), (x, y + 1, z + 1), (x + 1, y + 1, z), (x + 1, y + 1, z + 1)], t, 1.0)
        if (x + 1, y, z) not in cells:
            face([(x + 1, y, z), (x + 1, y + 1, z), (x + 1, y, z + 1), (x + 1, y + 1, z + 1)], s, .80)
        if (x, y, z + 1) not in cells:
            face([(x + 1, y, z + 1), (x + 1, y + 1, z + 1), (x, y, z + 1), (x, y + 1, z + 1)], s, .90)
    return im


def _mb_corner(side, n=7, h=5):
    """A cave corner: stone floor and two stone walls (x = 0, z = 0), moss blocks on the floor and grown up both walls
    in a patch, a two-block moss mound on the floor."""
    mb, st = ('moss_top', side), ('stone', 'stone')
    cells = {}
    for a in range(n):
        for b in range(n): cells[(a, 0, b)] = st
        for y in range(1, h + 1): cells[(0, y, a)] = st; cells[(a, y, 0)] = st
    rnd = random.Random(7)
    for a in range(n):  # moss up the walls: higher near the corner, ragged
        top = max(0, h - a + rnd.randint(-1, 1))
        for y in range(1, min(h, top) + 1): cells[(0, y, a)] = mb; cells[(a, y, 0)] = mb if a + y + rnd.randint(0, 1) < h + 1 else st
    for a in range(n):
        for b in range(n):
            if a + b < 7 + rnd.randint(-1, 1): cells[(a, 0, b)] = mb
    cells[(3, 1, 2)] = cells[(2, 1, 3)] = cells[(2, 1, 2)] = cells[(2, 2, 2)] = mb
    return cells


def mb_candidates(sides):
    rows = []
    for s in sides:
        face_on = [['stone'] * 8 for _ in range(5)]
        for x, y in ((2, 1), (3, 1), (4, 1), (1, 2), (2, 2), (3, 2), (4, 2), (5, 2), (2, 3), (3, 3), (4, 3), (5, 3), (6, 3)):
            face_on[y][x] = s
        rows.append((_mb_code(s), [named([at(s, 128), tiled(s, 3, 48)], ['side 1x', 'side 3x3']),
                                   named([wall(face_on, 32), wall(face_on, 16), wall(face_on, 32, .45)],
                                         ['wall 32 px', '16 px', 'cave x0.45'], 8)],
                     'side at 1x, 3x3 (repeats?),\nthen a moss patch on a\nstone wall, face on'))
    rows.append(('mixed up with?', [named([at(r, 48) for r in MB_RISKS], MB_RISKS, 8)], 'existing moss and green\ntiles'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('MossBlock: the side tile of each option (top and bottom are moss_top in every option) at 1x, as 3x3, and '
              'as a patch on a stone wall', width)
    for r in rows: s.row(*r)
    return s


def mb_corners(sides):
    rows = []
    for s in sides:
        c = _mb_corner(s)
        rows.append((_mb_code(s), [_mb_iso(c, 40), _mb_iso(c, 20), _mb_iso(c, 40, .45)],
                     'cave corner: moss floor\n(tops), walls (sides),\na mound; 40 | 20 px |\n40 cave x0.45'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('MossBlock in a cave corner, seen from above: the floor shows moss_top, the walls the side tile', width)
    for r in rows: s.row(*r)
    return s


def mb_family(sides):
    rows = []
    for s in sides:
        names = [s] + [r for r in MB_RISKS if r != s]; lab = [_mb_code(s)] + names[1:]
        rows.append((_mb_code(s), [named([at(n, 40) for n in names], lab, 12),
                                   named([at(n, 20, .45) for n in names], [''] * len(names), 6)], '40 px | 20 px cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('MossBlock side with its look-alikes: 40 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the V6c volcanic cave voxels (voxel session, 2026-12-22; owner picks V1, V2, V6) ------------------
# Magma block (fully glowing, weak light; only at lava and vents), glowing basalt (almost black, glowing veins, very
# weak light; patches farther from lava), columnar basalt (vertical joints on the sides, a hexagon top; C4's column
# fields, 1x1 columns stepping 0...2 high) and Scoria (red-brown porous slag). The two glowing blocks light their own
# faces fully (a model face's light_emission 15: a quad's least block light) and give the world only a weak light
# (lightEmission): drawn here at their own colour in every light, the cells round them lit by 0.85^(15 - level) like
# the engine's light_curve(). VOPICK holds the shipped tiles; --pick swaps them; --options shows every <key>_<code>.
VOPICK = {'magma': 'magma', 'basalt_glowing': 'basalt_glowing', 'basalt_columnar': 'basalt_columnar',
          'basalt_columnar_top': 'basalt_columnar_top', 'scoria': 'scoria'}
VOPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in VOPICK))
VO_RISKS = {'magma': ['lava', 'mat_orange', 'terracotta_orange', 'sandstone_red', 'redsand'],
            'basalt_glowing': ['basalt', 'obsidian', 'peat', 'black_sand', 'deepslate_coal'],
            'basalt_columnar': ['basalt', 'obsidian', 'bog_oak_side', 'black_sand', 'deepslate'],
            'basalt_columnar_top': ['basalt', 'obsidian', 'black_sand', 'deepslate'],
            'scoria': ['laterite', 'terracotta_brown', 'trunk_jungle_side', 'deepslate_ruby', 'mud', 'tuff', 'ash']}
VO_LIGHT = {'magma': (6, 4, 1), 'basalt_glowing': (3, 2, 0), 'lava': (15, 9, 3)}  # the assets' lightEmission
VO_SELF = ('magma', 'basalt_glowing')  # faces lit by themselves (light_emission 15 on the model faces)
VO_AMBIENT = .04  # VoxelLightingGlobals.DefaultAmbient


def _vo_key(name):
    if name == 'lava': return 'lava'
    return next((k for k in sorted(VOPICK, key=len, reverse=True) if name == VOPICK[k] or name.startswith(k + '_')), None)


def _vo_code(name):
    k = _vo_key(name)
    return name[len(k) + 1:] if k and name.startswith(k + '_') else 'pick'


def vo_scene(grid, px, amb=1.0, back='basalt', back_f=.55):
    """A cave face on: grid cells are tile names, None = open (the far wall `back` at back_f). Light per cell: the
    ambient amb, or the block light of the emitters (VO_LIGHT, falling 1 per block, Manhattan) through 0.85^(15 - level)
    per channel, smoothed between cell centres like the vertex light. VO_SELF blocks keep their own colour; lava is
    drawn x1.3 (its glow)."""
    import numpy as np
    h, w = len(grid), max(len(r) for r in grid)
    emit = [(x, y, VO_LIGHT[_vo_key(c)]) for y, r in enumerate(grid) for x, c in enumerate(r) if c and _vo_key(c) in VO_LIGHT]
    L = np.full((h, w, 3), float(amb))
    for y in range(h):
        for x in range(w):
            for ex, ey, e in emit:
                d = abs(ex - x) + abs(ey - y)
                lv = [max(0, v - max(1, d)) for v in e]
                L[y, x] = np.maximum(L[y, x], [0.85 ** (15 - v) if v > 0 else 0 for v in lv])
    base = Image.new('RGBA', (w * px, h * px), (0, 0, 0, 255)); over = []
    for y, row in enumerate(grid):
        for x, c in enumerate(row):
            if c is None:
                t = at(back, px).point(lambda v: int(v * back_f)); t.putalpha(255); base.paste(t, (x * px, y * px))
            elif _vo_key(c) in VO_SELF or c == 'lava':
                over.append((at(c, px, 1.3) if c == 'lava' else at(c, px), (x * px, y * px)))
            else:
                base.paste(at(c, px), (x * px, y * px))
    big = np.stack([np.asarray(Image.fromarray(L[..., i].astype(np.float32), 'F').resize(base.size, Image.BILINEAR))
                    for i in range(3)], -1)
    a = np.asarray(base).astype(float); a[..., :3] = np.clip(a[..., :3] * big, 0, 255)
    base = Image.fromarray(a.astype(np.uint8), 'RGBA')
    for t, pos in over: base.paste(t, pos)
    return base


def _vo_cave(p, w=30, h=13):
    """A volcanic cave face on: basalt round it, a lava pool in the floor lined with magma blocks, glowing basalt patches
    farther off (floor, wall, ceiling), Scoria patches on a wall and the floor, a column field of columnar basalt
    stepping 0...2 high on the right."""
    g = [['basalt'] * w for _ in range(h)]
    for y in range(2, 10):
        for x in range(2, w - 2): g[y][x] = None
    for x in range(12, 18): g[10][x] = 'lava'; g[11][x] = 'lava' if 13 <= x <= 16 else p['magma']
    for x in (10, 11, 18, 19): g[10][x] = p['magma']
    g[9][11] = g[9][18] = None
    for x, y in ((5, 10), (6, 10), (6, 11), (23, 10), (1, 5), (1, 6), (0, 6), (8, 1), (9, 1), (21, 1)): g[y][x] = p['basalt_glowing']
    for x, y in ((2, 10), (3, 10), (3, 11), (28, 4), (28, 5), (27, 5), (29, 6)): g[y][x] = p['scoria']
    for x, n in ((22, 1), (24, 2), (25, 1), (26, 3), (27, 2)):
        for i in range(n): g[9 - i][x] = p['basalt_columnar']
    return g


def vo_candidates(opts):
    rows = []
    for key, os_ in opts:
        if not os_: continue
        ims = [named([at(o, 128) for o in os_], [_vo_code(o) for o in os_], 10),
               named([tiled(o, 3, 48) for o in os_], ['3x3'] * len(os_), 10)]
        if key in VO_SELF:  # a 3x2 patch in a dark basalt wall: the block keeps its colour, the basalt round it lit by it
            ims.append(named([vo_scene([['basalt'] * 5, ['basalt', o, o, 'basalt', 'basalt'], ['basalt', o, 'basalt', 'basalt', 'basalt'],
                                        ['basalt'] * 5], 24, VO_AMBIENT) for o in os_], ['dark'] * len(os_), 8))
        ims.append(named([at(r, 48) for r in VO_RISKS[key]], VO_RISKS[key]))
        rows.append((key, ims, 'each option at 1x,\nthen 3x3 (repeats?)' + ('\n| in a dark basalt wall\n(only its own light)' if key in VO_SELF else '')
                     + '\nright: mixed up with?'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6c volcanic cave voxels: candidates at 1x, as 3x3, the glowing ones in the dark, then the existing tiles '
              'they could be mixed up with (48 px)', width)
    for r in rows: s.row(*r)
    s.save('vo_1_candidates.png')


def _vo_columns_above(p, w=10, h=7, seed=3):
    """Column field from above: every block a column top, heights 0...2 shown as light x.80 / .90 / 1.0, basalt round."""
    rnd = random.Random(seed); g = []
    for y in range(h):
        row = []
        for x in range(w):
            edge = x in (0, w - 1) or y in (0, h - 1)
            row.append(('basalt', 1.0) if edge else (p['basalt_columnar_top'], (.80, .90, 1.0)[rnd.randrange(3)]))
        g.append(row)
    return g


def vo_columns(sets):
    rows = []
    for tag, p in sets:
        g = _vo_columns_above(p)
        im = Image.new('RGBA', (len(g[0]) * 32, len(g) * 32), BG + (255,))
        for y, r in enumerate(g):
            for x, (n, f) in enumerate(r): im.paste(at(n, 32, f), (x * 32, y * 32))
        side = [[None] * 10 for _ in range(4)]
        for x, n in enumerate((1, 2, 1, 3, 2, 2, 1, 3, 1, 2)):
            for i in range(n): side[3 - i][x] = p['basalt_columnar']
        rows.append((tag, [im, vo_scene(side + [['basalt'] * 10], 32, 1.0, back_f=.40), vo_scene(side + [['basalt'] * 10], 16, .45, back_f=.40)],
                     'column field from above\n(heights 0..2 as light)\n| side 32 px | 16 px cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Columnar basalt fields (C4): tops from above, 1x1 columns stepping 0...2 high, then from the side', width)
    for r in rows: s.row(*r)
    return s


def vo_caves(sets):
    rows = []
    for tag, p in sets:
        g = _vo_cave(p)
        rows.append((tag, [vo_scene(g, 24, 1.0), vo_scene(g, 24, .45)], 'lit | cave light x0.45'))
        rows.append(('', [vo_scene(g, 24, VO_AMBIENT), vo_scene(g, 12, VO_AMBIENT)],
                     'dark: only lava, magma\n(6,4,1) and glowing\nbasalt (3,2,0) light it\n24 px | 12 px'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('Mock volcanic cave face on: lava pool lined with magma, glowing basalt farther off, Scoria patches, a column '
              'field; open cells show the far wall x0.55', width)
    for r in rows: s.row(*r)
    return s


def vo_family(p):
    rows = []
    for key in VOPICK:
        o = p[key]; names = [o] + VO_RISKS[key]; lab = [_vo_code(o)] + VO_RISKS[key]
        rows.append((key, [named([at(n, 40) for n in names], lab, 12), named([at(n, 20, .45) for n in names], [''] * len(lab), 6)],
                     '40 px | 20 px cave'))
    width = 190 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows)
    s = Sheet('V6c volcanic voxels with their look-alikes: 40 px | 20 px cave light', width)
    for r in rows: s.row(*r)
    return s


# --- Sections for the tube worms (voxel session, 2026-12-22; DEC-960) ----------------------------------------------
# A tuft of white tubes with red plumes at the foot of a vent chimney (V6v S6), 25...30 deep. Box models, so every view
# is 3D. Under water the sheet does what the game does: sky light down one level per 3 blocks, block light from magma
# (6,4,1) and glowing basalt (3,2,0), then the light lost per block and channel on the way down and to the eye and the
# fog (Water.asset, UnderwaterFog.shader). A candidate's boxes come from layouts.json in the candidate dir.
TWPICK = {'tube_worm': 'tube_worm'}
TWPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in TWPICK))
TW_FOG, TW_FOG_DENSITY, TW_FOG_DARK = (.11, .44, .85), .008, .03  # fog colour, density and darkening of the water
TW_LOSS = [.005 + .0065 * min(4, -math.log(c / .85)) for c in TW_FOG]


def tw_boxes(t):
    bs = _box(); path = os.path.join(EXTRA or '', 'layouts.json')
    if t != 'tube_worm' and os.path.exists(path):
        import json
        return [bs.Box(x, z, w, h, top, y0, tuple(lean) if lean else None, tx=tx) for x, z, w, h, top, y0, lean, tx in json.load(open(path))[t]]
    return bs.LAYOUTS['TubeWorm']


def tw_lit(im, depth, dist, levels):
    """A block image as seen depth blocks under the surface from dist blocks away, at block light levels (r, g, b)."""
    import numpy as np
    a = np.asarray(im.convert('RGBA')); l = _lin_np(a[..., :3])
    sky = max(0, 15 - depth // 3); f = 1 - math.exp(-(TW_FOG_DENSITY * dist) ** 2)
    for i in range(3):
        k = .85 ** (15 - max(sky, levels[i])) * math.exp(-TW_LOSS[i] * (depth + dist))
        l[..., i] = l[..., i] * k * (1 - f) + f * _lin_np([TW_FOG[i] * 255])[0] * math.exp(-TW_FOG_DARK * depth)
    out = Image.fromarray(_srgb_np(l)).convert('RGBA'); out.putalpha(im.getchannel('A')); return out


def tw_scene(ground, worms, t, px=64, depth=0, dist=6):
    """Isometric: ground {(x, z): [tiles from the bottom up]}, worms on top of the columns in `worms`."""
    c30, s30 = math.cos(math.pi / 6), math.sin(math.pi / 6); bs = _box()
    W = max(x for x, _ in ground) + 1; D = max(z for _, z in ground) + 1; H = max(len(v) for v in ground.values()) + 1
    im = Image.new('RGBA', (int((W + D) * c30 * px) + 4, int((W + D) * s30 * px + (H + .3) * px)), DEEP + (255,))
    if depth: im.paste(tw_lit(Image.new('RGBA', (1, 1), (0, 0, 0, 255)), depth, 60, (0, 0, 0)).getpixel((0, 0)), (0, 0, im.width, im.height))
    em = [((x, y, z), VO_LIGHT[n]) for (x, z), col in ground.items() for y, n in enumerate(col) if n in VO_SELF]
    for (x, z) in sorted(ground, key=lambda c: c[0] + c[1]):
        col = ground[(x, z)]
        for y in range(len(col) + 1):
            if y == len(col) and (x, z) not in worms: continue
            b = bs.render('cube', tile(col[y]), px) if y < len(col) else bs.render(tw_boxes(t), tile(t), px, turn=(x * 7 + z * 5 + x * z) % 4)
            if depth:
                own = y < len(col) and col[y] in VO_SELF
                lv = [15] * 3 if own else [max([0] + [e[i] - max(1, abs(p[0] - x) + abs(p[1] - y) + abs(p[2] - z)) for p, e in em]) for i in range(3)]
                b = tw_lit(b, depth, dist, lv)
            im.alpha_composite(b, (max(0, int((x - z + D - 1) * c30 * px)), int((x + z) * s30 * px + (H - 1 - y) * px - .2 * px)))
    return im.crop((0, 0, im.width, im.height - int(1.1 * px))) if (H > 3) else im


def tw_vent():
    """The foot of a chimney: basalt ground with a magma spot and glowing basalt, a sulfide chimney at the back."""
    g = {(x, z): ['basalt'] for x in range(6) for z in range(5)}
    for c, n in {(0, 0): 4, (1, 0): 5, (0, 1): 3, (1, 1): 2, (2, 0): 2}.items(): g[c] = ['basalt'] + ['sulfide'] * n
    for c in ((3, 1), (4, 1)): g[c] = ['magma']
    for c in ((3, 0), (4, 2), (5, 1)): g[c] = ['basalt_glowing']
    for c in ((0, 3), (1, 3), (2, 1)): g[c] = ['sulfide']
    return g, {(0, 2), (1, 2), (2, 1), (2, 2), (0, 3), (3, 2), (3, 3)}


def tw_candidates(opts):
    s = Sheet('Tube worm candidates: tile (also the inventory icon) | 3D close by, on sulfide | a group of three | small, as from '
              '10 / 20 / 40 blocks', 1500)
    for t in opts:
        one = _box().render(tw_boxes(t), tile(t), 200, ground=tile('sulfide'))
        three = tw_scene({(x, z): ['sulfide'] for x in range(3) for z in range(2)}, {(0, 0), (1, 1), (2, 0)}, t, 84)
        s.row(t.split('_')[-1], [tile(t), one, three] + [tw_scene({(0, 0): ['sulfide']}, {(0, 0)}, t, n) for n in (48, 24, 12)],
              f'{len(tw_boxes(t))} boxes')
    s.save('tw_1_candidates.png')


def tw_vents(opts):
    g, w = tw_vent()
    s = Sheet('At the foot of a chimney (sulfide, basalt, magma, glowing basalt): daylight | 28 blocks deep from 6 blocks away | '
              '28 deep from 25 away', 1700)
    for t in opts:
        far = tw_scene(g, w, t, 24, 28, 25)
        s.row(t.split('_')[-1], [tw_scene(g, w, t, 60), tw_scene(g, w, t, 60, 28, 6), far], 'red loses about half there')
    return s


def tw_neighbours(opts):
    names = ['sulfide', 'basalt', 'magma', 'basalt_glowing']
    s = Sheet('On and beside each vent block: ' + ', '.join(names) + '; daylight (top), 28 deep (below)', 1500)
    for t in opts:
        for lab, d in (('day', 0), ('28 deep', 28)):
            s.row(t.split('_')[-1] if not d else '', [tw_scene({(0, 0): [n, n], (1, 0): [n], (0, 1): [n], (1, 1): [n]}, {(1, 0), (0, 1)}, t, 84, d, 5)
                                                       for n in names], lab)
    return s


# --- Sections for the tall reeds (voxel session, 2026-12-25) ----------------------------------------------------------
# A repeating lower part under a top with the cattails, beside the short one-block reed: on the bank, in water one and two
# deep, in the biome tints. Water plants stand inside the water block, whose surface lies 0.1 under the block top.
TRPICK = {'reeds_lower': 'reeds_tall_tint', 'reeds_top': 'reeds_tall_top_tint', 'reeds_straps': 'reeds_tall_straps_tint'}
TRPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in TRPICK))
# biome: (grass colour, water colour, bank block, bed block)
TR_BIOMES = {'Plains': ((124, 194, 74), (61, 117, 219), 'grass', 'gravel'), 'Swamp': ((110, 122, 58), (82, 112, 77), 'grass', 'mud'),
             'Desert': ((192, 178, 90), (66, 130, 219), 'sand', 'sand')}
# columns from the bank into the water: (ground depth under the water surface, parts from the bottom up)
TR_SHORE = [(0, 's'), (0, 'lt'), (0, 's'), (0, 'lt'), (1, 'lt'), (1, 'llt'), (1, 'lt'), (1, ''), (2, 'llt'), (2, 'lllt'), (2, 'llt'), (2, '')]


def tr_tint(name, colour):
    import make_tint_tiles as mt
    key = f'{name}#{colour}'
    if key not in _cache: _cache[key] = mt.tint(tile(name), None, colour)
    return _cache[key]


def tr_cross(im, px, h=None):
    """The cross model seen level from 20 degrees off a plane's normal: a wide and a narrow quad through the block's middle
    (each half of the narrow one before or behind the wide one). 1.3 px wide, the middle on the block's middle."""
    wide, slim = round(px * math.sqrt(2) * math.cos(math.radians(25))), round(px * math.sqrt(2) * math.cos(math.radians(65))); h = h or px
    W = wide + 2; out = Image.new('RGBA', (W, h), (0, 0, 0, 0))
    a, b = im.resize((wide, h), Image.BOX), im.resize((slim, h), Image.BOX)
    x0, m = (W - slim) // 2, slim // 2
    out.alpha_composite(b.crop((0, 0, m, h)), (x0, 0)); out.alpha_composite(a, ((W - wide) // 2, 0))
    out.alpha_composite(b.crop((m, 0, slim, h)), (x0 + m, 0)); return out


def tr_scene(parts, biome, px, cross=False, shore=TR_SHORE):
    """The shore face on. parts: {'l': lower tile, 't': top tile}; the short reed is 's'.
    A lower part above the water shows its dry form, two blocks high (DEC-1108)."""
    grass, water, bank, bed = TR_BIOMES[biome]; parts = {'s': 'reeds_tint', **parts}
    W, base = len(shore), 3; H = base + 4  # base: the row of the water's top block and of the bank's ground block
    im = Image.new('RGBA', (W * px, H * px), SKY + (255,)); wet = Image.new('RGBA', im.size, (0, 0, 0, 0))
    small = lambda t: t.resize((px, px), Image.BOX)
    for x, (depth, _) in enumerate(shore):
        for y in range(base + depth, H):
            if y > base + depth or depth: t = small(tile(bed if y == base + depth else ('sand' if bed == 'sand' else 'dirt')))
            elif bank == 'grass':
                t = small(tile('dirt_grass_tint')); o = small(tr_tint('dirt_grass_tint_overlay', grass)); t = Image.alpha_composite(t, o)
            else: t = small(tile(bank))
            im.paste(t, (x * px, y * px))
        if depth:
            ImageDraw.Draw(wet).rectangle([x * px, base * px + round(px * .1), (x + 1) * px - 1, (base + depth) * px - 1], fill=water + (120,))
    for x, (depth, col) in enumerate(shore):
        for i, k in enumerate(col):
            tall = k == 'l' and i >= depth; h = px * (2 if tall else 1)
            t = tr_tint(TRPICK['reeds_straps'] if tall else parts[k], grass); t = tr_cross(t, px, h) if cross else t.resize((px, h), Image.BOX)
            im.alpha_composite(t, (max(0, x * px + (px - t.width) // 2), (base + depth - i) * px - h))
    im = Image.alpha_composite(im, wet); d = ImageDraw.Draw(im)
    for x, (depth, _) in enumerate(shore):
        if depth: d.line([x * px, base * px + round(px * .1), (x + 1) * px - 1, base * px + round(px * .1)], fill=tuple(min(255, v + 70) for v in water) + (255,), width=max(1, px // 32))
    return im


def tr_sets():
    if not OPTIONS: return [('pick', {'l': TRPICK['reeds_lower'], 't': TRPICK['reeds_top']})]
    codes = sorted(f[:-4].rsplit('_', 1)[1] for f in os.listdir(EXTRA) if f.startswith('reeds_lower_'))
    return [(c, {'l': f'reeds_lower_{c}', 't': f'reeds_top_{c}'}) for c in codes]


def tr_parts():
    s = Sheet('Tall reeds: lower part | top part | short reed (today) at 1x, Plains tint | columns of 1, 2 and 3 lower + top beside the '
              'short reed: 128 px, 32, 16', 1560)
    for code, p in tr_sets():
        g = TR_BIOMES['Plains'][0]; l, t, k = (tr_tint(n, g) for n in (p['l'], p['t'], 'reeds_tint'))
        one = lambda im: Image.alpha_composite(Image.new('RGBA', im.size, SKY + (255,)), im)
        def cols(px):
            im = Image.new('RGBA', (4 * px, 4 * px), SKY + (255,))
            for x, col in enumerate(((k,), (l, t), (l, l, t), (l, l, l, t))):
                for i, q in enumerate(col): im.alpha_composite(q.resize((px, px), Image.BOX), (x * px, (3 - i) * px))
            return im
        s.row(code, [one(l), one(t), one(k), cols(128), cols(32), cols(16)])
    s.save('tr_1_parts.png')


def tr_shore():
    for biome in TR_BIOMES:
        s = Sheet(f'{biome}: bank with the short reed and lower + top | one-deep water: 1, 2, 1 blocks above it | two-deep water: 1, 2, 1 '
                  'above; as the crossed planes look, 80 px, then 32 and 16 px', 1800)
        for code, p in tr_sets(): s.row(code, [tr_scene(p, biome, 80, True), tr_scene(p, biome, 32, True), tr_scene(p, biome, 16, True)])
        s.save(f'tr_2_shore_{biome.lower()}.png')


# --- Sections for the dark scoria (voxel session, 2026-12-23; DEC-990, DEC-991) --------------------------------------
# ScoriaDark is the flank of the cinder cones, Scoria (red) their cap, Basalt the lanes that run down. Shown on 8x6
# walls (repeats?), as a cone face on with cap and lanes, and beside every block it could be mixed up with.
SDPICK = {'scoria_dark': 'scoria_dark', 'scoria': 'scoria'}
SDPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in SDPICK))
SD_NEAR = ['basalt', 'ash', 'trunk_jungle_side', 'trunk_spruce_side', 'bog_oak_side', 'mud', 'peat', 'black_sand', 'tuff', 'deepslate']
_sd_code = lambda n: n.split('_')[-1] if n not in SDPICK.values() or OPTIONS and n != 'scoria' else n


def sd_cone(dark, red, w=26, h=13):
    """A cinder cone face on: dark flanks, a red cap with a ragged edge, two basalt lanes, a trunk beside it."""
    rnd = random.Random(5); g = [[None] * w for _ in range(h)]
    edge = [rnd.randrange(3) for _ in range(w)]
    for y in range(h):
        half = 3 + y * .72
        for x in range(w):
            if abs(x - w / 2 + .5) > half: continue
            lane = abs(x - (w / 2 - 3 - y * .25)) < 1.1 and y > 1 or abs(x - (w / 2 + 3 + y * .4)) < 1.3 and y > 3
            g[y][x] = 'basalt' if lane else red if y < 3 + edge[x] else dark
        if y > 3: g[y][0] = 'trunk_jungle_side'; g[y][w - 1] = 'trunk_spruce_side'
    return g


def sd_sheets(darks, reds, sfx):
    s = Sheet('ScoriaDark: 1x | 8x6 wall at 40 px (repeats?) | 8x6 at 16 px | 1x of the red Scoria', 1010)
    for o in darks: s.row(_sd_code(o), [at(o, 128), tiled_wh(o, 8, 6, 40), tiled_wh(o, 8, 6, 16), at('scoria', 128)])
    s.save(f'sd_1_walls{sfx}.png')
    s = Sheet('Beside its neighbours: 48 px day | 12 px day', 1330)
    for o in list(darks) + list(reds):
        names = [o, 'scoria'] + SD_NEAR
        s.row(_sd_code(o), [named([tiled(n, 2, 32) for n in names], [_sd_code(o)] + names[1:]),
                            wall([[n for n in names for _ in (0, 1)]] * 3, 12)])
    s.save(f'sd_2_neighbours{sfx}.png')
    s = Sheet('A cone face on, dark flanks, red cap, basalt lanes, trunks at the sides: 24 px | 8 px', 1080)
    for r in reds:
        for o in darks: g = sd_cone(o, r); s.row(f'{_sd_code(o)} + {_sd_code(r)}', [wall(g, 24), wall(g, 8)])
    s.save(f'sd_3_cone{sfx}.png')


def tiled_wh(name, w, h, px):
    return wall([[name] * w for _ in range(h)], px)


# --- Sections for the gypsum crystals (voxel session, 2026-12-23; DEC-1012...1015) ------------------------------------
# GypsumCrystal is the block of the giant beams, GypsumCrystalCluster the small tuft. Both light themselves, so the
# neighbours are shown in day light and in cave light (x0.45) while the crystal keeps its full tone.
GCPICK = {'gypsum_crystal': 'gypsum_crystal', 'gypsum_crystal_cluster': 'gypsum_crystal_cluster'}
GCPICK.update(dict(kv.split('=') for kv in PICK_ARG.split(',') if kv and kv.split('=')[0] in GCPICK))
GC_NEAR = ['snow', 'ice', 'packed_ice', 'gypsum', 'crystal_quartz', 'crystal_amethyst', 'calcite', 'sinter', 'marble', 'chalk', 'terracotta_white', 'flowstone_top']


def gc_sheets(blocks, clusters, sfx):
    s = Sheet('GypsumCrystal: 1x | 8x6 wall at 40 px (repeats?) | 8x6 at 16 px', 880)
    for o in blocks: s.row(o.split('_')[-1], [at(o, 128), tiled_wh(o, 8, 6, 40), tiled_wh(o, 8, 6, 16)])
    s.save(f'gc_1_walls{sfx}.png')
    s = Sheet('GypsumCrystal inside its look-alikes, 24 px: day | cave light (the crystal lights itself)', 1560)
    for o in blocks:
        for f, lab in ((1, 'day'), (.45, 'cave light')):
            ims = []
            for n in GC_NEAR:
                im = tiled(n, 4, 24) if f == 1 else wall([[n] * 4] * 4, 24, f); im.paste(tiled(o, 2, 24), (24, 24)); ims.append(im)
            s.row(o.split('_')[-1], [named(ims, GC_NEAR)], lab)
    s.save(f'gc_2_neighbours{sfx}.png')
    s = Sheet('GypsumCrystalCluster: tile (also the inventory icon) | on a limestone floor, four turns', 1300)
    for o in clusters:
        s.row(o.split('_')[-1], [tile(o)] + [_box().render(_box().LAYOUTS['GypsumCrystalCluster'], tile(o), 130, ground=tile('limestone'), turn=t) for t in range(4)])
    s.save(f'gc_3_cluster{sfx}.png')


# --- Sections for the limestone ores (voxel session, 2026-12-25) ----------------------------------------------------
# The eleven ores on the unchanged Limestone tile, for karst caves. --pick silver=<tile>,iron=<tile> swaps a tile;
# --options adds the sheet of every limestone_<ore>_<code> in the candidate dir.
LO_PICK = dict({o: f'limestone_{o}' for o in ORES}, **dict(kv.split('=') for kv in PICK_ARG.split(',') if BATCH == 'limestone-ore' and '=' in kv))


def lo_save(title, rows, name):
    s = Sheet(title, 200 + max(sum(im.width + 10 for im in ims) for _, ims, _ in rows))
    for r in rows: s.row(*r)
    s.save(name)


def lo_row(new, note=''):
    g = patch('limestone', new, 6, 3, ((1, 1), (2, 1), (4, 1)))
    return [at(new, 128), wall(g, 40), wall(g, 16), wall(g, 40, .45), wall(g, 16, .45), wall(patch('flowstone', new, 5, 3, ((1, 1), (2, 1), (3, 2))), 40),
            wall(patch('sinter', new, 5, 3, ((1, 1), (2, 1), (3, 2))), 40)]


def lo_sheet():
    lo_save('Limestone ores: stone version | new 1x | in limestone 40 px, 16 px | cave light x0.45 40 px, 16 px | in flowstone | in sinter',
            [(o, [at(stone_ore(o), 128)] + lo_row(LO_PICK[o]), '') for o in ORES], 'lo_1_ores.png')


def lo_options():
    opts = [(o, sorted(f[:-4] for f in os.listdir(EXTRA) if f.startswith(f'limestone_{o}_') and f.endswith('.png'))) for o in ORES]
    lo_save('Options: 1x | in limestone 40 px, 16 px | cave light x0.45 40 px, 16 px | in flowstone | in sinter',
            [(f.split('_', 1)[1], lo_row(f), '') for _, fs in opts for f in fs], 'lo_2_options.png')


def lo_cave(ore, w=32, h=15):
    """A cave wall face on: limestone with flowstone sheets and a sinter lens, ore blobs of 1-4 blocks, one per ore."""
    g = [['limestone'] * w for _ in range(h)]; rnd = random.Random(5)
    for x in range(w):
        for y in range(h):
            if math.hypot((x - 25) / 6, (y - 4) / 2.6) < 1: g[y][x] = 'sinter'
            if y > 11 + 1.3 * math.sin(x / 3.1) or math.hypot((x - 6) / 5, (y - 7) / 1.7) < 1: g[y][x] = 'flowstone'
    for i, o in enumerate(ORES):
        x, y = 2 + (i % 6) * 5 + (i // 6) * 2, 2 + (i // 6) * 6 + i % 3
        for dx, dy in ((0, 0), (1, 0), (1, 1), (0, 1))[:rnd.randint(2, 4)]: g[y + dy][x + dx] = ore(o)
    return g


def lo_caves():
    rows = []
    for t, f in (('today, y < 64', lambda o: f'deepslate_{o}'), ('today, y > 64', stone_ore), ('new', LO_PICK.get)):
        g = lo_cave(f); rows += [(t, [wall(g, 32), wall(g, 32, .45)], '32 px day | cave x0.45')]
    g = lo_cave(LO_PICK.get); rows += [('new, far', [wall(g, 12), wall(g, 12, .45)], '12 px ~80 blocks')]
    lo_save('Cave wall: limestone, flowstone sheets, a sinter lens, one blob of every ore', rows, 'lo_3_cave.png')


# --- Loose stones (voxel session 2026-12-25, DEC-1095) -------------------------------------------------------------
def ls_sheet():
    """The model on its grounds in all four quarter turns, then small as from afar, day and cave light."""
    s = Sheet('Loose stones: four quarter turns | 24 px | 24 px cave light', 1500); st = _box().STONES['LooseStones']
    for t, grounds in (('rock_stones', ('stone', 'grass_top', 'snow')), ('rock_moss_stones', ('grass_top', 'stone', 'dirt'))):
        for g in grounds:
            s.row(f'{t} on {g}', [_box().render(st, tile(t), 130, ground=tile(g), turn=k) for k in range(4)]
                  + [_box().render(st, tile(t), 24, light=l, ground=tile(g)) for l in (1.0, .45)])
    return s


if BATCH == 'gypsum-crystal':
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        gc_sheets([f for f in _files if f.startswith('gypsum_crystal_')], [f for f in _files if f.startswith('gypsum_cluster_K')], '_all')
    else:
        gc_sheets([GCPICK['gypsum_crystal']], [GCPICK['gypsum_crystal_cluster']], '')
elif BATCH == 'scoria-dark':
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        sd_sheets([f for f in _files if f.startswith('scoria_dark_')], ['scoria'] + [f for f in _files if f.startswith('scoria_M')], '_all')
    else:
        sd_sheets([SDPICK['scoria_dark']], [SDPICK['scoria']], '')
elif BATCH == 'tube-worm':
    if OPTIONS:
        _opts = sorted(f[:-4] for f in os.listdir(EXTRA) if f.startswith('tube_worm_') and f.endswith('.png'))
        if _opt('--order'): _opts = [f'tube_worm_{c}' for c in _opt('--order').split(',')]
        tw_candidates(_opts); tw_vents(_opts).save('tw_2_vent_all.png'); tw_neighbours(_opts[:1]).save('tw_3_neighbours.png')
    else:
        _o = [TWPICK['tube_worm']]
        tw_vents(_o).save('tw_2_vent.png'); tw_neighbours(_o).save('tw_3_neighbours.png')
elif BATCH == 'volcanic':
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        _opts = [(k, [f for f in _files if _vo_key(f) == k and f != VOPICK[k]]) for k in VOPICK]
        vo_candidates(_opts)
        _by = {k: o for k, o in _opts if o}; _n = max(len(o) for o in _by.values())
        _sets = [(f'set {i + 1}', {k: (_by[k][i] if k in _by and i < len(_by[k]) else _by.get(k, [VOPICK[k]])[0])
                                   for k in VOPICK}) for i in range(_n)]
        vo_caves(_sets).save('vo_2_caves_all.png'); vo_columns(_sets).save('vo_3_columns_all.png')
        for t, p in _sets: vo_family(p).save(f"vo_4_family_{t.replace(' ', '')}.png")
    else:
        vo_caves([('pick', VOPICK)]).save('vo_2_caves.png'); vo_columns([('pick', VOPICK)]).save('vo_3_columns.png')
        vo_family(VOPICK).save('vo_4_family.png')
elif BATCH == 'moss-block':
    if OPTIONS:
        _sides = sorted(f[:-4] for f in os.listdir(EXTRA) if f.startswith('moss_block') and f.endswith('.png'))
        _sfx = '_all'
    else:
        _sides = [MBPICK['side']]; _sfx = ''
    mb_candidates(_sides).save(f'mb_1_candidates{_sfx}.png'); mb_corners(_sides).save(f'mb_2_corner{_sfx}.png')
    mb_family(_sides).save(f'mb_3_family{_sfx}.png')
elif BATCH == 'palm':
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        _logs = [f for f in _files if f.startswith('log_palm_') and not f.endswith('_top')]
        _leaves = [f for f in _files if f.startswith('leaves_palm_')]
        pa_candidates(_logs, _leaves); pa_logs(_logs).save('pa_2_logs_all.png')
        _n = max(len(_logs), len(_leaves)); _sets = []
        for i in range(_n):  # option i of the log with option i of the leaves (the recommended pair first)
            lo = _logs[min(i, len(_logs) - 1)]; le = _leaves[min(i, len(_leaves) - 1)]
            _sets.append((f'{_pa_code(lo)}+{_pa_code(le)}', {'log_palm': lo, 'log_palm_top': _pa_top(lo), 'leaves_palm': le}))
        pa_scenes(_sets).save('pa_3_island_all.png')
        for t, p in _sets: pa_family(p).save(f"pa_4_family_{t.replace('+', '_')}.png")
    else:
        pa_logs([PAPICK['log_palm']]).save('pa_2_logs.png'); pa_scenes([('pick', PAPICK)]).save('pa_3_island.png')
        pa_family(PAPICK).save('pa_4_family.png')
elif BATCH == 'limestone-ore':
    lo_sheet(); lo_caves()
    if OPTIONS: lo_options()
elif BATCH == 'loose-stones':
    ls_sheet().save('ls_1_stones.png')
elif BATCH == 'karst':
    _sets = ka_sets(); _sfx = '_all' if OPTIONS else ''
    ka_candidates(_sets).save(f'ka_1_candidates{_sfx}.png'); ka_neighbours(_sets).save(f'ka_2_neighbours{_sfx}.png')
    ka_hall(_sets).save(f'ka_3_hall{_sfx}.png'); ka_family(_sets).save(f'ka_4_family{_sfx}.png')
elif BATCH == 'flowstone':
    _sets = fl_sets(); _sfx = '_all' if OPTIONS else ''
    fl_candidates(_sets).save(f'fl_1_candidates{_sfx}.png'); fl_neighbours(_sets).save(f'fl_2_neighbours{_sfx}.png')
    fl_floor(_sets).save(f'fl_3_floor{_sfx}.png'); ka_hall(_sets).save(f'fl_4_hall{_sfx}.png')
    fl_family(_sets).save(f'fl_5_family{_sfx}.png')
elif BATCH == 'v6c-mossy-ice':
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        _opts = [(k, [f for f in _files if f.rsplit('_', 1)[0] == k]) for k in VCPICK]
        vc_candidates(_opts)
        _by = {k: o for k, o in _opts if o}; _n = max(len(o) for o in _by.values())
        _sets = [(f'set {i + 1}', {k: (_by[k][i] if k in _by and i < len(_by[k]) else _by.get(k, [VCPICK[k]])[0])
                                   for k in VCPICK}) for i in range(_n)]
        for t, p in _sets: vc_caves(t, p).save(f"vc_2_caves_{t.replace(' ', '')}.png")
        vc_floor(_sets).save('vc_3_floor_all.png')
        for t, p in _sets: vc_family(p).save(f"vc_4_family_{t.replace(' ', '')}.png")
    else:
        vc_caves('pick', VCPICK).save('vc_2_caves.png'); vc_floor([('pick', VCPICK)]).save('vc_3_floor.png')
        vc_family(VCPICK).save('vc_4_family.png')
elif BATCH == 'hot-spring':
    _keys = list(HSPICK)
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        _opts = [(k, [f for f in _files if f.rsplit('_', 1)[0] == k]) for k in _keys]
        hs_candidates(_opts)
        _by = dict(_opts); hs_water(_by['spring_floor']).save('hs_2_water_all.png')
        _n = max(len(o) for o in _by.values())
        _sets = [(f'set {i + 1}', {k: (o[i] if i < len(o) else o[0]) for k, o in _by.items()}) for i in range(_n)]
        hs_rings(_sets).save('hs_3_rings_all.png')
        for t, p in _sets: hs_family(p).save(f"hs_4_family_{t.replace(' ', '')}.png")
    else:
        hs_water([HSPICK['spring_floor']]).save('hs_2_water.png'); hs_rings([('pick', HSPICK)]).save('hs_3_rings.png')
        hs_family(HSPICK).save('hs_4_family.png')
elif BATCH == 'log-bleached':
    if OPTIONS:
        _opts = sorted(f[:-4] for f in os.listdir(EXTRA) if f.startswith('log_bleached_') and f.endswith('.png')
                       and not f.endswith('_top.png'))
        lb_candidates(_opts); lb_logs(_opts).save('lb_2_logs_all.png')
        lb_scenes(_opts).save('lb_3_fringe_all.png'); lb_family(_opts).save('lb_4_family_all.png')
    else:
        _o = [LBPICK['log_bleached']]
        lb_logs(_o).save('lb_2_logs.png'); lb_scenes(_o).save('lb_3_fringe.png'); lb_family(_o).save('lb_4_family.png')
elif BATCH == 'sinter':
    if OPTIONS:
        _opts = sorted(f[:-4] for f in os.listdir(EXTRA) if f.startswith('sinter_') and f.endswith('.png')
                       and not f.endswith('_top.png'))
        sin_candidates(_opts); sin_neighbours(_opts).save('sin_2_neighbours_all.png')
        sin_scenes(_opts).save('sin_3_field_all.png'); sin_family(_opts).save('sin_4_family_all.png')
    else:
        _o = [SINPICK['sinter']]
        sin_neighbours(_o).save('sin_2_neighbours.png'); sin_scenes(_o).save('sin_3_field.png')
        sin_family(_o).save('sin_4_family.png')
elif BATCH == 'obsidian':
    if OPTIONS:
        _opts = sorted((f[:-4] for f in os.listdir(EXTRA) if f.startswith('obsidian_') and f.endswith('.png')),
                       key=lambda f: (f.endswith('_OLD'), f))
        obs_candidates(_opts); obs_neighbours(_opts).save('obs_2_neighbours_all.png')
        obs_scenes(_opts).save('obs_3_scenes_all.png'); obs_family(_opts).save('obs_4_family_all.png')
    else:
        _o = [OBSPICK['obsidian']]
        obs_neighbours(_o).save('obs_2_neighbours.png'); obs_scenes(_o).save('obs_3_scenes.png')
        obs_family(_o).save('obs_4_family.png')
elif BATCH == 'moss-vines':
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        _opts = [(k, [f for f in _files if f.rsplit('_', 1)[0] == k]) for k in MVPICK]
        mv_candidates(_opts)
        _by = {k: o for k, o in _opts if o}; _n = max(len(o) for o in _by.values())
        _sets = [('now', dict(MVPICK))]
        for i in range(_n):  # option i of every voxel together (the recommended first)
            _sets.append((f'set {i + 1}', {k: (_by[k][i] if k in _by and i < len(_by[k]) else MVPICK[k]) for k in MVPICK}))
        mv_scene(_sets).save('mv_2_cloudtree_all.png')
    else:
        mv_scene([('pick', MVPICK)]).save('mv_2_cloudtree.png')
elif BATCH == 'v6b-s4':
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        _of = lambda pre: [f for f in _files if f.rsplit('_', 1)[0] == pre]
        _opts = [(k, _of(k)) for k in ('leaves_cherry', 'trunk_cherry_side', 'trunk_cherry_top', 'lily_pad', 'pink_petals',
                                       'trunk_pine_side', 'trunk_pine_top')]
        s4_candidates(_opts)
        _by = {k: o for k, o in _opts if o}; _n = max(len(o) for o in _by.values()); _sets = []
        for i in range(_n):  # option i of every voxel together (the recommended first)
            p = {k: (o[i] if i < len(o) else o[0]) for k, o in _by.items()}
            _sets.append((f'set {i + 1}', p))
        s4_logs(_sets).save('s4_2_logs_all.png'); s4_grove(_sets).save('s4_3_grove_all.png'); s4_pond(_sets).save('s4_4_pond_all.png')
    else:
        s4_logs([('pick', S4PICK)]).save('s4_2_logs.png'); s4_grove([('pick', S4PICK)]).save('s4_3_grove.png')
        s4_pond([('pick', S4PICK)]).save('s4_4_pond.png')
elif BATCH == 'v6v':
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        _opts = [(k, [f for f in _files if f.rsplit('_', 1)[0] == k]) for k in V6VPICK]
        v6v_candidates(_opts)
        v6v_neighbours([(k, o) for k, os_ in _opts for o in os_]).save('v6v_2_neighbours_all.png')
        _n = max(len(o) for _, o in _opts); _sets = []
        for i in range(_n):  # option i of every voxel together (the recommended first)
            _sets.append((f'set {i + 1}', {k: (o[i] if i < len(o) else o[0]) for k, o in _opts}))
        v6v_scenes(_sets).save('v6v_3_scenes_all.png')
        for t, p in _sets: v6v_family(p).save(f"v6v_4_family_{t.replace(' ', '')}.png")
    else:
        v6v_neighbours(list(V6VPICK.items())).save('v6v_2_neighbours.png')
        v6v_scenes([('pick', V6VPICK)]).save('v6v_3_scenes.png'); v6v_family(V6VPICK).save('v6v_4_family.png')
elif BATCH == 'ocean':
    if OPTIONS:
        _files = sorted(f[:-4] for f in os.listdir(EXTRA) if f.endswith('.png'))
        _codes = lambda pre: sorted({f.split('_')[-1] for f in _files if f.startswith(pre)})
        _opts = [('sea_pickle', _codes('sea_pickle1_')), ('sponge', sorted((f for f in _files if 'sponge_' in f), key=lambda f: f[-3:])),
                 ('packed_ice', [f for f in _files if f.startswith('packed_ice_')]), ('blue_ice', [f for f in _files if f.startswith('blue_ice_')]),
                 ('snow', [f for f in _files if f.startswith('snow_')]), ('ice', [f for f in _files if f.startswith('ice_')]),
                 ('bluecol', [f for f in _files if f.startswith('bluecol_')]), ('packedcol', [f for f in _files if f.startswith('packedcol_')])]
        ocean_candidates(_opts)
        _by = {k: o for k, o in _opts if o}; _n = max(len(o) for o in _by.values()); _sets = []
        for i in range(_n):  # option i of every voxel together (the recommended first)
            p = {k: (o[i] if i < len(o) else o[0]) for k, o in _by.items()}
            if 'sea_pickle' in p: p['sea_pickle'] = f"sea_pickle1_{p['sea_pickle']}"
            p.setdefault('sponge', 'tube_sponge'); p.setdefault('sponge_block', 'sponge')
            _sets.append((f'set {i + 1}', p))
        if 'ice' not in _by and all(k in _by for k in ('packed_ice', 'blue_ice')): ocean_iceberg([(t, {'snow': 'snow', **p}) for t, p in _sets]).save('ocean_2_iceberg_all.png')
        if 'sea_pickle' in _by: ocean_floor(_sets).save('ocean_3_floor_all.png')
        if all(k in _by for k in ('ice', 'packed_ice', 'blue_ice')):  # one sheet per recipe, then the blue colours
            _ice_sets = [(o.split('_')[-1], {'ice': o, 'packed_ice': o.replace('ice_', 'packed_ice_', 1),
                                              'blue_ice': o.replace('ice_', 'blue_ice_', 1)}) for o in _by['ice']]
            _rec = _ice_sets[0]  # the recommended recipe is the first; the other blue colours are shown on it
            _ice_sets += [(f"{_rec[0]}+{c.split('_')[-1]}", {**_rec[1], 'blue_ice': c})
                          for c in _by.get('bluecol', [])[1:]]
            for t, p in _ice_sets: ocean_ice_family(p).save(f"ocean_4_ice_family_{t.replace('+', '_')}.png")
            ocean_iceberg(_ice_sets).save('ocean_2_iceberg_all.png')
    else:
        ocean_iceberg([('pick', OCEANPICK)]).save('ocean_2_iceberg.png'); ocean_floor([('pick', OCEANPICK)]).save('ocean_3_floor.png')
        ocean_ice_family(OCEANPICK).save('ocean_4_ice_family.png')
elif BATCH == 'v6b':
    _keys = list(V6BPICK)
    if OPTIONS:
        _code = lambda f: f[:-4].split('_')[-1]
        _files = sorted(f for f in os.listdir(EXTRA) if f.endswith('.png'))
        _opts = [(k, [f[:-4] for f in _files if f[:-4].rsplit('_', 1)[0] == k and not (k == 'kelp' and 'top' in f)]) for k in _keys]
        v6b_candidates([(k, o) for k, o in _opts if k != 'kelp_top'])
        _by = dict(_opts)
        _n = max(len(o) for o in _by.values())
        _sets = []
        for i in range(_n):  # option i of every voxel together (the recommended first)
            p = {k: (o[i] if i < len(o) else o[0]) for k, o in _by.items() if o}
            p['kelp_top'] = p['kelp'].replace('kelp_', 'kelp_top_')
            _sets.append((f'set {i + 1}', p))
        v6b_reef(_sets).save('v6b_2_reef_all.png'); v6b_forest(_sets).save('v6b_3_forest_all.png')
        v6b_cloud(_sets).save('v6b_4_flat_flora_all.png')
    else:
        v6b_reef([('pick', V6BPICK)]).save('v6b_2_reef.png'); v6b_forest([('pick', V6BPICK)]).save('v6b_3_forest.png')
        v6b_cloud([('pick', V6BPICK)]).save('v6b_4_flat_flora.png')
elif BATCH == 'v6a':
    ore_sheet(); ore_lineup(); rock_sheet(); rock_family(); geode_sheet()
elif BATCH == 'v6g-raw-ore':
    if OPTIONS:
        # every <voxel>_<code>.png in the candidate dir, in code order
        _opts = [(k, sorted((f[:-4] for f in os.listdir(EXTRA) if f.startswith(k + '_') and f.endswith('.png')), key=_code_no))
                 for k in RAWPICK]
        raw_candidates(_opts); raw_veins(_opts).save('raw_2_veins_all.png'); raw_family(_opts).save('raw_3_family_all.png')
    else:
        _opts = [(k, [RAWPICK[k]]) for k in RAWPICK]
        raw_veins(_opts).save('raw_2_veins.png'); raw_family(_opts).save('raw_3_family.png')
elif BATCH == 'tall-reeds':
    tr_parts(); tr_shore()
elif BATCH == 'v6g-g4':
    if OPTIONS:
        g4_candidates()
        g4_neighbours([('loess', f'loess_LO{i}') for i in (1, 2, 3)] + [('till', f'till_TI{i}') for i in (1, 2, 3)]
                      + [('bogoak', (f'bogoak_BO{i}_side', f'bogoak_BO{i}_top')) for i in (1, 2)]).save('g4_2_neighbours_all.png')
        g4_profiles_sheet([('LO1/TI1/BO1', ('loess_LO1', 'till_TI1', 'bogoak_BO1_side', 'bogoak_BO1_top')),
                           ('LO2/TI2/BO2', ('loess_LO2', 'till_TI2', 'bogoak_BO2_side', 'bogoak_BO2_top')),
                           ('LO3/TI3/BO3', ('loess_LO3', 'till_TI3', 'bogoak_BO3', 'bogoak_BO3', True))]).save('g4_3_profiles_all.png')
    else:
        g4_neighbours([('loess', G4PICK['loess']), ('till', G4PICK['till']),
                       ('bogoak', (G4PICK['bogoak'], G4PICK['bogoak_top']))]).save('g4_2_neighbours.png')
        g4_profiles_sheet([('pick', (G4PICK['loess'], G4PICK['till'], G4PICK['bogoak'], G4PICK['bogoak_top']))]).save('g4_3_profiles.png')
    g4_family()
else:
    if OPTIONS:
        candidates_sheet()
        neighbour_sheet(['limestone_L1', 'limestone_L2', 'limestone_L3', 'gypsum_G1', 'gypsum_G2', 'gypsum_G3', 'laterite_T1',
                         'laterite_T2', 'laterite_T3', 'fossil_L1_F1', 'fossil_L1_F2', 'petrified_P1_side', 'petrified_P2_side',
                         'petrified_P3_side'])
    neighbour_sheet(None); walls_sheet(); strata_family(); fossil_sheet()
