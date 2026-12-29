using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.WorldGen.Flora;
using UnityEngine;

namespace Engine.Scripts.VoxelConfig.Data.Generation{
    /// <summary>
    ///     Defines a biome: its blocks, the parameter boxes that place it, its flora rules and its colours. Which biomes
    ///     are active is decided by a <c>BiomeSet</c>, not by the data package.
    /// </summary>
    [CreateAssetMenu(fileName = "BiomeDefinition", menuName = "Infinitile/Generation/Biome")]
    public class Biome : ScriptableObject{
        [SerializeField] public Voxel.Voxel TopBlock;

        [Tooltip("Top block of columns whose surface lies under water, so lake and sea floors carry no grass. "
                 + "Empty uses UnderBlock.")]
        [SerializeField] public Voxel.Voxel UnderwaterTopBlock;

        [SerializeField] public Voxel.Voxel UnderBlock;

        [SerializeField] public Voxel.Voxel StoneBlock;

        [Tooltip("Top block of dry columns under snow (snow caps, snowy shores). Empty: the snow block of the surface rules.")]
        [SerializeField] public Voxel.Voxel SnowTopBlock;

        [Tooltip("A rock this biome has beside its stone block, for example its bands of terracotta: a volcano's cone replaces it like the stone. "
                 + "Empty: none.")]
        [SerializeField] public Voxel.Voxel StrataBlock;

        [Tooltip("Further rocks like the strata block (at most three).")]
        [SerializeField] public Voxel.Voxel[] StrataPalette;

        [Tooltip("Forest floor: replaces the top block on dry columns where the tree density noise is high, so dense "
                 + "forest stands on its own ground (litter). Empty: none. Beaches, snow and underwater ground keep their blocks.")]
        [SerializeField] public Voxel.Voxel ForestFloorBlock;

        [Tooltip("Factor of the tree density noise (0…2, mean 1) from which the forest floor block lies. Higher: smaller patches.")]
        [Range(0f, 2f)] [SerializeField] public float ForestFloorDensity = 1.5f;

        [Tooltip("Meadow: replaces the top block on dry columns below the tree line (surface rules), so a "
                 + "biome of bare stone carries grass and trees on its lower slopes and rock above. The meadow is soil "
                 + "for flora rules that need soil. Empty: none. Beaches, forest floor, snow and underwater ground keep their blocks.")]
        [SerializeField] public Voxel.Voxel MeadowBlock;

        [Tooltip("Top block of beach columns just above the water surface, and the two blocks under it. Beaches are "
                 + "patchy (surface rules). Empty: the biome has no beaches.")]
        [SerializeField] public Voxel.Voxel BeachBlock;

        [Tooltip("Largest beach height in blocks: a beach covers columns whose top block lies up to this many blocks "
                 + "above the water surface, minus one; the beach noise scales it down per column.")]
        [Min(0)] [SerializeField] public int BeachHeight = 3;

        [Tooltip("Bare rock of steep slopes and of dry ground above the tree line (the surface rule slot "
                 + "@rock). Empty: those rules skip the biome.")]
        [SerializeField] public Voxel.Voxel RockBlock;

        [Tooltip("The biome never takes snow or ice, whatever its temperature (hot biomes). Snow and ice "
                 + "read the surface biome, so both stop at the same border.")]
        [SerializeField] public bool NeverSnows;

        [Tooltip("The sea ice of this biome forms below its own temperature instead of the surface rules' "
                 + "iceTemperature (frozen oceans freeze from their band edge). The ice wobble still leaves open leads.")]
        [SerializeField] public bool OwnSeaIce;

        [Tooltip("The sea-ice temperature of this biome when Own Sea Ice is on.")]
        [Range(-1f, 1f)] [SerializeField] public float SeaIceTemperature = -0.58f;

        [Tooltip("With Own Sea Ice, the ice wobble is scaled by this factor: above 1 the open leads and "
                 + "polynyas grow wider and reach deeper into the cold part of the biome.")]
        [Range(0f, 5f)] [SerializeField] public float SeaIceWobble = 1f;

        [Tooltip("Water biome: only columns under water may take this biome. A dry column of it takes the nearest land box. On for the oceans.")]
        [SerializeField] [UnityEngine.Serialization.FormerlySerializedAs("SubmergedOnly")]
        public bool IsUnderwaterBiome;

        // --- Layout ---------------------------------------------------------------------------------------------------

        // §6.1
        [Tooltip("The parameter boxes that place this biome. Boxes of one data source must not " +
                 "overlap; a point in no box takes the nearest box.")]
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
            int bands = 1;
            if (StrataBlock && StrataPalette != null)
                foreach (Voxel.Voxel band in StrataPalette){
                    if (!band || bands >= BiomeDef.MaxStrataBlocks) continue;
                    ushort id = voxelId(band);
                    switch (bands++){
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
                floraRuleStart = 0,
                floraRuleCount = 0,
                // Plants need solid ground; the mesh layer of the top block decides, no registry needed.
                floraGround = TopBlock && TopBlock.meshLayer == Mesh.MeshLayer.Solid ? (byte)1 : (byte)0,
                meadowGround = MeadowBlock ? (byte)1 : (byte)0,
                neverSnows = NeverSnows ? (byte)1 : (byte)0,
                ownSeaIce = OwnSeaIce ? (byte)1 : (byte)0,
                seaIceTemperature = SeaIceTemperature,
                seaIceWobbleExtra = OwnSeaIce ? SeaIceWobble - 1f : 0f,
                forestFloorDensity = ForestFloorDensity,
                beachHeight = BeachBlock ? (byte)Mathf.Clamp(BeachHeight, 0, 255) : (byte)0
            };
        }

        /// <summary>
        ///     Burst mirror of a biome. The flora rules lie in a flattened rule array addressed by <see cref="floraRuleStart" />.
        /// </summary>
        public struct BiomeDef : IDisposable{
            public ushort topBlock;

            /// <summary>Top block of a column whose upper neighbour is water; 0 keeps <see cref="topBlock" />.</summary>
            public ushort underwaterTopBlock;

            public ushort underBlock;
            public ushort stoneBlock;

            /// <summary>Top block of a snow-covered dry column; 0 = the snow block of the surface rules.</summary>
            public ushort snowTopBlock;

            /// <summary>Most blocks a band palette holds.</summary>
            public const int MaxStrataBlocks = 4;

            /// <summary>First block of the biome's own rock bands; 0 = none.</summary>
            public ushort strataBlock;

            /// <summary>Further blocks of the bands; 0 = none.</summary>
            public ushort strataBlock1, strataBlock2, strataBlock3;

            /// <summary>Top block of a beach column and the two blocks under it; 0 without a registry.</summary>
            public ushort beachBlock;

            /// <summary>Top block of dry columns in dense forest; 0 = none.</summary>
            public ushort forestFloorBlock;

            /// <summary>Tree density factor from which the forest floor block lies.</summary>
            public float forestFloorDensity;

            /// <summary>Top block of dry columns below the tree line; 0 = none, or no registry.</summary>
            public ushort meadowBlock;

            /// <summary>1 when the biome has a meadow block, also without a registry.</summary>
            public byte meadowGround;

            /// <summary>Largest beach height h_b,max in blocks; 0 = the biome has no beaches.</summary>
            public byte beachHeight;

            /// <summary>Bare rock of steep and high ground (surface rule slot @rock); 0 = none.</summary>
            public ushort rockBlock;

            /// <summary>1 when the biome never takes snow or ice.</summary>
            public byte neverSnows;

            /// <summary>1 when the sea ice forms below <see cref="seaIceTemperature" /> instead of the rules' limit.</summary>
            public byte ownSeaIce;

            public float seaIceTemperature;

            /// <summary>The sea ice's wobble factor minus 1 (0 without an own sea ice, so a default def keeps the wobble).</summary>
            public float seaIceWobbleExtra;

            /// <summary>The factor on the ice wobble of the sea ice.</summary>
            public readonly float SeaIceWobble => 1f + seaIceWobbleExtra;

            public int floraRuleStart;
            public int floraRuleCount;

            /// <summary>1 when the top block is solid ground that carries plants.</summary>
            public byte floraGround;

            /// <summary>1 when a flora rule of the biome follows a density noise: its intervals are computed per column.</summary>
            public byte floraDensity;

            /// <summary>
            ///     How many rules at the end of the biome's list join the species roll only at the shore: its bank rules, in a
            ///     biome whose rules sum above 1, so they take no room from the other plants away from the water. 0 for none.
            /// </summary>
            public int floraShoreRules;

            public void Dispose(){ }
        }
    }
}
