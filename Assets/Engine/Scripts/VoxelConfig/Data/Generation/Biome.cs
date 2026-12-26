using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.WorldGen.Flora;
using UnityEngine;

namespace Engine.Scripts.VoxelConfig.Data.Generation{
    /// <summary>
    ///     Defines a biome: surface blocks, its classification target in parameter space, its Biome-first
    ///     height parameters and its flora rules. Which biomes are active is decided by a <c>BiomeSet</c>, not by
    ///     the data package.
    /// </summary>
    [CreateAssetMenu(fileName = "BiomeDefinition", menuName = "Infinitile/Generation/Biome")]
    public class Biome : ScriptableObject{
        [SerializeField] public Voxel.Voxel TopBlock;

        [Tooltip("Top block of columns whose surface lies under water, so lake and sea floors carry no grass. "
                 + "Empty uses UnderBlock.")]
        [SerializeField] public Voxel.Voxel UnderwaterTopBlock;

        [SerializeField] public Voxel.Voxel UnderBlock;

        [SerializeField] public Voxel.Voxel StoneBlock;

        [Tooltip("Top block of dry columns colder than the freeze temperature (snow caps, snowy shores). "
                 + "Empty: the biome never takes snow.")]
        [SerializeField] public Voxel.Voxel SnowTopBlock;

        [Tooltip("The water surface over columns of this biome freezes to ice where it is colder than the freeze "
                 + "temperature. Off: the biome's water never freezes.")]
        [SerializeField] public bool FreezesWater;

        [Tooltip("Replaces the stone block in horizontal bands (WorldGenSettings strata). Empty: uniform stone.")]
        [SerializeField] public Voxel.Voxel StrataBlock;

        [Tooltip("Further band blocks (at most three): the bands then cycle through StrataBlock and these, from the "
                 + "bottom up. Empty: every band is the StrataBlock.")]
        [SerializeField] public Voxel.Voxel[] StrataPalette;

        [Tooltip("Forest floor: replaces the top block on dry columns where the tree density noise is high, so dense "
                 + "forest stands on its own ground (litter). Empty: none. Beaches, snow and underwater ground keep their blocks.")]
        [SerializeField] public Voxel.Voxel ForestFloorBlock;

        [Tooltip("Factor of the tree density noise (0…2, mean 1) from which the forest floor block lies. Higher: smaller patches.")]
        [Range(0f, 2f)] [SerializeField] public float ForestFloorDensity = 1.5f;

        [Tooltip("Meadow: replaces the top block on dry columns below the tree line (WorldGenSettings tree line), so a "
                 + "biome of bare stone carries grass and trees on its lower slopes and rock above. The meadow is soil "
                 + "for flora rules that need soil. Empty: none. Beaches, forest floor, snow and underwater ground keep their blocks.")]
        [SerializeField] public Voxel.Voxel MeadowBlock;

        [Tooltip("Top block of beach columns just above the water surface, and the two blocks under it. Beaches are "
                 + "patchy (WorldGenSettings beaches). Empty: the biome has no beaches.")]
        [SerializeField] public Voxel.Voxel BeachBlock;

        [Tooltip("Largest beach height in blocks: a beach covers columns whose top block lies up to this many blocks "
                 + "above the water surface, minus one; the beach noise scales it down per column.")]
        [Min(0)] [SerializeField] public int BeachHeight = 3;

        [Tooltip("Density generator: bare rock of steep slopes and of dry ground above the tree line (the surface rule slot "
                 + "@rock). Empty: those rules skip the biome.")]
        [SerializeField] public Voxel.Voxel RockBlock;

        [Tooltip("Density generator: the biome never takes snow or ice, whatever its temperature (hot biomes). Snow and ice "
                 + "read the surface biome, so both stop at the same border.")]
        [SerializeField] public bool NeverSnows;

        [Tooltip("WorldGen v2: the sea ice of this biome forms below its own temperature instead of the surface rules' "
                 + "iceTemperature (frozen oceans freeze from their band edge). The ice wobble still leaves open leads.")]
        [SerializeField] public bool OwnSeaIce;

        [Tooltip("WorldGen v2: the sea-ice temperature of this biome when Own Sea Ice is on.")]
        [Range(-1f, 1f)] [SerializeField] public float SeaIceTemperature = -0.58f;

        [Tooltip("WorldGen v2: with Own Sea Ice, the ice wobble is scaled by this factor: above 1 the open leads and "
                 + "polynyas grow wider and reach deeper into the cold part of the biome.")]
        [Range(0f, 5f)] [SerializeField] public float SeaIceWobble = 1f;

        // --- Classification target ------------------------------------------------------------------------------------

        [Range(0f, 1f)] [SerializeField] public float TargetHumidity = 0.5f;

        [Range(0f, 1f)] [SerializeField] public float TargetTemperature = 0.5f;

        [Range(0f, 1f)] [SerializeField] public float TargetContinental = 0.5f;

        [Tooltip("Target erosion E in [0,1]; low = rugged, high = flat.")]
        [Range(0f, 1f)] [SerializeField] public float TargetErosion = 0.5f;

        [Tooltip("Target peaks-and-valleys PV in [-1,1]; -1 = valley floor, +1 = peak.")]
        [Range(-1f, 1f)] [SerializeField] public float TargetPV;

        /// <summary>Target normalised height h in [0,1] (Terrain-first only). The serialized name is kept for existing assets.</summary>
        [Tooltip("Target normalised height h in [0,1]; only used by the Terrain-first classifier.")]
        [Range(0f, 1f)] [SerializeField] public float TargetHeight = 0.5f;

        [Tooltip("The target height is a floor: columns above it pay no height distance, only columns below it "
                 + "(Terrain-first only). On for a biome that may hold every height from its target up, so a "
                 + "neighbour with a higher target cannot win its summits by height alone.")]
        [SerializeField] public bool TargetHeightIsFloor;

        [Tooltip("Water biome: only columns under water may take this biome. v1 (Terrain-first): a dry column never "
                 + "classifies to it, the next nearest biome takes it. v2 (density): the dry-column rule gives a dry column "
                 + "of this biome the nearest land box. On for Ocean.")]
        [SerializeField] [UnityEngine.Serialization.FormerlySerializedAs("SubmergedOnly")]
        public bool IsUnderwaterBiome;

        // --- Biome-first height parameters ----------------------------------------------------------------------------

        [Tooltip("Base height Offset_b in blocks.")]
        [SerializeField] public float HeightOffset = 136f;

        [Tooltip("Overall detail amplitude in blocks; multiplied with OctaveWeights to give a_{b,i}.")]
        [SerializeField] public float HeightAmplitude = 6f;

        [Tooltip("Relative weight per detail octave (512, 256, 128, 64, 32, 16 blocks). Missing entries count as 0.")]
        [SerializeField] public float[] OctaveWeights ={ 1f, 0.6f, 0.3f, 0.12f, 0.05f, 0.02f };

        [Tooltip("Jaggedness J_b: amplitude of the peak noise in blocks.")]
        [SerializeField] public float Jaggedness;

        // --- WorldGen v2 layout ---------------------------------------------------------------------------------------

        // §6.1
        [Tooltip("Density generator: the parameter boxes that place this biome. Boxes of one data source must not " +
                 "overlap; a point in no box takes the nearest box. v1 ignores them.")]
        [SerializeField] public List<Engine.Scripts.WorldGen.Biomes.BiomeBox> Boxes = new();

        // --- Flora ----------------------------------------------------------------------------------------------------

        [Tooltip("Flora rules of this biome; evaluated in order, probabilities are cumulative.")]
        [SerializeField] public List<FloraRule> FloraRules = new();

        [SerializeField] public Color RepresentativeColor = Color.magenta;

        // --- Water ----------------------------------------------------------------------------------------------------

        [Tooltip("Colour of a biome-tinted liquid's surface (water) over this biome; blended over about 16 blocks at the border; keep the biomes close to one blue.")]
        [SerializeField] public Color WaterColor = DefaultWaterColor;

        [Tooltip("Underwater fog colour in a biome-tinted liquid over this biome, before the sky light.")]
        [SerializeField] public Color WaterFogColor = DefaultWaterFogColor;

        /// <summary>Water colour of a new biome, and of a missing one.</summary>
        public static readonly Color DefaultWaterColor = new(0.24f, 0.46f, 0.86f);

        /// <summary>Underwater fog colour of a new biome, and of a missing one.</summary>
        public static readonly Color DefaultWaterFogColor = new(0.11f, 0.44f, 0.85f);

        // --- Grass and plants -----------------------------------------------------------------------------------------

        // DEC-122
        [Tooltip("Mean colour of the biome-tinted grass (grass block tops and side bands) in this biome; blended over about 16 blocks at the border.")]
        [SerializeField] public Color GrassColor = DefaultGrassColor;

        [Tooltip("Mean colour of the biome-tinted plants (grass tufts, tall grass, ferns, reeds) in this biome; blended like the grass.")]
        [SerializeField] public Color FoliageColor = DefaultFoliageColor;

        // DEC-206
        [Tooltip("Mean colour of the biome-tinted leaf litter (std:LitterLeaves) in this biome; blended like the grass.")]
        [SerializeField] public Color LitterColor = DefaultLitterColor;

        // --- Air fog (AD-186) --------------------------------------------------------------------------------------------

        [Tooltip("Colour of this biome's own air fog, before the sky light; blended with the biomes around the camera.")]
        [SerializeField] public Color FogColor = DefaultFogColor;

        [Tooltip("Density of this biome's own air fog per block around the camera (0 = none, the horizon fog only); 0.012 hides about half at 60 blocks.")]
        [Min(0f)] [SerializeField] public float FogDensity;

        /// <summary>Air fog colour of a new biome, and of a missing one: a pale grey mist.</summary>
        public static readonly Color DefaultFogColor = new(0.8f, 0.84f, 0.84f);

        /// <summary>Grass colour of a new biome, and of a missing one (Plains, #7cc24a).</summary>
        public static readonly Color DefaultGrassColor = new(0x7c / 255f, 0xc2 / 255f, 0x4a / 255f);

        /// <summary>Plant colour of a new biome, and of a missing one (Plains, #6aae3a).</summary>
        public static readonly Color DefaultFoliageColor = new(0x6a / 255f, 0xae / 255f, 0x3a / 255f);

        /// <summary>Leaf litter colour of a new biome, and of a missing one: the brown broadleaf litter of DEC-201.</summary>
        public static readonly Color DefaultLitterColor = new(0.595f, 0.409f, 0.294f);

        public BiomeDef ToStruct(VoxelRegistry voxelRegistry){
            return ToStruct(v => voxelRegistry.GetIdOrThrow(v.GetFullName()));
        }

        /// <summary>Conversion with block ids from <paramref name="voxelId" /> (the registry, or a test's own table).</summary>
        public BiomeDef ToStruct(Func<Voxel.Voxel, ushort> voxelId){
            if (!TopBlock || !UnderBlock || !StoneBlock)
                throw new InvalidOperationException($"Biome {name}: TopBlock, UnderBlock and StoneBlock must be set");
            BiomeDef def = ToStruct();
            def.topBlock = voxelId(TopBlock);
            def.underwaterTopBlock = voxelId(UnderwaterTopBlock ? UnderwaterTopBlock : UnderBlock);
            def.underBlock = voxelId(UnderBlock);
            def.stoneBlock = voxelId(StoneBlock);
            def.snowTopBlock = SnowTopBlock ? voxelId(SnowTopBlock) : (ushort)0;
            def.forestFloorBlock = ForestFloorBlock ? voxelId(ForestFloorBlock) : (ushort)0;
            def.meadowBlock = MeadowBlock ? voxelId(MeadowBlock) : (ushort)0;
            def.strataBlock = StrataBlock ? voxelId(StrataBlock) : (ushort)0;
            // The band palette: the strata block first, then the further blocks that are set.
            def.strataCount = StrataBlock ? (byte)1 : (byte)0;
            if (StrataBlock && StrataPalette != null)
                foreach (Voxel.Voxel band in StrataPalette){
                    if (!band || def.strataCount >= BiomeDef.MaxStrataBlocks) continue;
                    ushort id = voxelId(band);
                    switch (def.strataCount++){
                        case 1: def.strataBlock1 = id; break;
                        case 2: def.strataBlock2 = id; break;
                        default: def.strataBlock3 = id; break;
                    }
                }

            def.beachBlock = BeachBlock ? voxelId(BeachBlock) : (ushort)0;
            def.rockBlock = RockBlock ? voxelId(RockBlock) : (ushort)0;
            return def;
        }

        /// <summary>Conversion without block ids (tests, preview). Flora rule ranges are assigned by the config builder.</summary>
        public BiomeDef ToStruct(){
            return new BiomeDef{
                targetHumidity = TargetHumidity,
                targetTemperature = TargetTemperature,
                targetContinental = TargetContinental,
                targetErosion = TargetErosion,
                targetPV = TargetPV,
                targetElevation = TargetHeight,
                elevationIsFloor = TargetHeightIsFloor ? (byte)1 : (byte)0,
                isUnderwaterBiome = IsUnderwaterBiome ? (byte)1 : (byte)0,
                heightOffset = HeightOffset,
                heightAmplitude = HeightAmplitude,
                jaggedness = Jaggedness,
                floraRuleStart = 0,
                floraRuleCount = 0,
                // Plants need solid ground; the mesh layer of the top block decides, no registry needed.
                floraGround = TopBlock && TopBlock.meshLayer == Mesh.MeshLayer.Solid ? (byte)1 : (byte)0,
                // Bare stone: the top block is the stone block itself.
                soilGround = TopBlock && TopBlock != StoneBlock ? (byte)1 : (byte)0,
                meadowGround = MeadowBlock ? (byte)1 : (byte)0,
                freezesWater = FreezesWater ? (byte)1 : (byte)0,
                neverSnows = NeverSnows ? (byte)1 : (byte)0,
                ownSeaIce = OwnSeaIce ? (byte)1 : (byte)0,
                seaIceTemperature = SeaIceTemperature,
                seaIceWobbleExtra = OwnSeaIce ? SeaIceWobble - 1f : 0f,
                forestFloorDensity = ForestFloorDensity,
                beachHeight = BeachBlock ? (byte)Mathf.Clamp(BeachHeight, 0, 255) : (byte)0,
                beachFloraGround = BeachBlock && BeachBlock.meshLayer == Mesh.MeshLayer.Solid ? (byte)1 : (byte)0
            };
        }

        /// <summary>
        ///     Burst mirror of a biome. The per-octave coefficients live in <c>WorldGenConfig.OctaveCoefficients</c>,
        ///     the flora rules in a flattened rule array addressed by <see cref="floraRuleStart" />.
        /// </summary>
        public struct BiomeDef : IDisposable{
            public ushort topBlock;

            /// <summary>Top block of a column whose upper neighbour is water; 0 keeps <see cref="topBlock" />.</summary>
            public ushort underwaterTopBlock;

            public ushort underBlock;
            public ushort stoneBlock;

            /// <summary>Top block of a snow-covered dry column; 0 = the biome takes no snow.</summary>
            public ushort snowTopBlock;

            /// <summary>1 when the water surface over the biome's columns may freeze to ice.</summary>
            public byte freezesWater;

            /// <summary>Most blocks a band palette holds.</summary>
            public const int MaxStrataBlocks = 4;

            /// <summary>Block of the strata bands in the stone (the first of the palette); 0 = uniform stone.</summary>
            public ushort strataBlock;

            /// <summary>Further blocks of the band palette, used up to <see cref="strataCount" />.</summary>
            public ushort strataBlock1, strataBlock2, strataBlock3;

            /// <summary>Number of blocks the bands cycle through; 0 or 1 = every band is <see cref="strataBlock" />.</summary>
            public byte strataCount;

            /// <summary>Top block of a beach column and the two blocks under it; 0 without a registry.</summary>
            public ushort beachBlock;

            /// <summary>Top block of dry columns in dense forest (<c>SurfaceCover.IsForestFloor</c>); 0 = none.</summary>
            public ushort forestFloorBlock;

            /// <summary>Tree density factor from which the forest floor block lies.</summary>
            public float forestFloorDensity;

            /// <summary>Top block of dry columns below the tree line (<c>SurfaceCover.IsMeadow</c>); 0 = none, or no registry.</summary>
            public ushort meadowBlock;

            /// <summary>1 when the biome has a meadow block: its dry columns below the tree line are soil.</summary>
            public byte meadowGround;

            /// <summary>Largest beach height h_b,max in blocks; 0 = the biome has no beaches.</summary>
            public byte beachHeight;

            /// <summary>1 when the beach block is solid ground that carries plants.</summary>
            public byte beachFloraGround;

            /// <summary>WorldGen v2: bare rock of steep and high ground (surface rule slot @rock); 0 = none.</summary>
            public ushort rockBlock;

            /// <summary>WorldGen v2: 1 when the biome never takes snow or ice.</summary>
            public byte neverSnows;

            /// <summary>WorldGen v2: 1 when the sea ice forms below <see cref="seaIceTemperature" /> instead of the rules' limit.</summary>
            public byte ownSeaIce;

            public float seaIceTemperature;

            /// <summary>WorldGen v2: the sea ice's wobble factor minus 1 (0 without an own sea ice, so a default def keeps the wobble).</summary>
            public float seaIceWobbleExtra;

            /// <summary>WorldGen v2: the factor on the ice wobble of the sea ice.</summary>
            public readonly float SeaIceWobble => 1f + seaIceWobbleExtra;

            public float targetHumidity;
            public float targetTemperature;
            public float targetContinental;
            public float targetErosion;
            public float targetPV;

            /// <summary>Target normalised height h in [0,1].</summary>
            public float targetElevation;

            /// <summary>1 when <see cref="targetElevation" /> is a floor: no height distance above it.</summary>
            public byte elevationIsFloor;

            /// <summary>1 when only submerged columns may take this biome (<see cref="Biome.IsUnderwaterBiome" />).</summary>
            public byte isUnderwaterBiome;

            public float heightOffset;
            public float heightAmplitude;
            public float jaggedness;
            public int floraRuleStart;
            public int floraRuleCount;

            /// <summary>1 when the top block is solid ground that carries plants.</summary>
            public byte floraGround;

            /// <summary>1 when the top block is soil (not the biome's stone block): ground for flora rules that need soil.</summary>
            public byte soilGround;

            /// <summary>1 when a flora rule of the biome follows a density noise: its intervals are computed per column.</summary>
            public byte floraDensity;

            /// <summary>
            ///     How many rules at the end of the biome's list join the species roll only at the shore: its bank rules, in a
            ///     biome whose rules sum above 1, so they take no room from the other plants away from the water. 0 for none.
            /// </summary>
            public int floraShoreRules;

            /// <summary>
            ///     Block of strata band number <paramref name="band" /> (<c>SurfaceCover.StrataBand</c>, any integer):
            ///     the palette repeats from the bottom up.
            /// </summary>
            public readonly ushort StrataBlockOf(int band){
                if (strataCount <= 1) return strataBlock;
                int i = band % strataCount;
                if (i < 0) i += strataCount;
                return i switch{
                    0 => strataBlock,
                    1 => strataBlock1,
                    2 => strataBlock2,
                    _ => strataBlock3
                };
            }

            public void Dispose(){ }
        }
    }
}
