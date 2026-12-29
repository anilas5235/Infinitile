"""What an effect costs, from a render probe run with its four rows "<name> off", "<name> on", "<name> on, again", "<name> off, again".

  probe_cost.py <result.txt> <name> --limit 0.30 [--spread 0.1] [--control sky/no-smoke]

A place counts when it was built, no frame was without focus and two rows of a kind differ by at most --spread ms. Places
whose name starts with "warm-up" never count. --control names a place without the effect: a cost there is the run's own error.
Set the limit before the run, and write it into the plan.
"""
import argparse
import re
import sys

parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
parser.add_argument('result')
parser.add_argument('name', help='the text before " off" and " on", like wind')
parser.add_argument('--limit', type=float, required=True, help='ms of the graphics card at the worst place')
parser.add_argument('--spread', type=float, default=0.1)
parser.add_argument('--control')
args = parser.parse_args()

place, rows = None, {}
for line in open(args.result, encoding='utf-8'):
    if line.startswith('PROBLEM'):
        print(line.strip())
    m = re.match(r'Pose (\S+):.*; (built|NOT BUILT)', line)
    if m:
        place = m[1]
        rows[place] = {'built': m[2] == 'built'}
    c = [x.strip() for x in line.split('|')]
    if place and len(c) > 11 and c[1].startswith(args.name + ' o'):
        if c[4] == 'n/a':
            sys.exit('VOID: no GPU times, build the player with -goalrunFrameTiming')
        rows[place][c[1]] = dict(gpu=float(c[4]), gpu95=float(c[5]), main=float(c[6]), lost=int(c[11].split()[0]))

good, bad = {}, []
print('| place | GPU off, ms | on, ms | cost | same kind differs by | p95 cost | main thread cost | counts |')
print('|---|---|---|---|---|---|---|---|')
for p, r in rows.items():
    if p.startswith('warm-up'):
        continue
    four = [r.get(args.name + end) for end in (' off', ' on', ' on, again', ' off, again')]
    if None in four:
        bad.append(p)
        print(f'| {p} | rows missing |')
        continue
    a, b, c, d = four
    cost = lambda key: (b[key] + c[key] - a[key] - d[key]) / 2
    apart = max(abs(a['gpu'] - d['gpu']), abs(b['gpu'] - c['gpu']))
    counts = r['built'] and apart <= args.spread and not any(x['lost'] for x in four)
    if counts:
        good[p] = cost('gpu')
    else:
        bad.append(p)
    print(f"| {p} | {(a['gpu'] + d['gpu']) / 2:.2f} | {(b['gpu'] + c['gpu']) / 2:.2f} | {cost('gpu'):+.2f} | {apart:.2f} | "
          f"{cost('gpu95'):+.2f} | {cost('main'):+.2f} | {'yes' if counts else 'NO'} |")

if args.control and abs(good.get(args.control, 1)) > 0.05:
    print(f'\nDOUBTFUL: {args.control} has no such effect, but shows a cost or does not count')
places = {p: v for p, v in good.items() if p != args.control}
if not places:
    sys.exit('\nVOID: no place counts')
worst = max(places, key=places.get)
print(f'\nWorst place {worst}: {places[worst]:+.2f} ms GPU, limit {args.limit:.2f}: ' + ('HELD' if places[worst] <= args.limit else 'BROKEN'))
if bad:
    print('Do not count, repeat them once: ' + ', '.join(bad))
