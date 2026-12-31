"""Tile checks for a voxel batch. Needs Pillow.

1. Regeneration check: compare a make_tiles.py output dir with the committed KenneyDerived tiles, pixel by pixel (RGB
   and alpha separately). Exits 1 if a committed tile changed.
       python .claude/skills/new-voxel/compare_tiles.py <project root> <generated dir>
   Run it after every make_tiles.py edit: a new batch must leave every committed tile unchanged unless the owner asked
   for that tile to change.

2. Look-alike check (--similar): the mean colour of each given tile against every committed tile (KenneyDerived and
   the Kenney pack, the tiles outside the game too), as CIE76 Lab delta E (the distance between the mean colours in CIELAB), closest first.
       python .claude/skills/new-voxel/compare_tiles.py <project root> --similar <tile.png | dir> [...] [--top 8]
   Under about 5 the two blocks read as the same at play distance. The strata batch found Chalk vs Calcite 2.9,
   Kaolin vs TerracottaWhite 4.5 and Laterite vs TerracottaBrown 8.4. Laterite almost vanished
   next to that terracotta, so the closest blocks also belong on the review sheet's "mixed up with?" column. List
   every pair under ~5 in the PR body as a placement note for the phase session.

Gotcha this script avoids: ImageChops.difference(a, b).getbbox() on RGBA images looks at the alpha channel only, so two
opaque tiles with different colours compare as equal. Compare RGB and alpha on their own."""
import math
import os
import sys

from PIL import Image, ImageChops

args = sys.argv[1:]
root = args[0]
derived = os.path.join(root, 'Assets/Engine/Resources/Artwork/KenneyDerived')
kenney = os.path.join(root, 'Assets/Engine/Resources/Artwork/kenney_voxel-pack/PNG/Tiles')
kenney_spare = os.path.join(root, 'Docs/Art/kenney-voxel-pack/PNG/Tiles')  # the tiles the game does not use


def pngs(path):
    if os.path.isdir(path):
        return [os.path.join(path, f) for f in sorted(os.listdir(path)) if f.endswith('.png') and not f.startswith('_')]
    return [path]


def lab_mean(path):
    """CIELAB (D65) of the tile's mean linear colour over its opaque pixels."""
    im = Image.open(path).convert('RGBA')
    lin = lambda c: c / 12.92 if c <= .04045 else ((c + .055) / 1.055) ** 2.4
    s = [0.0, 0.0, 0.0]; n = 0
    data = im.tobytes()
    for i in range(0, len(data), 4):
        r, g, b, a = data[i:i + 4]
        if a < 128: continue
        s[0] += lin(r / 255); s[1] += lin(g / 255); s[2] += lin(b / 255); n += 1
    if n == 0: return None
    r, g, b = (v / n for v in s)
    x = (.4124 * r + .3576 * g + .1805 * b) / .95047
    y = .2126 * r + .7152 * g + .0722 * b
    z = (.0193 * r + .1192 * g + .9505 * b) / 1.08883
    f = lambda t: t ** (1 / 3) if t > .008856 else 7.787 * t + 16 / 116
    return 116 * f(y) - 16, 500 * (f(x) - f(y)), 200 * (f(y) - f(z))


if '--similar' in args:
    top = int(args[args.index('--top') + 1]) if '--top' in args else 8
    rest = [a for i, a in enumerate(args[1:], 1) if a not in ('--similar', '--top') and args[i - 1] != '--top']
    new = [p for a in rest for p in pngs(a)]
    new_names = {os.path.basename(p) for p in new}
    known = {}
    for d in (kenney_spare, kenney, derived):  # KenneyDerived wins on a name clash
        for p in pngs(d):
            name = os.path.basename(p)
            # grey biome-tint tiles and the tinted water pattern are never seen grey
            if name not in new_names and '_tint' not in name and not name.startswith('water'):
                known[name[:-4]] = p
    known_lab = {k: lab_mean(p) for k, p in known.items()}
    for p in new:
        lab = lab_mean(p)
        if lab is None: print(os.path.basename(p), ': no opaque pixels'); continue
        near = sorted((math.dist(lab, v), k) for k, v in known_lab.items() if v)
        print(f'{os.path.basename(p)[:-4]}: ' + ', '.join(f'{k} {d:.1f}' for d, k in near[:top]))
    sys.exit(0)

gen = args[1]
changed, only_new, same = [], [], 0
for p in pngs(gen):
    f = os.path.basename(p)
    q = os.path.join(derived, f)
    if not os.path.exists(q):
        only_new.append(f)
        continue
    a = Image.open(q).convert('RGBA')
    b = Image.open(p).convert('RGBA')
    if a.size != b.size:
        changed.append(f'{f} (size {a.size} -> {b.size})')
        continue
    rgb = ImageChops.difference(a.convert('RGB'), b.convert('RGB')).getbbox()
    alpha = ImageChops.difference(a.getchannel('A'), b.getchannel('A')).getbbox()
    if rgb or alpha:
        changed.append(f'{f} (rgb box {rgb}, alpha box {alpha})')
    else:
        same += 1
print(f'{same} committed tiles unchanged')
print('changed:', *changed, sep='\n  ') if changed else print('changed: none')
print('not in KenneyDerived (new, or generated but not shipped):', ', '.join(only_new) or 'none')
sys.exit(1 if changed else 0)
