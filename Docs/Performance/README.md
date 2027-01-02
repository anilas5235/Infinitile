# The full performance suite: runs and results

The suite times every biome and every feature of the shipped world, chunk by chunk, and compares them with the last run.
Then it visits the same places in the finished game and measures the frame times there. It is a rare, long run, not a
test of every day. What it times and how it finds its chunks is in the [System
overview](../../Assets/Engine/Docs/SystemOverview.md), "The full performance suite".

## Start a run

Before it starts:

- the owner has given the go for this run, and nobody uses the computer until it ends;
- no Unity Editor and no Infinitile is open, the Unity Hub runs, and no other program computes (no build, no second
  session);
- the checkout is the commit to be measured, without changes in `Assets`, `Packages` or `ProjectSettings`, and nobody
  works in it meanwhile.

```bash
python Docs/Tools/editor_queue.py during <session> "full performance suite" -- bash Docs/Tools/perf_suite/run.sh <run folder outside the repo>
```

`during` keeps every other Unity of this PC away and says when it is free again. The run takes 85 to 90 min and about 120 MB for its
player. `git fetch` before, so that it compares with the last accepted run.

It builds the player once, without a window, into the run folder; a player in `Builds/` stays as it is. Then, twice: it
opens the Editor, brings it to the front, times and closes it, and does the same with the player, full screen: the goal
run, then the tour through every place. At the end it writes the result file into [runs](runs) and the page
`report.html` into the run folder. It stops at the first problem, also at an error the game logs or a world that is
never built, and says why; the same command goes on with the passes that are missing. A try without numbers that count:
`--dry --only Biome.Jungle`; it too opens an Editor window and then the game in a window of 1920 x 1080, which may take
the focus. The Editor's half alone: `--no-player`; the same call without it adds the player's half later, on the same
commit. A run with `--only`, `--no-everyday` or `--passes 1` is a try too: its result stays in the run folder.

## Read the page

- **Red**: a limit is broken. Generation at most 10 ms and light at most 3 ms on the mean of the six classes. In the
  game, 8.33 ms (120 fps) for 95 % of the frames, at every place, on every flight and in the goal run.
- **Yellow**: a chunk takes more than 12 ms to generate, or a stage is more than 10 % slower than in the last run. In
  the game: a frame over 16.67 ms at a place in both passes, p95 more than 10 % and 0.5 ms slower than last time at the
  same place, passes that far apart, or no frame times at all. A yellow row wants an explanation. Write one sentence into
  the result file under `explained`, with the name the page shows (`"Biome.Jungle/light": "…"`), and make the page again:
  `python Docs/Tools/perf_report.py report <result.json> --html <page.html>`. Without an explanation the owner decides.
- **Built near it**: the share of the world within 4 chunks of the player that stood at the worst moment of a flight. Under
  99 % the row is yellow: frames get cheaper when the world falls behind, so its p95 is worth less than it looks.
- **Yellow, and named at the top**: another computer, Unity version, seed or number of worker threads than in the last
  run, no row left to compare, or other programs that kept more than half a processor core busy. Read these first: they
  put every number in doubt.
- **No change**: the difference is under 1 %, or not larger than what the two passes of one run differ by. When the passes
  differ by more than 10 %, the row is yellow: a change could hide between them. This and the 10 % also hold for the
  everyday benchmarks.
- **Moved**: the world changed at this place, so the suite took other chunks, and the row is not compared. To compare all
  the same, time the old list on the new version: `run.sh … --pinned <old run folder>/pass1/samples.json`. That run is
  compared with the one that timed these chunks, and never becomes the last accepted run.

## The finished game at another picture size

How a release does in 4K, for example, measured with the unpacked release itself: no Editor and no build.

```bash
python Docs/Tools/editor_queue.py during <session> "release in 4K" -- bash Docs/Tools/perf_suite/run.sh <run folder outside the repo> \
  --game <folder with Infinitile.exe> --commit <sha it was built from> --places Docs/Performance/runs/<newest>.json --size 3840x2160
```

It takes about 40 min and the whole computer, like a run of the suite, and the main monitor has to have that many pixels. The
goal run, then all places of the named result at draw distance 12, then the ten slowest of them at distance 16, and a second
look at the five slowest of both. The same command goes on after a stop. `--dry` tries it out of sight in about 20 min and needs a lock line (`editor_queue.py take`); its
numbers count for nothing.

The result goes into `player/`: a page to read and a file with all numbers. It stands apart from [runs](runs) on purpose. The
suite never compares with it, because it has other pixels, no chunk times and mostly one look per place. The page shows the
frame times of the named result beside the new ones, says which places have changed since, and whether the processor or the
graphics card was the limit. The window values Unity keeps for the next start of the game are put back at the end.

| Result | What it showed |
|---|---|
| [2026-12-30, 825dd7d3 (build of 2.0) at 3840 x 2160](player/2026-12-30-825dd7d3-3840x2160.md) | All 61 places under 8.33 ms at p95 at draw distance 12, the slowest 6.41 ms (flight over the cloud forest); 14 single frames over 8.33 ms, none over 16.67. The ten slowest at distance 16: all under 8.33, the slowest 7.40 ms (geothermal field); the turn in the forest and the flight over the cloud forest had two frames over 16.67 ms each, in one of their two looks (worst 19.6 ms). The graphics card is the limit everywhere |

## Compare two commits

`Docs/Tools/perf_suite/compare.sh` says what a change costs in the chunk generation: four fresh Editors in the order A B B A, about
15 min. How to call it stands at its top; its `dry` starts Unity twice, so take a lock line for it (`editor_queue.py take`). Its set folder needs the chunks of an earlier run; the result file has them:
`python Docs/Tools/perf_report.py pinned Docs/Performance/runs/<file>.json <set folder>/pinned.json`.

**Before a release** the last measured commit is A and the release commit B, with these rows. The light job is the control, as long as its
code did not change in between; when it did, take the full suite.

```
Ocean|Class.Ocean|Ocean|0.3
Coast|Class.Coast|Coast|0.3
Lowland|Class.Lowland|Lowland|0.3
Massif|Class.Massif|Massif|0.3
TallMassif|Class.TallMassif|TallMassif|0.3
CoastalCliff|Class.CoastalCliff|CoastalCliff|0.3
control|Class.Lowland|light|-|light
```

## Keep a result

The result file goes to master in a pull request of its own or with the change it measures. The newest one on master is the
last accepted run, and the next run is compared with it. The raw files stay in the run folder, which may be deleted then.

A comparison leaves one line: in the DEC of the change when it has one, else in the table "Comparisons" below. Name both commits, the
starts that count, the difference and the limit.

## Runs so far

A result file holds the numbers only. This makes the page that explains them, with the change against the run before:
`python Docs/Tools/perf_report.py report Docs/Performance/runs/<file>.json --html <page.html>`. In the file every value
stands once per pass, so two numbers far apart mean an unsure row. `rows` are the chunks (`generation`, `light` and
`points` in ms per chunk, on one worker thread), `places` the frame times of the tour, `goal` the goal run, `everyday`
the everyday benchmarks.

| Run | What it showed |
|---|---|
| [2026-12-29, 5264ebf7](runs/2026-12-29-5264ebf7.json) | The first whole run, so nothing to compare yet. All 61 places under 8.33 ms at p95, the slowest 4.30 ms (flight over the cloud forest). A mean chunk of the six classes: generation 7.4 ms, light 2.8 ms. Yellow: cinder cones 16.1 ms and volcano pipes 12.4 ms per chunk, cause not measured yet; light differs by 10 to 12 % between the passes in seven rows |

## The start of a world

How to run it: `Assets/Engine/Docs/ChunkPipeline.md`, "Measuring" (`-startprobe`). Measured 2026-12-31 on 1ec49710: a release
player (Mono) at 1920 × 1080, full screen and in front, draw distance 12, Ryzen 7 5800X, RX 6900 XT. Two calls, each with one
start of the program and five more starts of the world; they differ by at most 1.4 %. Seconds since the scene was asked for, in the
first column since it woke up (Unity's own start and the splash screen are not in it):

| | First world of the program (2) | Later worlds (mean of 10) |
|---|---|---|
| Voxels and textures ready | 0.17 | 0.11 |
| World stands, no chunk yet | 2.29 and 2.32 | 2.00 |
| First frame over: until here the picture stands still | 3.53 and 3.56 | 2.03 (2.00 to 2.06) |
| Player can move | 3.75 and 3.78 | 2.18 (2.14 to 2.21) |
| Everything in the draw distance built | 6.19 and 6.25 | 4.61 (4.54 to 4.66) |

- **Nearly all of the wait is one step**, "world stands": 1.9 s later, 2.1 s at the first start, in a single frame. What takes the time
  inside it is not split up yet.
- **The first world costs 1.6 s more**, 1.2 s of it in its first frame (0.03 s later).
- The ground is there 0.01 to 0.03 s after the first frame, the player is free 0.1 to 0.2 s after that. The longest frame in
  between is 19 to 51 ms.
- **One look at a column of the noise graph costs 0.12 ms** (0.120 and 0.127, mean of 200 far apart, on the main thread).
- The files were in Windows' memory already, since the player had just been built. A start right after switching on the PC is not measured.

## Comparisons

Only those that belong to no decision.

| Date, commits | What it showed |
|---|---|
| 2027-01-01, the point build: 1ec49710, e17af4db (before PR #354) and 078d06eb (after it) | No difference, three starts each, all count, limit 5 % and more than the spread. `PointBuild ms/chunk` ("Shipped") 7.51, 7.50, 7.46 ms, spread 0.17: about 7.5 ms is its value with 60 samples. Coast 2.33, 2.34, 2.37; Lowland 2.46, 2.54, 2.50. The values of this row and of "Forest" from before PR #354 have 15 samples and are lower, since the values rise within a run |
| 2026-12-30, 1e126019 against 825dd7d3 (2.0) | Not timed, an estimate from the code: under +0.02 ms per chunk (limit +0.2, DEC-1163). In the generator only the flora of four forest biomes got one more rule, with the same noise and one more comparison per column. Benchmarks 41 of 41 and gates 9 of 9 on 825dd7d3 and on d3a4f2bc, the release state, which only adds arrows to the menu; there scheduler p95 2.94 ms in the capped flight and 1.24 in the free one |
| 2026-12-30, 5264ebf7 against 1e126019 (2.0) | Nothing slower. Mean of the six classes: generation 7.63 → 7.58 ms, light 2.90 → 2.87 (the control), points 2.67 → 2.74; two good starts a side, limit +0.3 ms. The gates on 1e126019: 9 of 9, scheduler p95 3.03 ms in the capped flight and 1.29 in the free one |
| 2026-12-29, the swamps of DEC-1195, cadecefd against 37409dc6 | Swamp chunks −0.06 ms, the lowered belt around them −0.33, typical chunks −0.07 (limit +0.1) |
| 2026-12-29, the distances of DEC-1216 and DEC-1217, one player of 936c3e53 | Graphics card: plants to 128 instead of 96 blocks +0.00 ms; the limits for water and light patterns save 0.02 to 0.07 ms |

Not explained: one of twelve starts for DEC-1246 was 6 % slower as a whole and never again.
