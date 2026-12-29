using System;
using System.Runtime.InteropServices;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Blending;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Flora;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     Burst-side mirror of <see cref="WorldGenSettings" />: enums, floats and flattened NativeArrays,
    ///     read-only inside jobs. Built by <see cref="WorldGenSettings.ToConfig" />.
    ///     <para>
    ///         Ownership: every container in this struct is created by <c>ToConfig</c> for this instance and
    ///         released by <see cref="Dispose" />, which <c>GeneratorConfig.Dispose</c> calls. Nothing here is a view
    ///         of registry memory. A default instance (<see cref="IsCreated" /> false) owns nothing and may be disposed,
    ///         but it cannot travel inside a job struct (the job safety system rejects unconstructed containers), so
    ///         every job-carried config comes from <c>ToConfig</c>.
    ///     </para>
    /// </summary>
    public struct WorldGenConfig : IDisposable{
        /// <summary>World seed as the hash functions take it.</summary>
        public uint Seed;

        /// <summary>Stone of the fill before the surface rules and the strata; the first biome's stone block when not set.</summary>
        public ushort DensityStoneVoxel;

        // --- Blending -----------------------------------------------------------------------------------------------
        public BlendMethod MaterialMethod;

        /// <summary>The kernel of <see cref="BlendMethod.DistanceBlend" />; not created for <see cref="BlendMethod.None" />.</summary>
        public KernelSet MaterialKernel;

        /// <summary>Taps of <see cref="MaterialKernel" />; empty when unused. Owned.</summary>
        [ReadOnly] public NativeArray<KernelTap> MaterialTaps;

        // --- Water --------------------------------------------------------------------------------------------------
        /// <summary>
        ///     Water surface level in world Y: water fills y &lt; WaterLevel. Mirrors
        ///     <c>WorldGenSettings.WaterLevel</c> for the flora conditions.
        /// </summary>
        public int WaterLevel;

        /// <summary>Voxel id of the water that fills the columns up to <see cref="WaterLevel" />.</summary>
        public ushort WaterVoxel;

        /// <summary>Voxel id of the frozen water surface.</summary>
        public ushort IceVoxel;

        // --- Flora density noises (FloraPlacement) ------------------------------------------------------------------
        /// <summary>Wavelength in blocks of each flora density noise, indexed by <see cref="FloraDensity" />.</summary>
        public float4 FloraDensityWavelength;

        /// <summary>Contrast c of each density noise: its factor is clamp(1 + c · D, 0, 2) for the noise D in −1…1.</summary>
        public float4 FloraDensityContrast;

        /// <summary>Active biomes in BiomeSet order. Owned.</summary>
        [ReadOnly] public NativeArray<Biome.BiomeDef> Biomes;

        /// <summary>
        ///     The merged biome layout with its compiled lookups and the blocks per biome id (§6). Owned.
        /// </summary>
        public Engine.Scripts.WorldGen.Biomes.BiomeLayoutData Layout;

        /// <summary>
        ///     The compiled surface rules (§7, §8), attached by the chunk scheduler (or a test) once the noise graph is
        ///     compiled (<see cref="Engine.Scripts.WorldGen.Surface.SurfaceRuleCompiler" />). Owned; empty before
        ///     attaching, and then P5 fills stone and water only.
        /// </summary>
        public Engine.Scripts.WorldGen.Surface.SurfaceRules SurfaceRules;

        // --- Flora -------------------------------------------------------------------------------------------------
        /// <summary>r_tree: spacing radius of structure and stack species (default 3); tree variants have their own.</summary>
        public int TreeSpacingRadius;

        /// <summary>Largest horizontal reach of a multi-block species from its anchor column (canopy, branches, lean).</summary>
        public int FloraReach;

        /// <summary>Largest spacing radius of any multi-block species (<see cref="TreeSpacingRadius" /> or a variant's).</summary>
        public int FloraSpacingMax;

        /// <summary>
        ///     Columns a chunk evaluates beyond its border for multi-block flora: <see cref="FloraReach" /> +
        ///     <see cref="FloraSpacingMax" />, 0 when no biome has a multi-block rule.
        /// </summary>
        public int FloraPadding;

        /// <summary>True when a flora rule grows only in the foot belt: the chunk job then computes the foot field per chunk.</summary>
        [MarshalAs(UnmanagedType.U1)] public bool FloraFootBelt;

        /// <summary>
        ///     The dead-tree rule's index in <see cref="FloraRules" /> plus one, 0 for none: the snags the geothermal fields
        ///     stand where they drop a tree (§10.18, DEC-858). In no biome's range; only the fields pick it.
        /// </summary>
        public int FloraDeadTree;

        /// <summary>
        ///     The palm rule's index in <see cref="FloraRules" /> plus one, 0 for none: the trees of a sea island whose column
        ///     lies in one of <see cref="FloraPalmBiomes" /> (§10.18, DEC-869). In no biome's range; only the islands pick it.
        /// </summary>
        public int FloraPalm;

        /// <summary>The active biomes (bit per index) in which a sea island's trees become palms.</summary>
        public uint FloraPalmBiomes;

        /// <summary>
        ///     The biomes (bit per biome index) in which a sea island keeps only <see cref="Geology.IslandShapes.SparseKeep" />
        ///     of its trees (§10.18, DEC-869): the cold seas' island biome.
        /// </summary>
        public uint FloraSparseBiomes;

        /// <summary>Flora rules of every active biome, addressed by <c>BiomeDef.floraRuleStart/floraRuleCount</c>. Owned.</summary>
        [ReadOnly] public NativeArray<FloraRuleDef> FloraRules;

        /// <summary>Structure species, indexed by <see cref="FloraRuleDef.Structure" />. Owned.</summary>
        [ReadOnly] public NativeArray<FloraStructureDef> FloraStructures;

        /// <summary>Voxels of every structure in <see cref="FloraStructures" />. Owned.</summary>
        [ReadOnly] public NativeArray<FloraVoxel> FloraVoxels;

        /// <summary>Tree species, indexed by <see cref="FloraRuleDef.Tree" />. Owned.</summary>
        [ReadOnly] public NativeArray<TreeSpeciesDef> TreeSpecies;

        /// <summary>Variants of every species in <see cref="TreeSpecies" />. Owned.</summary>
        [ReadOnly] public NativeArray<TreeVariantDef> TreeVariants;

        /// <summary>The template plants (§11.5), indexed by <see cref="FloraRuleDef.TemplateSet" />. Owned.</summary>
        public PlantTemplateConfig Templates;

        /// <summary>
        ///     Replace class (<see cref="FloraVoxelClass" />) per voxel id for the flora voxels; id 0 is air, ids not
        ///     covered (terrain, water) count as solid. Owned.
        /// </summary>
        [ReadOnly] public NativeArray<byte> VoxelClasses;

        /// <summary>
        ///     The plant ground (<see cref="VoxelConfig.Data.Voxel.VoxelPlantGround" />, Auto resolved) per voxel id, for the
        ///     flora (§11.4); empty or not created: every block counts as soil. Owned; set by the chunk scheduler
        ///     or a fixture with <see cref="PlantGroundTable.Create" />.
        /// </summary>
        [ReadOnly] public NativeArray<byte> PlantGround;

        /// <summary>Caves, lava, ores and the bedrock floor. Owns its ore rules.</summary>
        public CaveConfig Caves;

        /// <summary>
        ///     The feature rows (§10.11). Owned. Their conditions are bound to the noise graph by the
        ///     chunk scheduler (or a tool) with <see cref="Geology.FeatureList.Bind" />; unbound, the chunks list no features.
        /// </summary>
        public Geology.FeatureConfig Features;

        /// <summary>
        ///     The strata rules (§10.10). Owned. Bound to the noise graph like <see cref="Features" />
        ///     (<see cref="Geology.Strata.Bind" />); unbound, P6b writes nothing.
        /// </summary>
        public Geology.StrataConfig Strata;

        /// <summary>The land volcanoes' cone rock and nests (§10.18). Owned; empty without a registry.</summary>
        public Geology.VolcanoBodyConfig VolcanoBody;

        /// <summary>The volcanoes' surface dress (§10.18); empty without a registry.</summary>
        public Geology.VolcanoDressConfig VolcanoDress;

        /// <summary>The deep sea's vent fields' rock (§10.18); empty without a registry.</summary>
        public Geology.VentDressConfig VentDress;

        /// <summary>True when at least one active biome has a flora rule.</summary>
        public readonly bool HasFlora => FloraRules.IsCreated && FloraRules.Length > 0;

        /// <summary>Replace class of the voxel <paramref name="id" /> for flora stamping.</summary>
        public readonly byte VoxelClassOf(ushort id){
            if (id == 0) return FloraVoxelClass.Air;
            return id < VoxelClasses.Length ? VoxelClasses[id] : FloraVoxelClass.Solid;
        }

        /// <summary>The plant ground of the voxel <paramref name="id" />: soil when the table is missing or empty, none for air and unknown ids.</summary>
        public readonly byte PlantGroundOf(ushort id){
            if (!PlantGround.IsCreated || PlantGround.Length == 0) return (byte)VoxelConfig.Data.Voxel.VoxelPlantGround.Soil;
            return id != 0 && id < PlantGround.Length ? PlantGround[id] : (byte)VoxelConfig.Data.Voxel.VoxelPlantGround.None;
        }

        /// <summary>Number of active biomes.</summary>
        public readonly int BiomeCount => Biomes.IsCreated ? Biomes.Length : 0;

        /// <summary>False for a default instance; true for <c>ToConfig</c> results.</summary>
        public bool IsCreated => Biomes.IsCreated;

        public void Dispose(){
            if (Biomes.IsCreated) Biomes.Dispose();
            if (MaterialTaps.IsCreated) MaterialTaps.Dispose();
            if (FloraRules.IsCreated) FloraRules.Dispose();
            if (FloraStructures.IsCreated) FloraStructures.Dispose();
            if (FloraVoxels.IsCreated) FloraVoxels.Dispose();
            if (TreeSpecies.IsCreated) TreeSpecies.Dispose();
            if (TreeVariants.IsCreated) TreeVariants.Dispose();
            Templates.Dispose();
            if (VoxelClasses.IsCreated) VoxelClasses.Dispose();
            if (PlantGround.IsCreated) PlantGround.Dispose();
            Caves.Dispose();
            Features.Dispose();
            Strata.Dispose();
            VolcanoBody.Dispose();
            Layout.Dispose();
            SurfaceRules.Dispose();
        }
    }
}
