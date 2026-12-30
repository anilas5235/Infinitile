---
name: world-tour
description: Recipe for a world tour of Infinitile (Welttour, Weltreise), the search for faults in the generated world before a release or after a large change of the world generation. It covers the scripts in Docs/Tools/world_tour (world to disk, checks block by block, shot lists with free views), the choice of seeds and places, the known false alarms, the independent review of the pictures, the proof of a find and the report. Load it whenever a session is asked for a world tour, to look for errors in the world, or to say how often something happens in it. For a few pictures of known spots `playtest-screenshots` is enough.
---

# World tour

A tour answers two questions: **is anything in the world broken**, and **how often does a player meet it**. Rules check
the blocks, eyes check the pictures. A tour fixes nothing: the owner reads the report and picks.

Use it before a release, or after a change that touches the whole world. A change of one feature needs only a small
one: `--only` for its places, 16 random areas, the lists of its kinds.

Load with it: `editor-queue-timing` (the lock line), `unity-cli` (the Unity Hub has to run), `playtest-screenshots`
(shot lists, sheets, spots).

## The run

| Step | Command | Time in the tour for 2.0 (three seeds, 370 areas) |
|---|---|---|
| 1. World to disk | `run.py dump 1337,4711,90210` | 10 min, 30 GB |
| 2. Checks | `check.py` | about 3 min (estimated: 16 areas took 8 s) |
| 3. Shot lists | `lists.py tour <seed>`, for each seed | under 1 min each (estimated: 16 areas took 6 s) |
| 4. Pictures | `run.py shoot "Logs/tour/lists/*.json"` | about 95 min for 2,100 pictures |
| 5. Review | independent agents, one per seed and group | about 15 min side by side |
| 6. Proof | `lists.py places`, `run.py shoot`, look into the code | the longest part, half a day |
| 7. Report | by hand | 1 h |

The scripts are in `Docs/Tools/world_tour/`; each says at its top what it takes. All of them write into `Logs/tour`,
which git ignores. Start from a fresh `origin/master`, or from the commit that is to be judged, and commit nothing in
between: the report names it (`dump` writes it into `dump.txt`). Run from the root of your worktree, with no Editor open on it:

```bash
python Docs/Tools/world_tour/run.py dump 1337,4711,90210 --name world-tour     # in the background
python Docs/Tools/world_tour/check.py                                  # every seed; 4 processes, about 1 GB each
for s in 1337 4711 90210; do python Docs/Tools/world_tour/lists.py tour $s; done
python Docs/Tools/world_tour/run.py shoot "Logs/tour/lists/1337-*.json" --name world-tour   # in the background
```

- **The dump test is not in master yet.** `run.py dump` runs the report test `WorldDumpTests`, which waits in the
  branch `claude/world-dump-test` (draft PR 328) until version 2.0 is out; do not delete that branch. This paragraph goes with its merge. While
  `Assets/Engine/Tests/EditMode/WorldDumpTests.cs` is missing, fetch it and never commit it with other work:
  `git fetch origin claude/world-dump-test && git checkout FETCH_HEAD -- Assets/Engine/Tests/EditMode/WorldDumpTests.cs Assets/Engine/Tests/EditMode/WorldDumpTests.cs.meta`.
  The two files are staged then, so commit by file name only. Take them out at the end with `git rm -f` and both names.
- Unity starts without a window and only on a free lock line. Both Unity steps wait up to 10 min for memory and take no
  start beside a timing. Call `shoot` again after it stopped, or when it says TAKE IT AGAIN: it takes what is missing.
- **Try the way first** with `run.py dump 1337 --only Forest,cave_karst --random 4`: 16 areas, 1.2 GB. Dump
  2 min, checks and lists 15 s, the first two sheets 2 min. A rule or list that breaks is found there and not after an hour.
- Read `Logs/tour/dump.txt`: "0 of n chunks differ when they are generated again in another order" is a check of its
  own. A chunk that differs depends on what was generated before it, which is a grave fault.
- Changed `check.py`? Run `python Docs/Tools/world_tour/test_check.py`. It plants one fault per rule in a made-up
  area: a rule that says 0 must be able to say 1.

## Seeds and places

- Asked for one seed, tour that one only. Before a release take all three.
- **1337** is the shipped seed: what players and all documents see. The dump takes the two nearest places of everything
  `locate` knows (every biome, feature, cave kind, river, peak). **4711 and 90210** are there so that one lucky seed
  does not hide a fault; one place of each kind is enough. Other seeds do as well, but these two can be compared with
  the tour for 2.0.
- **The random areas** (48 per seed, within 8 km) are the only ones that say *how often*. The others were chosen for
  what is there, so they count too many volcanoes. `check.py` gives "per km2" for the random ones only.
- **Biome borders** come from the map: one place for every two biomes that touch. Faults like straight lines, two water
  colours and beaches without a sea sit there and in no biome's middle.
- **Water**: one river from far inland to the sea and a few lakes. Ends of rivers and tiny ponds are a kind of their own.
- By hand, once the first pictures are good: the same spots in the evening, at night and at dawn (`time` 18, 0, 6 in
  a copy of the list), above and in the clouds, a torch in a cave (`setvoxel` in the console), and one long flight over the
  loaded edge with the recorder of `new-animation`.

## What the checks find

`check.py --rules` lists all rules. In the table it prints:

- **HAS TO BE 0**: open water, liquid over air, water beside lava, a dry plant that makes a hole in water, holes in the
  bottom, slabs over nothing, light that is too dark. All were 0 in 370 areas for 2.0, so one hit is a find. The light
  rule cannot see light that is too *bright*.
- **LOOK**: these always find something. Compare with the tour for 2.0 (three seeds, 370 areas, so with fewer areas
  take the share), then look at the largest ones:

| Rule | In 370 areas for 2.0 | What it is as a rule, and when it is a fault |
|---|---|---|
| `loose_piece` | 14 | Three slabs of 20 to 36 blocks were faults and are fixed since; pieces of 1 to 6 blocks at cave mouths are crumbs and stay |
| `float_rock_cave`, `float_rock_sky` | 1,333 and 81 | Crumbs in caves, ice, pieces under water. Use `loose_piece`; look at those with many blocks only |
| `float_trees_*`, `leaves_without_log_or_ground` | 330 | Moss and leaves of trees cut by a cave. A single leaf over a tree top is a fault |
| `ore_in_other_rock` | 66,405 | Decided: ores keep their rock's look in granite, basalt, chalk, calcite (DEC-276, 397, 566, 1051, 1086). A new pair in the list at the end is worth a question |
| `lava_open_side` | 2,050 in 5 areas | Lava flows of volcanoes stand open. Under the ground it has to be 0 |
| `plant_without_hold`, `plant_on_wrong_ground` | 534 | The script looks at one block of the hold only. Cactus columns, vines and moss are fine; look at the pairs at the end for anything else |
| `stack_tip_in_middle`, `stack_end_without_tip` | 1,200 and 193 | Kelp and dripstone that grow together or meet a roof |
| `straight_border` | 380 | Mostly beaches and strata. Long ones between two biomes are the hard borders below |
| `tree_flat_at_chunk_border` | 53 | Wide crowns end somewhere. It is a fault only when one side of a trunk is missing in the picture |
| `spike`, `pit`, `grass_under_block` | 1,900 grass | Rocks, ravines and overhangs |
| `trunk_foot_in_water` | 4 | Swamp trees |

- **AT THE CHUNK BORDER**: the border's number must lie between those of the other 31 places in a chunk. Clearly over
  the highest means that something is cut at chunks.

The JSON of each area has the place of every find. For a question no rule asks, load the area with `views.py` in five
lines of Python. A find that comes back in every tour becomes a rule in `check.py` with a planted fault in its test.

## Pictures and their review

Look at the overview sheet of every list yourself first, to sort out failed spots. Then give the sheets to
**independent agents that see no numbers and no earlier finds**, one per seed and group (biome, feature, cave, border
and water). They get: the sheets, the lists, the paragraph on false alarms below, and the order to write per finding the
picture, what is wrong, how much a player notices it from 1 to 5, and how sure they are. They also say what they
looked at and found good; a review without that is worth little. The owner's looks are in
`playtest-screenshots` ("Review before the owner").

False alarms of the pictures, all seen in the tour for 2.0:

- The first picture under water after one above water has no water look; the first after a jump in time shows the old
  sky. Take such a picture twice in the list and drop the first.
- Black shapes, leaves without a tree or a gap far away stand at the edge of the loaded world. They are gone from close
  by. That the world ends there without fog is decided (DEC-109, DEC-661).
- An eye inside a cloud sees white, one inside leaves sees green, and one inside rock sees dark faces that float. Read the voxel at
  the eye before you look for a fault in the renderer.
- The land biomes that `locate` finds near a coast are photographed from the sea.
- Places of `canyon`, `shield`, `old_sea`, `folded`, `fault`, `volcanic`, `maar` and `river` are often
  kinds of rock below the ground: from above nothing shows their name.
- Cave pictures are lit evenly (`run.py` does that for lists named `cave…`), so they say nothing about light. Take one
  with a torch for that.

## Proof

A suspicion is not a find. Before it goes into the report:

1. **See it from close by and from two sides.** `lists.py places <seed> finds` takes lines of name, area and block
   and picks eyes that really see it (then `run.py shoot`). Call the list `cave_finds` for places under the ground,
   else they are black. Half of the suspicions of the tour for 2.0 ended here.
2. **Count it.** With a rule over the random areas, or at least "3 of 160 border places".
3. **Name the cause**, as file and line, or write that it is not proven. "Gone in the second run" is a result as well.
4. **Look whether it is decided.** Search `Docs/Decisions.html` and the documents for the word, and the
   list below. The owner is asked about nothing twice.

Looked odd, but decided or harmless: dark ores high in volcanoes (DEC-566); stone ores in granite, basalt, chalk and
calcite (see above); sandstone and stone fossils that nothing places (DEC-393); rare hot-spot islands (DEC-870); no fog
at the edge of the world (DEC-109, DEC-661); rivers that end where their valley rises over the sea (DEC-241); the look of
the vent fields (DEC-958). Matters of taste the owner knows from the tour for 2.0: badlands and desert end on a hard line
while grass fades, two blues of sea water meet on a line, boulders on the deep sea floor are flat and black, steep grass
hills show the earth sides of their steps.

## The report

One Markdown file in the notes folder, in the owner's language and in simple words, with a copy of the picture of every
find beside it (`Logs/tour` gets deleted). In this order:

1. **The result in one sentence**: does anything stop the release? Then what it rests on: areas, km2, pictures, seeds,
   commit, and that nothing was changed.
2. **Errors, most important first**, as a table: find, picture, place (seed and block, or eye with yaw and pitch), how
   often, how much a player notices it (1 to 5), likely cause with file and line, effort. Say which numbers are
   estimates, and what changes the world's hashes and so needs a timing.
3. **Matters of taste** in a table of their own. They are the owner's to judge, not faults.
4. **Checked by numbers**: every rule with its result, also the zeros.
5. **Looked odd, but decided or harmless**, with the DEC, and the suspicions that were taken back.
6. **Not covered well**: what no picture shows, what was only estimated.

The owner picks from it. Each picked find becomes its own task with its own PR. When a tour changes one of the tables
above (a new false alarm, a decided oddity), change it here.

The dump is 30 GB: delete the `*.vox` and `*.light` files when the report is accepted. What is left is small, and
`check.py` still prints its table. After the fixes dump again with `--dump Logs/tour-after` and compare the two tables.
