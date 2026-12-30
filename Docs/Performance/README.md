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
bash Docs/Tools/perf_suite/run.sh <run folder outside the repo>
```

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
look at the five slowest of both. The same command goes on after a stop. `--dry` tries it out of sight in about 20 min; its
numbers count for nothing.

The result goes into `player/`: a page to read and a file with all numbers. It stands apart from [runs](runs) on purpose. The
suite never compares with it, because it has other pixels, no chunk times and mostly one look per place. The page shows the
frame times of the named result beside the new ones, says which places have changed since, and whether the processor or the
graphics card was the limit. The window values Unity keeps for the next start of the game are put back at the end.

## Keep a result

The result file goes to master in a pull request of its own or with the change it measures. The newest one on master is the
last accepted run, and the next run is compared with it. The raw files stay in the run folder.

## Runs so far

A result file holds the numbers only. This makes the page that explains them, with the change against the run before:
`python Docs/Tools/perf_report.py report Docs/Performance/runs/<file>.json --html <page.html>`. In the file every value
stands once per pass, so two numbers far apart mean an unsure row. `rows` are the chunks (`generation`, `light` and
`points` in ms per chunk, on one worker thread), `places` the frame times of the tour, `goal` the goal run, `everyday`
the everyday benchmarks.

| Run | What it showed |
|---|---|
| [2026-12-29, 5264ebf7](runs/2026-12-29-5264ebf7.json) | The first whole run, so nothing to compare yet. All 61 places under 8.33 ms at p95, the slowest 4.30 ms (flight over the cloud forest). A mean chunk of the six classes: generation 7.4 ms, light 2.8 ms. Yellow: cinder cones 16.1 ms and volcano pipes 12.4 ms per chunk, cause not measured yet; light differs by 10 to 12 % between the passes in seven rows |
