"""Reads the dump of a world tour (blocks on disk) and finds eyes with a free view in it. A module for lists.py and for
one-off questions; it has no command line. Needs numpy.

    import views
    dump = views.Dump("Logs/tour")
    area = dump.load(1337, "Forest-0")            # area.V[x, z, y] holds voxel ids, local to area.x0 and area.z0
    dump.names[area.V[10, 20, 130]]
    eyes = area.toward((100, 140, 90), 60, 38)    # local target; best first
    views.write("Logs/tour/lists/mine.json", "mine", 1337, [{"name": "a", "shots": [views.shot(area, eyes[0], "one")]}])
"""
import json
import math
import os

import numpy as np

H = 512      # build height
SEA = 127    # height of the sea's top block
MAP, STEP = 640, 16   # the maps: MAP x MAP points, one every STEP blocks, the origin in the middle


def read_table(path):
    with open(path, encoding="utf-8") as file:
        rows = [line.rstrip("\n").split("\t") for line in file if line.strip()]
    return [dict(zip(rows[0], row)) for row in rows[1:]]


class Dump:
    def __init__(self, root):
        self.root = root
        rows = read_table(os.path.join(root, "voxels.tsv"))
        self.names = [r["name"] for r in rows]
        self.columns = {k: np.array([int(r[k]) for r in rows]) for k in rows[0] if k not in ("name", "layer")}
        water = self.names.index("Water")
        self.wet = np.array([n == "Water" for n in self.names]) | (self.columns["inliquid"] == water)
        self.lava = np.array([n == "Lava" for n in self.names])
        self.leaf = np.array([n.startswith("Leaves") for n in self.names]) & (self.columns["collision"] == 1)
        self.log = np.array([n.startswith("Log") for n in self.names])
        self.solid = (self.columns["collision"] == 1) | self.lava
        with open(os.path.join(root, "biomes.txt"), encoding="utf-8") as file:
            self.biomes = file.read().split("\n")

    def path(self, seed, name):
        return os.path.join(self.root, str(seed), name)

    def areas(self, seed):
        """What regions.tsv says about every area of the seed, by its name."""
        return {r["name"]: {k: v if k == "name" else int(v) for k, v in r.items()} for r in read_table(self.path(seed, "regions.tsv"))}

    def map(self, seed, name, kind):
        """A map of the seed: biome (np.uint8), wet (np.uint8) or top (np.int16), index [x, z]."""
        return np.fromfile(self.path(seed, f"map_{name}"), kind).reshape(MAP, MAP)

    def load(self, seed, name):
        return Area(self, self.areas(seed)[name], seed)


class Area:
    """One area of the dump with its blocks. All points are local: (x - x0, y, z - z0)."""

    def __init__(self, dump, row, seed):
        self.dump, self.row, self.x0, self.z0, self.n = dump, row, row["x0"], row["z0"], row["side"]
        self.V = np.fromfile(dump.path(seed, row["name"]) + ".vox", np.uint16).reshape(self.n, self.n, H)
        self.solid, self.wet = dump.solid[self.V], dump.wet[self.V]
        ground = self.solid & ~dump.leaf[self.V] & ~dump.log[self.V]
        self.ground_y = H - 1 - np.argmax(ground[:, :, ::-1], 2)

    def see(self, eye, yaw, pitch, far=70, fov=60, rays=(9, 6)):
        """How far a fan of rays gets, in blocks, and which of them hit something."""
        a, b = np.meshgrid(np.linspace(-fov * .8, fov * .8, rays[0]), np.linspace(-fov * .45, fov * .45, rays[1]))
        yaws, pitches = np.radians(yaw + a.ravel()), np.radians(np.clip(pitch + b.ravel(), -88, 88))
        way = np.stack([np.sin(yaws) * np.cos(pitches), -np.sin(pitches), np.cos(yaws) * np.cos(pitches)], 1)
        p = np.floor(np.array(eye)[None, None] + way[:, None] * np.arange(.5, far, .7)[None, :, None]).astype(int)
        x, y, z = p[..., 0], p[..., 1], p[..., 2]
        out = (x < 0) | (x >= self.n) | (z < 0) | (z >= self.n) | (y < 0) | (y >= H)
        hit = self.solid[np.clip(x, 0, self.n - 1), np.clip(z, 0, self.n - 1), np.clip(y, 0, H - 1)] & ~out
        return np.where(hit.any(1), hit.argmax(1), hit.shape[1]) * .7 + .5, hit.any(1)

    def free(self, x, y, z, r=1):
        return not self.solid[max(0, x - r):x + r + 1, max(0, z - r):z + r + 1, y - 1:y + 2].any()

    def toward(self, target, dist, up, yaws=8, tries=(0, 6, 12, 20, 30)):
        """Eyes at a distance from the target that really see it, those with little close in front first."""
        found = []
        for k in range(yaws):
            yaw = 360 * k / yaws
            for extra in tries:
                eye = np.array([target[0] - math.sin(math.radians(yaw)) * dist, target[1] + up + extra, target[2] - math.cos(math.radians(yaw)) * dist])
                x, y, z = (int(c) for c in eye)
                if not (2 <= x < self.n - 2 and 2 <= z < self.n - 2 and 2 < y < H - 2) or not self.free(x, y, z):
                    continue
                d = np.array(target, float) - eye
                length = np.linalg.norm(d)
                p = np.floor(eye + d / length * np.arange(1, length - 1.5, .5)[:, None]).astype(int)
                if self.solid[np.clip(p[:, 0], 0, self.n - 1), np.clip(p[:, 2], 0, self.n - 1), np.clip(p[:, 1], 0, H - 1)].any():
                    continue
                pitch = math.degrees(math.asin(-d[1] / length))
                if abs(pitch) > 78:
                    continue
                reach, _ = self.see(eye, yaw, pitch, far=max(20, dist * 1.5))
                blocked = (reach < min(6, dist * .4)).mean()
                found.append((round(blocked, 1), extra, {"eye": tuple(eye - .5), "yaw": round(yaw, 1), "pitch": round(pitch, 1)}))
                break
        return [e for _, _, e in sorted(found, key=lambda f: f[:2])]

    def on_ground(self, rng, count=2, centre=None, spread=60, far=70, pitch=4):
        """Eyes of somebody who stands on open ground (or just over the water) and looks far."""
        cx, cz = centre or (self.n // 2, self.n // 2)
        best = []
        for _ in range(70):
            x, z = int(cx + rng.integers(-spread, spread + 1)), int(cz + rng.integers(-spread, spread + 1))
            if not (3 <= x < self.n - 3 and 3 <= z < self.n - 3):
                continue
            y = self.ground_y[x, z] + 2
            if y < H and self.wet[x, z, y - 1]:
                y = int(np.nonzero(self.wet[x, z])[0].max()) + 2
            if y > H - 4 or not self.free(x, y, z):
                continue
            for yaw in range(0, 360, 45):
                reach, hit = self.see((x + .5, y + .5, z + .5), yaw, pitch, far)
                if (reach < 5).mean() <= .2:
                    best.append((reach.mean() * (.6 + .4 * hit.mean()), {"eye": (x, y, z), "yaw": yaw, "pitch": pitch}))
        return spread_out(best, count, lambda a, b: abs((a["yaw"] - b["yaw"] + 180) % 360 - 180) >= 90 or math.dist(a["eye"], b["eye"]) > 30)

    def in_hollow(self, rng, at, count=3, spread=24, far=50, wet=False):
        """Eyes in hollows under the ground near a point, those with the widest view first."""
        x, y, z = at
        lo = [max(3, x - spread), max(3, z - spread), max(3, y - 20)]
        hi = [min(self.n - 3, x + spread), min(self.n - 3, z + spread), min(H - 3, y + 24)]
        box = tuple(slice(a, max(a, b)) for a, b in zip(lo, hi))
        under = np.arange(lo[2], max(lo[2], hi[2]))[None, None] < self.ground_y[box[0], box[1], None] - 3
        cells = np.argwhere(~self.solid[box] & (self.wet[box] == wet) & under)
        best = []
        for i in rng.integers(0, len(cells), 160) if len(cells) else ():
            a = cells[i] + lo
            p = (int(a[0]), int(a[2]), int(a[1]))
            if not self.free(*p):
                continue
            for yaw in range(0, 360, 60):
                reach, hit = self.see((p[0] + .5, p[1] + .5, p[2] + .5), yaw, 5, far, rays=(7, 5))
                if (reach < 3).mean() <= .12:
                    best.append((reach.mean() * hit.mean(), {"eye": p, "yaw": yaw, "pitch": 5}))
        return spread_out(best, count, lambda a, b: math.dist(a["eye"], b["eye"]) > 10)

    def under_water(self, rng, count=2, far=45):
        """Eyes four blocks over the ground of a sea or lake."""
        best = []
        for x, z in rng.integers(30, self.n - 30, (300, 2)):
            y = self.ground_y[x, z]
            if not self.wet[x, z, y + 1:y + 6].all():
                continue
            for yaw in range(0, 360, 90):
                reach, hit = self.see((x + .5, y + 4.5, z + .5), yaw, 8, far, rays=(5, 4))
                if (reach < 4).mean() < .15:
                    best.append((reach.mean() * hit.mean(), {"eye": (int(x), int(y + 4), int(z)), "yaw": yaw, "pitch": 8}))
        return spread_out(best, count, lambda a, b: math.dist(a["eye"], b["eye"]) > 30)


def spread_out(scored, count, apart):
    """The best ones that are apart from each other."""
    out = []
    for _, e in sorted(scored, key=lambda s: -s[0]):
        if all(apart(e, o) for o in out):
            out.append(e)
        if len(out) == count:
            break
    return out


def shot(area, eye, name, **more):
    x, y, z = eye["eye"]
    return {"name": name, "pos": [round(float(area.x0 + x + .5), 1), round(float(y + .5), 1), round(float(area.z0 + z + .5), 1)], "yaw": float(eye["yaw"]), "pitch": float(eye["pitch"]), **more}


def write(path, name, seed, spots, width=1280, height=720, **defaults):
    """A list for the shot runner (skill playtest-screenshots). A file that says the same already is not touched."""
    text = json.dumps({"name": name, "seed": seed, "width": width, "height": height, "defaults": {"time": 12.5, "hud": False, **defaults}, "spots": spots}, indent=1)
    if os.path.exists(path):
        with open(path, encoding="utf-8") as file:
            if file.read() == text:
                return
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as file:
        file.write(text)
