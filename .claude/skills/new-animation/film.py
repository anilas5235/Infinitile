"""Films out of numbered frames, and pictures that make a movement judgeable without a film. Needs Pillow and numpy.

  film.py film  <out.webp|out.gif> <folder> [<folder> ...]   one film; several folders run side by side, frame by frame
  film.py strip <out.png> <folder> --at X,Y[,W]              what one short row of pixels does over time, one line per frame
  film.py sheet <out.png> <folder> [--count 12]              evenly spaced frames in one picture, numbered
  film.py still <folder a> [<folder b>]                      numbers: how much changes from frame to frame, or between two runs

Every folder holds frames whose names sort in order (f000.jpg, f001.jpg, ...), all of one size.
Options: --fps 15   --width 800 (of one folder's film)   --crop X,Y,W,H (pixels of the frame, before the width)
         --names "before|new" (drawn over the films)   --from N --to N (frames)   --quality 80 (webp)
"""
import argparse
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

BAR = 28  # height of the line with the names


def frames(folder, args):
    files = sorted(p for p in Path(folder).iterdir() if p.suffix.lower() in ('.png', '.jpg', '.jpeg'))
    files = files[args.start:args.end]
    if not files:
        sys.exit(f'no frames in {folder}')
    return files


def load(path, args, resize=True):
    image = Image.open(path).convert('RGB')
    if args.crop:
        x, y, w, h = args.crop
        image = image.crop((x, y, x + w, y + h))
    if resize and image.width != args.width:
        # Enlarged with hard pixels, so an edge can be judged; made smaller smoothly
        how = Image.Resampling.NEAREST if args.width > image.width else Image.Resampling.LANCZOS
        image = image.resize((args.width, round(image.height * args.width / image.width)), how)
    return image


def film(args):
    runs = [frames(f, args) for f in args.folders]
    count = min(len(r) for r in runs)
    if len({len(r) for r in runs}) > 1:
        print(f'the folders differ in length, the film stops after {count} frames')
    names = args.names.split('|') if args.names else []
    font = ImageFont.load_default(size=18)
    pictures = []
    for i in range(count):
        parts = [load(r[i], args) for r in runs]
        top = BAR if names else 0
        whole = Image.new('RGB', (sum(p.width for p in parts) + 6 * (len(parts) - 1), parts[0].height + top), 'white')
        x = 0
        for k, part in enumerate(parts):
            whole.paste(part, (x, top))
            if k < len(names):
                ImageDraw.Draw(whole).text((x + 6, 3), names[k], fill='black', font=font)
            x += part.width + 6
        pictures.append(whole)
    save = dict(save_all=True, append_images=pictures[1:], duration=round(1000 / args.fps), loop=0)
    if args.out.lower().endswith('.gif'):
        # One palette for all frames, or flat areas flicker in a way the game does not
        many = Image.new('RGB', (pictures[0].width, pictures[0].height * 4))
        for k in range(4):
            many.paste(pictures[k * (count - 1) // 3], (0, k * pictures[0].height))
        palette = many.quantize(256)
        pictures = [p.quantize(palette=palette, dither=Image.Dither.NONE) for p in pictures]
        pictures[0].save(args.out, append_images=pictures[1:], **{k: v for k, v in save.items() if k != 'append_images'})
    else:
        pictures[0].save(args.out, quality=args.quality, method=2, **save)
    print(f'{args.out}: {count} frames, {count / args.fps:.1f} s, {pictures[0].size}, {Path(args.out).stat().st_size / 1e6:.1f} MB')


def strip(args):
    x, y, *w = args.at
    w = w[0] if w else 160
    rows = [np.asarray(load(f, args, resize=False))[y, x:x + w] for f in frames(args.folders[0], args)]
    image = Image.fromarray(np.stack(rows))
    image.resize((image.width * 4, image.height * 4), Image.Resampling.NEAREST).save(args.out)
    print(f'{args.out}: row {y}, pixels {x} to {x + w}, time runs down, {len(rows)} frames')


def sheet(args):
    files = frames(args.folders[0], args)
    count = min(args.count, len(files))
    picks = [k * (len(files) - 1) // max(count - 1, 1) for k in range(count)]
    args.width = min(args.width, 480)
    images = [load(files[k], args) for k in picks]
    across, (w, h) = min(4, count), images[0].size
    whole = Image.new('RGB', (across * (w + 4), -(-count // across) * (h + 24)), 'white')
    for n, (k, image) in enumerate(zip(picks, images)):
        at = (n % across * (w + 4), n // across * (h + 24))
        whole.paste(image, (at[0], at[1] + 20))
        ImageDraw.Draw(whole).text((at[0] + 4, at[1] + 2), files[k].stem, fill='black', font=ImageFont.load_default(size=14))
    whole.save(args.out)
    print(f'{args.out}: frames ' + ', '.join(files[k].stem for k in picks))


def joined(a, b):
    """The largest connected area that changed, in % of the picture. A calm movement changes many thin edges, a jump one large area."""
    m = np.abs(a - b).max(axis=2) > 12
    h, w = m.shape[0] // 4, m.shape[1] // 4
    todo = {(int(y), int(x)) for y, x in zip(*np.nonzero(m[:h * 4, :w * 4].reshape(h, 4, w, 4).mean((1, 3)) > 0.7))}
    best = 0
    while todo:
        edge, size = [todo.pop()], 0
        while edge:
            y, x = edge.pop()
            size += 1
            for near in ((y + 1, x), (y - 1, x), (y, x + 1), (y, x - 1)):
                if near in todo:
                    todo.remove(near)
                    edge.append(near)
        best = max(best, size)
    return 100 * best / (h * w)


def still(args):
    runs = [[np.asarray(load(f, args, resize=False)).astype(np.int16) for f in frames(folder, args)] for folder in args.folders[:2]]
    pairs = list(zip(runs[0], runs[1])) if len(runs) == 2 else list(zip(runs[0], runs[0][1:]))
    # A JPEG alone changes a pixel by a few steps
    moved = [100 * float(np.mean(np.abs(a - b).max(axis=2) > 12)) for a, b in pairs]
    order = sorted(range(len(moved)), key=lambda k: -moved[k])[:5]
    print(('between the two runs' if len(runs) == 2 else 'from frame to frame') +
          f': {np.median(moved):.2f} % of the pixels in the middle, {max(moved):.2f} % at most; most at frames ' +
          ', '.join(f'{k} ({moved[k]:.2f} %)' for k in order))
    areas = [joined(a, b) for a, b in pairs]
    order = sorted(range(len(areas)), key=lambda k: -areas[k])[:5]
    print(f'largest joined area that changed: {np.median(areas):.2f} % in the middle; most at frames ' + ', '.join(f'{k} ({areas[k]:.2f} %)' for k in order))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('what', choices=['film', 'strip', 'sheet', 'still'])
    parser.add_argument('paths', nargs='+')
    numbers = lambda text: [int(n) for n in text.split(',')]
    parser.add_argument('--fps', type=float, default=15)
    parser.add_argument('--width', type=int, default=800)
    parser.add_argument('--crop', type=numbers)
    parser.add_argument('--at', type=numbers)
    parser.add_argument('--names')
    parser.add_argument('--from', dest='start', type=int)
    parser.add_argument('--to', dest='end', type=int)
    parser.add_argument('--count', type=int, default=12)
    parser.add_argument('--quality', type=int, default=80)
    args = parser.parse_args()
    if args.what == 'still':
        args.folders = args.paths
    else:
        args.out, args.folders = args.paths[0], args.paths[1:]
        if not args.folders:
            parser.error('a file to write and at least one folder of frames')
    if args.what == 'strip' and not args.at:
        parser.error('strip needs --at X,Y[,W]')
    {'film': film, 'strip': strip, 'sheet': sheet, 'still': still}[args.what](args)


if __name__ == '__main__':
    main()
