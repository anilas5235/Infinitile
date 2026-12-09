"""Box-model voxels (ocean voxel session, 2026-12-09): small upright boxes standing on the block floor, such as sea
pickles and tube sponges. Like the Torch, a box is five quads (four sides and a top) and the shape is data only.

One tile per voxel is the front view of its boxes, so it is also the flat inventory icon. Every box has its own
rectangle in the tile: its x range in texels (1/16 block) and its height from the bottom. All four sides of a box show
that rectangle, so a box needs a square footprint. The top shows either the rectangle's top texel row, stretched over
the box depth (top='tip'), or a square of the tile just above the rectangle (top='cap').

    python Docs/Tools/box_shapes.py <project root>              writes the quad and shape assets of every layout
    python Docs/Tools/box_shapes.py <project root> --check      fails if a written asset differs

make_tiles.py imports LAYOUTS and tile(); voxel_review_sheet.py imports render() for a 3D preview. The GUIDs come from
the asset names (uuid5), so a re-run writes the same files."""
import math
import os
import sys
import uuid

from PIL import Image, ImageDraw

N = 128  # tile size in px
T = 8    # px per texel (16 texels per block)


class Box:
    """An upright box on the block floor: x0..x1 and z0..z1 in texels (square footprint), h texels high."""

    def __init__(self, x0, z0, w, h, top='tip'):
        self.x0, self.x1, self.z0, self.z1, self.h, self.top = x0, x0 + w, z0, z0 + w, h, top
        self.w = w
        assert 0 <= self.x0 and self.x1 <= 16 and 0 <= self.z0 and self.z1 <= 16, 'box inside the block'
        assert h + (w if top == 'cap' else 0) <= 16, 'rectangle (and cap) inside the tile'


# The layouts: shape name -> boxes. No two boxes of one layout overlap in x (each has its own tile rectangle).
LAYOUTS = {
    # Sea pickles: 1 to 4 slender colonies, 3 texels wide, 4 to 7 high; the top shows the glowing tip row.
    'SeaPickle1': [Box(7, 6, 3, 6)],
    'SeaPickle2': [Box(4, 8, 3, 6), Box(9, 4, 3, 4)],
    'SeaPickle3': [Box(2, 8, 3, 5), Box(6, 3, 3, 7), Box(11, 9, 3, 4)],
    'SeaPickle4': [Box(1, 3, 3, 6), Box(5, 10, 3, 4), Box(9, 4, 3, 7), Box(12, 11, 3, 5)],
    # Tube sponge: three tubes of different heights, open at the top (the cap square shows the opening).
    'TubeSponge': [Box(2, 3, 4, 10, 'cap'), Box(7, 9, 3, 6, 'cap'), Box(11, 4, 3, 8, 'cap')],
}


def rect(b):
    """The box's side rectangle in the tile, in px (left, top, right, bottom); the cap square sits on top of it."""
    return b.x0 * T, N - b.h * T, b.x1 * T, N


def tile(boxes, paint):
    """The tile of one layout: paint(box, i, j) gives the colour of texel column i (0 = left) and row j (0 = bottom) of
    the box's side, j == box.h .. box.h + w - 1 being the cap rows (cap boxes only); None leaves it clear."""
    im = Image.new('RGBA', (N, N), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    for b in boxes:
        rows = b.h + (b.w if b.top == 'cap' else 0)
        for j in range(rows):
            for i in range(b.w):
                c = paint(b, i, j)
                if c is None: continue
                x = (b.x0 + i) * T; y = N - (j + 1) * T
                d.rectangle([x, y, x + T - 1, y + T - 1], fill=tuple(c[:3]) + (255,))
    return im


def quads(b):
    """The five quads of a box as (name, positions p00..p03, uvs uv00..uv03), in the Torch's conventions: every side
    shows the tile rectangle unmirrored as seen from outside, the normal (p01 - p00) x (p02 - p00) points out."""
    s = 1 / 16
    x0, x1, z0, z1, h = b.x0 * s, b.x1 * s, b.z0 * s, b.z1 * s, b.h * s
    u0, u1, v0, vh = b.x0 * s, b.x1 * s, 0.0, b.h * s
    if b.top == 'cap': tv0, tv1 = vh, vh + b.w * s
    else: tv0, tv1 = vh - s, vh
    return [
        ('Front', [(x0, 0, z1), (x1, 0, z1), (x0, h, z1), (x1, h, z1)], [(u1, v0), (u0, v0), (u1, vh), (u0, vh)]),
        ('Back', [(x0, 0, z0), (x0, h, z0), (x1, 0, z0), (x1, h, z0)], [(u0, v0), (u0, vh), (u1, v0), (u1, vh)]),
        ('Left', [(x0, 0, z0), (x0, 0, z1), (x0, h, z0), (x0, h, z1)], [(u1, v0), (u0, v0), (u1, vh), (u0, vh)]),
        ('Right', [(x1, 0, z0), (x1, h, z0), (x1, 0, z1), (x1, h, z1)], [(u0, v0), (u0, vh), (u1, v0), (u1, vh)]),
        ('Up', [(x0, h, z0), (x0, h, z1), (x1, h, z0), (x1, h, z1)], [(u0, tv0), (u0, tv1), (u1, tv0), (u1, tv1)]),
    ]


def _normal(p):
    a = [p[1][k] - p[0][k] for k in range(3)]; c = [p[2][k] - p[0][k] for k in range(3)]
    n = (a[1] * c[2] - a[2] * c[1], a[2] * c[0] - a[0] * c[2], a[0] * c[1] - a[1] * c[0])
    ln = math.sqrt(sum(v * v for v in n)) or 1
    return tuple(v / ln for v in n)


# --- 3D preview (review sheets) -------------------------------------------------------------------------------------
SHADE = {(0, 1, 0): 1.0, (1, 0, 0): .80, (0, 0, 1): .90}  # top, +x, +z faces (the ones the preview looks at)


CROSS = [('D1', [(0, 0, 0), (0, 1, 0), (1, 0, 1), (1, 1, 1)], [(0, 0), (0, 1), (1, 0), (1, 1)]),
         ('D2', [(0, 0, 1), (0, 1, 1), (1, 0, 0), (1, 1, 0)], [(0, 0), (0, 1), (1, 0), (1, 1)])]


def render(boxes, tex, px=128, light=1.0, bg=None, ground=None):
    """An isometric view of the boxes (seen from +x +z, above) drawn from their quads and the tile tex, px wide per
    block, times light (a factor or an (r, g, b) tuple); boxes='cross' draws the tile on the two diagonal quads of a cross plant instead, 'cube' on a whole block; ground: an optional block
    tile drawn as the floor under them."""
    c30, s30 = math.cos(math.pi / 6), math.sin(math.pi / 6)
    W = px * 2 * c30; H = px * (2 * s30 + 1.2)
    im = Image.new('RGBA', (int(W) + 2, int(H) + 2), (bg or (0, 0, 0)) + ((255,) if bg else (0,)))
    ox, oy = W / 2, px * 1.2 + 1
    proj = lambda p: (ox + (p[0] - p[2]) * c30 * px, oy + (p[0] + p[2]) * s30 * px - p[1] * px - px * s30 * 0)
    tex = tex.convert('RGBA')

    def face(p3, uv, img, shade):
        (ax, ay), (bx, by), (cx, cy) = proj(p3[0]), proj(p3[1]), proj(p3[2])
        (au, av), (bu, bv), (cu, cv) = [(u * img.width, (1 - v) * img.height) for u, v in uv[:3]]
        # screen = A + a (B - A) + b (C - A); texture = uvA + a (uvB - uvA) + b (uvC - uvA)
        e1, e2 = (bx - ax, by - ay), (cx - ax, cy - ay)
        det = e1[0] * e2[1] - e1[1] * e2[0]
        if abs(det) < 1e-9: return
        i11, i12, i21, i22 = e2[1] / det, -e2[0] / det, -e1[1] / det, e1[0] / det  # (X,Y) - A -> (a, b)
        du1, dv1, du2, dv2 = bu - au, bv - av, cu - au, cv - av
        ka = (du1 * i11 + du2 * i21, du1 * i12 + du2 * i22)
        kb = (dv1 * i11 + dv2 * i21, dv1 * i12 + dv2 * i22)
        coef = (ka[0], ka[1], au - ka[0] * ax - ka[1] * ay, kb[0], kb[1], av - kb[0] * ax - kb[1] * ay)
        f = img.transform(im.size, Image.AFFINE, coef, Image.NEAREST)
        m = Image.new('L', im.size, 0)
        d = proj(p3[3])
        ImageDraw.Draw(m).polygon([(ax, ay), (bx, by), d, (cx, cy)], fill=255)
        m = Image.composite(f.getchannel('A'), m, m) if f.mode == 'RGBA' else m
        ks = [shade * c for c in (light if isinstance(light, tuple) else (light,) * 3)]
        f = Image.merge('RGB', [ch.point(lambda v, k=k: int(v * k)) for ch, k in zip(f.convert('RGB').split(), ks)]).convert('RGBA')
        f.putalpha(m)
        im.alpha_composite(f)

    if ground is not None:
        g = ground.convert('RGBA')
        face([(0, 0, 0), (0, 0, 1), (1, 0, 0), (1, 0, 1)], [(0, 0), (0, 1), (1, 0), (1, 1)], g, 1.0)
    if boxes == 'cross':  # far quad first; both faces show the tile
        for _, p, uv in CROSS[::-1]: face(p, uv, tex, .92)
        return im
    if boxes == 'cube':  # a whole block: the tile on its three faces in view
        for p, k in (([(0, 1, 0), (0, 1, 1), (1, 1, 0), (1, 1, 1)], 1.0), ([(1, 0, 0), (1, 1, 0), (1, 0, 1), (1, 1, 1)], .80),
                     ([(1, 0, 1), (0, 0, 1), (1, 1, 1), (0, 1, 1)], .90)):
            face(p, [(0, 0), (0, 1), (1, 0), (1, 1)], tex, k)
        return im
    for b in sorted(boxes, key=lambda b: (b.x0 + b.z0)):  # far boxes first
        for _, p, uv in quads(b):
            n = tuple(round(v) for v in _normal(p))
            if n in SHADE: face(p, uv, tex, SHADE[n])
    return im


# --- Assets ---------------------------------------------------------------------------------------------------------
QUAD_SCRIPT = '445781633436408eb1618f0f35f27b48'   # QuadDefinition.cs
SHAPE_SCRIPT = '33d8813f542849ba9f913f9b873fda02'  # VoxelShape.cs
_NS = uuid.UUID('6f1c7f0e-2b55-4c4e-9a1a-6b3c1a0f5e21')
HEAD = ('%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!114 &11400000\nMonoBehaviour:\n  m_ObjectHideFlags: 0\n'
        '  m_CorrespondingSourceObject: {fileID: 0}\n  m_PrefabInstance: {fileID: 0}\n  m_PrefabAsset: {fileID: 0}\n'
        '  m_GameObject: {fileID: 0}\n  m_Enabled: 1\n  m_EditorHideFlags: 0\n')
META = ('fileFormatVersion: 2\nguid: {}\nNativeFormatImporter:\n  externalObjects: {{}}\n  mainObjectFileID: 11400000\n'
        '  userData: \n  assetBundleName: \n  assetBundleVariant: \n')


def guid(name):
    return uuid.uuid5(_NS, 'Infinitile/Shapes/' + name).hex


def _num(v):
    v = round(v, 6)
    return str(int(v)) if v == int(v) else repr(v)


def _v3(p): return '{x: %s, y: %s, z: %s}' % tuple(_num(c) for c in p)
def _v2(p): return '{x: %s, y: %s}' % tuple(_num(c) for c in p)


def assets():
    """Every asset file of every layout: {relative path: text}, under Standard/Shapes/<layout>/."""
    out = {}
    for shape, boxes in LAYOUTS.items():
        refs = []
        for k, b in enumerate(boxes):
            for side, p, uv in quads(b):
                name = f'{shape}Box{k + 1}{side}'
                body = HEAD + (f'  m_Script: {{fileID: 11500000, guid: {QUAD_SCRIPT}, type: 3}}\n  m_Name: {name}\n'
                               '  m_EditorClassIdentifier: Assembly-CSharp::Runtime.Engine.VoxelConfig.Data.QuadDefinition\n')
                body += ''.join(f'  position0{i}: {_v3(q)}\n' for i, q in enumerate(p))
                body +=''.join(f'  uv0{i}: {_v2(q)}\n' for i, q in enumerate(uv))
                out[f'{shape}/{name}.asset'] = body
                out[f'{shape}/{name}.asset.meta'] = META.format(guid(name))
                refs.append(guid(name))
        body = HEAD + (f'  m_Script: {{fileID: 11500000, guid: {SHAPE_SCRIPT}, type: 3}}\n  m_Name: {shape}\n'
                       '  m_EditorClassIdentifier: Assembly-CSharp::Runtime.Engine.VoxelConfig.Data.VoxelShape\n  quads:\n')
        body += ''.join(f'  - quadDef: {{fileID: 11400000, guid: {g}, type: 2}}\n    drawCondition: 0\n' for g in refs)
        out[f'{shape}/{shape}.asset'] = body
        out[f'{shape}/{shape}.asset.meta'] = META.format(guid(shape))
        out[f'{shape}.meta'] = ('fileFormatVersion: 2\nguid: {}\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {{}}\n'
                                '  userData: \n  assetBundleName: \n  assetBundleVariant: \n').format(guid(shape + '/'))
    return out


if __name__ == '__main__':
    root = sys.argv[1]; check = '--check' in sys.argv
    base = os.path.join(root, 'Assets/Engine/Resources/VoxelDataPackages/Standard/Shapes')
    bad = []
    for rel, text in assets().items():
        path = os.path.join(base, rel)
        if check:
            if not os.path.exists(path) or open(path, encoding='utf-8', newline='').read().replace('\r\n', '\n') != text:
                bad.append(rel)
            continue
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, 'w', encoding='utf-8', newline='\n') as f: f.write(text)
    if check:
        print('differs:', bad if bad else 'none'); sys.exit(1 if bad else 0)
    print(len(assets()), 'files ->', base)
