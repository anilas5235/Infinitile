"""Checks the dump of a world tour block by block and adds up what it finds. Needs numpy and scipy.

    python Docs/Tools/world_tour/check.py [<seed> ...] [--only Forest,cave] [--workers 4] [--again]
    python Docs/Tools/world_tour/check.py --rules

Without a seed it takes every seed of the dump. An area is checked again only when it was dumped again since (or with
--again), and the table can still be printed when the blocks (*.vox, *.light) are deleted.
Prints one table: first the rules that have to be 0, then those that find things to look at, then the comparisons. Every
find with its place in the world is in <dump>/checks/<seed>-<area>.json, up to 25 per rule and area.

A find counts only in the inner 160 x 160 blocks of an area, where every neighbour is there; a loose piece counts in the
whole area, a straight border in 192 x 192. "per km2" is over the random areas only: the others were chosen for what is there.
Options: --dump <folder> (default Logs/tour).
"""
import argparse
import collections
import glob
import json
import multiprocessing
import os
import time

import numpy as np
from scipy import ndimage

import views
from views import H

EDGE = 32           # blocks at the edge of an area that only serve as neighbours; also the width of a chunk
KEEP = 25
WIDTH = {"loose_piece": 224, "straight_border": 192}   # blocks of an area in which a find counts; the others: 160
SIDES = ((1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0))
ALL = SIDES + ((0, 0, 1), (0, 0, -1))
TOUCH = np.ones((3, 3, 3), bool)
ROCKS = ("DeepSlate", "Limestone", "SandStoneRed", "Greystone", "Stone")   # an ore's name begins with its rock's
ROCK_BLOCK = {"Greystone": "StoneGrey"}
LOOSE_AT_MOST = 3000   # blocks; larger pieces are islands

ZERO, LOOK, COMPARE = "has to be 0", "look at the finds", "compare"
RULES = {
    "bottom_hole": (ZERO, "air in the lowest layer"),
    "water_open_side": (ZERO, "water beside air"),
    "water_over_air": (ZERO, "water over air"),
    "lava_over_air": (ZERO, "lava over air"),
    "water_touches_lava": (ZERO, "water beside lava"),
    "dry_plant_beside_water": (ZERO, "a plant that holds no water beside water: a hole in the water"),
    "partial_block_over_nothing": (ZERO, "a slab, a stair or a snow layer over air or water"),
    "light_too_dark": (ZERO, "a cell darker than its neighbour allows, counted per colour and direction"),
    "light_too_dark_at_border": (ZERO, "the same at a chunk border"),
    "loose_piece": (LOOK, "rock or earth under the open sky that touches nothing, not in water"),
    "lava_open_side": (LOOK, "lava beside air: the lava flows of volcanoes stand like that; never underground"),
    "lava_open_side_underground": (ZERO, "lava beside air under the ground"),
    "trunk_foot_in_water": (LOOK, "the foot of a trunk with water on two sides or more"),
    "tree_flat_at_chunk_border": (LOOK, "a tree with a flat side of 9 blocks or more right at a chunk border"),
    "leaves_without_log_or_ground": (LOOK, "leaves with no log that stand on nothing"),
    "float_trees_sky": (LOOK, "leaves and logs that touch nothing"),
    "float_trees_cave": (LOOK, "the same under the ground"),
    "float_rock_sky": (LOOK, "blocks without contact, also in water and ice; loose_piece is the sharper rule"),
    "float_rock_cave": (LOOK, "the same under the ground, mostly crumbs in caves"),
    "plant_without_hold": (LOOK, "a plant with nothing at its hold; a cactus column, moss and vines hold in the game"),
    "plant_on_wrong_ground": (LOOK, "a plant on a block that is no ground for it"),
    "stack_tip_in_middle": (LOOK, "a tip piece inside a plant of several pieces"),
    "stack_end_without_tip": (LOOK, "such a plant that ends without its tip"),
    "straight_border": (LOOK, "14 blocks or more in a straight line where the ground changes"),
    "spike": (LOOK, "ground 4 blocks or more over all its neighbours"),
    "pit": (LOOK, "ground 4 blocks or more under all its neighbours"),
    "grass_under_block": (LOOK, "grass under a full block"),
    "ore_in_other_rock": (LOOK, "an ore in a rock it was not drawn for"),
    "ores": (COMPARE, "all ores"),
    "trees": (COMPARE, "all groups of leaves and logs"),
}
SEAMS = {"top": "the ground's block changes", "biome": "the biome changes", "all": "any block changes", "height": "the ground steps 3 blocks or more"}


def moved(a, dx, dz, dy):
    """The array of neighbours: r[p] = a[p + d], empty outside."""
    r, to, of = np.zeros_like(a), [slice(None)] * 3, [slice(None)] * 3
    for axis, d in enumerate((dx, dz, dy)):
        if d > 0:
            of[axis], to[axis] = slice(d, None), slice(None, -d)
        elif d < 0:
            of[axis], to[axis] = slice(None, d), slice(-d, None)
    r[tuple(to)] = a[tuple(of)]
    return r


class Kinds:
    """What the rules need to know about each voxel id."""

    def __init__(self, dump):
        self.names, c = dump.names, dump.columns
        self.c, self.water, self.lava, self.leaf, self.log = c, dump.wet, dump.lava, dump.leaf, dump.log
        starts = lambda *p: np.array([n.startswith(p) for n in self.names])
        self.collides = c["collision"] == 1
        self.full = self.collides & (c["hides"] == 1)
        self.plant = c["support"] > 0
        self.tip = np.array([n.endswith(("Top", "Tip")) for n in self.names])
        self.rock = self.collides & ~starts("Leaves", "Log", "Lily", "Cactus", "Mushroom", "SnowLayer")
        self.grass = self.names.index("Grass")
        self.ore, self.ore_rock = np.array(["Ore" in n for n in self.names]), np.zeros(len(self.names), int)
        for i in np.nonzero(self.ore)[0]:
            rock = next((r for r in ROCKS if self.names[i].startswith(r)), None)
            rock = ROCK_BLOCK.get(rock, rock)
            if rock in self.names:
                self.ore_rock[i] = self.names.index(rock)


class Check:
    def __init__(self, dump, seed, row):
        self.dump, self.k, self.row, self.seed = dump, Kinds(dump), row, seed
        self.n, self.x0, self.z0 = row["side"], row["x0"], row["z0"]
        self.finds, self.count = {}, collections.Counter()
        base = dump.path(seed, row["name"])
        V = np.fromfile(base + ".vox", np.uint16).reshape(self.n, self.n, H)
        self.top = min(H, max(int(np.nonzero(V.any(axis=(0, 1)))[0].max()) + 3, 140))
        self.V = V = V[:, :, :self.top]
        self.biome = np.fromfile(base + ".surface", np.uint8).reshape(self.n, self.n)
        k = self.k
        self.air, self.solid, self.wet, self.lava, self.full = V == 0, k.collides[V], k.water[V], k.lava[V], k.full[V]
        self.leaf, self.log, self.plant = k.leaf[V], k.log[V], k.plant[V]
        self.ground = self.solid & ~self.leaf & ~self.log
        self.ground_y = self.top - 1 - np.argmax(self.ground[:, :, ::-1], 2)
        self.sky_y = self.top - 1 - np.argmax(~self.air[:, :, ::-1], 2)
        self.ground_id = np.take_along_axis(V, self.ground_y[:, :, None], 2)[:, :, 0]

    # Finds
    def name(self, x, z, y):
        return self.k.names[self.V[x, z, y]] if 0 <= x < self.n and 0 <= z < self.n and 0 <= y < self.top else "-"

    def place(self, x, z, y):
        b = self.biome[x, z]
        return {"at": [int(self.x0 + x), int(y), int(self.z0 + z)], "block": self.name(x, z, y), "biome": self.dump.biomes[b] if b < len(self.dump.biomes) else int(b)}

    def around(self, x, z, y):
        return {"sides": [self.name(x + dx, z + dz, y) for dx, dz, _ in SIDES], "over": self.name(x, z, y + 1), "under": self.name(x, z, y - 1)}

    def inside(self, p):
        return ((p[:, :2] >= EDGE) & (p[:, :2] < self.n - EDGE)).all(1)

    def add(self, rule, cells, more=None):
        """Counts the cells (a mask, or a list of x, z, y) and keeps some of them, spread over all."""
        cells = np.argwhere(cells) if cells.dtype == bool else cells.reshape(-1, 3)
        cells = cells[self.inside(cells)]
        self.count[rule] += len(cells)
        for p in cells[::max(1, -(-len(cells) // KEEP))]:
            x, z, y = map(int, p)
            self.finds.setdefault(rule, []).append({**self.place(x, z, y), **(more or self.around)(x, z, y)})
        return cells

    def add_things(self, rule, things, key):
        """Counts things that are more than one cell and keeps the largest."""
        self.count[rule] += len(things)
        if things:
            self.finds[rule] = sorted(things, key=lambda t: -t[key])[:KEEP]

    # Rules
    def liquids(self):
        self.add("bottom_hole", self.V[:, :, :1] == 0)
        beside_air = np.zeros_like(self.air)
        for d in SIDES:
            beside_air |= moved(self.air, *d)
        over_air = moved(self.air, 0, 0, -1)
        self.add("water_open_side", self.wet & beside_air)
        self.add("water_over_air", self.wet & over_air)
        lava = self.add("lava_open_side", self.lava & beside_air)
        self.add("lava_open_side_underground", lava[lava[:, 2] < self.ground_y[lava[:, 0], lava[:, 1]]])
        self.add("lava_over_air", self.lava & over_air)
        by_lava, by_water = np.zeros_like(self.air), np.zeros_like(self.air)
        for d in ALL:
            by_lava |= moved(self.lava, *d)
        for d in SIDES:
            by_water |= moved(self.wet, *d)
        self.add("water_touches_lava", self.wet & by_lava)
        self.add("dry_plant_beside_water", ~self.air & ~self.solid & ~self.wet & ~self.lava & by_water)
        partial = self.solid & ~self.full & ~self.leaf & ~self.plant
        self.add("partial_block_over_nothing", partial & (over_air | moved(self.wet, 0, 0, -1)))

    def plants(self):
        """The game's own rule for what holds a plant, but only for the first block of the hold."""
        P = np.argwhere(self.plant)
        if not len(P):
            return
        V, k, c = self.V, self.k, self.k.c
        ids = V[tuple(P.T)]
        hold = P + np.stack([c["hx"][ids], c["hz"][ids], c["hy"][ids]], 1)
        ok = ((hold >= 0) & (hold < V.shape)).all(1)
        P, ids, holder = P[ok], ids[ok], V[tuple(hold[ok].T)]
        over = V[P[:, 0], P[:, 1], np.minimum(P[:, 2] + 1, self.top - 1)]
        on_water = c["support"][ids] == 5
        held = (c["holdson"][ids] & c["holder"][holder]) != 0
        held |= (c["stacked"][ids] == 1) & (c["stacked"][holder] == 1) & (c["entry"][ids] == c["entry"][holder])
        held |= on_water & k.water[holder]
        held |= (c["form_strand"][ids] == 1) & (c["dry"][over] == c["dry"][ids])
        held |= (c["form_group"][ids] == 1) & k.full[holder]
        nothing = (holder == 0) | k.water[holder] & ~on_water | (c["collision"][holder] == 0)
        self.add("plant_without_hold", P[~held & nothing])
        self.add("plant_on_wrong_ground", P[~held & ~nothing])
        pairs = collections.Counter(zip(ids[~held].tolist(), holder[~held].tolist()))
        self.finds["_plant_pairs"] = [[k.names[a], k.names[b], n] for (a, b), n in pairs.most_common(40)]
        stacked = c["stacked"][ids] == 1
        P, ids = P[stacked], ids[stacked]
        after = P - np.stack([c["hx"][ids], c["hz"][ids], c["hy"][ids]], 1)
        ok = ((after >= 0) & (after < V.shape)).all(1)
        after = np.where(ok, V[tuple(np.where(ok[:, None], after, 0).T)], 0)
        goes_on, tip = (c["stacked"][after] == 1) & (c["entry"][after] == c["entry"][ids]), k.tip[ids]
        self.add("stack_tip_in_middle", P[tip & goes_on])
        self.add("stack_end_without_tip", P[~tip & ~goes_on])

    def pieces(self, mask):
        """The connected pieces of a mask that end inside the area: the box and the cells of each."""
        label, _ = ndimage.label(mask, TOUCH)
        for i, box in enumerate(ndimage.find_objects(label), 1):
            if all(0 < box[a].start and box[a].stop < self.n for a in (0, 1)):
                yield box, np.argwhere(label[box] == i) + [s.start for s in box]

    def beside_water(self, box):
        return self.wet[tuple(slice(max(0, s.start - 1), s.stop + 1) for s in box)]

    def floating(self):
        found = collections.defaultdict(list)
        for box, cells in self.pieces(self.solid & ~self.plant):
            x, z, y = middle = cells[len(cells) // 2]
            if box[2].start == 0 or not self.inside(middle[None])[0]:
                continue
            ids = self.V[tuple(cells.T)]
            of = collections.Counter(self.k.names[v] for v in ids.tolist()).most_common(3)
            rule = ("float_trees" if (self.k.leaf[ids] | self.k.log[ids]).mean() > .5 else "float_rock") + ("_sky" if self.sky_y[x, z] <= box[2].stop else "_cave")
            found[rule].append({**self.place(x, z, y), "blocks": len(cells), "of": of, "in_water": bool(self.beside_water(box).mean() > .3)})
        for rule, things in found.items():
            self.add_things(rule, things, "blocks")

    def loose_pieces(self):
        """Rock without contact, whatever trees touch it: a trunk does not carry a hill."""
        rock, found = self.k.rock[self.V], []
        top = self.top - 1 - np.argmax(rock[:, :, ::-1], 2)
        for box, cells in self.pieces(rock):
            if len(cells) > LOOSE_AT_MOST or box[2].start == 0 or self.beside_water(box).any() or not (cells[:, 2] == top[cells[:, 0], cells[:, 1]]).any():
                continue
            gaps = []
            for a, b, _ in cells[::max(1, len(cells) // 20)]:
                under = np.nonzero((rock | self.wet)[a, b, :box[2].start])[0]
                gaps += [box[2].start - 1 - under.max()] if len(under) else []
            over = np.unique(self.V[box[0], box[1], box[2].start:box[2].stop + 3])
            found.append({**self.place(*cells[len(cells) // 2]), "blocks": len(cells), "over_ground": int(np.median(gaps)) if gaps else -1,
                          "with_tree": bool(self.k.log[over].any() and self.k.leaf[over].any()), "of": [self.k.names[v] for v in np.unique(self.V[tuple(cells.T)])]})
        self.add_things("loose_piece", found, "blocks")

    def trees(self):
        no_log, flat = [], []
        for box, cells in self.pieces(self.leaf | self.log):
            low = cells[cells[:, 2].argmin()]
            if not self.inside(low[None])[0]:
                continue
            self.count["trees"] += 1
            tree = {**self.place(*low), "blocks": len(cells)}
            under = cells[cells[:, 2] > 0]
            if not self.log[tuple(cells.T)].any() and not self.ground[under[:, 0], under[:, 1], under[:, 2] - 1].any():
                no_log.append(tree)
            for axis in (0, 1):
                for border, last in ((box[axis].start, box[axis].start), (box[axis].stop, box[axis].stop - 1)):
                    area = int((cells[:, axis] == last).sum())
                    if border % EDGE == 0 and area >= 9:
                        flat.append({**tree, "flat": area, "border": "xz"[axis] + f" {(self.x0, self.z0)[axis] + border}"})
        self.add_things("leaves_without_log_or_ground", no_log, "blocks")
        self.add_things("tree_flat_at_chunk_border", flat, "flat")
        feet = np.argwhere(self.log & ~moved(self.log, 0, 0, -1))
        wet_sides = np.zeros(len(feet), int)
        for dx, dz, _ in SIDES:
            wet_sides += self.wet[np.clip(feet[:, 0] + dx, 0, self.n - 1), np.clip(feet[:, 1] + dz, 0, self.n - 1), feet[:, 2]]
        self.add("trunk_foot_in_water", feet[wet_sides >= 2])

    def ores(self):
        k, P = self.k, np.argwhere(self.k.ore[self.V])
        rock = k.ore_rock[self.V[tuple(P.T)]]
        same, other, beside = np.zeros(len(P), int), np.zeros(len(P), int), []
        for d in ALL:
            v = self.V[tuple(np.clip(P + d, 0, np.array(self.V.shape) - 1).T)]
            beside.append(v)
            same += (v == rock) | k.ore[v] & (k.ore_rock[v] == rock)
            other += k.full[v] & (v != rock) & ~k.ore[v]
        self.count["ores"] += len(P)
        bad = (same == 0) & (other >= 3)
        self.add("ore_in_other_rock", P[bad])
        pairs = collections.Counter()
        for p, near in zip(P[bad][:4000], np.array(beside).T[bad][:4000]):
            pairs[k.names[self.V[tuple(p)]], k.names[np.bincount(near).argmax()]] += 1
        self.finds["_ore_pairs"] = [[a, b, n] for (a, b), n in pairs.most_common(25)]

    def light(self):
        """Every cell must be at least as bright as each neighbour less what the cell itself takes away."""
        side, inner = self.row["lightside"], slice(EDGE, EDGE + self.row["lightside"])
        packed = np.fromfile(self.dump.path(self.seed, self.row["name"]) + ".light", np.uint16).reshape(side, side, H)[:, :, :self.top]
        takes = self.k.c["atten"][self.V[inner, inner]]
        lets, takes, found = takes < 15, np.maximum(takes, 1).astype(np.int8), []
        for channel, bits in (("sky", 12), ("red", 8), ("green", 4), ("blue", 0)):
            level = ((packed >> bits) & 15).astype(np.int8)
            for axis in range(3):
                a, t, o = (np.moveaxis(x, axis, 0) for x in (level, takes, lets))
                for up, bad in ((1, (a[:-1] - t[1:] > a[1:]) & o[1:]), (0, (a[1:] - t[:-1] > a[:-1]) & o[:-1])):
                    number = int(bad.sum())
                    if not number:
                        continue
                    self.count["light_too_dark"] += number
                    if axis < 2:
                        self.count["light_too_dark_at_border"] += int(bad[EDGE - 1::EDGE].sum())
                    p = np.argwhere(np.moveaxis(bad, 0, axis))[0]
                    p[axis] += up
                    found.append({**self.place(p[0] + EDGE, p[1] + EDGE, p[2]), "channel": channel, "along": "xzy"[axis], "cells": number})
        if found:
            self.finds["light_too_dark"] = sorted(found, key=lambda f: -f["cells"])[:KEEP]

    def ground_shape(self):
        g = self.ground_y.astype(int)
        p = np.pad(g, 1, mode="edge")
        near = np.stack([p[2:, 1:-1], p[:-2, 1:-1], p[1:-1, 2:], p[1:-1, :-2]])
        for rule, by in (("spike", g - near.max(0)), ("pit", near.min(0) - g)):
            at = np.argwhere(by >= 4)
            self.add(rule, np.c_[at, g[tuple(at.T)]], lambda x, z, y, by=by: {"blocks": int(by[x, z])})
        self.add("grass_under_block", (self.V == self.k.grass) & moved(self.full & ~self.leaf & ~self.log, 0, 0, 1))
        lines = []
        for axis in (0, 1):
            top, height = (self.ground_id, g) if axis == 0 else (self.ground_id.T, g.T)
            for i in np.nonzero((top[:-1] != top[1:]).sum(1) >= 14)[0]:
                pair = np.where(top[i] != top[i + 1], top[i].astype(np.int64) * 65536 + top[i + 1], -1)
                ends = np.r_[0, np.nonzero(np.diff(pair))[0] + 1, self.n]
                for a, b in zip(ends[:-1], ends[1:]):
                    j = int(a + b) // 2
                    if pair[a] < 0 or b - a < 14 or not (16 <= i < self.n - 16 and 16 <= j < self.n - 16):
                        continue
                    x, z = (int(i), j) if axis == 0 else (j, int(i))
                    lines.append({**self.place(x, z, g[x, z]), "length": int(b - a), "along": "zx"[axis], "at_chunk_border": bool((i + 1) % EDGE == 0), "other": self.k.names[top[i + 1][a]],
                                  "step": int(abs(height[i, j] - height[i + 1, j]))})
        self.add_things("straight_border", lines, "length")

    def seams(self):
        """How often something changes from one block to the next, by the place in the chunk; the last number is the border."""
        def by_place(changed_x, changed_z):
            sums = np.zeros(EDGE, int)
            for changes in (changed_x, changed_z):
                for i in range(EDGE):
                    sums[i] += int(changes[i::EDGE].sum())
            # A border lies between two chunks, so there is one less than there are chunks.
            sums[-1] = round(sums[-1] * (self.n // EDGE) / (self.n // EDGE - 1))
            return sums.tolist()

        columns = lambda a, test: [test(np.diff(a.astype(int), axis=axis)).sum(1 - axis) for axis in (0, 1)]
        differ = lambda d: d != 0
        self.finds["_seams"] = {
            "top": by_place(*columns(self.ground_id, differ)), "biome": by_place(*columns(self.biome, differ)),
            "height": by_place(*columns(self.ground_y, lambda d: abs(d) >= 3)),
            "all": by_place((self.V[:-1] != self.V[1:]).sum((1, 2)), (self.V[:, :-1] != self.V[:, 1:]).sum((0, 2))),
        }

    def run(self):
        for rule in (self.liquids, self.plants, self.floating, self.loose_pieces, self.trees, self.ores, self.light, self.ground_shape, self.seams):
            rule()
        return {"count": {k: v for k, v in self.count.items() if v}, "finds": self.finds}


def check_area(job):
    root, seed, row, out = job
    result = Check(views.Dump(root), seed, row).run()
    with open(out + ".part", "w", encoding="utf-8") as file:
        json.dump(result, file)
    os.replace(out + ".part", out)
    return row["name"]


def table(files):
    """Adds up the results and prints them."""
    total, random, areas = collections.Counter(), collections.Counter(), collections.Counter()
    plants, ores, seams, of_random = collections.Counter(), collections.Counter(), {}, 0
    for path in files:
        with open(path, encoding="utf-8") as file:
            result = json.load(file)
        chosen = "-random-" not in os.path.basename(path)
        of_random += not chosen
        for rule, n in result["count"].items():
            total[rule] += n
            areas[rule] += 1
            random[rule] += 0 if chosen else n
        for into, key in ((plants, "_plant_pairs"), (ores, "_ore_pairs")):
            for a, b, n in result["finds"].get(key, []):
                into[a, b] += n
        for kind, values in result["finds"]["_seams"].items():
            seams[kind] = np.add(seams.get(kind, 0), values)
    print(f"{len(files)} areas, {of_random} of them random")
    for kind in (ZERO, LOOK, COMPARE):
        print(f"\n{kind.upper():34}{'all':>9}{'areas':>7}{'random':>9}{'per km2':>10}")
        for rule, (of, text) in RULES.items():
            if of == kind:
                km2 = of_random * WIDTH.get(rule, 160) ** 2 / 1e6
                print(f"{rule:34}{total[rule]:9}{areas[rule]:7}{random[rule]:9}{random[rule] / km2 if km2 else 0:10.1f}  {text}")
    print("\nAT THE CHUNK BORDER, against the mean and the highest of the other 31 places in a chunk")
    for kind, values in seams.items():
        print(f"{SEAMS[kind]:34}{values[31]:9}{values[:31].mean():11.0f}{values[:31].max():9}")
    for title, pairs in (("plants without a hold", plants), ("ores in another rock", ores)):
        if pairs:
            print(f"\n{title}: " + ", ".join(f"{a} on {b} {n}" if title.startswith("plants") else f"{a} in {b} {n}" for (a, b), n in pairs.most_common(12)))
    return total


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("seeds", nargs="*", type=int)
    parser.add_argument("--dump", default="Logs/tour")
    parser.add_argument("--only", default="", help="only areas with one of these words in their name")
    parser.add_argument("--workers", type=int, default=4, help="each needs about 1 GB")
    parser.add_argument("--again", action="store_true")
    parser.add_argument("--rules", action="store_true", help="say what the rules are, and stop")
    args = parser.parse_args()
    if args.rules:
        for rule, (kind, text) in RULES.items():
            print(f"{rule:32}{kind:20}{text}")
        return
    dump, out = views.Dump(args.dump), os.path.join(args.dump, "checks")
    os.makedirs(out, exist_ok=True)
    jobs, files = [], []
    for seed in args.seeds or sorted(int(os.path.basename(os.path.dirname(p))) for p in glob.glob(os.path.join(args.dump, "*", "regions.tsv"))):
        for name, row in dump.areas(seed).items():
            if any(word in name.lower() for word in args.only.lower().split(",")):
                files.append(os.path.join(out, f"{seed}-{name}.json"))
                blocks = dump.path(seed, name + ".vox")
                if args.again or not os.path.exists(files[-1]) or os.path.exists(blocks) and os.path.getmtime(blocks) > os.path.getmtime(files[-1]):
                    jobs.append((args.dump, seed, row, files[-1]))
    began = time.time()
    if jobs:
        with multiprocessing.Pool(min(args.workers, len(jobs)), maxtasksperchild=6) as pool:
            for i, name in enumerate(pool.imap_unordered(check_area, jobs), 1):
                if i % 25 == 0:
                    print(f"{time.time() - began:.0f} s: {i} of {len(jobs)}", flush=True)
    print(f"checked {len(jobs)} areas in {time.time() - began:.0f} s")
    table(files)


if __name__ == "__main__":
    main()
