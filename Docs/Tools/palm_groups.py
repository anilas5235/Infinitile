"""Groups of two and three palms as templates (Palm_Group*.json), put together from the single palms of the Palm set, so
that no palm at a shore stands alone and no two trunks touch.
Usage: python Docs/Tools/palm_groups.py <project root>
Deterministic: it searches turned palms and places round the anchor, keeps the trunks apart and the crowns overlapping
as little as possible within 8 columns of the anchor, and writes the templates and PalmShore.set.json."""
import glob, json, os, random, sys, uuid

ROOT = os.path.join(sys.argv[1], 'Assets/Engine/Resources/VoxelDataPackages/Standard/Templates/Palm')
PAIRS, TRIPLES, TRIES, REACH = 5, 4, 5000, 8


def load(path):
    d = json.load(open(path, encoding='utf-8')); ax, az = d['anchor']; log = {}; leaf = set()
    for y, layer in enumerate(d['layers']):
        for z, row in enumerate(layer):
            for x, c in enumerate(row):
                if c != '.': (log.__setitem__((x - ax, y, z - az), 1) if d['palette'][int(c)] == 'std:LogPalm' else leaf.add((x - ax, y, z - az)))
    return set(log), leaf


def turn(cells, o):
    for _ in range(o & 3): cells = {(z, y, -x) for x, y, z in cells}
    return {(-x, y, z) for x, y, z in cells} if o & 4 else cells


def near(a, b, r): return any((x - u) ** 2 + (z - w) ** 2 < r * r and abs(y - v) <= 1 for x, y, z in a for u, v, w in b)


palms = {os.path.basename(p)[5:-5]: load(p) for p in sorted(glob.glob(ROOT + '/Palm_*.json')) if 'Group' not in p}
forms = {(n, o): (turn(l, o), turn(f, o)) for n, (l, f) in palms.items() for o in range(8)}
rnd = random.Random(1071)


def group(names):
    """The best placement of the named palms: (score, logs, leaves) or None."""
    best = None
    for _ in range(TRIES):
        logs, leaves, score, bases = [], [], 0, [(0, 0)]
        for i, n in enumerate(names):
            l, f = forms[n, rnd.randrange(8)]
            dx, dz = (0, 0) if i == 0 else (rnd.randint(-7, 7), rnd.randint(-7, 7))
            if i and not all(16 <= (dx - u) ** 2 + (dz - w) ** 2 <= 45 for u, w in bases[:i]): break
            l = {(x + dx, y, z + dz) for x, y, z in l}; f = {(x + dx, y, z + dz) for x, y, z in f}
            if any(near(l, k, 4) for k in logs): break
            score += sum(len(f & k) for k in leaves) * 3 + sum(len(f & k) + len(l & q) for k, q in zip(logs, leaves)) * 6
            if i: bases.append((dx, dz))
            logs.append(l); leaves.append(f)
        else:
            if best is not None and score >= best[0]: continue
            # The anchor is the middle of the group, so two groups side by side keep their trunks apart.
            cx, cz = round(sum(b[0] for b in bases) / len(bases)), round(sum(b[1] for b in bases) / len(bases))
            move = lambda cells: {(x - cx, y, z - cz) for x, y, z in cells}
            logs, leaves, bases = [move(q) for q in logs], [move(q) for q in leaves], [(x - cx, z - cz) for x, z in bases]
            log, cells = set().union(*logs), set().union(*logs, *leaves); crown = min(y for q in leaves for _, y, _ in q)
            if any(max(abs(x), abs(z)) > REACH for x, _, z in cells): continue
            if any(y >= crown - 2 and (x, y + 1, z) not in cells for x, y, z in log): continue  # no cut trunk end in the crowns
            best = score, logs, leaves, bases
    return best


def write(name, g):
    _, logs, leaves, bases = g; log = set().union(*logs); leaf = set().union(*leaves) - log; cells = log | leaf
    x0, z0 = min(c[0] for c in cells), min(c[2] for c in cells)
    size = [max(c[0] for c in cells) - x0 + 1, max(c[1] for c in cells) + 1, max(c[2] for c in cells) - z0 + 1]
    row = lambda y, z: ''.join('1' if (x + x0, y, z + z0) in log else '0' if (x + x0, y, z + z0) in leaf else '.' for x in range(size[0]))
    d = [('formatVersion', 1), ('kind', 'template'), ('name', name), ('size', size), ('anchor', [-x0, -z0]), ('ground', 0), ('band', [1, 1]),
         ('trunk', [list(b) for b in bases]), ('palette', ['std:LeavesPalm', 'std:LogPalm'])]
    layers = ',\n'.join('    [\n' + ',\n'.join(f'      "{row(y, z)}"' for z in range(size[2])) + '\n    ]' for y in range(size[1]))
    text = '{\n' + ''.join(f'  "{k}": {json.dumps(v)},\n' for k, v in d) + '  "layers": [\n' + layers + '\n  ]\n}\n'
    save(name + '.json', text)


def save(file, text):
    path = os.path.join(ROOT, file); open(path, 'w', encoding='utf-8', newline='\n').write(text)
    if not os.path.exists(path + '.meta'):
        guid = uuid.uuid5(uuid.NAMESPACE_URL, 'infinitile/templates/' + file).hex
        open(path + '.meta', 'w', encoding='utf-8', newline='\n').write(
            f'fileFormatVersion: 2\nguid: {guid}\nTextScriptImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n')


names, sets = sorted(palms), []
for count, kinds, key in ((2, PAIRS, 'Pair'), (3, TRIPLES, 'Triple')):
    found = {}
    for _ in range(40):
        pick = tuple(rnd.sample(names, count)); tops = [max(y for _, y, _ in palms[n][1]) for n in pick]
        if len(set(tops)) < count or frozenset(pick) in found: continue  # crowns at different heights
        g = group(pick)
        if g: found[frozenset(pick)] = g, pick
    use = {}
    for g, pick in sorted(found.values(), key=lambda q: q[0][0]):
        if len(sets) >= (PAIRS if count == 2 else PAIRS + TRIPLES) or any(use.get(n, 0) >= 2 for n in pick): continue
        for n in pick: use[n] = use.get(n, 0) + 1
        name = f'Palm_Group{key}{"ABCDEFGH"[len(sets) - (0 if count == 2 else PAIRS)]}'; write(name, g); sets.append((name, count))
        print(name, pick, 'bases', g[3], 'overlap', g[0])
shore = json.load(open(ROOT + '/PalmShore.set.json', encoding='utf-8'))
shore['ground'] = 'level'  # no palm of a group stands lower, at the water line
shore['templates'] = [{'file': n, 'weight': 1.0} for n, _ in sets]
save('PalmShore.set.json', json.dumps(shore, indent=2) + '\n')
