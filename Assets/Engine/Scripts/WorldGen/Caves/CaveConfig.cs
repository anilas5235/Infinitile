using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     Burst-side mirror of <c>CaveSettings</c>, part of <c>WorldGenConfig</c>. Built by the config builder; the
    ///     ore rules are owned and released by <see cref="Dispose" />.
    /// </summary>
    public struct CaveConfig : IDisposable{
        /// <summary>Run the cave, lava, ore and bedrock passes.</summary>
        [MarshalAs(UnmanagedType.U1)] public bool Enabled;

        // --- Cover --------------------------------------------------------------------------------------------------
        public int Cover;

        // --- Caverns ------------------------------------------------------------------------------------------------
        /// <summary>Wavelengths of the cavern noise in blocks: (horizontal, vertical).</summary>
        public float2 CavernWavelength;

        public float CavernThreshold;
        public float CavernEdgeRise;
        public float CavernFloorRise;
        public int CavernBandMin;
        public int CavernBandMax;
        public float CavernMaskWavelength;
        public float CavernMaskThreshold;

        /// <summary>Wavelengths of the pillar noise in blocks: (horizontal, vertical).</summary>
        public float2 PillarWavelength;

        public float PillarThreshold;

        /// <summary>Horizontal wavelength in blocks of the detail octave of the hall noise; vertical by the cavern ratio.</summary>
        public float CavernDetailWavelength;

        /// <summary>Amplitude of the detail octave; 0 leaves the hall noise plain.</summary>
        public float CavernDetailAmplitude;

        /// <summary>The detail octave is folded at its zero crossings (<see cref="Caverns.Ridge" />).</summary>
        [MarshalAs(UnmanagedType.U1)] public bool CavernDetailRidged;

        /// <summary>Wavelength in blocks of the warp of the hall noise; vertical by the cavern ratio.</summary>
        public float CavernWarpWavelength;

        /// <summary>Shift of the hall noise along x and z in blocks; 0 leaves it unwarped.</summary>
        public float CavernWarpAmplitude;

        // --- Worms --------------------------------------------------------------------------------------------------
        public int WormCellSize;
        public float WormsPerCell;
        public int WormStartMinY;
        public int2 WormLength;
        public float WormMinRadius;
        public float WormMaxRadius;
        public int WormRadiusPeriod;
        public int WormReach;

        /// <summary>Largest pitch in radians.</summary>
        public float WormMaxPitch;

        /// <summary>Yaw and pitch jitter per step in radians.</summary>
        public float WormYawJitter;

        public float WormPitchJitter;
        public float WormTurnDamping;
        public float WormBranchChance;
        public int WormMinY;

        /// <summary>Share of the turn towards its target a connector worm takes per step, 0…1.</summary>
        public float WormSteer;

        /// <summary>Every random worm sends a connector worm to the nearest other random worm.</summary>
        [MarshalAs(UnmanagedType.U1)] public bool WormLinks;

        /// <summary>Every random worm sends a connector worm to the nearest region of the cavern mask.</summary>
        [MarshalAs(UnmanagedType.U1)] public bool WormHallLinks;

        // --- Entrances ----------------------------------------------------------------------------------------------
        public float EntranceWavelength;
        public float EntranceThreshold;
        public int EntranceStartDepth;

        // --- Lava ---------------------------------------------------------------------------------------------------
        public ushort LavaVoxel;

        /// <summary>Lava next to water becomes this (§10.4); 0: off.</summary>
        public ushort ObsidianVoxel;
        public int LavaLevel;
        public float LavaMaskWavelength;
        public float LavaMaskThreshold;

        /// <summary>Wavelengths of the lava pocket noise in blocks: (horizontal, vertical).</summary>
        public float2 LavaPocketWavelength;

        public float LavaPocketThreshold;
        public float LavaPocketEdgeRise;
        public int LavaPocketBandMin;
        public int LavaPocketBandMax;

        // --- Aquifers (§10.8) ------------------------------------------------------------------------------------------
        /// <summary>Carved voxels take their aquifer cell's state (<see cref="Density.AquiferPass" />); needs the graph's aquifer outputs.</summary>
        [MarshalAs(UnmanagedType.U1)] public bool Aquifers;

        public float AquiferFloodThreshold;

        /// <summary>The band under the preliminary surface where carved voxels stay dry (no lava, no barrier); 0: none.</summary>
        public int AquiferSurfaceDepth;

        public int AquiferLavaMaxLevel;
        public float AquiferLavaThreshold;

        /// <summary>Flooded cells with a level below this always hold lava; above it only by the lava noise.</summary>
        public int AquiferWaterMinLevel;

        // --- Canyons ------------------------------------------------------------------------------------------------
        /// <summary>Run the canyon pass (density generator only).</summary>
        [MarshalAs(UnmanagedType.U1)] public bool Canyons;

        public float CanyonChance;

        /// <summary>Length in steps (blocks): smallest and largest.</summary>
        public int2 CanyonLength;

        public float CanyonMaxRadius;
        public float CanyonVerticalFactor;
        public float CanyonWidthJitter;

        /// <summary>Layers a width divisor holds on average.</summary>
        public int CanyonWidthSmoothness;

        /// <summary>The vertical term of the carve test is divided by this: 1 is an ellipsoid, larger values stand the walls up.</summary>
        public float CanyonWallFlatness;

        public float CanyonMaxPitch;
        public float CanyonMaxTurn;

        /// <summary>Share of the starts placed below the preliminary surface; the rest start at an absolute height.</summary>
        public float CanyonGroundShare;

        /// <summary>Depth of a ground start below the preliminary surface: smallest and largest.</summary>
        public int2 CanyonDepth;

        /// <summary>World y of an absolute start: lowest and highest.</summary>
        public int2 CanyonStartY;

        /// <summary>Rock kept under the top of a column whose top lies below the water level.</summary>
        public int CanyonRoofUnderWater;

        // --- Cave carver (Minecraft's cave carver) -------------------------------------------------------------------
        /// <summary>Run the cave carver pass (density generator only).</summary>
        [MarshalAs(UnmanagedType.U1)] public bool Carver;

        /// <summary>Chance that a start cell of <see cref="CaveCarver.CellSize" /> blocks holds caves.</summary>
        public float CarverChance;

        /// <summary>Bound of the three nested rolls that give a cell's cave count (0 … bound − 1, most of them few).</summary>
        public int CarverBound;

        /// <summary>World y of a cave's start: lowest and highest.</summary>
        public int2 CarverY;

        /// <summary>Steps of a tunnel (one block each), up to a quarter fewer.</summary>
        public int CarverRange;

        /// <summary>Per-cave multipliers of the horizontal and the vertical radius: smallest and largest.</summary>
        public float2 CarverHorizontal, CarverVertical;

        /// <summary>The floor as a share of the vertical radius below the centre (−1 … 0): smallest and largest.</summary>
        public float2 CarverFloor;

        /// <summary>A room's vertical radius over its horizontal one: smallest and largest.</summary>
        public float2 CarverRoomYScale;

        /// <summary>Rock kept under the top of a column whose top lies below the water level.</summary>
        public int CarverRoofUnderWater;

        /// <summary>
        ///     The deep carver (DEC-574, Minecraft's <c>cave_extra_underground</c>): chance that a start cell holds deep caves,
        ///     with their own start rolls; 0 turns it off. Every other row is the main carver's.
        /// </summary>
        public float DeepCarverChance;

        /// <summary>World y of a deep cave's start: lowest and highest.</summary>
        public int2 DeepCarverY;

        /// <summary>
        ///     A canyon's path ends at the first sampled step within this many blocks of water (the preliminary surface
        ///     below the water level, or a river or swamp weight of at least <see cref="CanyonRiverWet" />); 0: canyons ignore water.
        /// </summary>
        public int CanyonWaterDistance;

        /// <summary>River or swamp weight from which a probe counts as wet.</summary>
        public float CanyonRiverWet;

        /// <summary>A canyon whose path ends before this many steps is not carved.</summary>
        public int CanyonMinLength;

        // --- Water in carved space -----------------------------------------------------------------------------------
        /// <summary>
        ///     The rock skin: smallest and largest distance every carver keeps from water (terrain water below the water
        ///     level, the sea caves), varied by a smooth noise; y 0: none. At most <c>WaterSkinPass.MaxReach</c>.
        /// </summary>
        public float2 WaterSkin;

        /// <summary>
        ///     Sea caves (<see cref="SeaCavePath" />): on or off, the chance of a candidate per region, the length and the
        ///     height range, and the water a node's column needs above its preliminary surface.
        /// </summary>
        [MarshalAs(UnmanagedType.U1)] public bool SeaCaves;

        public float SeaCaveChance;
        public int2 SeaCaveLength, SeaCaveHeight;
        public int SeaCaveMinWater;

        /// <summary>
        ///     The shaped sea caves (<see cref="SeaCaveSites" />): the chance that a steep coast on a cell's chord holds a surf
        ///     cave, that a surf cave gets a way inland, and that a fitting cell of the sea holds a blue hole or a grotto.
        /// </summary>
        public float SurfCaveChance, SurfCaveLinkChance, SeaHoleChance;

        /// <summary>
        ///     Floor pools (<c>FloorPoolPass</c>): on or off, the chance of a small candidate per 16 × 16 cell and of a large
        ///     one per chunk, and the lowest y a pool's water may reach.
        /// </summary>
        [MarshalAs(UnmanagedType.U1)] public bool FloorPools;

        public float FloorPoolChance, FloorPoolLargeChance;
        public int FloorPoolMinY;

        // --- Cave dressing (§10.19) ---------------------------------------------------------------------------------
        /// <summary>
        ///     The cave dressing (<see cref="CaveDressing" />): on or off; its rows (P6f, the order of the settings: the ones
        ///     near lava first, then floors before ceilings before walls within a biome) and the rock swap rows (P6b). Owned.
        /// </summary>
        [MarshalAs(UnmanagedType.U1)] public bool Dressing;

        [ReadOnly] public NativeArray<CaveDressDef> DressRows;
        [ReadOnly] public NativeArray<CaveSwapDef> SwapRows;

        /// <summary>
        ///     1 per voxel id the dressing and the swaps may replace: the rock and deep rock hosts that no biome puts on top or
        ///     under its top (AD-86, AD-116). Ids past its end are no host. Owned.
        /// </summary>
        [ReadOnly] public NativeArray<byte> DressHost;

        /// <summary>The cave decor (<see cref="CaveDecor" />). Owned.</summary>
        public CaveDecorConfig Decor;

        /// <summary>Horizontal size of the dressing's patch noise cells in blocks (half of it along y).</summary>
        public int DressPatchCell;

        /// <summary>Chance of the second small pool candidate per 16 × 16 cell that is kept only in a mossy cave.</summary>
        public float MossyPoolChance;

        /// <summary>A mossy pool's bed and rim, the top layer of an ice pool, the rimstone terraces' rims, the hot pools' sinter rims.</summary>
        public ushort PoolClay, PoolIce, RimstoneVoxel, SinterVoxel;

        /// <summary>How many times as often a geode whose origin lies in a volcanic cave cell is kept (1: as everywhere).</summary>
        public float VolcanicGeodeFactor;

        /// <summary>Chance of a rimstone terrace candidate per 16 × 16 cell.</summary>
        public float RimstoneChance;

        /// <summary>Chance per region of <see cref="Density.RiverStretchPass.Region" />² columns that the karst galleries within its circle carry a river; 0: none.</summary>
        public float RiverChance;

        /// <summary>The rows near a vent hold within this share of an active or dormant volcano's radius R from its centre.</summary>
        public float VentReach;

        // --- Ores and bedrock ---------------------------------------------------------------------------------------
        /// <summary>Ore rules in settings order; rules without an ore or host voxel are left out. Owned.</summary>
        [ReadOnly] public NativeArray<OreRuleDef> Ores;

        /// <summary>
        ///     Host class per voxel id for the host modes Rock and AnyRock: 0 none, <see cref="RockHost" />,
        ///     <see cref="DeepRockHost" />. Ids past its end are no host. Owned.
        /// </summary>
        [ReadOnly] public NativeArray<byte> HostClass;

        /// <summary>
        ///     Per voxel id the pale rock whose ores take their limestone version (<see cref="LimeOre" />): 0 none,
        ///     <see cref="LimeHost" /> a rock host (limestone), <see cref="LimeLens" /> a rock that is no host otherwise and takes only these
        ///     ores (the calcite and flowstone lenses). Ids past its end are none. Owned.
        /// </summary>
        [ReadOnly] public NativeArray<byte> LimeRock;

        /// <summary>The limestone version per voxel id of an ore or its deep ore; 0: none. Ids past its end have none. Owned.</summary>
        [ReadOnly] public NativeArray<ushort> LimeOre;

        public const byte LimeHost = 1;
        public const byte LimeLens = 2;

        public const byte RockHost = 1;
        public const byte DeepRockHost = 2;

        /// <summary>The deep rock layer: <see cref="DeepSlateHost" /> becomes <see cref="DeepSlateVoxel" /> at y ≤ DeepSlateFull, and up to a wavy border below DeepSlateTop. 0: off.</summary>
        public ushort DeepSlateVoxel;

        public ushort DeepSlateHost;
        public int DeepSlateTop;
        public int DeepSlateFull;

        /// <summary>Large ore veins (§10.6, Minecraft OreVeinifier): off when false. Noise frequencies are 1 / wavelength.</summary>
        [MarshalAs(UnmanagedType.U1)] public bool LargeVeins;

        public float VeinToggleFrequency;
        public float VeinRidgeFrequency;
        public float VeinGapFrequency;
        public float VeinToggleThreshold;
        public float VeinRidgeWidth;
        public float VeinSolidness;
        public float2 VeinRichness;
        public float VeinGapThreshold;
        public int VeinEdgeFade;

        /// <summary>The vein types of the positive (0) and negative (1) toggle side, and a third one on the side <see cref="VeinThirdPositive" /> picks.</summary>
        public LargeVeinDef VeinPositive, VeinNegative, VeinThird;

        [MarshalAs(UnmanagedType.U1)] public bool VeinThirdPositive;

        /// <summary>Share of a vein's ore voxels that become its raw block.</summary>
        public float VeinRawChance;

        /// <summary>Geodes (§10.6, Minecraft GeodeFeature): off when false or without crystals.</summary>
        [MarshalAs(UnmanagedType.U1)] public bool Geodes;

        public float GeodeChance;
        public int GeodeCellSize;
        public int GeodeMinY, GeodeMaxY;
        public float GeodeCrackChance;

        /// <summary>Up to four crystal kinds; <see cref="GeodeCrystalCount" /> of them are set.</summary>
        public VoxelIds4 GeodeCrystals;

        public int GeodeCrystalCount;
        public ushort GeodeMiddle, GeodeOuter;

        /// <summary>Share of a geode's hollow voxels at its crystal lining that hold a cluster.</summary>
        public float GeodeClusterChance;

        /// <summary>The crystal clusters' voxels as they sit on a face (<see cref="ClusterForms" />): one kind per geode crystal, then the crystal caves'; 0: none.</summary>
        [ReadOnly] public NativeArray<ushort> Clusters;

        public ushort BedrockVoxel;
        public float BedrockChance1;
        public float BedrockChance2;

        /// <summary>
        ///     Columns beyond a block a worm can carve into it from: the reach of its path plus its largest radius.
        ///     A chunk enumerates the worm start cells within this distance of its border.
        /// </summary>
        public int WormPadding => WormReach + (int)math.ceil(WormMaxRadius);

        public void Dispose(){
            if (Ores.IsCreated) Ores.Dispose();
            if (HostClass.IsCreated) HostClass.Dispose();
            if (LimeRock.IsCreated) LimeRock.Dispose();
            if (LimeOre.IsCreated) LimeOre.Dispose();
            if (DressRows.IsCreated) DressRows.Dispose();
            if (SwapRows.IsCreated) SwapRows.Dispose();
            if (DressHost.IsCreated) DressHost.Dispose();
            if (Clusters.IsCreated) Clusters.Dispose();
            Decor.Dispose();
        }
    }

    /// <summary>Burst mirror of a <see cref="CaveDressRow" />.</summary>
    public struct CaveDressDef{
        public byte Biome, Face, Depth, NearVent, NearLava, FromLava;
        public ushort Voxel;
        public float PatchMin, PatchMax, Chance;
    }

    /// <summary>Burst mirror of a <see cref="CaveSwapRow" />: its cell sizes, threshold, salt and the vent condition.</summary>
    public struct CaveSwapDef{
        public byte Biome, NearVent;
        public ushort Voxel;
        public int Cell, CellY;
        public float Threshold;
        public uint Salt;
    }

    /// <summary>Burst mirror of <see cref="CaveDecorSettings" />, as voxel ids (0: left out). Owns its arrays.</summary>
    public struct CaveDecorConfig{
        /// <summary>On: the settings' switch, the dressing and the density generator.</summary>
        [MarshalAs(UnmanagedType.U1)] public bool Enabled;

        [ReadOnly] public NativeArray<CaveSpeleothemDef> Speleothems;
        [ReadOnly] public NativeArray<CavePlantDef> Plants;

        /// <summary>
        ///     Per voxel id what may carry decor: bit k for the cave biome k (the dressing's rock hosts and the ores in every
        ///     one, the voxels its rows and swaps write in their own), <see cref="Host" /> for a rock host or an ore,
        ///     <see cref="Field" /> for the floors the column fields and the ash replace. Ids past its end carry none.
        /// </summary>
        [ReadOnly] public NativeArray<byte> Support;

        public const byte Host = 0x20, Field = 0x40;

        public float StoneColumnChance;

        public ushort GlowWorm;
        public float GlowColonyChance;
        public int2 GlowThreads;

        /// <summary>A drift's layer voxel with one layer, the first id of its heights (two layers; 0: only one height), its height count and its full block.</summary>
        public ushort DriftLayer, DriftTwoLayers, DriftBlock;

        public int DriftLayers;
        public float DriftChance;

        public ushort Column, Ash;
        public float ColumnPatchMin, AshPatchMin;

        /// <summary>
        ///     The soil and the roots under a tree over a mossy cave (<see cref="Density.TreeRoots" />): the piece in the middle, at
        ///     the ceiling and at the end; and the dolines' rock.
        /// </summary>
        public ushort RootSoil, Roots, RootsBase, RootsTip, DolineRock;

        /// <summary>The ground and the life of the sea caves.</summary>
        public SeaCaveDressConfig SeaCaves;

        /// <summary>A crystal cave's pale lining and the voxel of its beams (<see cref="Geology.CrystalDress" />).</summary>
        public ushort CrystalLining, Crystal;

        public void Dispose(){
            if (Speleothems.IsCreated) Speleothems.Dispose();
            if (Plants.IsCreated) Plants.Dispose();
            if (Support.IsCreated) Support.Dispose();
        }
    }

    /// <summary>Burst mirror of a <see cref="CaveSpeleothemRow" />: the pieces from the rock to the tip, standing and hanging.</summary>
    public struct CaveSpeleothemDef{
        public byte Biome, MaxRadius;
        public ushort Block;
        public VoxelIds4 Up, Down;
        public float ColumnChance, ClusterChance;
    }

    /// <summary>Burst mirror of a <see cref="CavePlantRow" />: the voxel as it stands with the rock at −z, −x, +z, +x (walls; elsewhere all alike).</summary>
    public struct CavePlantDef{
        public byte Biome, NearMouth, Place;
        public VoxelIds4 Voxels;
        public float PatchMin, PatchMax, Chance;
    }

    /// <summary>One side of the large ore veins, as voxel ids (0: none).</summary>
    public struct LargeVeinDef{
        public ushort Ore, DeepOre, Filler, Raw;
        public int MinY, MaxY;

        /// <summary>Share of filled voxels that are ore, at the region's edge (x) and in its core (y).</summary>
        public float2 Richness;

        /// <summary>The vein's biomes (bits of BiomeSet indices) and provinces (bits of <see cref="Geology.Province" />); both 0: everywhere.</summary>
        public uint BiomeMask;

        public uint Provinces;

        /// <summary>Blocks from a fault trace within which the vein is fully present (third vein; 0: none).</summary>
        public float FaultReach;

        public bool Active => Ore != 0 && MaxY >= MinY;
        public bool Filtered => BiomeMask != 0 || Provinces != 0;
    }

    /// <summary>Four voxel ids.</summary>
    public struct VoxelIds4{
        public ushort X, Y, Z, W;
        public ushort this[int i] => i switch{ 0 => X, 1 => Y, 2 => Z, _ => W };
    }

    /// <summary>Burst mirror of one ore rule.</summary>
    public struct OreRuleDef{
        /// <summary>The rule's number in every hash of its veins (<see cref="Settings.OreRule.Salt" />).</summary>
        public int Salt;

        public ushort Ore;
        public ushort Host;
        public int MinY;
        public int MaxY;

        /// <summary>Veins per cell; with an ore region the richest land's value, the rule's mean · (1 + <see cref="RegionStrength" />).</summary>
        public float VeinsPerCell;

        public int2 VeinSize;
        public OreShape Shape;

        /// <summary>The ore in deep rock (host mode Rock); 0: <see cref="Ore" />.</summary>
        public ushort DeepOre;

        public OreHosts Hosts;
        public OreDistribution Distribution;

        /// <summary>Share of the voxels next to air that are left out.</summary>
        public float AirExposureDiscard;

        /// <summary>Bit per BiomeSet index of the biomes a vein may start in; all bits set: every biome.</summary>
        public uint BiomeMask;

        /// <summary>The rule has a biome filter (not every bit of <see cref="BiomeMask" /> set).</summary>
        public bool FiltersBiomes => BiomeMask != uint.MaxValue;

        /// <summary>The preferred hosts (AD-70; 0 unused) and the chance a vein voxel is dropped in any other host; 0 (the default): no preference.</summary>
        public VoxelIds4 PreferHosts;

        public float PreferDrop;

        /// <summary>
        ///     The ore region (§10.6): 0 for none; else a vein is kept with the share (1 + Strength · clamp(noise · InvSpread, −1, 1))
        ///     / (1 + Strength) of the region noise at its cell's column (<see cref="OreVeins.RegionShare" />).
        /// </summary>
        public float RegionStrength;

        public float RegionInvWavelength, RegionInvSpread;

        /// <summary>Salt of the region noise: the same for every rule that names the same region row.</summary>
        public uint RegionSalt;

        /// <summary>The rule's veins vary by an ore region.</summary>
        public readonly bool HasRegion => RegionStrength > 0f;

        /// <summary>True when a vein voxel over <paramref name="host" /> at world <paramref name="p" /> stays (<see cref="PreferHosts" />).</summary>
        public readonly bool KeepsOn(ushort host, int3 p, uint seed){
            if (PreferDrop <= 0f) return true;
            if (host == PreferHosts.X || host == PreferHosts.Y || host == PreferHosts.Z || host == PreferHosts.W) return true;
            return Core.Hash.Hash01(p.x, p.y, p.z, seed + (uint)Salt * 0x9E3779B9u, Core.HashSalts.OrePrefer) >= PreferDrop;
        }
    }
}
