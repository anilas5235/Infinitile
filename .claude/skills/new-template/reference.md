# new-template reference

Details for [SKILL.md](SKILL.md). Paths are relative to the repo root. The code is
`Assets/Engine/Scripts/WorldGen/Flora/PlantTemplate.cs` (format), `PlantTemplateLibrary.cs` (loading, validator,
palette, Burst builder), `TemplateShape.cs` (picks, orientations, stamp), `Density/FloraPass.cs` (fit, sink, carve
test, writes), `Flora/FloraConfigBuilder.cs` (rules → config) and `Commands/TemplateCommand.cs` (console).

## Template file (`<Kind>_<Name>.json`)

| Field | Type | Notes |
|---|---|---|
| `formatVersion` | 1 | anything else is refused |
| `kind` | `"template"` | |
| `name` | string | the file name without `.json`; unique per package |
| `size` | [x, y, z] | each ≥ 1 |
| `anchor` | [x, z] | the grid column over the anchor column; must lie in the grid |
| `ground` | int, default 0 | the grid layer at world y 0 (the first voxel above the anchor's top block); lower layers are sunk. Every shipped template: 0 |
| `band` | [from, to], optional | trunk layers, in y above the ground layer, inclusive, that repeat upwards (growth) or drop from the top (shrink). Shipped trees: `[1, 1]` |
| `trunk` | [[x, z], …] | columns relative to the anchor whose ground-layer solid voxel reaches down up to 3 voxels over air or water. Most lying logs: `[]` (`FallenLog_MossyA` has one) |
| `palette` | ["std:Name", "std:Name#suffix", …] | full voxel names (package prefix `std`), at most 62; an unknown name is an error |
| `layers` | `layers[y][z]` = string of `size.x` chars | y bottom first; `.` air, `0-9a-zA-Z` = palette index 0…61 |

Contact columns are the columns with a voxel in the ground layer (the anchor column if none). `"near"` sets need
their uncut ground within 1 block of the anchor's top, `"level"` sets exactly level; otherwise the plant is left out
and the anchor stays taken. The plant is also left out when the raw carve took the ground under a contact column.

## Set file (`<Kind>.set.json`)

| Field | Default | Notes |
|---|---|---|
| `formatVersion`, `kind` `"set"`, `name` | | `name` = file name without `.set.json` |
| `templates` | | `[{"file": "<template name>", "weight": 1.0}]`; templates resolve in the set's package first; weights ≥ 0, not all 0 |
| `holeChance`, `bumpChance`, `hangChance` | 0.2, 0.1, 0.05 | leaves only: hole = an outer leaf left out (never one with a plant or a log under it, or one a part of the crown hangs on), bump = a leaf added beside/above a leaf, hang = under one |
| `altLeaf`, `altLeafChance` | `""`, 0 | a full voxel name per leaf voxel with that chance |
| `band` | [0, 0] | layers the trunk band may drop (negative) or add; the band keeps at least one layer |
| `ground` | `"near"` | or `"level"` |
| `sink` | [0, 0] | rolled per anchor; the plant sits that many layers lower |
| `sinkToLowestGround` | false | a sunk plant on a slope sinks to the lowest contact ground |
| `spacing` | 3 | 0…5; no other multi-block anchor within this radius |

Shipped sets (2026-12-09):

| Set | n | weights | hole / bump / hang | band | ground | sink | spacing |
|---|---|---|---|---|---|---|---|
| Oak | 6 | 1, 0.7, 0.35 | 0.2 / 0.1 / 0.05 | −1…1 | near | 0 | 3 |
| Birch | 5 | 1 | 0.15 / 0.08 / 0.03 | −1…1 | near | 0 | 2 |
| Spruce | 5 | 1, 0.35 | 0.1 / 0.05 / 0 | −1…2 | near | 0 | 2 |
| JungleTree | 5 | 1, 0.35 | 0.2 / 0.12 / 0.08 | −1…2 | near | 0 | 3 |
| Acacia | 5 | 1, 0.35 | 0.12 / 0.06 / 0 | 0…1 | near | 0 | 4 |
| Willow | 4 | 1 | 0.15 / 0.1 / 0.08 | 0…1 | near | 0 | 4 |
| Bush | 4 | 1, 0.35 | 0.2 / 0.1 / 0 | 0 | near | 0 | 1 |
| Cactus | 5 | 1, 0.35 | 0 | 0 | near | 0 | 2 |
| Boulder, BoulderMossy | 5 each | 1, 0.35 | 0 | 0 | near | 1 | 2 |
| FallenLog | 4 | 1, 0.35 | 0 | 0 | level | 0 | 3 |

## Orientation suffixes (`VoxelOrientation.Suffix`, `PlantTemplatePalette`)

| Voxel `facing` | Suffixes | Turned with the template |
|---|---|---|
| None | none (a suffix is an error) | stays |
| Axis (logs) | `""`/`y`, `x`, `z` | x and z swap on odd quarter turns |
| Horizontal (wall fans, vines …) | `""`/`+z`, `+x`, `-z`, `-x` | turns with the template, mirrors across x |
| Full | the four above plus `+y`, `-y` | as Horizontal; `+y`/`-y` stay |
| any but None | append `u` for the upper (upside-down) half | the half stays |

Orientation `o` 0…7: bit 2 mirrors x first, bits 0–1 count quarter turns `(x, z) → (z, −x)`.
`template place … <o>` shows one; `PlantTemplatePalette.Inverse(o)` undoes it (used by `template save`).

## Voxel classes in the stamp

`FloraVoxelClass.Of(meshLayer, collision)`: Air 0, Foliage 1 (cross plants), Leaves 2 (transparent with
collision), Solid 3 (everything else). A template voxel is written only over a voxel of a lower class; a solid one
also over water, ice and snow covers. Terrain is solid, so a template never replaces terrain, and sunk layers fill
only air or water. Only class Leaves gets the hole, bump, hang and alt-leaf noise.

## `.meta` for template and set files

Write it by hand with a new GUID (`python -c "import uuid; print(uuid.uuid4().hex)"`), LF line endings:

```yaml
fileFormatVersion: 2
guid: <new 32-hex guid>
TextScriptImporter:
  externalObjects: {}
  userData: 
  assetBundleName: 
  assetBundleVariant: 
```

A new kind folder also needs a folder meta (`<Kind>.meta` next to the folder: `folderAsset: yes`,
`DefaultImporter`), as `Templates/Oak.meta`.

## Flora rule in a biome asset (`Standard/Bioms/<Biome>.asset`)

```yaml
  - SpeciesVoxel: {fileID: 0}
    SpeciesStructure: {fileID: 0}
    SpeciesTree: {fileID: 11400000, guid: <TreeSpecies asset guid>, type: 2}   # v1 still grows this
    TemplateSet: {fileID: 4900000, guid: <Kind.set.json.meta guid>, type: 3}
    TemplateSwaps:
    - From: {fileID: 11400000, guid: <voxel asset guid, e.g. Leaves>, type: 2}
      To: {fileID: 11400000, guid: <voxel asset guid, e.g. LeavesAutumn>, type: 2}
    Probability: 0.0008
    …                                      # the rule's other fields as in its neighbours
```

- Exactly one species field must be set (`FloraRule.IsValid`), or the rule is skipped with a warning.
  Every shipped template rule uses `SpeciesTree`; S3b plans `SpeciesStructure` for the reef rules (any solid
  ground). With a set wired the rule is multi-block whatever the species.
- A swap's target must take every orientation suffix the swapped voxel has in the set (validated).
- Rule fields that matter for templates: `Probability`, `DensityNoise`, `DensityInfluence`, `StopsAtTreeLine`,
  `RequiresSoil`, `RequiresBeachGround`, `MinHeightAboveWater` (negative = may stand in that much water),
  `RequiresWaterGround`, `RequiresSurfaceFromSameBiome`. The tooltips in `FloraRules.cs` explain each.
- The config builder logs a missing set as a warning and a set that fails to load or validate as an error, and the
  rule then places nothing in the density generator (DEC-512). Grep `Editor.log` for the biome name after wiring.

## Console (in Play mode, `T` or `/`)

| Command | Does |
|---|---|
| `template place <name> x y z [o]` | the plain template (no noise, band 0), base voxel at x y z |
| `template garden <prefix> x y z` | every template of the prefix along +x, 20 apart, each on a cleared 17 × 17 platform of the voxel under x y z |
| `template save <name> x y z [o] [height 32] [depth 4]` | Editor only: the box ± 8 around the anchor back to a file, orientation undone, band kept |

`place` and `garden` can be undone; `save` cannot. `help template` lists the forms. The S3b PR adds an optional `water` word to `garden`
(an underwater garden) and the in-water form for water plants in `place` (not on master on 2026-12-09).

## PR body template

```markdown
<Slice>: <what the sets are> (DEC-…, spec v…).

## What is built
- **Sets** (`Templates/<Kind>/`): <Kind> n (names, weights) … ; swaps per rule; where they are wired (biomes, odds).
- **Review:** n rounds with the reviewer sub-session (offline / in game), GREEN at round n; replaced on the way: … .
- **Tests:** new guards …; changed constants (and why).

## Tests (what `select_tests.py` picked, Burst on)
- EditMode at <sha>: total / passed / failed / skipped, duration.
- PlayMode at <sha>: … .
- Flora report: hash before → after, counts per biome (notes path).

## Cost
ABBA <order>, `DensityChunkJob_Run_Game_MsPerChunk`, focused, Burst on: All p50/p95 master → branch, per class,
master runs x % apart (or: owed, waits for the owner's go).

## Not verified
- …

## Decisions
- DEC-…: question, pick, by whom.

## For the owner
- Sheets and shots: coordinator notes `<folder>/…`; a spot to `tp` to; questions as options, recommendation first.

🤖 Generated with [Claude Code](https://claude.com/claude-code)
```
