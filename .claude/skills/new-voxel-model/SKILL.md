---
name: new-voxel-model
description: "Recipe for giving a voxel a real 3D form in Infinitile: a JSON box model (Standard/Models/*.json) in place of a full block or two crossed planes, as the crystal clusters, loose stones, mushrooms, corals, coral fans and rock columns have one. Covers when a model is the right tool, the format (boxes, turns, top, cut_at_wall, uv), the tools that write models and tiles (box_shapes.py, solid_shapes.py), texture bleeding, UV layout and padding with an offline check (check_model_uvs.py), leaning edges, open ends, stacked pieces, joints, flicker, light, quad counts and their measured cost, the review steps and the tests. Load it together with new-voxel whenever a session makes, redraws, reviews or fixes a voxel with a 3D shape, replaces a cross by a solid form, edits a file in Standard/Models, or sees wrong colours, slits, steps, dotted lines or flicker on a model. A shape that should move in place is `new-animation`; small things that fly are `new-particles`."
---

# New voxel model

How to give a voxel a real shape. This skill covers only what a **shape** adds. The process (own session and PR, the
owner picks every look), tile style, asset wiring, GUIDs, review sheets, the test wall and the Smoke set are in
`new-voxel`: load it too, and follow its section 0 first.

Next to this file:
- [reference.md](reference.md): where each fact lives in code and docs, the shape tools' building blocks, asset wiring,
  facings, how far colours bleed, how to read the check's output, where the evidence comes from.
- The format itself, key by key, and most shipped models: `Assets/Engine/Docs/MeshAndRenderPipeline.md`, "Version 1.15".
- `check_model_uvs.py`: offline check for bleeding, slits, flicker and UVs outside the tile. Under half a minute for
  all models.

Marks used below: **[code]** = read in the code, **[game]** = seen in the game, **[one]** = the experience of a single
session: a good first guess, not a rule.

## 1. Is a model the right tool?

| The thing is … | Use |
|---|---|
| a block of the ground or a wall | a full cube (`new-voxel`) |
| thin and flat by nature: grass, leaves, reeds, thin roots | a cross or a plane with a cut-out tile |
| a small solid body inside one block: stone, mushroom, crystal, sponge, stalagmite | **a model** |
| bigger than a block | a template of voxels (`new-template`), or a column of stacked pieces (section 6) |
| a plain part of a block: slab, stair, layer | the models that exist (`Half`, `Stairs`, `Layer`) |

A cross shows a solid body as a paper cut-out from above and from the side. That is why the owner had stones,
mushrooms, corals and columns redone as models. Ask early for things like these; do not start with a cross.

## 2. The format in one example

A model is a JSON list of boxes in **texels** (16 per block; x east, y up, z south; the voxel's front is +Z). A post
with a slimmer, glowing tip:

```json
{
  "comment": "A candle: a post and a flame.",
  "random_rotation": true,
  "elements": [
    { "from": [6, 0, 6], "to": [10, 7, 10],
      "faces": {
        "south": {"uv": [1, 1, 5, 8]}, "north": {"uv": [1, 1, 5, 8]},
        "west":  {"uv": [1, 1, 5, 8]}, "east":  {"uv": [1, 1, 5, 8]},
        "up":    {"uv": [1, 10, 5, 14]} } },
    { "from": [7.5, 6.5, 7.5], "to": [8.5, 9, 8.5],
      "faces": {
        "south": {"uv": [8, 1, 9, 3.5], "glow": 200, "light_emission": 14, "ao": false},
        "north": {"uv": [8, 1, 9, 3.5], "glow": 200, "light_emission": 14, "ao": false},
        "west":  {"uv": [8, 1, 9, 3.5], "glow": 200, "light_emission": 14, "ao": false},
        "east":  {"uv": [8, 1, 9, 3.5], "glow": 200, "light_emission": 14, "ao": false},
        "up":    {"uv": [8, 5, 9, 6], "glow": 200, "light_emission": 14, "ao": false} } }
  ]
}
```

- `uv` is `[u1, v1, u2, v2]` in texels from the tile's **bottom-left**: v = 0 is the lowest row of the picture, while your
  drawing code counts from the top. The same rectangle on all four sides shows unmirrored from outside. The tile is 128 px,
  so one texel is **8 px**.
- A missing face is not drawn. Leave out what nobody can see (the underside on the floor, the end inside another box).
- A face without `cullface` is always drawn. Only a face that lies on the block's border may have one.
- A flat box (`from` = `to` on one axis) is a plane. `rotation` turns a box, or takes a list of turns, applied in order.
  An angle stays under 90; write a bigger turn as two entries.
- `top` gives a box a smaller or shifted upper end, so its sides lean. Section 5 says why you want that.
- An unknown key is an error, so a typo never passes in silence.

**Do not type coordinates by hand** beyond a handful of boxes. A generator writes the JSON and also knows where each
face lies in the tile, so model and tile cannot drift apart:

| Tool (`Docs/Tools/`) | Good for |
|---|---|
| `box_shapes.py` | upright and leaning boxes (`Box`; `top='cap'` gives the top a square of its own), pointed crystals (`Point`; their tips are cut out of the tile, see section 5), stones with bevels (`Stone`) |
| `solid_shapes.py` | tapering bodies (caps, shelves), forked branches, fans, leaves, cups, rings with 4 or 6 sides. It packs the rectangles, paints past every face and fills the gaps. First choice for a new shape; the steps are in [reference.md](reference.md) |

Both write the files (`python Docs/Tools/box_shapes.py .`) and verify them (`… . --check`; the root comes first, without it
every file counts as different). `make_tiles.py` draws the tiles from the same layouts.

What they do not do for you:
- `box_shapes.tile()` paints exactly to the edge of each rectangle. Add the margin of section 4 yourself.
- The only preview is `box_shapes.render()`: one view from above, for the layouts of that file, turned by quarter turns.
  It shades the sides, the game does not (section 7). For `solid_shapes.py` or a model of your own, write a small painter
  in the scratchpad from the tools' own quads: `solid_shapes.quads(solids, scale_of(solids))` (without the scale the UVs are
  wrong), `box_shapes.quads` / `point_quads` / `stone_quads` per part. You need views along each axis and from above.
- `solid_shapes.py` checks open ends and joints only where you ask for it (section 6).

## 3. Shape and look

What the owner took and turned down, over all batches:

- **Look at the real thing first.** Straight, even, geometric shapes were rejected each time: straight tapers ("zu
  geometrisch", obelisks and pencils), upright clubs for corals ("sehen alle nicht wie Korallen aus"). What passed
  came from photos: stalagmites are bent and knobbly, corals leave one foot at a slant, fork, and turn pale at the
  tips. Use photos for ideas only, never trace.
- **Name the thing it must not look like**, then check for it. Shapes that failed: stacked boxes (crates, marshmallows,
  a pagoda), equal bulges at equal spacing (a table leg), wedges (wooden wedges), straight prisms out of one point
  (crystals, where corals were wanted), thick caps on tubes (matches), one straight tube with a smooth tip (lipstick).
- **Bevel and tip it.** A box becomes a stone with two bevelled bands and a lean of 5 to 8 degrees.
- **Uneven beats even.** One big part off the middle and unlike smaller ones round it. An evenly fanned layout is a
  flower or a plus when you look at it head on. Look along every axis and from above.
- **Few boxes, flat colours.** Two or three tones per face, light side and dark side painted in. For small boxes this
  replaces the advice of `new-voxel` to start from a recoloured Kenney tile: its grain mixes texel sizes on them and was rejected.
- **Offer 2 or 3 options with their quad counts.** Twice the owner took the cheaper one against the recommendation (pink coral: 56
  quads over 70; tan mushroom: 30 over 42).
- **One form per kind.** Colours of one family (three corals, their fans) each get a form of their own, and the wall form may
  differ from the standing one. A dead twin keeps the form and gets a grey tile.
- **Break up repeats** with `random_rotation` (a quarter turn per column, no cost per quad), except for shapes that grow
  out of a wall. Those take their second look from `topBottom`.
- **If it stays a cross:** seen along an axis, both planes fall on one line, one of them mirrored. A shape beside the
  middle shows up twice, a swaying strand reads as a chain. Keep the main shape on the tile's middle column (px 64)
  and its sway under half its width [one: hanging roots, game]. Lay the tile over its own mirror image before the owner picks: a
  sheet that shows one plane hides this.

## 4. UVs and texture bleeding

**What the shader does [code].** It keeps a lookup inside the *tile*, not inside your *rectangle*. At the tile's border
nothing bleeds. At the border of a rectangle in the middle of the tile, the neighbouring pixels do get in:

| Distance (128 px per block, 1080p) | What gets mixed in |
|---|---|
| close | at most half a screen pixel, **if** the edge lies on a pixel border. If it cuts through a tile pixel, that whole pixel belongs to nobody and shows as a band of its own |
| ~15 blocks (mip 1) | up to 3 px past the edge |
| ~30 blocks (mip 2) | up to 6 px |
| ~60 blocks (mip 3) | up to 12 px, so nearly the average of the area |

Clear pixels past the edge do not add a colour, they lower the alpha: below 0.5 the pixel is cut away and the ground shows
through as a hairline slit [game: crystal clusters].

**Rules**
1. **Paint past every edge** by at least 1 px, better 2 px (0.25 texel), in the face's own colour, wherever the edge
   meets another face. This one step fixed the slits of the crystals. `solid_shapes.py` does rules 1 to 3 by itself (0.3 texel
   past, gap 0.6, one clear square); `box_shapes.tile()` does none of them.
2. **Leave a gap** of 0.4 to 0.6 texel (3 to 5 px) between the rectangles of different colours. Rectangles that go on
   into each other on the model too (two bands of one stone) may touch.
3. **Fill the rest of the tile with a fitting colour** when the faces are full rectangles, not with nothing. Then the
   far mips mix stone with stone. Keep one small corner clear all the same: a foliage tile without clear pixels is
   imported in another format and breaks the texture array.
4. **Put edges on whole pixels** (multiples of 0.125 texel) where you can.
5. **Stay inside 0 … 16.** A UV outside is clamped and smears the border row. It also happens by itself: without `uv`, a face
   takes the tile at the box's own place, so a box that leaves the block leaves the tile.
6. **One texel density per voxel.** Aim at 1 (8 px per texel, like the blocks around it) and draw no fine detail on
   faces below about 0.5. Faces that are plain in one direction (a stem) may be squeezed; that is where the room comes
   from. Flat colours stand it: shipped fans and mushrooms go down to 0.2 and nobody saw mixed pixel sizes.
7. **Opposite sides share one rectangle.** Mirror neighbouring faces when each is half light, half dark, so that light
   meets light at the edge: four big tones round the body, not eight stripes.
8. **Keep the flat sprite as the icon.** A tile of packed faces is unreadable in the inventory. Leave `all` on the
   sprite and let the faces take a slot of their own (`"texture": "#body"`, `textureSlots` in the asset). Only when the
   tile is itself a front view of the voxel (sea pickle, tube worm) one tile does both.

**Check it** before you show anything, and again on the final tile:

```bash
# a candidate that no voxel uses yet
python .claude/skills/new-voxel-model/check_model_uvs.py . --model "$SCRATCH/pot.json" --tile "$SCRATCH/pot_A1.png"
# a wired model with the committed tiles
python .claude/skills/new-voxel-model/check_model_uvs.py . MyModel
```

It parses and bakes the model like the engine and compares every face's border with a tile that holds only that face. `ERROR`
lines must go. `slit` lines must go. `bleed` at mip 0 or 1 needs a look; at mip 3 alone it is seen from 60 blocks and
rarely matters. `on the pixel` means rule 1 was skipped: single screen pixels can drop out. It cannot see edges that the
tile cuts out inside a rectangle (section 5), nor a rectangle that shows the wrong part of the picture.

## 5. Leaning edges: geometry, not paint

A tile pixel is 1/8 texel, so a slanted edge cut out of the tile is a **staircase**, and two cut-outs that meet show a
dotted line or a dark hem, from 3 blocks and nearer [game: stones, mushrooms, corals, columns]. It looks like bleeding and is not.

- **Solid with leaning flat sides** (stone, cap, bevel, branch, column): use `top`. The four sides share their edges,
  nothing is cut out, the quad count is the same. The `uv` rectangle spans the side at its widest, and the face shows the part
  inside its leaning edges.
- `top` works only along the box's own y. Build a shape that grows out of a wall standing, then turn it by +90 about x (two turns
  of 45).
- A round outline on **one** flat face (the shelf of the bracket fungus) needs one box per band: 27 quads where the cut-out had 21.
- **Thin or ragged things**, and outlines that four corners cannot make, stay cut out of the tile.
- To judge an edge, look from 2 to 3 blocks at a diagonal one against a contrasting ground, and zoom into the picture.

## 6. Joints, stacked pieces, feet

- **Overlap parts, never let them end on each other.** A stem runs on into the cap, a twig starts inside its branch. In a
  tile that crosses a joint, let the drawing run a few pixels past it, and let that strip repeat **everything** the next
  part shows there: stems alone cut the feet of the next part's leaves off flat [game: reeds].
- **No open ends.** Give every arm an end face, also where twigs grow out of it, or one looks into the arm at the fork. It costs
  one quad per arm. Leave a face out only where another part covers all of it. In `solid_shapes.py`, pass a forked shape
  through `_rooted(solids)` and add your kind of branch to `STEMS`: it stops on an open **far** end. It does not stop when the
  start of a twig still pokes out of its branch, and the UV check sees neither, so look at every fork from all sides.
- **No two faces in one plane.** They flicker. Put a plane beside another at least 0.06 texel off [one: reeds, clean on
  stills to 60 blocks]. The check reports faces in one plane.
- **Feet under the floor.** A tipped body needs its foot 0.5 to 0.7 texel under the floor, or a gap shows on one side.
  Limit: 3.2 texels, the page bounds (shipped feet: up to 1.4), and only for a voxel that always stands: the bounds have no
  room upwards, so a voxel that can hang or be turned ends its foot at 0, or uses `cut_at_wall` [code].
- **Out of a wall:** start the leaning box so far behind the wall that **all four** corners of its foot have z < 0 after the turn
  (`_walled` does that), and set `cut_at_wall`. It ends the box exactly on the wall. A face with only one corner behind the wall
  is left out, with a warning.
- **Stay inside the block** (0 … 16) on x and z. The bounds that the culling trusts give 1/6 block more to the sides and
  nothing upwards, and the random offset of small plants uses up that room.
- **Stacked pieces** (base, middle, frustum, tip): each piece must end in the outline the next one starts with, size *and*
  place. `_check_joints` in `solid_shapes.py` and the test `RockColumns_PiecesMeetInOneOutline` check it for the families they
  list: add yours to both. Leave the end faces out, they are hidden inside every column. For cut-out pieces, compare the opaque pixels of one piece's lowest row with the next one's top row, for every
  pair that can meet. `random_rotation` is safe: the turn is picked per column, so all pieces turn alike. Which piece stands
  where is the job of the plant asset (`new-voxel`, "Hold").
- **A part that reaches into the block above** takes the clicks meant for that block: `pick_in_block` ends its target box at its
  own block's top. If it looks different in water, `Voxel.inLiquidModel` names a second model: it needs `inLiquid`,
  stays one block high (flora rules take the height from the dry model), and the in-liquid test in `PointBuildTests` allows
  only `ReedsTall` today, so extend it.
- **A picture two blocks high** on one tile: cut the quads at the block's border (see the next section). The lower half
  is `[0, 0, 16, 8]`, the upper one `[0, 8, 16, 16]`. No standard test sees them swapped: compare the cut planes
  with the uncut one, corner by corner, in a test.

## 7. Light on a model

All [code]; no preview tool shows any of it.

- An always-drawn face takes the light of the voxel's own cell, one value for the whole face. Exceptions:
  - A level face across the whole block (petals, layers) is lit like the face of a block.
  - A water plant whose next part stands dry above it takes the light up there and no caustics (`goes_on_above`). Two voxels count
    as one plant when both have the same random **offset** and the same `random_rotation`, on the same mesh layer. The quarter
    turn alone makes no plant.
- **Ambient occlusion fades over the height of the quad.** Beside the ground a quad is darkest at its foot and clear at
  its top. A quad two blocks high is still half dark at the joint, where the piece beside it has none: a step in brightness.
  Cut tall quads at the block's border and give the upper half `"ao": false` [game: reeds].
- **Which faces get it:** the lookups step along the face's normal, up and right, cut to whole numbers. A face tilted on
  every axis steps nowhere, so the baker switches its ambient occlusion off by itself. Upright, level and once-turned faces, and
  sides that lean only by `top`, still darken beside solid blocks. That mix on one body (icicle) shows only side by side and
  may stay. Parts that turn too dark where they touch the ground want `"ao": false`.
- **No face shade on the foliage layer**, where these bodies are: `VoxelFoliage.mat` has it at 1 on all sides. What is
  not painted light or dark looks flat. The layers of solid, cut-out and see-through blocks do have it (top light, sides
  darker), but on sky light only. A block that lights itself evenly loses its edges: give the sides different `light_emission`
  (`CubeGlowingShaded`: 15, 14, 13), and do not let the voxel's own light go above the lowest of them.
- Judge light levels only in the game, two levels side by side. Previews have no tone mapping and look brighter.

## 8. Quads and cost

Each face is one quad and one point in the buffers, drawn always unless it has a `cullface`. There is no fixed budget; the owner accepts a cost per case.

- **Building a chunk: the most quads in ONE voxel set the time**, hardly the number of voxels. One GPU thread builds all quads
  of a voxel in turn, so one branch coral costs about as much as a whole reef. To save time, take quads off the heaviest voxel;
  fewer plants do not help.
- **Drawing and memory: the sum counts.** Multiply the quads by the count in a mean and in the fullest chunk of the densest
  biome (`VoxelCountReportTests`, explicit; add your voxel to its `Counted` pattern) and write both into the PR.
- **A cube of 32 blocks holds at most 98,304 points** (one partition). A dense build of large models goes over it, about 1,640 corals
  (worked out, not seen), and then has holes.

| Quads per voxel | Shipped | Extra point build per chunk (median) |
|---|---|---|
| 1 to 5 | cross, flat plants, torch, one sea pickle | |
| 6 to 10 | rock column pieces | fullest chunk +0.06 to +0.14 ms, old build on both sides |
| 14 to 30 | mushrooms, loose stones, bracket fungus | fullest chunk of mushrooms +0.06 ms |
| 32 to 48 | crystal clusters, coral fans | fullest chunk of fans +0.14 ms |
| 60 to 65 | branch corals | one coral +0.23 ms, a mean reef chunk +0.25 ms |
| 80 | tube worm | |

How to read it (DEC-1118): solid shapes with today's point build against crosses with the slower one before DEC-1123, 8 builds sent
together. The loose stones were timed another way, one build at a time before DEC-1123: +0.3 to +0.4 ms (DEC-1097), so do not
compare them with the table. Frames with a still camera: no measurable difference in frame time, but at the close reef the p95 of
the GPU time rose from 4.0 to 5.3 ms. Flying was not measured.

- Many faces can go: undersides, ends **wholly** inside other parts, backs against a wall.
- A partition (32³) holds 98,304 points per render layer; quads beyond that are dropped [code]. Generated worlds are far below; a cube
  filled with a rich model by the `fill` command is not.
- **When to measure:** a voxel with more quads than any in its biome so far, a common voxel whose quads grow about
  tenfold (rule of thumb), or a new pass in the generator. Every timing run needs the owner's go and a timing window (`editor-queue-timing`). If you do not measure, say so in the PR.

## 9. Review steps

1. **Offline sheet**, for picking the form: the model on its **real biome ground**, all four quarter turns, one view of at least
   200 px per block, one small one as from afar, cave light. Joined pieces as whole columns of 1, 2, 3 and 5 blocks.
   A sheet cannot show joints, light, bleeding at a distance or steps in motion.
2. **Blind look:** show an agent the picture without the name and ask what it is. Then ask it for every jagged edge,
   slit, open end and dark step. Pass those on as defects, not as taste [one: loose stones, the owner stopped at exactly the
   edge that the agent had named]. It throws out bad drafts well, but does not predict the owner's taste.
3. **Check:** `check_model_uvs.py`, `--check` of the shape tool, `compare_tiles.py`.
4. **In the game** (`new-voxel`, test wall; `playtest-screenshots`): 2 to 3 blocks away and zoomed in, then 8, 20 and 60;
   from above; every facing; at a joint; on land and under water if it lives there. For water use
   `VoxelRegistry.InLiquidOf(id)`, the dry voxel leaves air holes. Move the camera slowly once: flicker does not show
   on stills.
5. **Agent look, then the owner's look**, before the tests. The set for the owner holds a close shot from about 2 blocks,
   with the edges and joints enlarged (nearest neighbour, × 2.5). Send the pictures as files.

## 10. Tests

`new-voxel` section 4 has the table and the Smoke set. Run Smoke after the **first** wired voxel, not after the last:
`dotnet build` and the tools' own checks do not see everything the registry rejects. Smoke holds the shape
fixtures named here; `select_tests.py` adds `ShippedChunkHashTests`. On top of it:

| Case | Run or extend |
|---|---|
| any new model | `VoxelModelTests`: a case with the quad count, every corner in the block (feet down to `PlantOffsetDownMax`), every face looking outwards, an end face per arm, the slot name. A closed body with `top`: every edge belongs to two quads, only the foot edges to one. Compare the `flags` of plain faces through `BakerFlags`, not with 0: the baker sets the no-AO bit |
| a voxel among the first 63 base voxels gets another model or tile | `PointBuildTests` partition 3 changes: check the point count by hand (voxels × extra quads), then re-record with a comment |
| a voxel in the list of `PointBuildTests.PathSample` (stones, clusters, tube worm, torch, reeds, …) gets another model | `BuildPoints_ModelsAmongBlocks_MatchRecordedPoints`: re-record both seeds with a comment. A new tile alone does not change it |
| a new foliage voxel | a row in `PlaceablePlantTests` (`new-voxel`, "Hold") |
| models out of a wall, leaning or turned | `FaceDirectionTests` (its check of the shipped quads is in Smoke). It checks only faces that still lie in an axis plane, against the page bounds; leaning ones need your own case |
| one voxel becomes several pieces that the world places | the proof that nothing else moved: read all pieces as the old voxel, take the new ids out, and every pin of `ShippedChunkHashTests` must give its old value; then re-record. It does not prove which piece stands where: test the order too [one: hanging roots] |
| only the look changes | `ShippedChunkHashTests` must **not** move: ids and placement are the same |
| `VoxelModel.cs`, a shader or the registry changes | what the script picks, and a proof that every other model bakes the same quads bit for bit |

A new test case is C# code, so the script then picks every engine test as well; only the re-recorded pins in `PointBuildTests`,
`VoxelVariantTests` and `ShippedChunkHashTests` stay with Smoke (`unity-tests`).

No test has caught a wrong look so far. All real defects were found by eye on close pictures.

## 11. Traps

| You see | Cause | Fix |
|---|---|---|
| steps or a dotted line on a slanted edge | the tile cuts the edge out | `top` (section 5) |
| the ground through a hairline between two faces | clear pixels right past the edge | paint 1 to 2 px past it |
| a thin band of another colour along an edge, close up | the edge cuts through a tile pixel, or the neighbour starts there | whole pixels, a gap |
| colours of another face far away | mipmaps | a wider gap, fill the tile |
| the border row smeared over a face | a UV outside 0 … 16, often an automatic one | set `uv` |
| one looks into a branch at a fork | no end face | an end face on every arm (section 6) |
| flicker | two faces in one plane | move one, or drop it |
| a brightness step at a joint | ambient occlusion over a tall quad | cut the quad, `ao: false` above |
| a gap under a tipped body | the foot stands on the floor | lower the foot |
| a chain or a zigzag in place of a strand on a cross | the two planes mirror each other | put the main shape on the axis, with little sway |
| a face is missing | zero area, covered by another plain box, clear pixels, or `cut_at_wall` left no four corners | run the check, read the log at load |
| the wrong half of a picture on a cut plane | `uv` counted from the top | v = 0 is the tile's bottom |
| `cullface … drawn always` in the log | the turned face no longer points that way | drop the `cullface` |
| the top part of a tall plant cannot be selected | the lower part's model reaches over it | `pick_in_block` |
| all faces look alike in the dark | even self-light | uneven `light_emission` |
| the voxel is missing or an old shape shows after an asset edit | the open Editor kept old data | force a domain reload (`unity-cli`) |
