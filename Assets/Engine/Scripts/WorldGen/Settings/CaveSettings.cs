using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Caves;
using UnityEngine;
using Voxel = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     Caves, lava, ores and the bedrock floor: 3D passes that run after the terrain fill and carve or replace the
    ///     stone below the surface. The surface itself (height, biome, top blocks, flora pick) does not change. The same
    ///     values apply everywhere; there is no per-biome factor.
    /// </summary>
    [Serializable]
    public class CaveSettings{
        [Tooltip("Run the cave, lava, ore and bedrock passes.")]
        public bool Enabled = true;

        [Header("Cover")]
        [Tooltip("Caverns and lava pockets carve nothing closer than this many blocks below the surface, and worms start "
                 + "below it; a worm may still wander up and break the surface.")]
        [Min(0)]
        public int Cover = 8;

        [Header("Caverns")]
        [Tooltip("Horizontal wavelength of the cavern noise in blocks.")]
        public float CavernWavelength = 96f;

        [Tooltip("Vertical wavelength of the cavern noise in blocks.")]
        public float CavernVerticalWavelength = 48f;

        [Tooltip("Cavern noise value (−1…1) above which a hall is carved, in the middle of the band.")]
        [Range(-1f, 1f)]
        public float CavernThreshold = .45f;

        [Tooltip("How far the threshold rises towards the top of the band, so halls close off under it.")]
        [Min(0f)]
        public float CavernEdgeRise = .6f;

        [Tooltip("How far the threshold rises towards the bottom of the band; negative values lower it, so the halls "
                 + "open widest on the floor.")]
        public float CavernFloorRise = -.15f;

        [Tooltip("Lowest y a hall may carve; the bedrock floor stays.")]
        public int CavernBandMin = 4;

        [Tooltip("Highest y a hall may carve.")]
        public int CavernBandMax = 90;

        [Tooltip("Wavelength of the 2D cavern mask in blocks.")]
        public float CavernMaskWavelength = 384f;

        [Tooltip("Cavern mask value (−1…1) above which halls may form; tune it towards about 15 % of the area.")]
        [Range(-1f, 1f)]
        public float CavernMaskThreshold = .35f;

        [Tooltip("Horizontal wavelength of the pillar noise in blocks.")]
        public float PillarWavelength = 12f;

        [Tooltip("Vertical wavelength of the pillar noise in blocks; much longer than the horizontal one, so pillars stand upright.")]
        public float PillarVerticalWavelength = 96f;

        [Tooltip("Pillar noise value (−1…1) above which stone stays standing inside a hall.")]
        [Range(-1f, 1f)]
        public float PillarThreshold = .55f;

        [Tooltip("Horizontal wavelength in blocks of the detail octave added to the cavern noise (bays, alcoves, bumpy "
                 + "walls and ceilings); its vertical wavelength follows the cavern ratio.")]
        public float CavernDetailWavelength = 28f;

        [Tooltip("Amplitude of the detail octave against the cavern noise range of −1…1; 0 turns it off.")]
        [Min(0f)]
        public float CavernDetailAmplitude = .3f;

        [Tooltip("Fold the detail octave at its zero crossings (ridged noise), so the walls get fins and crevices "
                 + "instead of smooth bumps.")]
        public bool CavernDetailRidged = true;

        [Tooltip("Wavelength in blocks of the warp that bends the cavern noise; its vertical wavelength follows the "
                 + "cavern ratio.")]
        public float CavernWarpWavelength = 64f;

        [Tooltip("How far in blocks the warp shifts the cavern noise along x and z (twisted, asymmetric halls with "
                 + "overhangs); 0 turns it off.")]
        [Min(0f)]
        public float CavernWarpAmplitude = 20f;

        [Header("Worms")]
        [Tooltip("Edge of a worm start cell in blocks.")]
        [Min(1)]
        public int WormCellSize = 64;

        [Tooltip("Mean number of worms per start cell (0…2): every cell holds the whole part, and one more with the "
                 + "fraction as its chance, so from 1 up no cell is empty.")]
        [Range(0f, 2f)]
        public float WormsPerCell = 1.2f;

        [Tooltip("Lowest start y of a worm away from an entrance.")]
        public int WormStartMinY = 20;

        [Tooltip("Steps of a worm, 1 block each.")]
        public IntRange WormLength = new(96, 224);

        [Tooltip("Smallest radius of a worm in blocks.")]
        [Min(.5f)]
        public float WormMinRadius = 1.5f;

        [Tooltip("Largest radius of a worm in blocks.")]
        [Min(.5f)]
        public float WormMaxRadius = 4f;

        [Tooltip("Steps over which the radius changes from one value to the next.")]
        [Min(1)]
        public int WormRadiusPeriod = 24;

        [Tooltip("Largest horizontal distance in blocks a worm and its branch walk from the worm's start.")]
        [Min(1)]
        public int WormReach = 128;

        [Tooltip("Largest pitch of a worm in degrees, up or down.")]
        [Range(0f, 89f)]
        public float WormMaxPitch = 35f;

        [Tooltip("Random turn added to the yaw rate per step, in degrees.")]
        [Min(0f)]
        public float WormYawJitter = 6f;

        [Tooltip("Random change added to the pitch rate per step, in degrees.")]
        [Min(0f)]
        public float WormPitchJitter = 4f;

        [Tooltip("Share of the yaw and pitch rates kept from one step to the next (0…1); higher values give longer bends.")]
        [Range(0f, 1f)]
        public float WormTurnDamping = .8f;

        [Tooltip("Chance that a worm branches once; the branch gets half the remaining length.")]
        [Range(0f, 1f)]
        public float WormBranchChance = .25f;

        [Tooltip("Lowest y a worm may carve; the floor below it stays solid.")]
        [Min(3)]
        public int WormMinY = 3;

        [Tooltip("Every worm sends a connector worm from a random point of its path to a random point of the path of the "
                 + "nearest other worm of the 3×3 cells around it (within 75 % of the reach, not too steep), so no tunnel "
                 + "lies alone.")]
        public bool WormLinks = true;

        [Tooltip("Every worm sends a connector worm from a random point of its path to the nearest region of the cavern "
                 + "mask within 75 % of the reach, aiming a few blocks above the floor of the cavern band, where the halls "
                 + "open widest.")]
        public bool WormHallLinks = true;

        [Tooltip("Share of the turn towards its target a connector worm takes per step (0…1); lower values keep more of "
                 + "the random bends but need more steps to arrive.")]
        [Range(0f, 1f)]
        public float WormSteer = .25f;

        [Header("Entrances")]
        [Tooltip("Wavelength of the 2D entrance mask in blocks.")]
        public float EntranceWavelength = 96f;

        [Tooltip("Entrance mask value (−1…1) above which worms may break the surface; tune it towards about 3 % of the land.")]
        [Range(-1f, 1f)]
        public float EntranceThreshold = .7f;

        [Tooltip("Worms that start inside the entrance mask start this many blocks below the surface at most.")]
        [Min(0)]
        public int EntranceStartDepth = 4;

        [Header("Lava")]
        [Tooltip("Voxel of the lava pockets and of the cave floor below the lava level.")]
        public Voxel LavaVoxel;

        [Tooltip("Where lava touches water it becomes this (Minecraft's obsidian); none leaves the lava. Density generator only.")]
        public Voxel ObsidianVoxel;

        // DEC-288
        [Tooltip("Carved voxels at or below this y become lava, in every column. The density generator ships 10; the v1 lava " +
                 "pockets were tuned for 5, below the top of their band.")]
        public int LavaLevel = 10;

        [Tooltip("Wavelength of the 2D lava mask in blocks.")]
        public float LavaMaskWavelength = 256f;

        [Tooltip("Lava mask value (−1…1) above which lava forms; tune it towards about 40 % of the area.")]
        [Range(-1f, 1f)]
        public float LavaMaskThreshold = -.15f;

        [Tooltip("Horizontal wavelength of the lava pocket noise in blocks.")]
        public float LavaPocketWavelength = 32f;

        [Tooltip("Vertical wavelength of the lava pocket noise in blocks; much shorter than the horizontal one, so pockets are flat.")]
        public float LavaPocketVerticalWavelength = 8f;

        [Tooltip("Pocket noise value (−1…1) above which a pocket is carved, in the middle of the band.")]
        [Range(-1f, 1f)]
        public float LavaPocketThreshold = .35f;

        [Tooltip("How far the pocket threshold rises towards the top and bottom of the band.")]
        [Min(0f)]
        public float LavaPocketEdgeRise = .6f;

        [Tooltip("Lowest y a lava pocket may carve.")]
        [Min(3)]
        public int LavaPocketBandMin = 3;

        [Tooltip("Highest y a lava pocket may carve.")]
        public int LavaPocketBandMax = 10;

        [Header("Aquifers")]
        // §10.8
        [Tooltip("Density generator: carved voxels take the state of the nearest aquifer cell (dry or lava), " +
                 "with rock barriers between cells of different states and a seal, so no lava stands beside air. " +
                 "Needs the graph's aquifer outputs.")]
        public bool Aquifers = true;

        [Tooltip("An aquifer cell deeper than 8 under its surface floods when its floodedness noise (−1…1) lies above this.")]
        [Range(-1f, 1f)]
        public float AquiferFloodThreshold = .56f;

        [Tooltip("The dry band under the land surface: within this many blocks under the preliminary surface a carved voxel holds no lava " +
                 "and no barrier. Own levels stay this far under the surface too. 0 turns the band off.")]
        [Range(0, 32)]
        public int AquiferSurfaceDepth = 10;

        [Tooltip("A flooded cell with its level at or below this y holds lava when |lava noise| exceeds the threshold; otherwise it stays dry.")]
        public int AquiferLavaMaxLevel = 54;

        [Tooltip("|Lava noise| above which a deep flooded cell holds lava.")]
        [Range(0f, 1f)]
        public float AquiferLavaThreshold = .3f;

        [Tooltip("A flooded cell with its level below this y always holds lava.")]
        public int AquiferWaterMinLevel = 30;

        [Header("Canyons")]
        [Tooltip("Carve canyons: long, deep slots that open the land (density generator only).")]
        public bool Canyons;

        [Tooltip("Chance that a chunk holds a canyon start.")]
        [Range(0f, 1f)]
        public float CanyonChance = .04f;

        [Tooltip("Length of a canyon in blocks (one step per block): smallest and largest.")]
        public int CanyonLengthMin = 85;

        public int CanyonLengthMax = 127;

        [Tooltip("Largest horizontal radius in the middle of a canyon; the radius bulges from the ends to the middle.")]
        public float CanyonMaxRadius = 6f;

        [Tooltip("Vertical radius as a multiple of the horizontal one.")]
        public float CanyonVerticalFactor = 3f;

        [Tooltip("How much a layer can narrow: its radius is divided by 1 + this · a · b for two rolls a and b, so 1 makes layers up to twice as narrow (ledges and overhangs in the walls).")]
        [Range(0f, 1f)]
        public float CanyonWidthJitter = 1f;

        [Tooltip("Layers a width holds on average before it is rolled again.")]
        [Min(1)]
        public int CanyonWidthSmoothness = 3;

        [Tooltip("How straight the walls stand: the vertical term of the carve test is divided by this. 1 carves an ellipsoid; 6 carves steep walls with a flat top and floor.")]
        [Range(1f, 16f)]
        public float CanyonWallFlatness = 6f;

        [Tooltip("Largest slope of the canyon's direction (y over the horizontal).")]
        [Range(0f, 1f)]
        public float CanyonMaxPitch = .1f;

        [Tooltip("Steering gain: each step the direction turns by the yaw rate times this, and the slope takes the pitch rate times this. The rates carry over from step to step.")]
        [Range(0f, .5f)]
        public float CanyonMaxTurn = .05f;

        [Tooltip("Share of the canyon starts placed below the ground (the preliminary surface at the start); the rest start at an absolute height.")]
        [Range(0f, 1f)]
        public float CanyonGroundShare = .5f;

        [Tooltip("Depth of a ground start below the preliminary surface, in blocks: smallest and largest.")]
        public int CanyonDepthMin = 10;

        public int CanyonDepthMax = 45;

        [Tooltip("Height of an absolute start (world y): lowest and highest.")]
        public int CanyonStartYMin = 74;

        public int CanyonStartYMax = 131;

        [Tooltip("Blocks of rock a canyon leaves under a water column (the top below the water level); 0 lets it open the seabed.")]
        public int CanyonRoofUnderWater;

        [Tooltip("A canyon's path ends where it comes within this many blocks of water (the sea, a lake or a river, tested in 2D on " +
                 "the preliminary surface and the river weight), and the canyon tapers out there; 0 lets canyons ignore water.")]
        [Range(0, 32)]
        public int CanyonWaterDistance = 16;

        [Tooltip("River or swamp weight from which the canyons' water test counts a probe as wet (the river bed rule uses 0.3).")]
        [Range(0f, 1f)]
        public float CanyonRiverWet = .3f;

        [Tooltip("A canyon whose path ends before this many steps (blocks) because of water is not carved at all.")]
        [Range(0, 127)]
        public int CanyonMinLength = 32;

        [Header("Water in carved space")]
        [Tooltip("Rock every carver keeps between its carved space and water below the water level (the sea, lakes, rivers, the sea caves), " +
                 "in blocks: smallest and largest, varied by a smooth noise so tunnels end at different distances. A largest of 0 turns it off.")]
        [Range(0f, 8f)]
        public float WaterSkinMin = 3f;

        [Range(0f, 8f)]
        public float WaterSkinMax = 6f;

        [Tooltip("Flooded sea caves right under the sea floor, open to the sea and apart from the dry caves (the skin keeps them apart).")]
        public bool SeaCaves = true;

        [Tooltip("Chance that a 512 × 512 region holds a sea cave candidate; a candidate becomes a cave when all of it lies under the sea " +
                 "and land lies within 256 blocks (farther than 96 only a share stays).")]
        [Range(0f, 1f)]
        public float SeaCaveChance = .4f;

        [Tooltip("Length of a sea cave from its entrance, in blocks: shortest and longest.")]
        [Range(4, 80)]
        public int SeaCaveLengthMin = 40;

        [Range(4, 80)]
        public int SeaCaveLengthMax = 80;

        [Tooltip("Height of a sea cave's chambers, in blocks: lowest and highest.")]
        [Range(2, 14)]
        public int SeaCaveHeightMin = 5;

        [Range(2, 14)]
        public int SeaCaveHeightMax = 14;

        [Tooltip("Water a sea cave's columns need above the sea floor (the preliminary surface), in blocks.")]
        [Range(0, 32)]
        public int SeaCaveMinWater = 4;

        [Tooltip("Chance that a steep sea coast found in a 256 × 256 cell holds a surf cave: half flooded, with a dry back (1: one per 6 km of sea shore). Needs the sea caves.")]
        [Range(0f, 1f)]
        public float SurfCaveChance = 1f;

        [Tooltip("Chance that a surf cave gets a way inland from its dry back; it leads into another cave where it meets one.")]
        [Range(0f, 1f)]
        public float SurfCaveLinkChance = .3f;

        [Tooltip("Chance that a 512 × 512 cell with a shallow, wide sea that never freezes holds a blue hole or a grotto (0.9: one per 4 km² of sea). Needs the sea caves.")]
        [Range(0f, 1f)]
        public float SeaHoleChance = .9f;

        [Tooltip("Small pools of water dug into flat cave and canyon floors, filled flush with the floor and resting on rock.")]
        public bool FloorPools = true;

        [Tooltip("Chance that a 16 × 16 cell holds a small floor pool candidate (3–7 wide, 1–2 deep); it becomes a pool where it finds a floor that holds it.")]
        [Range(0f, 1f)]
        public float FloorPoolChance = .49f;

        [Tooltip("Chance that a chunk holds a large floor pool candidate (8–14 wide, 2–3 deep); it tries several spots for a wide basin.")]
        [Range(0f, 1f)]
        public float FloorPoolLargeChance = .65f;

        [Tooltip("Lowest y a floor pool's water may reach.")]
        [Range(0, 511)]
        public int FloorPoolMinY = 30;

        // §10.19, DEC-577, DEC-578, DEC-581
        [Header("Cave dressing")]
        [Tooltip("Dress the cave biomes (density generator only): the floor, ceiling and wall rows, the rock swaps, the pools per biome and the " +
                 "rimstone terraces.")]
        public bool Dressing = true;

        [Tooltip("P6f: the dressing rows of every cave biome, the ones near lava first, then floors, ceilings and walls.")]
        public List<CaveDressRow> DressRows = new();

        [Tooltip("P6b: the rock swap rows (lenses in the biome volume).")]
        public List<CaveSwapRow> SwapRows = new();

        [Tooltip("What stands and hangs in the caves: speleothems, plants, glow-worms, snow drifts, column fields and ash.")]
        public CaveDecorSettings Decor = new();

        [Tooltip("Horizontal size of the dressing's patch noise cells in blocks (half of it along y).")]
        [Range(4, 64)]
        public int DressPatchCell = 8;

        [Tooltip("Chance that a 16 × 16 cell holds a second small floor pool candidate that becomes a pool only in a mossy cave (twice the pools).")]
        [Range(0f, 1f)]
        public float MossyPoolChance = .49f;

        [Tooltip("The bed and the rim of a pool in a mossy cave.")]
        public Voxel PoolClay;

        [Tooltip("The top water layer of a pool in an ice cave.")]
        public Voxel PoolIce;

        [Tooltip("Chance that a 16 × 16 cell holds a rimstone terrace candidate; it is built only on a sloping karst floor.")]
        [Range(0f, 1f)]
        public float RimstoneChance = .5f;

        [Tooltip("Chance per region of 384 x 384 blocks that the karst galleries within its circle (80...150 blocks) carry a river. The rivers lie at y 79...119: with a sea level under about 122 one can meet the open air of a hillside and stand open there.")]
        [Range(0f, 1f)]
        public float RiverChance = .3f;

        [Tooltip("The rims of the rimstone terraces.")]
        public Voxel RimstoneVoxel;

        [Tooltip("The rims of the hot pools: the rimstone terraces of volcanic caves (none: karst only).")]
        public Voxel SinterVoxel;

        [Tooltip("How many times as often a geode whose origin lies in a volcanic cave is kept (1: as everywhere).")]
        [Range(1f, 4f)]
        public float VolcanicGeodeFactor = 2f;

        [Tooltip("The rows with NearVent hold within this share of an active or dormant volcano's radius R from its centre.")]
        [Range(0f, 1f)]
        public float VentReach = .5f;

        [Header("Cave carver")]
        [Tooltip("Carve Minecraft's carver caves: winding tunnels and rooms that ignore the surface, so they open hillsides (density generator only).")]
        public bool Carver;

        [Tooltip("Chance that a cell of 16 × 16 columns holds carver caves.")]
        [Range(0f, 1f)]
        public float CarverChance = .08f;

        [Tooltip("Bound of the three nested rolls that give a cell's cave count: 0 up to this − 1, most cells only a few.")]
        [Range(1, 32)]
        public int CarverBound = 15;

        [Tooltip("Height of a cave's start (world y): lowest and highest.")]
        public int CarverYMin = 72;

        public int CarverYMax = 244;

        [Tooltip("Steps of a tunnel in blocks; each tunnel takes up to a quarter fewer.")]
        [Range(8, 128)]
        public int CarverRange = 112;

        [Tooltip("Per-cave multiplier of the horizontal radius: smallest and largest.")]
        public float CarverHorizontalMin = .7f;

        public float CarverHorizontalMax = 1.4f;

        [Tooltip("Per-cave multiplier of the vertical radius: smallest and largest.")]
        public float CarverVerticalMin = .8f;

        public float CarverVerticalMax = 1.3f;

        [Tooltip("The floor of a cave as a share of the vertical radius below the centre (−1 carves the whole ellipsoid, nearer 0 flattens the floor): smallest and largest.")]
        public float CarverFloorMin = -1f;

        public float CarverFloorMax = -.4f;

        [Tooltip("A room's vertical radius over its horizontal one: smallest and largest.")]
        public float CarverRoomYScaleMin = .1f;

        public float CarverRoomYScaleMax = .9f;

        [Tooltip("Blocks of rock the carver leaves under a water column (the top below the water level); with 0 only the rock skin keeps it from the water.")]
        public int CarverRoofUnderWater;

        [Tooltip("Chance that a cell of 16 × 16 columns holds deep carver caves (Minecraft's second cave carver): the main carver's tunnels and rooms, " +
                 "started deep in the rock; 0 turns it off. Needs the carver on.")]
        [Range(0f, 1f)]
        public float DeepCarverChance = .07f;

        [Tooltip("Height of a deep cave's start (world y): lowest and highest.")]
        public int DeepCarverYMin = 11;

        public int DeepCarverYMax = 50;

        [Header("Ores")]
        [Tooltip("Ore veins: each rule replaces only its host voxel, within its y range.")]
        public List<OreRule> Ores = new();

        // §10.6, DEC-264/265
        [Tooltip("The density generator's ores and rock deposits: the same rules for the 512-high " +
                 "world. The height-field generator keeps Ores.")]
        public List<OreRule> DensityOres = new();

        [Tooltip("Rock the ore rules of host mode Rock turn into their ore and the deposits of mode AnyRock replace (Minecraft's " +
                 "stone_ore_replaceables): stone and the rock deposits.")]
        public List<Voxel> RockHosts = new();

        [Tooltip("Deep rock (Minecraft's deepslate_ore_replaceables): the ore rules of host mode Rock put their DeepOre here, the " +
                 "deposits of mode AnyRock replace it too.")]
        public List<Voxel> DeepRockHosts = new();

        [Tooltip("Pale rock whose ores take their limestone version (LimeOres), at every height: limestone, and the calcite, flowstone and " +
                 "dripstone of the karst caves. One that is no RockHost takes only these ores, where the caves' rock lenses put it. Density generator only.")]
        public List<Voxel> LimeRocks = new();

        [Tooltip("The limestone version of each ore. The deep variant of the ore (DeepOre of its rules) takes the same one.")]
        public List<LimeOreRow> LimeOres = new();

        [Tooltip("Ore regions: slow 2D noises that make a DensityOres rule richer in some land and poorer in other land, the world " +
                 "total unchanged. A rule names its row in Region; rules naming the same row vary together. Density generator only.")]
        public List<OreRegion> OreRegions = new();

        [Header("Deep slate")]
        [Tooltip("Voxel of the deep rock layer; none switches the layer off.")]
        public Voxel DeepSlateVoxel;

        [Tooltip("The only voxel the deep rock layer replaces (Minecraft's default block rule: stone).")]
        public Voxel DeepSlateHost;

        [Tooltip("Lowest y without deep slate: between DeepSlateFull and here the two rocks meet in a wavy line.")]
        public int DeepSlateTop = 72;

        [Tooltip("Highest y that is all deep slate.")]
        public int DeepSlateFull = 64;

        [Header("Large ore veins")]
        [Tooltip("Minecraft's large ore veins (OreVeinifier, section 10.5): long ribbons of ore and filler rock where the toggle noise " +
                 "is far from zero; the positive side is the first vein type, the negative side the second. Density generator only.")]
        public bool LargeVeins = true;

        [Tooltip("Wavelength in blocks of the toggle noise that picks the vein regions and their type.")]
        public float VeinToggleWavelength = 170f;

        [Tooltip("Wavelength in blocks of the two ridge noises whose zero lines are the ribbons.")]
        public float VeinRidgeWavelength = 32f;

        [Tooltip("Wavelength in blocks of the gap noise that breaks the ore inside a ribbon into runs.")]
        public float VeinGapWavelength = 32f;

        [Tooltip("|toggle| a voxel needs to lie in a vein region (Minecraft 0.4).")]
        [Range(0f, 1f)]
        public float VeinToggleThreshold = .4f;

        [Tooltip("A ribbon is where both ridge noises are below this (Minecraft 0.08).")]
        [Range(0f, 1f)]
        public float VeinRidgeWidth = .08f;

        [Tooltip("Share of the ribbon voxels the vein fills at all (Minecraft 0.7).")]
        [Range(0f, 1f)]
        public float VeinSolidness = .7f;

        [Tooltip("Share of filled voxels that are ore at the region's edge and from |toggle| 0.6 in (Minecraft 0.1…0.3); the rest is filler.")]
        public Vector2 VeinRichness = new(.1f, .3f);

        [Tooltip("Gap noise above which a voxel may be ore (Minecraft −0.3).")]
        [Range(-1f, 1f)]
        public float VeinGapThreshold = -.3f;

        [Tooltip("Blocks over which a vein region fades in at both ends of its y range (Minecraft 20).")]
        public int VeinEdgeFade = 20;

        [Tooltip("The vein of the positive toggle side (Minecraft copper: y 0…50, here 64…114).")]
        public LargeVeinType PositiveVein = new();

        [Tooltip("The vein of the negative toggle side (Minecraft iron: y −60…−8, here 4…56).")]
        public LargeVeinType NegativeVein = new();

        [Tooltip("A third vein type on one toggle side, in a y range apart from that side's own vein. Where it has Biomes or " +
                 "Provinces, it lies only where their blend weight is high and fades out towards their edge. No ore: off.")]
        public LargeVeinType ThirdVein = new();

        [Tooltip("The toggle side of the third vein: on, the positive side (with PositiveVein); off, the negative side.")]
        public bool ThirdVeinPositive;

        [Tooltip("Share of a vein's ore voxels that become its raw block instead (Minecraft 0.02). Types without a raw block keep the ore.")]
        [Range(0f, 1f)]
        public float VeinRawChance = .02f;

        [Header("Geodes")]
        [Tooltip("Rare round geodes in the deep rock (Minecraft GeodeFeature, section 10.5): a crystal shell, calcite, then an " +
                 "outer basalt shell around a hollow, most of them cracked open on one side. Density generator only.")]
        public bool Geodes = true;

        [Tooltip("Chance that a cell of GeodeCellSize² columns holds a geode.")]
        [Range(0f, 1f)]
        public float GeodeChance = .167f;

        [Tooltip("Edge in blocks of the column cells that hold at most one geode each.")]
        public int GeodeCellSize = 32;

        [Tooltip("Lowest y of a geode's centre.")]
        public int GeodeMinY = 6;

        [Tooltip("Highest y of a geode's centre.")]
        public int GeodeMaxY = 60;

        [Tooltip("Share of geodes cracked open on one side (Minecraft 0.95).")]
        [Range(0f, 1f)]
        public float GeodeCrackChance = .95f;

        [Tooltip("The crystal kinds; each geode takes one at random.")]
        public List<Voxel> GeodeCrystals = new();

        [Tooltip("The crystal clusters on the lining of a geode's hollow, one per crystal kind in the same order; empty: none.")]
        public List<Voxel> GeodeClusters = new();

        [Tooltip("Share of the hollow's blocks at the crystal lining that hold a cluster.")]
        [Range(0f, 1f)]
        public float GeodeClusterChance = .35f;

        [Tooltip("The middle shell (Minecraft calcite).")]
        public Voxel GeodeMiddle;

        [Tooltip("The outer shell (Minecraft smooth basalt).")]
        public Voxel GeodeOuter;

        [Header("Bedrock")]
        [Tooltip("Voxel of the bottom layer: all of y 0 and part of y 1 and y 2.")]
        public Voxel BedrockVoxel;

        [Tooltip("Share of y 1 that is bedrock.")]
        [Range(0f, 1f)]
        public float BedrockChance1 = .5f;

        [Tooltip("Share of y 2 that is bedrock.")]
        [Range(0f, 1f)]
        public float BedrockChance2 = .25f;

        /// <summary>
        ///     Every wavelength (in blocks) the cave passes divide by that is not positive and finite. Reported rather
        ///     than clamped, like <c>WorldGenSettings.InvalidScales</c>.
        /// </summary>
        internal IEnumerable<(string field, float value)> InvalidScales(){
            foreach ((string field, float value) in Wavelengths())
                if (!(value > 0f) || float.IsPositiveInfinity(value))
                    yield return (field, value);
        }

        private IEnumerable<(string field, float value)> Wavelengths(){
            yield return (nameof(CavernWavelength), CavernWavelength);
            yield return (nameof(CavernVerticalWavelength), CavernVerticalWavelength);
            yield return (nameof(CavernMaskWavelength), CavernMaskWavelength);
            yield return (nameof(PillarWavelength), PillarWavelength);
            yield return (nameof(PillarVerticalWavelength), PillarVerticalWavelength);
            yield return (nameof(CavernDetailWavelength), CavernDetailWavelength);
            yield return (nameof(CavernWarpWavelength), CavernWarpWavelength);
            yield return (nameof(EntranceWavelength), EntranceWavelength);
            yield return (nameof(LavaMaskWavelength), LavaMaskWavelength);
            yield return (nameof(LavaPocketWavelength), LavaPocketWavelength);
            yield return (nameof(LavaPocketVerticalWavelength), LavaPocketVerticalWavelength);
            yield return (nameof(VeinToggleWavelength), VeinToggleWavelength);
            yield return (nameof(VeinRidgeWavelength), VeinRidgeWavelength);
            yield return (nameof(VeinGapWavelength), VeinGapWavelength);
        }

        /// <summary>Values that break the passes (empty ranges, a radius range upside down), as (field, problem).</summary>
        internal IEnumerable<(string field, string problem)> InvalidRanges(){
            if (WormCellSize < 1) yield return (nameof(WormCellSize), $"must be at least 1, got {WormCellSize}");
            if (WormLength.Min < 1 || WormLength.Max < WormLength.Min)
                yield return (nameof(WormLength), $"must be 1 ≤ min ≤ max, got {WormLength.Min}…{WormLength.Max}");
            if (!(WormMinRadius > 0f) || WormMaxRadius < WormMinRadius)
                yield return (nameof(WormMinRadius), $"must be 0 < min ≤ max, got {WormMinRadius}…{WormMaxRadius}");
            if (WormRadiusPeriod < 1) yield return (nameof(WormRadiusPeriod), $"must be at least 1, got {WormRadiusPeriod}");
            if (WormReach < 1) yield return (nameof(WormReach), $"must be at least 1, got {WormReach}");
            if (VeinEdgeFade < 1) yield return (nameof(VeinEdgeFade), $"must be at least 1, got {VeinEdgeFade}");
            foreach ((string field, string problem) in InvalidVeins()) yield return (field, problem);
            if (GeodeCellSize < 24) yield return (nameof(GeodeCellSize), $"must be at least 24 (a geode reaches 16 blocks from its cell), got {GeodeCellSize}");
            if (GeodeMaxY < GeodeMinY) yield return (nameof(GeodeMinY), $"must be min ≤ max, got {GeodeMinY}…{GeodeMaxY}");
            if (GeodeCrystals != null && GeodeCrystals.Count > 4) yield return (nameof(GeodeCrystals), $"holds at most 4 kinds, got {GeodeCrystals.Count}");
            if (GeodeClusters != null && GeodeClusters.Count > (GeodeCrystals?.Count ?? 0))
                yield return (nameof(GeodeClusters), $"holds at most one per crystal kind, got {GeodeClusters.Count} for {GeodeCrystals?.Count ?? 0}");
            if (DressRows != null && DressRows.Count > CaveDressing.MaxRows)
                yield return (nameof(DressRows), $"holds at most {CaveDressing.MaxRows} rows, got {DressRows.Count}");
            if (SwapRows != null && SwapRows.Count > CaveDressing.MaxSwapRows)
                yield return (nameof(SwapRows), $"holds at most {CaveDressing.MaxSwapRows} rows, got {SwapRows.Count}");
            if (Decor?.Plants != null && Decor.Plants.Count > CaveDecor.MaxPlants)
                yield return (nameof(Decor), $"holds at most {CaveDecor.MaxPlants} plants, got {Decor.Plants.Count}");
            if (Decor?.SeaCaves != null)
                foreach ((string list, List<Voxel> voxels) in Decor.SeaCaves.Lists())
                    if (voxels != null && voxels.Count > SeaCaveDressSettings.MaxVoxels)
                        yield return (nameof(Decor), $"holds at most {SeaCaveDressSettings.MaxVoxels} voxels in {nameof(CaveDecorSettings.SeaCaves)}.{list}, got {voxels.Count}");
            if (Decor?.Speleothems != null)
                foreach (CaveSpeleothemRow row in Decor.Speleothems){
                    if (row == null) continue;
                    int pieces = (row.PieceBase ? 1 : 0) + (row.PieceMiddle ? 1 : 0) + (row.PieceFrustum ? 1 : 0) + (row.PieceTip ? 1 : 0);
                    if (pieces is not (0 or 4)) yield return (nameof(Decor), $"needs all four pointed pieces for {row.Biome} or none, got {pieces}");
                }

            if (Decor?.Speleothems != null)
                for (int i = 0; i < Decor.Speleothems.Count; i++)
                    for (int k = 0; k < i; k++)
                        if (Decor.Speleothems[i] != null && Decor.Speleothems[k] != null && Decor.Speleothems[i].Biome == Decor.Speleothems[k].Biome)
                            yield return (nameof(Decor), $"has two speleothem rows for {Decor.Speleothems[i].Biome}");
            foreach ((string field, string problem) in InvalidOres(nameof(Ores), Ores)) yield return (field, problem);
            foreach ((string field, string problem) in InvalidOres(nameof(DensityOres), DensityOres)) yield return (field, problem);
            foreach ((string field, string problem) in SharedSalts(nameof(Ores), Ores, r => r.Salt)) yield return (field, problem);
            foreach ((string field, string problem) in SharedSalts(nameof(DensityOres), DensityOres, r => r.Salt)) yield return (field, problem);
            foreach ((string field, string problem) in SharedSalts(nameof(SwapRows), SwapRows, r => r.Salt)) yield return (field, problem);
            foreach ((string field, string problem) in InvalidRegions()) yield return (field, problem);
        }

        /// <summary>The ore region rows and the rules' names of them: unique names, a positive wavelength and spread, every name found.</summary>
        private IEnumerable<(string field, string problem)> InvalidRegions(){
            HashSet<string> names = new();
            if (OreRegions != null)
                for (int i = 0; i < OreRegions.Count; i++){
                    OreRegion row = OreRegions[i];
                    string field = $"{nameof(OreRegions)}[{i}]";
                    if (row == null){
                        yield return (field, "is empty");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(row.Name)) yield return ($"{field}.{nameof(OreRegion.Name)}", "is empty");
                    else if (!names.Add(row.Name)) yield return ($"{field}.{nameof(OreRegion.Name)}", $"'{row.Name}' is used twice");
                    if (!(row.Wavelength > 0f) || float.IsPositiveInfinity(row.Wavelength))
                        yield return ($"{field}.{nameof(OreRegion.Wavelength)}", $"must be positive and finite, got {row.Wavelength}");
                    if (!(row.Spread > 0f)) yield return ($"{field}.{nameof(OreRegion.Spread)}", $"must be positive, got {row.Spread}");
                }

            if (DensityOres == null) yield break;
            for (int i = 0; i < DensityOres.Count; i++){
                string region = DensityOres[i]?.Region;
                if (!string.IsNullOrEmpty(region) && !names.Contains(region))
                    yield return ($"{nameof(DensityOres)}[{i}].{nameof(OreRule.Region)}", $"names no {nameof(OreRegions)} row: '{region}'");
            }
        }

        private IEnumerable<(string field, string problem)> InvalidVeins(){
            foreach ((string name, LargeVeinType v) in new[]{ (nameof(PositiveVein), PositiveVein), (nameof(NegativeVein), NegativeVein), (nameof(ThirdVein), ThirdVein) }){
                if (v == null || !v.Ore) continue;
                if (v.MaxY < v.MinY) yield return ($"{name}.{nameof(LargeVeinType.MinY)}", $"must be min ≤ max, got {v.MinY}…{v.MaxY}");
                if (v.Richness != Vector2.zero && !(v.Richness.x >= 0f && v.Richness.x <= v.Richness.y && v.Richness.y <= 1f))
                    yield return ($"{name}.{nameof(LargeVeinType.Richness)}", $"must be 0 ≤ edge ≤ core ≤ 1, got {v.Richness.x}…{v.Richness.y}");
                if (v != ThirdVein && (v.Biomes is{ Count: > 0 } || v.Provinces != 0))
                    yield return ($"{name}.{nameof(LargeVeinType.Biomes)}", "only the third vein takes Biomes or Provinces");
                if (v != ThirdVein && v.FaultReach > 0f) yield return ($"{name}.{nameof(LargeVeinType.FaultReach)}", "only the third vein takes FaultReach");
                const float maxReach = Geology.GeologyLayer.MaxFaultDistance - Geology.GeologyLayer.FaultPreferenceFade;
                if (!(v.FaultReach >= 0f && v.FaultReach <= maxReach))
                    yield return ($"{name}.{nameof(LargeVeinType.FaultReach)}", $"must lie in [0, {maxReach}], got {v.FaultReach}");
            }

            LargeVeinType side = ThirdVeinPositive ? PositiveVein : NegativeVein;
            if (ThirdVein != null && ThirdVein.Ore && side != null && side.Ore && ThirdVein.MinY <= side.MaxY && side.MinY <= ThirdVein.MaxY)
                yield return ($"{nameof(ThirdVein)}.{nameof(LargeVeinType.MinY)}",
                    $"y {ThirdVein.MinY}…{ThirdVein.MaxY} overlaps the {(ThirdVeinPositive ? "positive" : "negative")} vein's y {side.MinY}…{side.MaxY}");
        }

        /// <summary>Two rows with one salt: their veins or lenses lie in the same places. A row without a salt counts with its place.</summary>
        private static IEnumerable<(string field, string problem)> SharedSalts<T>(string list, List<T> rows, Func<T, int> saltOf) where T : class{
            if (rows == null) yield break;
            Dictionary<int, int> first = new();
            for (int i = 0; i < rows.Count; i++){
                if (rows[i] == null) continue;
                int salt = saltOf(rows[i]);
                if (salt < 0) salt = i;
                if (!first.TryAdd(salt, i)) yield return ($"{list}[{i}].Salt", $"{salt} is the salt of row {first[salt]} already: take a number no row has");
            }
        }

        private static IEnumerable<(string field, string problem)> InvalidOres(string list, List<OreRule> ores){
            if (ores == null) yield break;
            for (int i = 0; i < ores.Count; i++){
                OreRule rule = ores[i];
                if (rule == null) yield return ($"{list}[{i}]", "is empty");
                else{
                    if (rule.VeinSize.Min < 1 || rule.VeinSize.Max < rule.VeinSize.Min)
                        yield return ($"{list}[{i}].{nameof(OreRule.VeinSize)}",
                            $"must be 1 ≤ min ≤ max, got {rule.VeinSize.Min}…{rule.VeinSize.Max}");
                    if (rule.PreferHosts is{ Count: > 4 })
                        yield return ($"{list}[{i}].{nameof(OreRule.PreferHosts)}", $"holds at most 4 hosts, got {rule.PreferHosts.Count}");
                    if (!(rule.PreferWeight >= 1f)) yield return ($"{list}[{i}].{nameof(OreRule.PreferWeight)}", $"must be ≥ 1, got {rule.PreferWeight}");
                }
            }
        }
    }

    /// <summary>An ore and its version in pale rock.</summary>
    [Serializable]
    public class LimeOreRow{
        public Voxel Ore;

        [Tooltip("The ore's voxel in the LimeRocks.")]
        public Voxel LimeOre;
    }

    /// <summary>One side of the large ore veins: its ore (and deep ore in deep rock), the filler rock and the y range.</summary>
    [Serializable]
    public class LargeVeinType{
        [Tooltip("Ore voxel of the vein.")]
        public Voxel Ore;

        [Tooltip("Ore voxel where the vein runs through deep rock (DeepRockHosts); none keeps Ore.")]
        public Voxel DeepOre;

        [Tooltip("Rock between the ore of the vein (Minecraft granite for copper, tuff for iron).")]
        public Voxel Filler;

        [Tooltip("Lowest y of the vein.")]
        public int MinY;

        [Tooltip("Highest y of the vein.")]
        public int MaxY;

        [Tooltip("Raw-ore block among the ore, at VeinRawChance of the ore voxels (Minecraft's raw copper and raw iron blocks); none: no raw blocks.")]
        public Voxel Raw;

        [Tooltip("Share of filled voxels that are ore, at the region's edge and from |toggle| 0.6 in; (0, 0): the shared VeinRichness.")]
        public Vector2 Richness;

        [Tooltip("Biomes of the vein, by blend weight (third vein only); none: every biome. With Provinces, either one is enough.")]
        public List<Biome> Biomes = new();

        [Tooltip("Provinces of the vein, by border weight (third vein only); none: every province.")]
        public ProvinceMask Provinces;

        [Tooltip("Third vein only: within this many blocks of a fault trace inside the fault region the vein is fully present, " +
                 "also outside its biomes and provinces, fading out over the next FaultFade blocks; 0: no fault preference.")]
        [Min(0f)]
        public float FaultReach;
    }

    /// <summary>One ore: its veins replace the host voxel within the y range.</summary>
    [Serializable]
    public class OreRule{
        [Tooltip("Voxel of the ore.")]
        public Voxel Ore;

        [Tooltip("The only voxel a vein replaces.")]
        public Voxel Host;

        [Tooltip("Lowest y of an ore voxel.")]
        public int MinY;

        [Tooltip("Highest y of an ore voxel.")]
        public int MaxY = 255;

        [Tooltip("Mean number of veins per 16³ cell; a fraction gives a vein in that share of the cells.")]
        [Min(0f)]
        public float VeinsPerCell = 1f;

        [Tooltip("Voxels per vein (Walk), or the deposit's size as Minecraft's ore size (Blob: about size / 4 voxels long).")]
        public IntRange VeinSize = new(4, 8);

        [Tooltip("Walk: a random walk of single voxels (v1 ores). Blob: a chain of size / 4 spheres along a short segment (rock " +
                 "deposits). Cluster: Minecraft's ore blob, size spheres with the block-centre test (v2 ores).")]
        public OreShape Shape = OreShape.Walk;

        [Tooltip("Which voxels a vein replaces: Host only the Host voxel; Rock the RockHosts with Ore and the DeepRockHosts with " +
                 "DeepOre (Ore without one); AnyRock both sets with Ore (deposits). Density generator only.")]
        public OreHosts Hosts = OreHosts.Host;

        [Tooltip("The ore in deep rock (host mode Rock); none puts Ore there too.")]
        public Voxel DeepOre;

        [Tooltip("Uniform: the same veins per cell at every y of the range. Triangle: VeinsPerCell at the middle of the range, " +
                 "falling to none at MinY and MaxY (Minecraft's trapezoid without a plateau); the range may reach outside the world.")]
        public OreDistribution Distribution = OreDistribution.Uniform;

        [Tooltip("Share of the vein's voxels next to air that are left out (Minecraft's discard_chance_on_air_exposure; water " +
                 "does not count). 1: buried veins only.")]
        [Range(0f, 1f)]
        public float AirExposureDiscard;

        [Tooltip("The biomes a vein may start in (the hard biome at its seed column); empty: all. Density generator only.")]
        public List<Biome> Biomes = new();

        // AD-70
        [Tooltip("Hosts the ore prefers (at most 4): in any other host a vein voxel is kept with the chance 1 / PreferWeight. " +
                 "Empty: no preference. Density generator only.")]
        public List<Voxel> PreferHosts = new();

        [Tooltip("How strongly the ore prefers PreferHosts: 1 is no preference.")]
        [Min(1f)]
        public float PreferWeight = 1f;

        [Tooltip("Name of the OreRegions row whose noise makes this rule richer or poorer by land; VeinsPerCell stays the world " +
                 "mean. Empty: the same everywhere. Density generator only.")]
        public string Region = "";

        // DEC-1236
        [Tooltip("The number that alone picks where the veins lie. Every row has its own: give a new one a number no row has, then no other row moves. " +
                 "-1: the row's place in the list.")]
        [Min(-1)]
        public int Salt = -1;
    }

    /// <summary>
    ///     One ore region noise (§10.6): a 2D simplex noise over the columns whose value scales the veins of the rules that
    ///     name it by 1 + Strength · clamp(noise / Spread, −1, 1), so the land varies between 1 − Strength and 1 + Strength
    ///     and the world mean stays 1.
    /// </summary>
    [Serializable]
    public class OreRegion{
        [Tooltip("The name the ore rules give in Region.")]
        public string Name = "";

        [Tooltip("Wavelength of the region noise in blocks.")]
        public float Wavelength = 1024f;

        [Tooltip("How far a region scales the veins up or down: 0.4 gives ×0.6 in the poorest land and ×1.4 in the richest.")]
        [Range(0f, 1f)]
        public float Strength = .4f;

        [Tooltip("Noise value (0…1) at which the scale reaches its ends; smaller values give more land at the ends.")]
        [Range(.05f, 1f)]
        public float Spread = .5f;
    }

    /// <summary>Which voxels an ore rule's veins replace (§10.6).</summary>
    public enum OreHosts : byte{
        /// <summary>Only <see cref="OreRule.Host" />.</summary>
        Host = 0,

        /// <summary>The rock hosts with the ore, the deep rock hosts with the deep ore.</summary>
        Rock = 1,

        /// <summary>The rock and deep rock hosts, all with the ore (rock and soil deposits).</summary>
        AnyRock = 2
    }

    /// <summary>The height distribution of an ore rule's veins.</summary>
    public enum OreDistribution : byte{
        Uniform = 0,
        Triangle = 1
    }

    /// <summary>The shape of an ore rule's veins.</summary>
    public enum OreShape : byte{
        /// <summary>A random walk of VeinSize voxels along the axes.</summary>
        Walk = 0,

        /// <summary>Minecraft's ore blob with a quarter of its spheres along a segment of VeinSize / 8 to each side of the seed.</summary>
        Blob = 1,

        /// <summary>Minecraft's ore blob (OreFeature): VeinSize spheres, every voxel whose centre lies inside one.</summary>
        Cluster = 2
    }
}
