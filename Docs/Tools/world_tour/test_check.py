"""Tests check.py on a small made-up area: a rule that says 0 has to be able to say something else.

    python Docs/Tools/world_tour/test_check.py

First the area is without a fault and nothing may be found; then one fault per rule is planted, and each rule has to find
its own. Needs numpy and scipy, no Unity and no dump; takes a few seconds.
"""
import os
import sys
import tempfile
import unittest

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import check
import views

COLUMNS = "id name dry orient collision liquid inliquid layer hides floor atten emission support hx hy hz holdson holder form_strand form_group stacked entry".split()
FULL = dict(collision=1, hides=1, atten=15)
PLANT = dict(support=1, hy=-1, holdson=1)
VOXELS = {
    "air": {}, "Stone": dict(FULL, holder=4), "Dirt": dict(FULL, holder=1), "Grass": dict(FULL, holder=1), "Granite": dict(FULL, holder=4), "StoneCoalOre": dict(FULL, holder=4),
    "Water": dict(liquid=1, hides=1, atten=1), "Lava": dict(liquid=1, hides=1, atten=15), "Leaves": dict(collision=1, hides=1, atten=2, holder=16), "LogOak": dict(FULL, holder=8),
    "SnowLayer": dict(collision=1, floor=2), "GrassF": PLANT, "ReedStem": dict(PLANT, stacked=1, entry=50), "ReedTop": dict(PLANT, stacked=1, entry=50),
}
IDS = {name: i for i, name in enumerate(VOXELS)}
SIDE, GROUND, UP = 224, 130, 180


def flat_land():
    V = np.zeros((SIDE, SIDE, views.H), np.uint16)
    V[:, :, :GROUND] = IDS["Stone"]
    V[:, :, GROUND] = IDS["Grass"]
    return V


def lit(V):
    """Full light wherever light gets in: never too dark."""
    lets = np.array([VOXELS[n].get("atten", 0) < 15 for n in VOXELS])
    return np.where(lets[V[32:-32, 32:-32]], 0xF000, 0).astype(np.uint16)


def faulty_land():
    V = flat_land()

    def cube(x, z, block="Stone", r=3, y=UP):
        V[x - r:x + r + 1, z - r:z + r + 1, y - r:y + r + 1] = IDS[block]

    def put(x, z, y, block):
        V[x, z, y] = IDS[block]

    cube(60, 60), put(60, 60, UP, "Water"), put(61, 60, UP, "air"), put(60, 60, UP - 1, "air")
    cube(80, 60), put(80, 60, UP, "Lava"), put(80, 60, UP - 1, "air")
    cube(100, 60), put(100, 60, UP, "Lava"), put(101, 60, UP, "Water")
    put(100, 80, GROUND - 20, "Lava"), put(101, 80, GROUND - 20, "air")
    cube(120, 60), put(120, 60, UP + 4, "GrassF")                               # a plant on rock
    put(140, 60, UP, "GrassF")                                                  # a plant over nothing
    put(60, 100, UP, "SnowLayer")
    cube(80, 100, "Granite"), put(80, 100, UP, "StoneCoalOre")
    V[90:96, 90:96, UP:UP + 6] = IDS["Leaves"]                                  # leaves alone, flat at x 96
    V[120, 100, GROUND + 1:GROUND + 6] = IDS["LogOak"]
    put(119, 100, GROUND + 1, "Water"), put(121, 100, GROUND + 1, "Water")
    put(130, 120, 0, "air")
    put(150, 100, GROUND + 1, "GrassF"), put(151, 100, GROUND + 1, "Water")
    cube(50, 150)                                                               # a loose rock
    V[70:73, 150:153, GROUND - 40:GROUND - 30] = 0
    put(71, 151, GROUND - 35, "Stone")                                          # a crumb in a cave
    V[70:73, 170:173, GROUND - 40:GROUND - 30] = 0
    put(71, 171, GROUND - 35, "Leaves")
    put(100, 150, GROUND + 1, "ReedTop"), put(100, 150, GROUND + 2, "ReedTop"), put(104, 150, GROUND + 1, "ReedStem")
    V[120:140, 150, GROUND] = IDS["Dirt"]                                       # a straight line
    V[130, 170, GROUND + 1:GROUND + 6] = IDS["Stone"]                           # a spike, on grass
    V[150, 170, GROUND - 5:GROUND + 1] = 0                                      # a pit
    return V


def dark_spots(light):
    light[63, 40, GROUND + 30] = 0   # the last column of a chunk
    light[70, 40, GROUND + 35] = 0
    return light


def result_of(V, light):
    with tempfile.TemporaryDirectory() as root:
        with open(os.path.join(root, "voxels.tsv"), "w", encoding="utf-8") as file:
            file.write("\t".join(COLUMNS) + "\n")
            for name, i in IDS.items():
                row = {"id": i, "name": name, "dry": i, "layer": "Solid", **VOXELS[name]}
                file.write("\t".join(str(row.get(c, 0)) for c in COLUMNS) + "\n")
        with open(os.path.join(root, "biomes.txt"), "w", encoding="utf-8") as file:
            file.write("Plains")
        os.mkdir(os.path.join(root, "1"))
        with open(os.path.join(root, "1", "regions.tsv"), "w", encoding="utf-8") as file:
            file.write("name\tx\ty\tz\tx0\tz0\tside\tlightside\n" + f"Plains-0\t0\t{GROUND}\t0\t-96\t-96\t{SIDE}\t{SIDE - 64}\n")
        base = os.path.join(root, "1", "Plains-0")
        V.tofile(base + ".vox"), light.tofile(base + ".light"), np.zeros((SIDE, SIDE), np.uint8).tofile(base + ".surface")
        dump = views.Dump(root)
        return check.Check(dump, 1, dump.areas(1)["Plains-0"]).run()


class CheckTests(unittest.TestCase):
    def test_a_flat_land_has_no_finds(self):
        V = flat_land()
        result = result_of(V, lit(V))
        self.assertEqual(result["count"], {})
        self.assertTrue(all(sum(values) == 0 for values in result["finds"]["_seams"].values()))

    def test_every_rule_finds_its_fault(self):
        V = faulty_land()
        result = result_of(V, dark_spots(lit(V)))
        for rule in check.RULES:
            with self.subTest(rule):
                self.assertGreater(result["count"].get(rule, 0), 0)

    def test_a_find_says_where_it_is(self):
        V = flat_land()
        V[50, 150, UP] = IDS["Stone"]
        find = result_of(V, lit(V))["finds"]["loose_piece"][0]
        self.assertEqual((find["at"], find["block"], find["biome"], find["over_ground"]), ([50 - 96, UP, 150 - 96], "Stone", "Plains", UP - GROUND - 1))


if __name__ == "__main__":
    unittest.main()
