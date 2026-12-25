---
name: new-template
description: "Recipe for making flora and world templates in Infinitile, from \"we need a template set for X\" to an owner-approved PR: multi-block plants and objects (trees, bushes, boulders, fallen logs, cacti, coral reefs, icebergs) as JSON voxel grids in Templates/<Kind>/ with a <Kind>.set.json. Covers when a template is the right tool, the file format, generated and hand-made candidates, the 8 orientations and the 17 × 17 × 40 limit, review sheets (template_sheet.py) and checks (template_checks.py), the reviewer sub-session loop, the owner's picks, wiring sets into biome flora rules with palette swaps, the tests, the in-game garden and biome tour, the ABBA cost and the PR rules. Load it whenever a session is asked to make, redraw, review, tune or wire a template or template set, or when a phase needs a multi-block plant or object that does not exist yet."
---

# New template

The path from "we need a template set for X" to an owner-approved PR, as the tree templates went (V6b S1b, PRs
#134 plan, #136 engine, #140 content, #141 odds, #142 cleanup) and the coral reefs are going (S3b, 2026-12-09).
Details (every JSON field, the biome rule YAML, the orientation suffixes, a PR body) are in
[reference.md](reference.md). One helper sits next to this file:
- `template_checks.py`: offline checks per template and per kind (limits, floating voxels, looks under the 8
  orientations, near-copies inside a kind).

Tool skills cover the rest; this skill doesn't repeat them:
- `new-voxel`: a voxel that a template needs and that does not exist yet.
- `unity-cli`: Editor commands and eval.
- `unity-tests`: test runs and tiers.
- `playtest-screenshots`: Play mode, the camera, `locate`/`goto`, captures, finding biome spots.
- `editor-queue-timing`: Editor slots, the owner's go and ABBA for timing.
- `pr-workflow`: commits, files never to commit, updating and reporting a PR.

The spec is `Docs/WorldGenV2/flora-tools.html` §11.5 (the plan, "T1 as built", "T2 as built", "S1c as built"), with
the decisions DEC-504…514 and DEC-525…529 in the register `Docs/Decisions.html` (their intros in
`Docs/WorldGenV2/defaults-risks.html` §18.19/§18.19b) and AD-105…109, AD-150…155 in §19 of that file.

## 0. Process rules (read first)

- **Own sub-session, own PR.** A template set is made in a session of its own (T2 for the trees, S1c for the odds,
  S3b for the reefs), on its own branch, one PR per slice. A phase session that needs a multi-block plant asks the
  coordinator for one. Sub-sessions run on Opus.
- **A reviewer sub-session before the owner looks.** The owner said "too many decisions" (2026-12-06, DEC-511):
  they see a reviewed short list, not raw candidates. Start a reviewer session (`start_session`, fresh, Opus,
  `use_worktree: false`) that judges the candidates against the world and design values and writes one
  `roundN/review.md` per round, GREEN or RED. The maker applies the feedback. At most 3 rounds (per kind in the
  in-game rounds); what is still open after that goes to the owner as options.
  - The reviewer works only in the notes folder: no Editor, no edits to the maker's worktree or branch.
  - Write the review brief as a `README.md` in the notes folder first: folders, names, engine facts, the world and
    design values, what a round returns. Copy `v6b-t2-templates/README.md` or `v6b-s3b-reefs/README.md` from the
    coordinator notes (`local_e1111095…`) and adapt it.
- **The owner picks.** Ask every decision as a choice, recommendation first (section 6). Never install an unpicked
  set into a shipped biome.
- **New voxels go through `new-voxel`**, in their own voxel session, and land (or are picked) first. No stand-ins.
- **DEC numbers come from the coordinator.** Ask before you write new DEC or AD rows; the V6b ranges were used up
  more than once.
- **The owner signs off every merge.** Open the PR, message the coordinator with the PR number, the head sha and
  what to look at, and stop. Never merge, never enable auto-merge. Update the branch by merging origin/master.
- **Editor time is shared.** Generate, edit, render sheets and run `template_checks.py` without an Editor. Take a
  slot (`editor-queue-timing`) only for the candidate menu, in-game rounds, tests and the bench, and batch them.
- **Code comments** may cite `DEC-n`, `AD-n` and `§n`, never requirement IDs, dates, phase names or project history; a § outside the WorldGen v2 spec
  names its spec ("Engine spec §16.16"); text the Editor shows carries no spec references (rule R8, Engine spec §2).

## 1. Template, voxel or rule?

| Use | When | Examples |
|---|---|---|
| **A template set** | a multi-block plant or object with a fixed shape, placed by a flora rule on one anchor column | trees, bushes, boulders, fallen logs, cacti (DEC-505: every multi-block plant), coral reef heads (S3b, DEC-623) |
| **A single-voxel flora rule** | one block (cross plant, flat cover, small rock) | grass, flowers, mushrooms, seagrass, coral plants, sea pickles |
| **A stack rule** (`MinStackHeight`/`MaxStackHeight`) | one voxel repeated straight up | kelp, reeds, the old cactus stacks |
| **A floor rule, disk or surface rule** | ground cover spread over many columns, no shape of its own | coral blocks as floor (AD-155 planned that; S3b replaced it by reef templates) |

- A template fits in **17 × 17 × 40** (± 8 from the anchor column, DEC-508, AD-107). Anything wider is not a
  template; ask the coordinator (it would grow `DensityLayout.Padding` again, which every chunk pays, DEC-509).
- A template is placed **on** the ground, with at most a few sunk layers. It never replaces terrain: the stamp
  writes a voxel only over one of a lower class (air < foliage < leaves < solid), and solid voxels also replace
  water, ice and snow covers. Carving, terrain shapes and hanging ice are not templates.
- The look of one block (a tile, a sprite) is `new-voxel`'s job. `Docs/Tools/flora_shapes.py` and
  `coral_shapes.py` draw single-voxel sprites (cross plants, coral plants); they play no part in templates.

## 2. The format

Files live in `Assets/Engine/Resources/VoxelDataPackages/Standard/Templates/<Kind>/`: one JSON per template
(`<Kind>_<Name>.json`) and one set (`<Kind>.set.json`), each with a hand-written `.meta` (section 7). Field by field
in [reference.md](reference.md). In short:
- **Template** (`"kind": "template"`, `formatVersion` 1): `size` [x, y, z], `anchor` [x, z] (the grid column over
  the anchor), `ground` (the grid layer of y 0, the first voxel above the anchor's top block; layers below are
  sunk), optional `band` [from, to] (trunk layers that repeat or drop), `trunk` (columns relative to the anchor
  that reach down over ponds), `palette` (full voxel names, `std:LogOak`, with an optional orientation suffix,
  `std:LogOak#x`), `layers` bottom first, rows along z, characters along x: `.` air, `0-9a-zA-Z` palette index.
- **Set** (`"kind": "set"`): weighted `templates`, `holeChance`/`bumpChance`/`hangChance` (outer-leaf noise, leaves
  only), `altLeaf` + `altLeafChance`, `band` [min, max] growth, `ground` `"near"` (contacts within 1 block) or
  `"level"`, `sink` [min, max], `sinkToLowestGround`, `spacing` 0…5.
- Names are unique per package: two files of one name hide each other (the library warns, a test fails).
- `PlantTemplate.ToJson()` / `PlantTemplateSet.ToJson()` write the canonical layout; hand-written files only need to
  parse. Commit them with LF in the index (`git ls-files --eol`).

## 3. Candidates

**Generated** (DEC-507): make many, so the review can choose.
- **Trees, bushes, boulders, logs, cacti:** the Editor menu **Infinitile/Flora/Generate Template Candidates**
  (`Assets/Engine/Editor/WorldGen/TemplateCandidates.cs`). It builds every variant of every `TreeSpecies` asset
  (`Standard/Trees/*.asset`) with `TreeShape` for at least 4 seeds (12 per kind at least), leaf noise off, bare
  branch ends trimmed, identical shapes skipped, and writes `<Species>_v<variant>c<n>.json` plus a
  `<Species>Candidates.set.json` to `Templates/_Candidates/<Species>/` (172 candidates of 18 kinds on 2026-12-05).
  Needs an Editor slot (`unity cmd eval` the static `TemplateCandidates.GenerateAll()`, or the menu).
  - **Move `_Candidates` out of `Assets/` right after** (into the notes folder `roundN/candidates/`) and never
    commit it: inside `Resources` the candidates load as package templates and clash with the picks' names.
- **A kind with no `TreeSpecies`** gets a generator script of its own in `Docs/Tools/` (Python, no Editor), seeded
  and deterministic, that writes the same JSON. S3b's `reef_candidates.py` grows reef heads from Minecraft's
  warm-ocean coral rules, keeps only shapes whose blocks all join the ground, dedups over the 8 orientations and
  takes twelve per family across the size range. *(Ships with the S3b PR, commit 5914af9; not on master on
  2026-12-09.)*
- Name generated candidates by their source (`<Kind>_v<variant>c<n>`, S3b used letters plus the seed, `t388`,
  `c252`), so a review can point at one.

**Hand-made** (the named templates: `Oak_FancyB`, `Oak_BroadA`, `Birch_TwinA`, `JungleTree_CanopyA`,
`Boulder_SlabA`, `FallenLog_MossyA` …, DEC-511):
- **Offline:** a small Python edit library over the JSON (T2's reviewer used `tlib.py` in the notes
  `v6b-t2-templates/round3/review-tools/`, with one script per kind: `broad.py`, `twin.py`, `willow.py` …). Draw
  straight branches only (elbows left end grain), end every branch in a leaf blob.
- **In game:** `template place <name> x y z [orientation]`, edit by hand, then `template save <name> x y z
  [orientation] [height 32] [depth 4]` (Editor only). Save undoes the orientation, keeps everything from the base
  layer up except air, water and snow layers, below it only what differs from the platform, makes base-layer logs the
  trunk, keeps an existing band, and writes `Templates/<prefix before _>/<name>.json`. `place` and `garden` can be undone; `save` cannot (it
  overwrites the file, so commit or copy the old one first).
- Name hand-made templates `<Kind>_<Word><Letter>` (`FlatA`, `SaguaroB`); a redrawn one gets the next letter.

## 4. Orientations and limits

- **8 orientations per placement** (DEC-506): the anchor's hash picks one; bit 2 mirrors x, bits 0–1 count quarter
  turns (+z → +x). The same template therefore appears in all 8 in the world. Design for it:
  - **A shape that looks the same turned or mirrored wastes the set.** `Oak_FancyA`, a regular four-branch spiral,
    showed "only 2 noticeable variants" and was replaced (owner, 2026-12-06). Break the symmetry of the commons.
    Round crowns, spruces, bushes and cacti are fine with 1 look; they get their variety from size.
  - **Oriented voxels turn with it:** logs `#x`/`#z` swap on odd turns; horizontal fronts (`#+x`, `#-z`, wall fans,
    vines) turn and mirror across x; `#+y`/`#-y` and the upper half (`u`) stay. A voxel with `facing: None` takes no
    suffix (the validator refuses it).
- **Limits** (`PlantTemplate`, `PlantTemplateValidator`):
  - no voxel more than **8** columns from the anchor column (`MaxExtent`); bump cells beyond 8 are dropped, not
    refused;
  - at most **40** layers high including the band's growth (`MaxHeight`); the plant top stays below the world top;
  - `spacing` **0…5**; chances **0…1**; weights not all 0; at most 62 palette entries;
  - anchor, ground layer, band and trunk columns inside the grid.
  - The flora padding (widest reach + largest spacing) must fit `DensityLayout.FloraRing` (16); with 8 + 5 it
    always does.
- **What varies per placement** (AD-106, AD-107): outer leaves (leaves with air on a side, but none that a plant
  hangs from) get holes, air beside or above a leaf a bump, air under a leaf a hang, leaves the alt leaf. Only
  voxels whose class is leaves are touched, so a reef or a boulder comes out exactly as drawn. The band repeats or
  drops trunk layers. Each roll hashes the anchor's world column, so every chunk builds the same plant.

## 5. Review

**Sheets:** `Docs/Tools/template_sheet.py <root> <json dir> <out dir> [--cols 6] [--block 12]`. One PNG per folder
(kind): every template drawn with its voxels' own tiles, iso from +x+z and −x−z plus a side view from +z, with name,
size, band and palette. The dark floor is the footprint. Run it from the worktree on the notes folder:
`python Docs/Tools/template_sheet.py . "$NOTES/round1/candidates/Oak" "$NOTES/round1/sheets"`.
- S3b adds `--bg` and `--ground` (water and sand colours), draws shaped voxels from their quads (cross plants,
  fans, wall fans, flat lichen) and marks the footprint on the ground layer. *(Ships with the S3b PR, branch
  `claude/worldgen-v2-v6b-s3b-reefs-bf2bca`; not on master on 2026-12-09.)* Old calls must still print the same
  sheets after a change to the tool.
- A shape read through a palette swap (a boulder set in grey, red, clay; a reef in pink, yellow, blue) gets a
  `Colours.png` with one template in each look: a shape must read in all of them.

**Checks:** `python .claude/skills/new-template/template_checks.py <dir>` on every round and every edit before it
goes back (`--edges` for shapes that join at edges, like Minecraft's coral trees). It prints per template the size,
extent, floating voxels, trunk faults (`DIAGONAL TRUNK`, `TRUNK`) and how many distinct looks the 8 orientations give, and per kind the pairs that read as
copies (side-silhouette distance under 0.2). The numbers are hints; the shipped Bush_MoundA and Bush_v1c1 read
0.17 and passed in game.

**The loop** (T2's four rounds, DEC-511; S3b's two):
1. **Offline rounds:** the maker writes `roundN/candidates/<Kind>/*.json`, the candidate sets and
   `roundN/sheets/<Kind>.png`; the reviewer writes `roundN/review.md` per kind: **picks** with a weight hint
   (common/rare) and why (size class, silhouette), **rejects** with the reason, **fixes** as concrete edits or an
   edited copy in `roundN/edited/<Kind>/`, **gaps** with what to aim for; overall GREEN or RED. The maker answers in
   `roundN/changes.md`.
2. **In-game rounds**, a kind at a time (T2 round 4, the owner asked for it): the maker lays the kind out with
   `template garden <Kind>_ x y z`, shoots 8 yaws × 3 heights per template plus an eye-level overview of the kind
   (`round4/<Kind>/iter<N>/`), and messages the reviewer "<Kind> iter<N> ready". The reviewer answers GREEN or RED
   with complete edited JSONs (every template the kind keeps, plus the set if a value changes). At most 3
   iterations per kind. Recipe in section 9.

**What the reviews judged** (the owner's points so far; check every new set against them):
- **Earth-like** (DEC-231, the terrain look reference): Minecraft's vanilla silhouettes as the base, Kenney block
  style, nothing physically impossible. For coral: "a reef that looks good and detailed in the world, not realism".
- **Straight trunks:** a stem is 1 × 1 or 2 × 2; two upright logs that touch only at a corner, a 1 × 2 or an L read
  as two thin trunks glued together (Birch_TwinA, Acacia_DoubleA, 2026-12-13). Forks branch off under or in the crown
  and join the trunk by faces. The checks and a test guard it.
- **Nothing floating:** no leaf without support, no log hanging in the air, every trunk reaches the ground; a block
  joined only at a corner reads as floating.
- **No bare log stubs and no end grain:** every lying log has wood or leaves at both ends, every upright log from
  two below the crown base up has something on top (fallen logs show their ends). A test guards it (section 8).
- **No two templates of a kind that read as copies**, and none that looks the same turned or mirrored.
- **Stems low enough** that a walker looks into the crown ("a bit high" → 1–2 bare layers cut on oaks and birches).
- **No bells or flat caps on conifer tips:** a plus or diamond under the top leaf, then 3 × 3, then a diamond.
- **Sizes and silhouettes differ**, not small leaf noise; the placement noise only touches single outer leaves.
- **Sets per shape, colours by swap** (AD-109): one boulder set for grey, red and clay, one fallen-log set for every
  wood, one bush set for the swamp bush, one reef set for three colours. The reviewer judges the shape across them.
- Rejected on the way (do not retry): DeadTree (dead forests), the symmetric spiral FancyA, dome-shaped acacias,
  a two-stem acacia on a lying log ("U" from two sides, DEC-514), stepped "ziggurat" boulders without a steep face.

## 6. The owner's picks

- The owner sees the reviewed short list per kind: the picks plus at most one or two "maybe" alternates, on sheets
  and, for the final look, in game (T2: "Do the feedback loop with in-game shots … type by type, and iterate").
- Write the questions to `owner-questions.md` in the notes folder and ask them in chat with the sheets
  (SendUserFile or an artifact). Each question is a choice, the recommendation first and marked:
  - **A (recommended): the reviewed list** as it stands, named per kind with the rare ones marked;
  - **B: with changes**, naming the maybes that could come in;
  - plus one question per real design fork, each with an A/B sheet (`Acacia_A_vs_B.jpg`, `ClawJoins.png`): the
    shape mix, the depth or ground gate, a weight.
- Record every answer as a DEC row in `Docs/Decisions.html` (numbers from the coordinator) and the rejected looks in
  the batch memory.
- The owner may override the recommendation (DEC-505 C, DEC-508 B). Build what they picked; if it has a cost,
  measure it and ask again (DEC-509).

## 7. Wiring

1. **Install the picks** into `Templates/<Kind>/`: the JSONs, `<Kind>.set.json`, and a `.meta` for each, written by
   hand with a new random 32-hex GUID (TextScriptImporter, [reference.md](reference.md)), so the biome references
   are right before Unity sees the files. Keep the review names. Delete what was dropped, metas too.
2. **Set values** (the shipped table is in reference.md): weights from the review (common 1.0, rare 0.35, the
   fancy oaks 0.7); leaf noise from AD-106's start values (hole 0.2, bump 0.1, hang 0.05) down to 0.1/0.05/0 for
   spruce, 0 for anything without leaves; `band` −1…1, −1…2 or 0…1 (Acacia, Willow) for trees whose template marks a
   band (all shipped ones mark layer 1, `[1, 1]`), 0…0 otherwise; `ground` `"level"` for lying shapes (FallenLog); `sink` [1, 1] for
   boulders; `spacing` 1…4 (≤ 5).
3. **Flora rules** in the biome assets `Standard/Bioms/<Biome>.asset` (the folder is spelled "Bioms"): set
   `TemplateSet` to the set file (`{fileID: 4900000, guid: <set meta guid>, type: 3}`) and `TemplateSwaps` From/To
   voxel references for colour or wood looks. Then `Probability` (per column, cumulative per biome), the density
   noise and influence, and the ground flags: `StopsAtTreeLine` + `RequiresSoil` for trees, bushes and fallen logs
   (a test checks it), `MinHeightAboveWater` and `RequiresWaterGround` for plants under water.
   - **A rule still needs exactly one species field** (`FloraRule.IsValid`): all 37 shipped template rules keep
     their v1 `SpeciesTree` (v1 still grows it until V7, AD-153). With a set wired, the density builder marks the
     rule multi-block (anchor spacing) whatever the species and ignores the species shape; `SpeciesStructure` also
     gives the rule "any solid ground". A density tree or structure rule without a usable set places nothing
     (DEC-512).
   - **A new kind with no v1 species:** S3b plans `SpeciesStructure` + `TemplateSet` for the reef rules, to be
     confirmed in the S3b PR. Follow what that PR ships.
   - One set, several rules: FallenLog oak and birch and BoulderRed red and clay are two rules each with the odds
     halved; autumn oaks, golden birches and larches are leaf swaps of the Oak, Birch and Spruce sets (S1c).
   - Edit the YAML by hand or through the Inspector. If an Editor save re-serialises other rules, keep only your
     change.
4. **Under water:** on master the stamp writes a solid voxel over water; leaves and plants are not written into
   water. The palette always names the **dry** voxel (`std:CoralBranchPink`, `std:CoralWallFanPink#+x`); there is
   no format change and no set field for water. S3b maps a voxel to its in-water form (registry `InLiquidOf`) when
   the cell is water: in the console commands now, in the generator's stamp with the reef wiring. `.` cells are
   never written, so the water stays. Leave a head out if its top would reach the surface (at least one water block
   above, as for kelp). *(S3b branch, not on master on 2026-12-09.)*
5. **Odds** come last, from an in-game tour of interior biome spots (S1c, DEC-525), not from sheets.
6. **Spec:** add a "<slice> as built" entry to §11.5 in `Docs/WorldGenV2/flora-tools.html` (sets, counts, weights,
   swaps, review, tests, cost), put the result once in the phase's §16 row (`Docs/WorldGenV2/plan.html`), and add the
   DEC rows to `Docs/Decisions.html` in number order (the "Adding a decision" item there shows the row), or hand the
   text to the coordinator if your brief does not let you edit the HTML.

## 8. Tests

Run them with `unity-tests`, on the merged head (origin/master merged in). T2 and S1c ran the **PR tier** (plain
EditMode + PlayMode) because they touch biome and settings assets. There is no owner rule for a PR that only adds
template JSON; run the PR tier unless the owner or coordinator says otherwise.

| Test | Guards | Breaks when |
|---|---|---|
| `PlantTemplateTests.PackageTemplateSets_Validate` | every set file loads and passes the validator | a limit, an unknown voxel, a bad suffix, a missing template file |
| `PlantTemplateTests.PackageTemplateNames_AreUnique` | one file per name per package | a copy left in `_Candidates`, two kinds using one name |
| `PlantTemplateTests.PackageTemplates_LogEndsDoNotFaceAir` | end grain in every template with leaves | a lying log end or a high upright log top faces air |
| `PlantTemplateTests.PackageTemplates_TrunksAreStraight` | no corner-only upright logs under the crown, a 1 × 1 or 2 × 2 trunk | a twin stem joined at a corner, a 1 × 2 or L trunk |
| `DensityTemplateFloraTests` (runs twice: shipped sets, and a test set on every tree and structure rule) | ring decisions equal the owning chunk's, only flora and template voxels written, determinism | a stamp change, a set that differs per chunk |
| `DataImporterTests.ShippedWorldGenSettings_FloraTablesResolveThroughTheRegistry` | ≥ 11 sets, reach + spacing = padding ≤ ring, every palette id resolves | an unknown voxel in a wired set, fewer sets |
| `DataImporterTests.ShippedWorldGenSettings_TreesStopAtTheTreeLineAndNeedSoil` | tree rules carry both flags; **counts tree rules (25)** | you add or split a tree rule: update the count and its comment |
| `DataImporterTests.ShippedWorldGenSettings_TaigaTreesAreSpruces`, `…_FallenLogsAreOfTheBiomesTrees` | the species per biome | a new species in the Taiga, a log of a wood the biome lacks |
| `TreeShapeTests.DensityConfig_TreeAndStructureRulesWithoutASet_PlaceNothing` | DEC-512 | a change to the rule builder |

- T2 failed once on the tree-rule count (18 → 20 after the FallenLog split), S1c once on the Taiga species (the
  larch counted Spruce twice). Both were test constants; fix them in the same PR and say so.
- New guards belong in the PR that needs them (T2 added the unique-name and log-end tests). A new kind with its own
  defect class gets its own test (S3b's phase-2 notes ask for "no floating kelp" over reefs).
- **Flora report** (explicit, `Report` category): `DensityFloraReportTests.FloraByBiome_Report` prints counts per
  biome and a flora voxel hash over 289 chunks of the shipped world (seed 1337). Use it to prove a refactor
  bit-identical (#142: `0x6A45519C812CB9B0` on both sides; T1: `0xD467B3F11102641F` with no set wired) and to see
  what a new set changes. The hash changes with any wired set or odds change; quote both values in the PR.

## 9. In-game checks

Take an Editor slot and enter Play mode. Shoot with the shot runner (`playtest-screenshots`): it goes to
Spectator, freezes the clock and hides the HUD itself, waits for the world at each spot, and writes the PNGs, a
`manifest.json` and (with `Docs/Tools/shot_sheet.py`) the sheets. Gardens stay as they are; the shooting part is a
shot list with one spot per template and an `orbit` round it (8 yaws × the pitches you want, `distance` from the
template's size), which replaces `evalgen.py`. `shoot_kind.sh` and `poses.py` in older notes compute those
targets and distances: have them write the list instead of the evals.
- **Garden:** `template garden <Kind>_ 60 175 <z>` lays every template of the prefix along +x, 20 blocks apart,
  each on a cleared 17 × 17 platform of the voxel under x y z (set one first: `setvoxel 60 174 <z> std:Grass`).
  It shows orientation 0 without placement noise. A row per kind; T2 floated it at y 175 over a Forest.
  - **Under water:** `template garden <prefix> x y z water` lays out an underwater garden, and `template place`
    writes water plants in their in-water form and leaves them out of dry cells. *(S3b PR, commit d4acf4a; not on
    master on 2026-12-09.)*
- **Candidates without installing:** put the JSON into `PlantTemplateLibrary.Extra` (name → JSON, wins over the
  package files) by eval, call `PlantTemplateLibrary.Clear()`, then `template garden`. T2's `shoot_kind.sh` in the
  notes `v6b-t2-templates/round4/` does that, waits for the garden, and shoots 8 yaws × 3 heights (low on the
  platform edge, 12°, 45°) into a RenderTexture, 24 shots per eval (`poses.py`, `evalgen.py`, `sheets.py`,
  `kind_overview.py`). Copy them to your scratchpad and fix the paths.
  - The console's garden edits run only while the HUD object is active; switch it on for the garden, off for the
    shots.
- **Biome tour** for the odds and the final look (S1c): `locate`/`goto` spots lie on biome borders, where the flora
  blends with the neighbour. Find interior spots by sampling the biome map
  (`VoxelWorld.Instance.TrySampleColumn` on a grid, `playtest-screenshots`) and shoot 12 views per spot (eye
  height, 16 up, 46 up; four yaws) as a shot list: one spot each, single shots or an orbit. Notes: `v6b-s1c-tuning/README.md` lists the spots of the shipped seed.
- Write shots straight to the notes folder; `Temp/` is wiped when the Editor closes. The owner looks in Play mode
  before the PR is ready.

## 10. Cost

- A set changes what the flora pass stamps, so the PR owes an **ABBA** of `DensityChunkJob_Run_Game_MsPerChunk`
  (All, Burst on, Editor focused before and after every run) against master, **on the owner's go each time**
  (`editor-queue-timing`). Report All p50 and p95 as the mean over the classes, per class, and how far the two
  master runs lay apart.
- References: T1's engine (padding 28 → 32) cost +5.9 % p50, accepted as DEC-509. T2's 53 templates and S1c's odds
  read within noise (+1.0 %, −0.1 %, master runs 3 % apart; DEC-529). #142 −3.1 %. A cost the noise does not hide
  needs its own DEC and the owner's acceptance.
- Restart the Editor at each swap when the two sides differ in Burst job code or struct layout; Burst may run the
  old code otherwise.
- Big crowns add leaf faces: §11.5 planned a report of the light and mesh jobs on the forest class for T2; #140's
  body does not show one. Offer it for a set with much larger crowns than the shipped ones.

## 11. Gotchas

- **`_Candidates` in `Resources`** loads as package templates and clashes with the picks (names hide each other).
  Move it out after generating.
- **`int(c)` on palette indices.** Indices above 9 are `a…z`, `A…Z`. Scripts must use the digit string
  (`'0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ'.index(c)`); T2's first `sym.py` used `int()`.
- **Grid axes:** `layers[y][z][x]`, y bottom first; `anchor` is [x, z]; the grid layer `ground` is world y 0
  (every shipped template has `ground` 0; S3b's sunk mushrooms use 1). Check a new hand-made shape on the sheet
  before the reviewer sees it.
- **Hand-written metas** need a new GUID each; a copied meta makes two assets share one GUID and the biome
  reference points at either.
- **Library cache:** `PlantTemplateLibrary` caches files; the `PlantTemplatePostprocessor` clears it on import. After
  writing files from outside the Editor, Refresh before you test.
- **Bash, not PowerShell, for `unity cmd eval`**, short evals (5 s); never file-based evals (`unity-cli`).
- **Line endings:** new `.json` and `.meta` must be `i/lf` in `git ls-files --eol`.

## 12. Finish

1. Commit the templates, sets, metas, the biome assets (only your rules), the tests you changed or added, and the
   spec, on your branch. Leave out churn (`pr-workflow`), the candidates and every shot.
2. Open the PR (template in [reference.md](reference.md)): the sets with counts and weights, the review rounds and
   where the sheets and shots are, the owner's picks (DEC rows), the swaps and odds, the tests (total / passed /
   failed / skipped, head), the flora report, the ABBA rows, and what is not verified.
3. Message the coordinator "ready for owner review" with the PR number, the head sha, and what the owner should look
   at (sheets, in-game shots, a spot to `tp` to).
4. Save the set's picks and the owner's taste notes as a memory (`<slice>-templates-<date>.md`) and link it to
   `terrain-look-reference`.
