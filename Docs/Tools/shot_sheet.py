"""Contact sheets for an in-game shot run (DEC-897...899): reads the run folder's manifest.json, which the game's shot
runner writes, and lays every spot's pictures out on one labelled sheet, plus an overview with the first shot of each
spot. Labels: the shot's name, eye position, yaw and pitch, time of day; a red label marks a shot that was not taken,
failed, or whose spot timed out waiting for the world. Needs Pillow.
Usage: python Docs/Tools/shot_sheet.py <run folder> [--out <dir>] [--cols 4] [--thumb 480]
Writes <out>/<spot>.jpg per spot and <out>/overview.jpg (default <out> = <run folder>/sheets) and prints a summary line
per spot (shots, wait, render time) for the review notes."""
import sys, os, json
from PIL import Image, ImageDraw, ImageFont

_args = sys.argv[1:]
_opt = lambda k, d: _args[_args.index(k) + 1] if k in _args else d
_pos = [a for i, a in enumerate(_args) if not a.startswith('--') and (i == 0 or not _args[i - 1].startswith('--'))]
if not _pos:
    sys.exit(__doc__)
RUN = _pos[0]
OUT = _opt('--out', os.path.join(RUN, 'sheets'))
COLS = int(_opt('--cols', '4'))
THUMB = int(_opt('--thumb', '480'))
BG, FG, DIM, BAD = (30, 30, 36), (235, 235, 235), (160, 160, 170), (230, 80, 70)
try:
    FONT = ImageFont.truetype('arial.ttf', 15); SMALL = ImageFont.truetype('arial.ttf', 12)
    TITLE = ImageFont.truetype('arial.ttf', 22)
except OSError:
    FONT = SMALL = TITLE = ImageFont.load_default()

with open(os.path.join(RUN, 'manifest.json'), encoding='utf-8') as f:
    M = json.load(f)
os.makedirs(OUT, exist_ok=True)


def fmt(v):
    return ' '.join(f'{c:g}' for c in v)


def thumb(path, w, h):
    try:
        im = Image.open(path).convert('RGB')
        return im.resize((w, h), Image.LANCZOS)
    except (OSError, ValueError):
        im = Image.new('RGB', (w, h), (60, 20, 20))
        ImageDraw.Draw(im).text((10, 10), 'missing', font=FONT, fill=BAD)
        return im


def sheet(title, sub, cells, path):
    """cells: (image path, line 1, line 2, bad)."""
    ratio = M['height'] / M['width']
    tw, th = THUMB, int(THUMB * ratio)
    cols = max(1, min(COLS, len(cells)))
    rows = (len(cells) + cols - 1) // cols
    pad, label, head = 8, 38, 56
    img = Image.new('RGB', (cols * (tw + pad) + pad, head + rows * (th + label + pad) + pad), BG)
    d = ImageDraw.Draw(img)
    d.text((pad, 8), title, font=TITLE, fill=FG)
    d.text((pad, 36), sub, font=SMALL, fill=DIM)
    for i, (p, l1, l2, bad) in enumerate(cells):
        x = pad + (i % cols) * (tw + pad)
        y = head + (i // cols) * (th + label + pad)
        img.paste(thumb(p, tw, th), (x, y))
        if bad: d.rectangle([x, y, x + tw - 1, y + th - 1], outline=BAD, width=3)
        d.text((x, y + th + 3), l1, font=FONT, fill=BAD if bad else FG)
        d.text((x, y + th + 21), l2, font=SMALL, fill=DIM)
    img.save(path, quality=90)


overview = []
for spot in M['spots']:
    cells = []
    render = 0.0
    for s in spot['shots']:
        bad = not s['taken'] or s.get('error') or spot['timedOut']
        l1 = s['name'] + ('  (NOT TAKEN)' if not s['taken'] else '') + ('  (TIMED OUT)' if spot['timedOut'] else '')
        l2 = f"eye {fmt(s['eye'])}  yaw {s['yaw']:g}  pitch {s['pitch']:g}  {s['time']:g} h" + ('  HUD' if s['hud'] else '')
        cells.append((os.path.join(RUN, s['file']), l1, l2, bad))
        render += s['renderMs']
    if not cells:
        continue
    sub = f"{M['list']}  seed {M['seed']}  draw {M['drawDistance']}  wait {spot['waitMs'] / 1000:.1f} s" + \
          ('  TIMED OUT' if spot['timedOut'] else '') + f"  {len(cells)} shots"
    sheet(spot['name'], sub, cells, os.path.join(OUT, spot['name'] + '.jpg'))
    overview.append((cells[0][0], spot['name'], cells[0][2], spot['timedOut']))
    taken = sum(1 for s in spot['shots'] if s['taken'])
    print(f"{spot['name']}: {taken}/{len(cells)} shots, wait {spot['waitMs'] / 1000:.1f} s"
          f"{' TIMED OUT' if spot['timedOut'] else ''}, render {render / max(1, len(cells)):.0f} ms/shot")

if overview:
    sheet(f"{M['list']} - overview", f"{M['status']}  {M['taken']}/{M['planned']} shots in {M['seconds']} s  started {M['started']}",
          overview, os.path.join(OUT, 'overview.jpg'))
print(f"{M['status']}: {M['taken']}/{M['planned']} shots in {M['seconds']} s -> {OUT}")
