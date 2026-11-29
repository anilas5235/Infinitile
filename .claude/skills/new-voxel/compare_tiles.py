"""Compare a make_tiles.py output dir with the committed KenneyDerived tiles, pixel by pixel (RGB and alpha separately).

Usage: python .claude/skills/new-voxel/compare_tiles.py <project root> <generated dir>
Prints the tiles that changed, the ones only in the output (new or not committed) and exits 1 if a committed tile changed.
Run it after every make_tiles.py edit: a new batch must leave every committed tile unchanged unless the owner asked
for that tile to change. Needs Pillow.

Gotcha this script avoids: ImageChops.difference(a, b).getbbox() on RGBA images looks at the alpha channel only, so two
opaque tiles with different colours compare as equal. Compare RGB and alpha on their own."""
import os
import sys

from PIL import Image, ImageChops

root, gen = sys.argv[1], sys.argv[2]
derived = os.path.join(root, 'Assets/Engine/Resources/Artwork/KenneyDerived')
changed, only_new, same = [], [], 0
for f in sorted(os.listdir(gen)):
    if not f.endswith('.png') or f.startswith('_'):
        continue
    p = os.path.join(derived, f)
    if not os.path.exists(p):
        only_new.append(f)
        continue
    a = Image.open(p).convert('RGBA')
    b = Image.open(os.path.join(gen, f)).convert('RGBA')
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
