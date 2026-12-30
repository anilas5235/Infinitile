"""Writes shot lists for a world tour out of the dump, with eyes that have a free view. Needs numpy and
scipy. Only the eyes over borders and waters are not proven: they come from the height map, 16 blocks apart.

    python Docs/Tools/world_tour/lists.py tour 1337 [--per 2] [--random 6]
    python Docs/Tools/world_tour/lists.py places 1337 finds < places.txt

tour     every kind of place in the dump (--per areas of each kind, --random of the random ones), the borders between
         every two biomes that touch, one river from inland to the sea, and lakes. Groups: biome, feature, cave, random,
         border, water. Prints the kinds it found no eye for.
places   pictures of single finds: one or two close views from different sides and one from far away. Each line of the
         input is "<name> <area> <x> <y> <z> [<distance> <height over it>]", in world blocks (default 25 and 12).

Options: --dump <folder> (default Logs/tour). A call replaces the lists of the same seed and group; one that stays the
same is not touched, so its pictures stay good. The lists go to <dump>/lists/<seed>-<group>-<number>.json; run.py shoot
takes them. A list whose name starts with "cave" is lit evenly there, because a cave is black without a torch.
"""
import argparse
import collections
import glob
import math
import os
import sys

import numpy as np

import views
from views import MAP, SEA, STEP

CAVES = {"cave", "cave_mossy", "cave_karst", "cave_ice", "cave_volcanic", "giant_hall", "dripstone_dome", "cave_lake", "ravine", "crystal_cave", "cave_river", "highlight",
         "sea_cave", "surf_cave", "sea_grotto", "pluton", "salt_dome"}
UNDER_WATER = {"vent", "guyot", "blue_hole", "CoralReef", "sea_grotto", "surf_cave"}   # besides every ocean
LARGE = {"extinct_volcano", "dormant_volcano", "active_volcano", "volcano", "shield_island", "forested_island", "hotspot", "peak", "maar", "canyon", "plug", "cinder_cone"}
PER_LIST = 12


def world(i):
    """The world position of a map point."""
    return (int(i) - MAP // 2) * STEP


def views_of(area, kind, rng, biomes):
    row = area.row
    x, y, z = row["x"] - row["x0"], row["y"], row["z"] - row["z0"]
    shots = []
    if kind in CAVES:
        group = "cave"
        shots += [views.shot(area, e, f"in{i}") for i, e in enumerate(area.in_hollow(rng, (x, y, z), 3))]
    else:
        group = "biome" if kind in biomes else "random" if kind == "random" else "feature"
        shots += [views.shot(area, e, f"ground{i}") for i, e in enumerate(area.on_ground(rng, 2, centre=None if kind == "random" else (x, z)))]
        top = min(max(int(area.ground_y[max(0, x - 4):x + 5, max(0, z - 4):z + 5].max()), SEA), views.H - 60)
        dist, up, count = (100, 45, 2) if kind in LARGE else (60, 38, 1)
        shots += [views.shot(area, e, f"above{i}") for i, e in enumerate(area.toward((x, top + 2, z), dist, up)[:count])]
    if kind in UNDER_WATER or "Ocean" in kind:
        shots += [views.shot(area, e, f"hollow{i}") for i, e in enumerate(area.in_hollow(rng, (x, y if kind == "vent" else min(y, SEA - 17), z), 2, wet=True))]
        shots += [views.shot(area, e, f"sea{i}") for i, e in enumerate(area.under_water(rng))]
    return group, shots


def borders(dump, seed, rng):
    """Two views across one border of every two biomes that touch often enough to be more than a corner."""
    biome, top = dump.map(seed, "biome.u8", np.uint8), dump.map(seed, "top.i16", np.int16)
    at = collections.defaultdict(list)
    for axis in (0, 1):
        a, b = (biome[:-1], biome[1:]) if axis == 0 else (biome[:, :-1], biome[:, 1:])
        for x, z in np.argwhere(a != b):
            at[tuple(sorted((int(a[x, z]), int(b[x, z]))))].append((int(x), int(z), axis))
    spots = []
    for (a, b), places in sorted(at.items(), key=lambda e: -len(e[1])):
        inside = [p for p in places if 6 < p[0] < MAP - 6 and 6 < p[1] < MAP - 6]
        if len(places) < 6 or not inside:
            continue
        x, z, axis = inside[int(rng.integers(len(inside)))]
        wx, wz = world(x) + STEP / 2 * (axis == 0), world(z) + STEP / 2 * (axis == 1)
        height = max(SEA, int(top[x - 4:x + 5, z - 4:z + 5].max())) + 26
        first, shots = float(rng.integers(8) * 45), []
        for i, yaw in enumerate((first, first + 180)):
            shots.append({"name": f"v{i}", "pos": [round(wx - math.sin(math.radians(yaw)) * 45, 1), height, round(wz - math.cos(math.radians(yaw)) * 45, 1)], "yaw": yaw % 360, "pitch": 28})
        spots.append({"name": f"{dump.biomes[a]}-{dump.biomes[b]}", "shots": shots})
    return spots


def waters(dump, seed, rng, rivers=9, lakes=9):
    """The longest river of the map from its upper end to the sea, and waters that never reach the sea."""
    from scipy import ndimage

    wet, top, biome = dump.map(seed, "wet.u8", np.uint8) > 0, dump.map(seed, "top.i16", np.int16), dump.map(seed, "biome.u8", np.uint8)
    sea = np.array(["Ocean" in name or "Reef" in name for name in dump.biomes])[biome]
    inland, around = wet & ~sea, np.ones((3, 3))
    label, count = ndimage.label(inland, around)
    mouth = ndimage.binary_dilation(sea, around) & inland
    way, before, line = np.full((MAP, MAP), -1), {}, collections.deque()
    for p in np.argwhere(mouth):
        way[tuple(p)] = 0
        line.append((int(p[0]), int(p[1])))
    while line:
        x, z = line.popleft()
        for u, w in ((x + dx, z + dz) for dx in (-1, 0, 1) for dz in (-1, 0, 1)):
            if 0 <= u < MAP and 0 <= w < MAP and inland[u, w] and way[u, w] < 0:
                way[u, w], before[u, w] = way[x, z] + 1, (x, z)
                line.append((u, w))
    height = lambda x, z: max(SEA, int(top[max(0, x - 2):x + 3, max(0, z - 2):z + 3].max()))
    spots = []
    if way.max() > 8:
        path = [tuple(int(c) for c in np.unravel_index(way.argmax(), way.shape))]
        while path[-1] in before:
            path.append(before[path[-1]])
        print(f"river: {len(path) * STEP} blocks from {world(path[0][0])}, {world(path[0][1])} to {world(path[-1][0])}, {world(path[-1][1])}")
        for k in range(rivers):
            i = round(k * (len(path) - 1) / (rivers - 1))
            (x, z), a, b = path[i], path[max(0, i - 6)], path[min(len(path) - 1, i + 6)]
            yaw = round(math.degrees(math.atan2(b[0] - a[0], b[1] - a[1])) % 360, 1)
            spots.append({"name": f"river_{k}", "shots": [{"name": "down", "pos": [world(x), height(x, z) + 22, world(z)], "yaw": yaw, "pitch": 22},
                                                          {"name": "low", "pos": [world(x), SEA + 4, world(z)], "yaw": yaw, "pitch": 5}]})
    closed = sorted(set(range(1, count + 1)) - set(np.unique(label[mouth]).tolist()))
    rng.shuffle(closed)
    for k, number in enumerate(closed[:lakes]):
        cells = np.argwhere(label == number)
        x, z = (int(c) for c in cells[len(cells) // 2])
        spots.append({"name": f"lake_{k}", "shots": [{"name": f"v{i}", "pos": [world(x) + d, height(x, z) + up, world(z) + d], "yaw": yaw, "pitch": pitch}
                                                    for i, (d, up, yaw, pitch) in enumerate(((-30, 30, 45, 38), (30, 18, 225, 25)))]})
    return spots


def save(folder, seed, group, spots):
    needed = math.ceil(len(spots) / PER_LIST)
    for old in glob.glob(os.path.join(folder, f"{seed}-{group}-*.json")):
        number = old[:-5].rsplit("-", 1)[1]
        if os.path.basename(old) == f"{seed}-{group}-{number}.json" and number.isdigit() and int(number) >= needed:
            os.remove(old)
    for i in range(0, len(spots), PER_LIST):
        views.write(os.path.join(folder, f"{seed}-{group}-{i // PER_LIST}.json"), f"{group}-{i // PER_LIST}", seed, spots[i:i + PER_LIST])
    print(f"{group:8} {len(spots):3} spots {sum(len(s['shots']) for s in spots):4} pictures")


def tour(args, dump, folder):
    rng, groups, none = np.random.default_rng(args.seed), collections.defaultdict(list), []
    for name in dump.areas(args.seed):
        kind, number = name.rsplit("-", 1)
        if int(number) >= (args.random if kind == "random" else args.per):
            continue
        group, shots = views_of(dump.load(args.seed, name), kind, rng, dump.biomes)
        if shots:
            groups[group].append({"name": name.replace(" ", "_"), "shots": shots})
        else:
            none.append(name)
    groups["border"], groups["water"] = borders(dump, args.seed, rng), waters(dump, args.seed, rng)
    for group in ("biome", "feature", "cave", "random", "border", "water"):
        save(folder, args.seed, group, groups[group])
    if none:
        print("no eye with a free view:", " ".join(none))


def places(args, dump, folder):
    spots, area = [], None
    for line in sys.stdin:
        p = line.split()
        if not p:
            continue
        if len(p) not in (5, 7):
            sys.exit(f"not '<name> <area> <x> <y> <z> [<distance> <height>]': {line.strip()}")
        x, y, z, dist, up = map(float, p[2:] + ([] if len(p) == 7 else [25, 12]))
        if area is None or area.row["name"] != p[1]:
            area = dump.load(args.seed, p[1])
        at = (x - area.x0 + .5, y + 1.6, z - area.z0 + .5)
        eyes = area.toward(at, dist, up) or area.toward(at, dist * .5, up * .5) or area.toward(at, 7, 2)
        close = eyes[:1] + [e for e in eyes[1:] if abs((e["yaw"] - eyes[0]["yaw"] + 180) % 360 - 180) >= 90][:1]
        shots = [views.shot(area, e, f"v{i}") for i, e in enumerate(close)] + [views.shot(area, e, "far") for e in area.toward(at, dist * 2.2, up * 1.6)[:1]]
        print(f"{p[0]}: {len(shots)} pictures" if shots else f"{p[0]}: nothing sees it")
        if shots:
            spots.append({"name": p[0], "shots": shots})
    save(folder, args.seed, args.name, spots)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    both = argparse.ArgumentParser(add_help=False)
    both.add_argument("--dump", default="Logs/tour")
    kinds = parser.add_subparsers(dest="kind", required=True)
    one = kinds.add_parser("tour", parents=[both])
    one.add_argument("seed", type=int)
    one.add_argument("--per", type=int, default=2)
    one.add_argument("--random", type=int, default=6)
    two = kinds.add_parser("places", parents=[both])
    two.add_argument("seed", type=int)
    two.add_argument("name")
    args = parser.parse_args()
    folder = os.path.join(args.dump, "lists")
    (tour if args.kind == "tour" else places)(args, views.Dump(args.dump), folder)


if __name__ == "__main__":
    main()
