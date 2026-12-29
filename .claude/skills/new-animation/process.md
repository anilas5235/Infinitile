# From the idea to the pull request: anything that moves

Shared by `new-animation` (things that move in the shaders of the voxels) and `new-particles` (small things of their own).
Both skills say **how to build**; this file says how one gets from an idea to a look the owner accepts, how to film it and how
to measure it.

## 1. The order of work

1. **Diagnosis, no code in the engine.** Read how the thing gets on the screen today. Write one page: two or three ways to build
   it with their cost in memory, chunk build and frame, what can break, and which decisions are the owner's. Write estimates as
   estimates.
2. **Prototype** on a throwaway branch or in the scratchpad (section 3), cheap and ugly inside, only for the look.
3. **Films** of two or three variants at the places the player knows (section 4).
4. **An independent agent looks first**, then the owner (section 5). The owner picks. **Nothing is built before the pick**; only
   plain bugs are fixed directly.
5. **Build** it properly, on a new branch from `origin/master`. The prototype's code does not go in: it reads things by name,
   counts too often and has no tests.
6. **Films of the real build, then a look in the game by the owner.** Films are for the first pick; the last word is in the game. The films of the leaves were „subtil
   (das ist ok)"; in the game the owner left them so, but had the plants move up to 128 blocks out in place of 80 (DEC-1216). The real build moves differently from the prototype often
   enough. The look is accepted **before** the long test runs and any timing.
7. **Tests** (`unity-tests`), **cost** (section 6), **docs and PR** (section 7), then the owner's yes for the merge.

One pull request per feature: the plants and the leaves in the wind are two, crumbs and smoke are two. Things that can wait for
each other (a second kind of plant, a second effect) follow as their own.

## 2. What the owner wants of movement

Decided so far, with the owner's reasons. A new effect starts from here:

- **Calm.** Of three strengths the lowest or the middle one was picked each time, and leaves got the lowest (0.03 blocks,
  DEC-1213). Offer calm, medium and strong, and recommend calm.
- **The bigger the thing, the less it moves.** A movement that suits one block is far too much on a plant several blocks high. One
  rule by size for all, no numbers per asset (DEC-1210).
- **What is stiff stands still.** Hanging roots do not move („nein kein Wind Bewegung für hängende Wurzelten“, DEC-1212). Ask
  the owner "should it move at all?" when it could be wood, stone or a solid body: "the roots are stiff" was first read as a fault, and
  movement was built that had to go again.
- **It fits the block world:** neither too cube-like nor too realistic. Plain colours and coarse, hard edges; no blur, no soft
  fades (DEC-1200; DEC-1206). Of the first smoke, plain cubes were „zu Würfelig"
  and the soft one was out at once.
- **Of edits, only breaking by hand shows something.** Placing shows nothing (DEC-1203); fills and console edits show nothing
  (DEC-1204). Wind, smoke and weather belong to the world and are not meant.
- **Repeating must stay calm too.** What is good once is too much every 0.15 s: from the second block of a held button on, 14
  crumbs in place of 24 (DEC-1201). Always try the fast repeated case.
- **Movement that sticks to the screen is wrong.** Light shafts that turned with the view were taken out again, and so was a
  strong wobble under water (DEC-665). Tie movement to places in the world.
- **A switch** in Settings, Video, on as shipped: the wind has one (DEC-1211). Water, clouds, caustics and the smoke have none. Offer it for what moves
  everywhere all the time. Files of the switch: reference.md.

## 3. The prototype

- It answers one question: does the owner like the look? Names in place of data, constants in the shader, no edits, no tests.
- **Read the log for `Shader error` in the first minute.** A broken shader compiles in C#, the run goes on, and an hour of pictures is worthless.
- One start of Unity does pictures and tests together; waiting for a place takes longer than either. Film before the first look: stills hide
  every fault of movement.
- Build the variants side by side behind one shader global or one public field, so that one run films all of them.
- **Note what the prototype leaves out** and look at exactly that again in the real build: joints, borders between partitions,
  edits, light, water.
- **Tidy test scenes hide faults.** Go to a real place early: two chimneys leaning on each other broke a search that every built scene passed.
- A dark or odd spot in a film: find out **what the pixel is** before you explain it. Turn the effect off at the same place and
  the same moment. One spot in the wind films was explained wrongly three times from the code; it was plain water behind reeds
  that bent aside, there without any wind.

## 4. Filming

[film_scenes_template.cs](film_scenes_template.cs) records numbered frames in the running game, without a window, several scenes and
variants in one run; its head says how to start it. [film.py](film.py) makes films and test pictures out of the folders
(`python .claude/skills/new-animation/film.py --help`).

- **Fixed time per frame.** `Time.captureDeltaTime` makes every rendered frame one step of the film, however slow the PC is. A
  screen recording of a hidden or busy Editor stutters and proves nothing about the movement.
- **Frame rate and size.** Slow movement: 15 frames per second, 800 or 1280 px wide, 10 to 20 s, WebP with quality 70 to 80: 2 to
  9 MB. Fast movement (crumbs): 30 frames per second, 640 px wide, 3 to 5 s. Say in the text that the game runs smoother than 15
  frames per second, or the owner takes the film's stutter for the effect's.
- **Length:** one whole round of the slowest wave that matters, at least 10 s for wind.
- **GIF or WebP.** WebP keeps the colours and is smaller. A GIF has 256 colours for everything, which hurts dark places and
  gradients.
- **When a film starts again, it jumps**: wind, clouds and water never meet their first frame. Say so beside the film. Do not
  shorten the waves to make it loop.
- **Compare in one film:** `film.py film out.webp run1/off run1/on --names "vorher|neu"` puts variants side by side, frame by
  frame. The same gust in both only comes from the same moment of the clock; two variants filmed one after the other differ by
  their gust too.
- **The hour** is set per scene (`Hour`): what glows or is lit by the sky looks different at night.
- **Places.** A small built stage shows every kind and every height in one picture; two or three places of the real world show
  whether it is too much. Include: the usual eye height, very close, from far, from above, the darkest place, the place where the
  thing touches water, leaves, snow or a wall, and a partition border (every 32 blocks).
- **One free-standing block from very close.** Faults at the edges (the frame of a targeted block, slits) are mild where a block is enclosed;
  that is how one was missed.
- **After switching the effect, wait a frame** before the picture: the first one still shows the old state.
- **Under water wait about 6 s of real time** before the first frame: the eye's adaptation tints it otherwise.
- **Dark places** (deep sea, night, caves): film them as they are, never brightened without saying so, tell the owner to look at them large, and add one brighter
  picture for the shape.
- Unity starts as in `unity-cli`, with a slot from `editor-queue-timing`. Pictures of single moments: `playtest-screenshots`.

## 5. Judging a movement

Nobody sees flicker or a jump on a still. Three pictures replace watching, for you and for the agent who looks first:

| Picture | Shows |
|---|---|
| `film.py strip out.png <folder> --at X,Y,W` | one row of pixels, time running down. A smooth curve is a calm movement, a zigzag trembles, a step is a jump, a line that comes and goes is flicker or a slit |
| `film.py sheet out.png <folder>` | twelve moments; what moves too far, and what does not move at all |
| `film.py still <folder>` | how much changes per frame, and the largest joined area that does. A frame far above the others is a jump: look at it |

- Put the strip across the tip, across a joint, and across an edge where a moving thing meets a still one. Crop and enlarge
  joints (`--crop X,Y,W,H --width 800`; enlarging keeps hard pixels).
- The agent gets films as frames, the strips, the owner's earlier picks, and the question "name every slit, jump, flicker,
  repetition and everything that is too much". It finds faults well. It cannot judge how smooth 60 to 120 fps are, a moving
  camera, or the owner's taste (size, time on the ground and the pace of breaking came from the owner's try in the game): its verdict goes to the owner as one voice.
- The first frame of a recording stands out by itself (1 % of the pixels, with the wind off too): leave it out with `--from 1`.
- Look at the effect **switched off** in the same scene. Water, clouds and caustics move by themselves.
- **For the owner:** German, one short page as a **local** HTML file beside the films, nothing published („nein nix veröffentlichen, lokales html
  reicht"), off and on side by side, large on a click, one question per film with a recommendation, the choice as
  A, B, C. Say what they could take for a fault and is none. Offer a try in the game for anything the player does with their hands.

## 6. Cost

The goal is 120 fps at p95, a frame of 8.33 ms (`editor-queue-timing`). Estimate first: how many corners, points, instances or
pixels, and how much per frame on the main thread. **Every timing needs the owner's yes**, a slot whose line says `timing`, and
nobody at the PC.

| What costs | How to measure | Limits used so far |
|---|---|---|
| drawing, on the graphics card | render probe in a player: the same place off, on, on again, off again | wind: 0.10 ms fine, up to 0.25 ms the owner decides; smoke: 0.3 ms right beside it |
| work in the moment something happens (a break) | an explicit report test (`BreakCrumbsTests.CostOfABreak_Report`), nothing else running | 0.5 ms of the main thread at p95. Take the worst usual case, not the simplest: grass with a plant on it, not a lone stone. Two p95 values do not add up |
| searching or preparing while chunks load | a `VoxelProfilerMarkers` marker, read from a goal run with a trace | 0.2 ms per frame at p95, nothing once the world stands |
| the point build | `PointBuildBenchmark`, ABBA | 0.2 ms per chunk |
| the first time | time the first use apart from the rest | see `new-particles`, "The first time" |

- **Write the limit and the verdict rule before the run**, with the places and what makes a row void.
- **Rows for the probe:** a switch that takes the effect off without rebuilding anything (`VoxelWind.On`, `VoxelWorldRenderer.DrawClouds`),
  a field in `RenderProbe.Variant`, four rows `"<name> off"`, `"<name> on"`, `"<name> on, again"`, `"<name> off, again"` in
  `PoseVariants`, and set your switch back at the end of `Run`, as it is done for the clouds.
- **The run:** a player built with `-goalrunFrameTiming` (`GoalRunPlayerBuild`, its head has the command; without it there are no GPU times), then
  `-renderprobe -renderprobe-draw 12 -renderprobe-only "<name> o" -renderprobe-list <poses.json> -renderprobe-out <file>`. The list
  has the format of a shot list, without a `fov` per shot (refused). Then `python .claude/skills/new-animation/probe_cost.py <file> <name> --limit 0.10`.
- **The first place comes twice**, the first time as `warm-up`: the first rows of a player were 0.27 ms slower than their twins.
- **A dry run first**, on the hidden desktop with one second per row; none of its numbers count. Look at its pictures: is the
  effect in every one of them, or is the eye inside a rock?
- **One place without the effect** as a control. A cost there is the run's own error.
- Both rows run the same build, so they do not show what the new code costs while the effect is **off**. Say so in the PR.
- Expected below 0.2 ms: do not book a break for it, let it ride along with the next build (`editor-queue-timing`, "Is a measurement
  worth it").

## 7. What the pull request owes

- `Assets/Engine/Docs/MeshAndRenderPipeline.md`: a new version section, the overview at the top, and the table "Drawing order" when
  something new is drawn. DEC rows in `Docs/Decisions.html` (its top names the next free numbers and
  the blocks other sessions hold: ask the coordinator for yours), AD rows in `Docs/WorldGenV2/defaults-risks.html`, the item in
  `Docs/GameSpec.html`. Two branches at once both take the next version number: check it when you merge master.
- The text says what stands still on purpose, what is left (a joint that is off by a hundredth, a jump that was accepted), what was
  not measured and what the owner has seen, on which commit.
- Take the films' scenes, the prototype branch and `FilmScenes.cs` out before the review.
