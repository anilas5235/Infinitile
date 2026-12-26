"""Offline check of the JSON voxel models: does a face show pixels of the tile that are not its own, do two faces flicker,
does a UV leave the tile? It bakes every model as VoxelModel.Bake does, finds the tiles through the voxel assets and
samples each face's border as the shaders do. Needs Pillow and numpy; no Unity.

    python .claude/skills/new-voxel-model/check_model_uvs.py <project root> [<model name> ...] [--tiles <dir>] [--all]
    python .claude/skills/new-voxel-model/check_model_uvs.py <project root> --model <json> --tile <png>

The first form checks the shipped models with the tiles of their voxels. --tiles: PNGs in that folder replace the
committed tiles of the same name. --all: also print clean models. The second form checks a candidate that no voxel uses
yet; --tile is used for every face, or give it once per slot: --tile body=<png> --tile tip=<png>.

Per model and tile set:
  ERROR model   the engine would reject the model (the known keys are read from the checkout's VoxelModel.cs)
  ERROR tile    a face without a texture, a missing tile, or one that is not 128 px
  ERROR clear   a face that lies on clear pixels only: it does not show in the game
  ERROR uv      a UV outside 0 ... 16: the shader clamps it, so the face smears the tile's border row
  ERROR flicker two faces in one plane that overlap: the depth test picks one per pixel and it flickers
  bleed         at the face's border the sampled colour differs from the face's own by 24 or more of 255, on a tenth of the
                border or more. mip 0 is close up: the edge cuts through a tile pixel of another colour, a band of its own
                width. mip 1 is ~15 blocks away, mip 2 ~30, mip 3 ~60 (128 px per block, 1080p, 60 degrees; a face with
                half the tile texels per texel shows them twice as far away)
  slit          an edge shared with another face cuts through a clear pixel: a gap of up to one tile pixel, close up
  on the pixel  shared edges that end exactly on a pixel border with clear pixels past it: alpha is the cut-off right on the
                edge, so single screen pixels can drop out. Paint one pixel past the edge
  tiny          a UV area without the centre of any tile pixel: nothing to compare
  out           corners outside the block, in texels (page bounds: 2.67 to the sides, 3.2 down, nothing upwards; a random offset uses
                up the same room)
Not seen: slits and steps on a leaning edge that the tile cuts out of its rectangle, and open ends one can look into; look at
those in the game.
Exit code 1 on an ERROR, 2 on a wrong call. Bleed and slit are hints: look at the place before you change anything."""
import argparse
import glob
import json
import math
import os
import re
import sys

import numpy as np
from PIL import Image

N, T = 128, 8  # tile px, px per texel
MIPS, CONTRAST, SHARE = 4, 24, .1
FACES = ('up', 'down', 'south', 'north', 'west', 'east')
SIDE = {'up': 'top', 'down': 'bottom', 'south': 'front', 'north': 'back', 'west': 'left', 'east': 'right'}
RING = ((0, 1), (1, 3), (3, 2), (2, 0))  # the quad's four edges as corner indices
BOUNDS = ((-16 / 6, 16 + 16 / 6), (-3.2, 16.0), (-16 / 6, 16 + 16 / 6))


# --- VoxelModel.Parse -----------------------------------------------------------------------------------------------
KEYS = {}  # what CheckKeys allows, by the name it is called with


def read_keys(root):
    found = glob.glob(os.path.join(root, 'Assets/Engine/Scripts/VoxelConfig/**/VoxelModel.cs'), recursive=True)
    text = open(found[0], encoding='utf-8').read() if found else ''
    for var, kind in (('root', 'model'), ('element', 'element'), ('r', 'rotation'), ('face', 'face')):
        m = re.search(r'CheckKeys\(%s, (?:"\w+"|where), ("[^)]*)\);' % var, text)
        if not m: sys.exit(f'{root}: no key list for a {kind} in VoxelModel.cs. Is this the project root?')
        KEYS[kind] = re.findall(r'"(\w+)"', m.group(1))


def parse(path):
    """The model, or a ValueError with the first thing that VoxelModel.Parse rejects."""
    def need(ok, text):
        if not ok: raise ValueError(text)

    def keys(d, kind, where):
        need(isinstance(d, dict), f'{where}: not an object')
        for k in d: need(k in KEYS[kind], f"{where}: unknown key '{k}' (this checkout knows {', '.join(KEYS[kind])})")

    number = lambda v: isinstance(v, (int, float)) and not isinstance(v, bool)
    vector = lambda v, n: isinstance(v, list) and len(v) == n and all(map(number, v))
    flag = lambda d, k, where: need(isinstance(d.get(k, True), bool), f"{where}: '{k}' must be true or false")
    model = json.load(open(path, encoding='utf-8')); keys(model, 'model', 'model')
    for k in KEYS['model']:
        if k not in ('elements', 'comment'): flag(model, k, 'model')
    need(isinstance(model.get('elements'), list), "'elements' must be a list")
    for i, e in enumerate(model['elements']):
        where = f'element {i}'; keys(e, 'element', where)
        for k in ('from', 'to'): need(vector(e.get(k), 3), f"{where}: '{k}' needs 3 numbers")
        need(all(a <= b for a, b in zip(e['from'], e['to'])), f"{where}: 'from' must not exceed 'to'")
        need(min(e['from']) >= -16 and max(e['to']) <= 32, f'{where}: coordinates must lie in -16 ... 32')
        if 'top' in e:
            need(vector(e['top'], 4), f"{where}: 'top' needs 4 numbers")
            need(all(a < b for a, b in zip(e['from'], e['to'])), f"{where}: 'top' needs a box, not a plane")
            need(e['top'][0] <= e['top'][2] and e['top'][1] <= e['top'][3], f"{where}: 'top' must be [x1, z1, x2, z2] with x1 <= x2, z1 <= z2")
            need(min(e['top']) >= -16 and max(e['top']) <= 32, f'{where}: coordinates must lie in -16 ... 32')
        rot = e.get('rotation', [])
        for r in rot if isinstance(rot, list) else [rot]:
            keys(r, 'rotation', f'{where} rotation'); flag(r, 'rescale', where)
            need(r.get('axis') in ('x', 'y', 'z'), f"{where}: 'axis' must be x, y or z")
            need(vector(r.get('origin'), 3), f"{where}: 'origin' needs 3 numbers")
            need(number(r.get('angle', 0)) and -90 < r.get('angle', 0) < 90, f"{where}: 'angle' must lie between -90 and 90")
        need(isinstance(e.get('faces'), dict), f"{where}: 'faces' must be an object")
        for name, d in e['faces'].items():
            need(name in FACES, f"{where}: unknown face '{name}'"); here = f'{where} {name}'; keys(d, 'face', here)
            need('uv' not in d or vector(d['uv'], 4), f"{here}: 'uv' needs 4 numbers")
            need(d.get('rotation', 0) in (0, 90, 180, 270), f"{here}: 'rotation' must be 0, 90, 180 or 270")
            t = d.get('texture', '#side'); need(isinstance(t, str) and re.match('#.', t), f"{here}: 'texture' must be a slot like \"#side\"")
            need(d.get('cullface', 'up') in FACES, f"{here}: 'cullface' must be a face name"); flag(d, 'ao', here)
            for k, top in (('glow', 255), ('light_emission', 15)):
                need(number(d.get(k, 0)) and 0 <= d.get(k, 0) <= top, f"{here}: '{k}' must lie in 0 ... {top}")
    return model


# --- VoxelModel.Bake ------------------------------------------------------------------------------------------------
def corners(face, f, t, top):
    lo = lambda x, z: (t[0] if x else f[0], f[1], t[2] if z else f[2])
    u = top or (f[0], f[2], t[0], t[2])
    hi = lambda x, z: (u[2] if x else u[0], t[1], u[3] if z else u[1])
    return {'up': [hi(0, 0), hi(0, 1), hi(1, 0), hi(1, 1)], 'down': [lo(0, 0), lo(1, 0), lo(0, 1), lo(1, 1)],
            'south': [lo(0, 1), lo(1, 1), hi(0, 1), hi(1, 1)], 'north': [lo(0, 0), hi(0, 0), lo(1, 0), hi(1, 0)],
            'west': [lo(0, 0), lo(0, 1), hi(0, 0), hi(0, 1)], 'east': [lo(1, 0), hi(1, 0), lo(1, 1), hi(1, 1)]}[face]


AUTO = {'up': lambda p: (p[0], p[2]), 'down': lambda p: (16 - p[0], p[2]), 'south': lambda p: (16 - p[0], p[1]),
        'north': lambda p: (p[0], p[1]), 'west': lambda p: (16 - p[2], p[1]), 'east': lambda p: (p[2], p[1])}


def turn(p, rotations):
    for r in rotations:
        o, a = r['origin'], math.radians(r.get('angle', 0)); c, s = math.cos(a), math.sin(a)
        x, y, z = (p[k] - o[k] for k in range(3)); i = 'xyz'.index(r['axis'])
        q = [(x, y * c - z * s, y * s + z * c), (x * c + z * s, y, -x * s + z * c), (x * c - y * s, x * s + y * c, z)][i]
        if r.get('rescale'): q = tuple(v if k == i else v / abs(c) for k, v in enumerate(q))
        p = tuple(v + w for v, w in zip(q, o))
    return p


def cut(p, uv):
    """cut_at_wall: corners behind z = 0 move along their quad's sides onto it; None if that leaves no four corners."""
    if all(q[2] >= 0 for q in p): return p, uv
    front = [q[2] > 1e-4 for q in p]; p, uv = list(p), list(uv)
    for i in range(4):
        if front[i]: continue
        a, b = i ^ 1, i ^ 2
        if front[a] == front[b]: return None
        k = a if front[a] else b; t = p[i][2] / (p[i][2] - p[k][2])
        p[i], uv[i] = (tuple(v + t * (w - v) for v, w in zip(c[i], c[k])) for c in (p, uv))
    return p, uv


def covered(e, face, elements):
    """The face lies flat against another plain box that covers it: the bake drops it."""
    if e.get('rotation') or e.get('top'): return False
    k = {'up': 1, 'down': 1, 'south': 2, 'north': 2, 'west': 0, 'east': 0}[face]; up = face in ('up', 'south', 'east')
    u, v = (k + 1) % 3, (k + 2) % 3; plane = (e['to'] if up else e['from'])[k]
    return any(b is not e and not b.get('rotation') and not b.get('top') and b['to'][k] - b['from'][k] > 1e-4
               and abs((b['from'] if up else b['to'])[k] - plane) < 1e-4
               and all(b['from'][i] <= e['from'][i] + 1e-4 and b['to'][i] >= e['to'][i] - 1e-4 for i in (u, v)) for b in elements)


def bake(model):
    """[(label, face, texture slot, corners in texels, UVs in texels)] in the order p00, p01, p02, p03."""
    out = []
    for i, e in enumerate(model['elements']):
        rot = e.get('rotation', []); rot = rot if isinstance(rot, list) else [rot]
        for face in FACES:
            d = e['faces'].get(face)
            if d is None or covered(e, face, model['elements']): continue
            p = corners(face, e['from'], e['to'], e.get('top')); auto = [AUTO[face](q) for q in p]
            lo, hi = [min(a[k] for a in auto) for k in (0, 1)], [max(a[k] for a in auto) for k in (0, 1)]
            if hi[0] - lo[0] < 1e-4 or hi[1] - lo[1] < 1e-4: continue
            r = d.get('uv') or (*lo, *hi)
            uv = []
            for a in auto:
                x, y = ((a[k] - lo[k]) / (hi[k] - lo[k]) for k in (0, 1))
                x, y = {0: (x, y), 90: (1 - y, x), 180: (1 - x, 1 - y), 270: (y, 1 - x)}[int(d.get('rotation', 0))]
                uv.append((r[0] + x * (r[2] - r[0]), r[1] + y * (r[3] - r[1])))
            p = [turn(q, rot) for q in p]
            if model.get('cut_at_wall'):
                both = cut(p, uv)
                if both is None: continue
                p, uv = both
            out.append((f'element {i} {face}', face, d.get('texture', '#')[1:], p, uv))
    return out


# --- What the shader reads ------------------------------------------------------------------------------------------
def spread(rgba, own, rounds):
    """The pixels own keep their value, the ones around them take the mean of their neighbours, ring by ring."""
    im, own = rgba.copy(), own.copy()
    for _ in range(rounds):
        total, count = np.zeros_like(im), np.zeros(own.shape)
        for dy, dx in ((0, 1), (0, -1), (1, 0), (-1, 0)):
            a, b = np.zeros_like(im), np.zeros(own.shape)
            ys, yd = (slice(max(0, -dy), N - max(0, dy)), slice(max(0, dy), N - max(0, -dy)))
            xs, xd = (slice(max(0, -dx), N - max(0, dx)), slice(max(0, dx), N - max(0, -dx)))
            a[yd, xd], b[yd, xd] = im[ys, xs], own[ys, xs]
            total += a * b[..., None]; count += b
        new = (count > 0) & ~own
        if not new.any(): break
        im[new] = total[new] / count[new][:, None]; own |= new
    return im


def mips(rgba):
    out = [rgba]
    for _ in range(MIPS - 1):
        a = out[-1]; out.append((a[::2, ::2] + a[1::2, ::2] + a[::2, 1::2] + a[1::2, 1::2]) / 4)
    return out


def sample(mip, m, uv):
    """The lookup at UVs in texels (from the bottom left), kept half a footprint inside the tile (voxel_tex_uv): the pixel
    itself at mip 0 (sharp texels close up), bilinear in the smaller ones."""
    size = mip.shape[0]; px = np.clip(uv * T, .5 * 2 ** m, N - .5 * 2 ** m) / 2 ** m
    at = lambda yy, xx: mip[np.clip(yy, 0, size - 1), np.clip(xx, 0, size - 1)]
    if m == 0: return at(np.floor(size - px[:, 1]).astype(int), np.floor(px[:, 0]).astype(int))
    x, y = px[:, 0] - .5, size - px[:, 1] - .5
    x0, y0 = np.floor(x).astype(int), np.floor(y).astype(int); fx, fy = (x - x0)[:, None], (y - y0)[:, None]
    return (at(y0, x0) * (1 - fx) + at(y0, x0 + 1) * fx) * (1 - fy) + (at(y0 + 1, x0) * (1 - fx) + at(y0 + 1, x0 + 1) * fx) * fy


def inside(uv):
    """The pixels whose centre lies in the face's UV quad."""
    c = (np.arange(N) + .5) / T; x, y = np.meshgrid(c, 16 - c); pos, neg = np.ones((N, N), bool), np.ones((N, N), bool)
    for i, j in RING:
        s = (uv[j][0] - uv[i][0]) * (y - uv[i][1]) - (uv[j][1] - uv[i][1]) * (x - uv[i][0]); pos &= s >= -1e-6; neg &= s <= 1e-6
    return pos | neg


def border(chain, uv, skip, shared):
    """({mip: (worst difference, share of the border)}, share of the shared edges with a slit, share that ends on the pixel):
    the border of a face as sampled from the tile against the same lookup in a tile that holds only this face, its pixels
    continued past its edges. The points lie a quarter of a screen pixel inside the edge."""
    own = inside(uv)
    if not own.any(): return {}, 0, 0
    alone = mips(spread(chain[0], own, 14)); worst, slits, onpx = {}, [0], [0]
    uv = np.array(uv); middle = uv.mean(0); t = ((np.arange(24) + .5) / 24)[:, None]
    for m in range(MIPS):
        diffs = [0]
        for e, (i, j) in enumerate(RING):
            if e in skip: continue
            d = uv[j] - uv[i]; n = np.array((-d[1], d[0])) / np.hypot(*d); n *= np.sign(n @ (middle - uv[i])) or 1
            line = uv[i] + t * d; step = n * (.02 if m == 0 else .25 * 2 ** m) / T
            real, want = sample(chain[m], m, line + step), sample(alone[m], m, line + step)
            both = (real[:, 3] >= 127) & (want[:, 3] >= 127)
            diffs.extend(np.where(both, np.abs(real[:, :3] - want[:, :3]).max(1), 0))
            if m == 0 and e in shared:
                past = sample(chain[0], 0, line - step); solid = want[:, 3] >= 127
                if solid.mean() < .5: continue  # the point of a cut-out tip
                slits.extend(solid & (real[:, 3] < 127)); onpx.extend(solid & (real[:, 3] >= 127) & (past[:, 3] < 127))
        d = np.array(diffs)
        if (d >= CONTRAST).mean() >= SHARE: worst[m] = (int(d.max()), (d >= CONTRAST).mean())
    return worst, np.mean(slits), np.mean(onpx)


# --- Geometry -------------------------------------------------------------------------------------------------------
def clip_area(a, b):
    """Area two convex polygons (counter-clockwise) share."""
    for i in range(len(b)):
        p, q = b[i], b[(i + 1) % len(b)]; side = lambda v: (q[0] - p[0]) * (v[1] - p[1]) - (q[1] - p[1]) * (v[0] - p[0]); out = []
        for j in range(len(a)):
            v, w = a[j], a[(j + 1) % len(a)]; s, t = side(v), side(w)
            if s >= 0: out.append(v)
            if s * t < 0: k = s / (s - t); out.append((v[0] + k * (w[0] - v[0]), v[1] + k * (w[1] - v[1])))
        a = out
        if len(a) < 3: return 0
    return abs(sum(a[i][0] * a[(i + 1) % len(a)][1] - a[(i + 1) % len(a)][0] * a[i][1] for i in range(len(a)))) / 2


def flicker(quads):
    """Pairs of faces within 0.03 texel of one plane that share more than 0.05 square texels."""
    planes = []
    for q in quads:
        p = np.array([q[3][k] for k in (0, 1, 3, 2)], float); n = np.cross(p[1] - p[0], p[2] - p[0]) + np.cross(p[2] - p[0], p[3] - p[0])
        planes.append((p, n / max(np.linalg.norm(n), 1e-9)))
    for i, (p, n) in enumerate(planes):
        for j in range(i + 1, len(planes)):
            q, m = planes[j]
            if abs(abs(n @ m) - 1) > 1e-5 or np.abs((q - p[0]) @ n).max() > .03: continue
            u = p[1] - p[0]; u /= np.linalg.norm(u); v = np.cross(n, u)
            flat = [[(float((c - p[0]) @ u), float((c - p[0]) @ v)) for c in r] for r in (p, q)]
            if n @ m < 0: flat[1].reverse()
            area = clip_area(*flat)
            if area > .05: yield quads[i][0], quads[j][0], area


# --- The project ----------------------------------------------------------------------------------------------------
def guid_of(meta): return re.search(r'^guid: (\w+)', open(meta, encoding='utf-8').read(), re.M).group(1)


def field(text, name):
    m = re.search(r'^  %s: \{.*?guid: (\w+)' % name, text, re.M); return m and m.group(1)


def texture_of(text, mode, slots, slot, face):
    if slot in slots: return slots[slot]
    if slot: return field(text, slot)
    side = 'all' if mode == 0 else SIDE[face] if mode == 2 or face in ('up', 'down') else 'side'
    return field(text, side)


def shipped(root, names):
    """{(model path, tile path per face): voxel names} and [(model name, error)] of the models that voxels use."""
    res = os.path.join(root, 'Assets/Engine/Resources'); uses, bad, seen = {}, {}, set()
    models = {guid_of(p + '.meta'): p for p in glob.glob(res + '/VoxelDataPackages/**/Models/*.json', recursive=True)
              if os.path.exists(p + '.meta')}
    known = {os.path.basename(p)[:-5] for p in models.values()}
    if not known: sys.exit(f'{res}: no voxel models. Is this the project root?')
    for n in names - known: bad[n] = 'no model of that name with a .json.meta (the names are those of the files in Standard/Models)'
    pngs = {guid_of(p): p[:-5] for p in glob.glob(res + '/Artwork/**/*.png.meta', recursive=True)}
    baked = {}
    for path in glob.glob(res + '/VoxelDataPackages/**/*.asset', recursive=True):
        text = open(path, encoding='utf-8').read(); mode = re.search(r'^  textureMode: (\d)', text, re.M)
        if not mode: continue
        slots = dict(re.findall(r'- name: (\S+)\s+texture: \{.*?guid: (\w+)', text))
        for key in ('model', 'inLiquidModel'):
            g = field(text, key)
            if g not in models: continue
            name = os.path.basename(models[g])[:-5]; seen.add(name)
            if names and name not in names or name in bad: continue
            if g not in baked:
                try: baked[g] = bake(parse(models[g]))
                except ValueError as e: bad[name] = str(e); continue
            tex = tuple(pngs.get(texture_of(text, int(mode.group(1)), slots, q[2], q[1])) for q in baked[g])
            uses.setdefault((models[g], tex), []).append(os.path.basename(path)[:-6])
    for n in sorted((names or known) - seen - set(bad)):
        text = 'no voxel uses this model, so it has no tiles: use --model and --tile'
        if names: bad[n] = text
        else: print(f'{n}\n  unused         {text}')
    return uses, bad


def candidate(path, tiles):
    by = dict(t.split('=', 1) if '=' in t else ('', t) for t in tiles); name = os.path.basename(path)[:-5]
    try: quads = bake(parse(path))
    except (ValueError, OSError) as e: return {}, {name: str(e)}
    return {(path, tuple(by.get(q[2], by.get('')) for q in quads)): ['candidate']}, {}


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('root'); ap.add_argument('names', nargs='*'); ap.add_argument('--tiles'); ap.add_argument('--all', action='store_true')
    ap.add_argument('--model'); ap.add_argument('--tile', action='append', default=[]); a = ap.parse_args()
    if bool(a.model) != bool(a.tile): ap.error('--model and --tile go together')
    if a.model and (a.names or a.tiles): ap.error('--model does not go with model names or --tiles')
    if a.tiles and not os.path.isdir(a.tiles): ap.error(f'--tiles {a.tiles}: no such folder')
    read_keys(a.root); names = set(a.names)
    uses, bad = candidate(a.model, a.tile) if a.model else shipped(a.root, names)
    for n, e in sorted(bad.items()): print(f'{n}\n  ERROR model    {e}')
    swap = {f: os.path.join(a.tiles, f) for f in os.listdir(a.tiles) if f.endswith('.png')} if a.tiles else {}
    chains, errors, clean, used = {}, len(bad), 0, set()

    def tile_of(png):
        """(tile, mip chain), or a text that says what is wrong with it."""
        if png not in chains:
            path = swap.get(os.path.basename(png), png)
            if path != png: used.add(os.path.basename(png))
            if not os.path.exists(path): chains[png] = f'{path}: no such file'
            else:
                im = np.array(Image.open(path).convert('RGBA')).astype(float)
                chains[png] = (im, mips(np.dstack([spread(im[..., :3], im[..., 3] > 0, 40), im[..., 3]]))) if im.shape[:2] == (N, N) \
                    else f'{path}: {im.shape[1]} x {im.shape[0]} px, not {N} x {N}'
        return chains[png]

    for (path, tex), voxels in sorted(uses.items(), key=str):
        name = os.path.basename(path)[:-5]; quads = bake(parse(path)); lines, dens, thin, tiny, hints, wrong = [], [], 0, 0, {}, {}
        edges = {}  # rounded 3D edge -> [(quad, edge, its UVs)]
        r3 = lambda p: tuple(round(v, 2) + 0. for v in p)
        for n, (_, _, _, p, uv) in enumerate(quads):
            for e, (i, j) in enumerate(RING):
                c, d = sorted(((r3(p[i]), r3(uv[i])), (r3(p[j]), r3(uv[j])))); edges.setdefault((c[0], d[0]), []).append((n, e, (c[1], d[1])))
        for n, (label, face, slot, p, uv) in enumerate(quads):
            far = max(max(-c, c - 16) for q in uv for c in q)
            if far > .01: wrong.setdefault(f'  ERROR uv       {far:.2f} texels outside the tile', []).append(label)
            for i, j in RING[:2]:
                w = math.dist(p[i], p[j])
                if w > .3: dens.append(math.dist(uv[i], uv[j]) / w)
            if not tex[n]:
                wrong.setdefault("  ERROR tile     no texture for " + (f"slot '#{slot}'" if slot else 'the voxel\'s texture mode'), []).append(label); continue
            got = tile_of(tex[n])
            if isinstance(got, str): wrong.setdefault(f'  ERROR tile     {got}', []).append(label); continue
            tile, chain = got; own = inside(uv); png = os.path.basename(tex[n])
            if not own.any(): tiny += 1; continue
            if tile[own][:, 3].max() < 127: wrong.setdefault(f'  ERROR clear    {png}: only clear pixels', []).append(label); continue
            if own.all(): continue  # the whole tile: the shader keeps the lookup inside it
            mates = {e: v for v in edges.values() if len(v) > 1 for q, e, _ in v if q == n}
            # an edge where the tile goes on into the neighbouring face is no border
            on = {e for e, v in mates.items() if any(q != n and t == next(x[2] for x in v if x[0] == n) for q, _, t in v)}
            full = np.dstack([chain[0][..., :3], tile[..., 3]])
            worst, slit, onpx = border([full] + chain[1:], uv, on, set(mates) - on); thin += onpx >= SHARE
            if worst: hints.setdefault(f'  bleed          {png}: ' + ', '.join(f'mip {m} {d} on {s:.0%}' for m, (d, s) in worst.items()), []).append(label)
            if slit >= SHARE: hints.setdefault(f'  slit           {png}: {slit:.0%} of the shared edges', []).append(label)
        errors += sum(map(len, wrong.values()))
        lines += [f'{k}; {len(v)} faces: {", ".join(v[:3])}{" ..." if len(v) > 3 else ""}' for k, v in (*wrong.items(), *hints.items())]
        if thin: lines.append(f'  on the pixel   {thin} faces')
        if tiny: lines.append(f'  tiny           {tiny} faces')
        for c, d, area in flicker(quads): lines.append(f'  ERROR flicker  {c} and {d}: {area:.2f} square texels'); errors += 1
        if not quads: lines.append('  ERROR model    no face is drawn'); errors += 1
        cs = [c for q in quads for c in q[3]] or [(0, 0, 0)]
        out = [(axis, min(c[k] for c in cs), max(c[k] for c in cs)) for k, axis in enumerate('xyz')]
        past = [f'{x} {lo:.2f} ... {hi:.2f}' for x, lo, hi in out if lo < -.01 or hi > 16.01]
        beyond = any(lo < l - .01 or hi > h + .01 for (_, lo, hi), (l, h) in zip(out, BOUNDS))
        if past: lines.append(f'  out            {", ".join(past)}' + (' (beyond the page bounds)' if beyond else ''))
        if not lines: clean += 1
        if lines or a.all or names or a.model:
            who = ', '.join(voxels[:3]) + (f' and {len(voxels) - 3} more' if len(voxels) > 3 else '')
            tiles = sorted({swap.get(os.path.basename(t), os.path.basename(t)) for t in tex if t})
            print(f'{name} ({who}): {len(quads)} quads, {min(dens, default=0):.2f} ... {max(dens, default=0):.2f} tile texels per texel')
            if names or a.model: print('  tiles          ' + ', '.join(tiles))
            print('\n'.join(lines) or '  clean')
    for f in sorted(set(swap) - used): print(f'{f} in --tiles was not used: no checked face shows a tile of that name')
    print(f'{clean} of {len(uses)} model and tile sets clean, {errors} errors')
    return 1 if errors else 0


if __name__ == '__main__': sys.exit(main())
