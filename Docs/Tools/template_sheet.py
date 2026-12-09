"""Review sheets for plant templates (§11.5): every template of a folder drawn from its JSON with the voxels' own tiles,
as an isometric view from two opposite corners and a side view, labelled with its name, size, band and palette.
Needs Pillow.
Usage: python Docs/Tools/template_sheet.py <project root> <template dir> <out dir> [--cols 6] [--block 12]
       [--bg r,g,b] [--ground r,g,b]
Every *.json under <template dir> that is a template ("kind": "template") goes on the sheet of its folder; sets are
skipped. One PNG per folder (a kind) is written to <out dir>. Cube voxels are drawn as blocks; voxels with another shape
(cross and fan plants, wall fans, flat lichen) are drawn from their shape's quads, turned by the orientation suffix.
--bg and --ground recolour the card and the footprint (a sea floor for the reefs, for example)."""
import sys, os, json, re, glob
from PIL import Image, ImageDraw, ImageFont

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
COLS = int(_opt('--cols', '6')); A = int(_opt('--block', '12')) // 2
_pos = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))]
ROOT, SRC, OUT = _pos[0], _pos[1], _pos[2]
os.makedirs(OUT, exist_ok=True)
_rgb = lambda t: tuple(int(c) for c in t.split(','))
BG = _rgb(_opt('--bg', '34,34,40')); FG = (230, 230, 230); DIM = (150, 150, 160); GROUND = _rgb(_opt('--ground', '70,74,64'))
try:
    FONT = ImageFont.truetype('arial.ttf', 14); SMALL = ImageFont.truetype('arial.ttf', 11)
except OSError:
    FONT = SMALL = ImageFont.load_default()
PACKAGE = os.path.join(ROOT, 'Assets/Engine/Resources/VoxelDataPackages/Standard')

# --- voxel name -> face tiles ---------------------------------------------------------------------------------------
_guid_png = {}
for meta in glob.glob(os.path.join(ROOT, 'Assets/**/*.png.meta'), recursive=True):
    with open(meta, encoding='utf-8', errors='ignore') as f:
        m = re.search(r'^guid: (\w+)', f.read(), re.M)
    if m: _guid_png[m.group(1)] = meta[:-5]
_assets = {}
for _p in glob.glob(os.path.join(PACKAGE, '**/*.asset'), recursive=True):
    with open(_p, encoding='utf-8', errors='ignore') as _f:
        if 'textureMode:' in _f.read(): _assets[os.path.basename(_p)[:-6]] = _p  # voxels only, not species of the same name
_tiles, _faces = {}, {}
_guid_asset = {}
for meta in glob.glob(os.path.join(PACKAGE, 'Shapes/**/*.asset.meta'), recursive=True):
    with open(meta, encoding='utf-8', errors='ignore') as f:
        m = re.search(r'^guid: (\w+)', f.read(), re.M)
    if m: _guid_asset[m.group(1)] = meta[:-5]
_shapes = {}


def _vec(t, k):
    m = re.search(r'^  %s: \{x: ([-\d.e]+), y: ([-\d.e]+)(?:, z: ([-\d.e]+))?\}' % k, t, re.M)
    return tuple(float(v) for v in m.groups() if v is not None)


def shape(name):
    """The quads of a voxel's shape as [((x, y, z) at uv (0, 1), at uv (1, 1), at uv (0, 0))], or None for a cube."""
    if name not in _shapes:
        with open(_assets[name], encoding='utf-8') as f:
            m = re.search(r'^  shape: \{fileID: 11400000, guid: (\w+)', f.read(), re.M)
        quads = None
        if m and _guid_asset.get(m.group(1)) and os.path.basename(_guid_asset[m.group(1)]) != 'Cube.asset':
            with open(_guid_asset[m.group(1)], encoding='utf-8') as f:
                refs = re.findall(r'quadDef: \{fileID: 11400000, guid: (\w+)', f.read())
            quads = []
            for g in refs:
                with open(_guid_asset[g], encoding='utf-8') as f:
                    t = f.read()
                corner = {_vec(t, 'uv0%d' % i): _vec(t, 'position0%d' % i) for i in range(4)}
                quads.append((corner[(0.0, 1.0)], corner[(1.0, 1.0)], corner[(0.0, 0.0)]))
        _shapes[name] = quads
    return _shapes[name]


# orientation suffix -> the turn of a shape's points about the voxel centre (VoxelOrientation.Rotation)
_TURN = {
    '': lambda x, y, z: (x, y, z),
    '+x': lambda x, y, z: (z, y, -x), '-z': lambda x, y, z: (-x, y, -z), '-x': lambda x, y, z: (-z, y, x),
    '+y': lambda x, y, z: (x, z, -y), '-y': lambda x, y, z: (x, -z, y),
}


def turned(quads, orient, flip):
    """The quads turned by the orientation (and by 180° about y for the −x −z view), in cell coordinates."""
    turn = _TURN.get(orient, _TURN[''])
    out = []
    for quad in quads:
        q = []
        for (x, y, z) in quad:
            a, b, c = turn(x - .5, y - .5, z - .5)
            if flip: a, c = -a, -c
            q.append((a + .5, b + .5, c + .5))
        out.append(q)
    return out


def _png(guid, px):
    key = (guid, px)
    if key not in _tiles:
        im = Image.open(_guid_png[guid]).convert('RGBA')
        _tiles[key] = im.resize((px, px), Image.BOX)
    return _tiles[key]


def faces(name):
    """(top, side) tile guids of a voxel by its plain name (no prefix, no orientation)."""
    if name not in _faces:
        with open(_assets[name], encoding='utf-8') as f:
            t = f.read()
        g = lambda k: (re.search(r'^  %s: \{fileID: 2800000, guid: (\w+)' % k, t, re.M) or [None, None])[1]
        mode = int(re.search(r'^  textureMode: (\d+)', t, re.M).group(1))
        top, side, every = g('top'), g('side'), g('all')
        _faces[name] = (top or every, side or every) if mode in (1, 2) else (every or top, every or side)
    return _faces[name]


def parse(entry):
    """'std:LogOak#x' -> ('LogOak', 'x')."""
    name, _, orient = entry.partition('#')
    return name.split(':', 1)[-1], orient


# --- drawing ---------------------------------------------------------------------------------------------------------
def _affine(tile, o, u, v):
    """The tile mapped onto the parallelogram o + s·u + t·v (s, t in 0…1), as (image, top-left)."""
    pts = [o, (o[0] + u[0], o[1] + u[1]), (o[0] + v[0], o[1] + v[1]), (o[0] + u[0] + v[0], o[1] + u[1] + v[1])]
    x0, y0 = min(p[0] for p in pts), min(p[1] for p in pts)
    x1, y1 = max(p[0] for p in pts), max(p[1] for p in pts)
    w, h = int(x1 - x0) + 1, int(y1 - y0) + 1
    det = u[0] * v[1] - u[1] * v[0]
    if abs(det) < 1: return Image.new('RGBA', (1, 1), (0, 0, 0, 0)), (int(x0), int(y0))  # seen edge-on
    n = tile.width
    # output (X, Y) relative to the box -> tile (s·n, t·n)
    ox, oy = o[0] - x0, o[1] - y0
    a, b = v[1] / det * n, -v[0] / det * n
    d, e = -u[1] / det * n, u[0] / det * n
    c, f = -(a * ox + b * oy), -(d * ox + e * oy)
    return tile.transform((w, h), Image.AFFINE, (a, b, c, d, e, f), Image.NEAREST), (int(x0), int(y0))


def _shade(im, k):
    r, g, b, a = im.split()
    return Image.merge('RGBA', [c.point(lambda x: int(x * k)) for c in (r, g, b)] + [a])


def iso(cells, size, flip, ground=0):
    """Isometric view from the +x +z corner (flip: from the −x −z corner), y up; cells: {(x, y, z): (name, orient)}.
    The footprint lies on the ground layer, over the voxels sunk below it."""
    sx, sy, sz = size
    if flip: cells = {(sx - 1 - x, y, sz - 1 - z): c for (x, y, z), c in cells.items()}
    proj = lambda X, Y, Z: ((X - Z) * A + sz * A, (X + Z) * A / 2 - Y * A + sy * A + 2)
    W, H = (sx + sz) * A + 2, int((sx + sz) * A / 2 + sy * A) + 4
    im = Image.new('RGBA', (W, H), (0, 0, 0, 0))
    # the ground layer's footprint
    d = ImageDraw.Draw(im)
    t = 2 * A
    solid = {p for p, (name, _) in cells.items() if not shape(name)}
    order = sorted(cells, key=lambda p: (p[1] >= ground, p[0] + p[2], p[1]))
    floor = next((i for i, p in enumerate(order) if p[1] >= ground), len(order))
    for i, (x, y, z) in enumerate(order):
        if i == floor:
            g = ground
            d.polygon([proj(0, g, 0), proj(sx, g, 0), proj(sx, g, sz), proj(0, g, sz)], fill=GROUND + (255,))
        name, orient = cells[(x, y, z)]
        top, side = faces(name)
        quads = shape(name)
        if quads:
            tile = _png(side, t)
            qs = turned(quads, orient, flip)
            for q in sorted(qs, key=lambda q: sum(p[0] + p[2] for p in q)):
                o, u, v = (proj(x + p[0], y + p[1], z + p[2]) for p in q)
                f, at = _affine(tile, o, (u[0] - o[0], u[1] - o[1]), (v[0] - o[0], v[1] - o[1]))
                im.alpha_composite(f, at)
            continue
        # a log lying along x shows its end on the ±x faces, along z on the ±z faces
        topt, xside, zside = _png(top, t), _png(side, t), _png(side, t)
        if orient == 'x': topt, xside, zside = _png(side, t).rotate(90), _png(top, t), _png(side, t).rotate(90)
        elif orient == 'z': topt, xside, zside = _png(side, t), _png(side, t).rotate(90), _png(top, t)
        if (x, y + 1, z) not in solid:
            p, q = proj(x, y + 1, z), proj(x + 1, y + 1, z)
            r = proj(x, y + 1, z + 1)
            f, at = _affine(topt, p, (q[0] - p[0], q[1] - p[1]), (r[0] - p[0], r[1] - p[1]))
            im.alpha_composite(f, at)
        if (x + 1, y, z) not in solid:
            p, q, r = proj(x + 1, y + 1, z + 1), proj(x + 1, y + 1, z), proj(x + 1, y, z + 1)
            f, at = _affine(_shade(xside, .8), p, (q[0] - p[0], q[1] - p[1]), (r[0] - p[0], r[1] - p[1]))
            im.alpha_composite(f, at)
        if (x, y, z + 1) not in solid:
            p, q, r = proj(x, y + 1, z + 1), proj(x + 1, y + 1, z + 1), proj(x, y, z + 1)
            f, at = _affine(_shade(zside, .62), p, (q[0] - p[0], q[1] - p[1]), (r[0] - p[0], r[1] - p[1]))
            im.alpha_composite(f, at)
    if floor == len(order):
        d.polygon([proj(0, ground, 0), proj(sx, ground, 0), proj(sx, ground, sz), proj(0, ground, sz)], fill=GROUND + (255,))
    return im


def side_view(cells, size, ground=0):
    """Orthographic view from +z: the nearest block of each (x, y), darker the farther back, and the plants in front of
    it; the line is the ground."""
    sx, sy, sz = size
    px = A
    im = Image.new('RGBA', (sx * px, sy * px + 2), (0, 0, 0, 0))
    best = {}
    for (x, y, z), c in sorted(cells.items(), key=lambda e: e[0][2]):
        if shape(c[0]): continue
        best[(x, y)] = (z, c)
    for (x, y), (z, (name, orient)) in best.items():
        top, side = faces(name)
        tile = _png(top, px) if orient == 'z' else _png(side, px).rotate(90) if orient == 'x' else _png(side, px)
        im.alpha_composite(_shade(tile, .55 + .45 * (z + 1) / sz), (x * px, (sy - 1 - y) * px))
    for (x, y, z), (name, orient) in sorted(cells.items(), key=lambda e: e[0][2]):
        if shape(name) and ((x, y) not in best or z > best[(x, y)][0]):
            im.alpha_composite(_shade(_png(faces(name)[1], px), .55 + .45 * (z + 1) / sz), (x * px, (sy - 1 - y) * px))
    gy = (sy - ground) * px
    ImageDraw.Draw(im).line([(0, gy), (sx * px, gy)], fill=GROUND + (255,), width=2)
    return im


def load(path):
    with open(path, encoding='utf-8') as f:
        j = json.load(f)
    if j.get('kind') != 'template': return None
    sx, sy, sz = j['size']
    pal = [parse(p) for p in j['palette']]
    cells = {}
    for y, layer in enumerate(j['layers']):
        for z, row in enumerate(layer):
            for x, ch in enumerate(row):
                if ch != '.': cells[(x, y, z)] = pal[int(ch, 36) if ch.isdigit() or ch.islower() else 36 + ord(ch) - 65]
    return j, cells


def card(path):
    loaded = load(path)
    if not loaded: return None
    j, cells = loaded
    size = tuple(j['size'])
    g = j.get('ground', 0)
    views = [iso(cells, size, False, g), iso(cells, size, True, g), side_view(cells, size, g)]
    band = j.get('band') or [-1, -1]
    lines = [j['name'], f"{size[0]}×{size[2]}×{size[1]}, {len(cells)} voxels" + (f", band {band[0]}–{band[1]}" if band[0] >= 0 else '')]
    gap = 8
    w = sum(v.width for v in views) + gap * (len(views) - 1)
    h = max(v.height for v in views) + 36
    c = Image.new('RGBA', (max(w, 160), h), BG + (255,))
    d = ImageDraw.Draw(c)
    d.text((0, 0), lines[0], fill=FG, font=FONT)
    d.text((0, 16), lines[1], fill=DIM, font=SMALL)
    x = 0
    for v in views:
        c.alpha_composite(v, (x, h - v.height)); x += v.width + gap
    return c


def sheet(title, cards, out):
    pad = 14
    cards = [c for c in cards if c]
    rows = [cards[i:i + COLS] for i in range(0, len(cards), COLS)]
    W = max(sum(c.width for c in r) + pad * (len(r) + 1) for r in rows)
    H = 40 + sum(max(c.height for c in r) + pad for r in rows) + pad
    s = Image.new('RGB', (W, H), BG)
    ImageDraw.Draw(s).text((pad, 12), title, fill=FG, font=FONT)
    y = 40
    for r in rows:
        x = pad
        for c in r:
            s.paste(c, (x, y), c); x += c.width + pad
        y += max(c.height for c in r) + pad
    s.save(out)
    print(os.path.basename(out), s.size, len(cards), 'templates')


groups = {}
for p in sorted(glob.glob(os.path.join(SRC, '**/*.json'), recursive=True)):
    groups.setdefault(os.path.dirname(p), []).append(p)
for folder, paths in groups.items():
    kind = os.path.relpath(folder, SRC).replace(os.sep, '_')
    kind = os.path.basename(SRC.rstrip('/\\')) if kind == '.' else kind
    cards = [card(p) for p in paths]
    if any(cards): sheet(f'{kind}: {sum(1 for c in cards if c)} templates (iso from +x+z, iso from −x−z, side from +z)', cards,
                         os.path.join(OUT, f'{kind}.png'))
