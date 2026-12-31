using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Registry;
using Unity.Collections;
using UnityEngine;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     World-generation settings beside the noise graph and the surface rules: water, the biome blend, flora
    ///     density, caves and ores, the geology and the active <see cref="BiomeSet" />. <see cref="ToConfig" /> builds the
    ///     Burst mirror (<see cref="WorldGenConfigBuilder" />), <see cref="ToCanonicalJson()" /> the experiment manifest
    ///     (<see cref="WorldGenSettingsJson" />).
    /// </summary>
    [CreateAssetMenu(fileName = "WorldGenSettings", menuName = "Voxel/WorldGenSettings", order = 0)]
    public class WorldGenSettings : ScriptableObject{
        [Header("Terrain")]
        [Tooltip("The stone the terrain is filled with before the surface rules and the rock layers; empty takes the first biome's stone block.")]
        public VoxelConfig.Data.Voxel.Voxel DensityStoneVoxel;

        [Header("Blending")]
        [Tooltip("How the blocks of two biomes meet: None is a hard border, DistanceBlend mixes them over the blend width.")]
        public BlendMethod MaterialMethod = BlendMethod.None;

        [Tooltip("Width of the DistanceBlend in blocks; at most 32.")]
        public float MaterialBlendWidth = 32f;

        /// <summary>The shipped water level; also the default of the column samplers' wetness test (AD-40).</summary>
        public const int DefaultWaterLevel = 127;

        [Header("Water")]
        [Tooltip("Water surface level in world Y. Water fills every column up to this level.")]
        public int WaterLevel = DefaultWaterLevel;

        [Tooltip("Voxel that fills every column up to the water level.")]
        public VoxelConfig.Data.Voxel.Voxel WaterVoxel;

        [Tooltip("Voxel of the frozen water surface.")]
        public VoxelConfig.Data.Voxel.Voxel IceVoxel;

        [Header("Vegetation")]
        [Tooltip("r_tree: anchors of multi-block flora (trees, cacti) are at least this many blocks apart (default 3).")]
        [Min(0)]
        public int TreeSpacingRadius = 3;

        [Header("Flora density")]
        [Tooltip("Flora rules with a density influence cluster into groves and patches, with clearings between them. "
                 + "Off: every rule is spread evenly.")]
        public bool FloraDensityNoise = true;

        [Tooltip("Wavelength of the Trees density noise in blocks: the size of groves and clearings.")]
        public float TreesDensityWavelength = 96f;

        [Tooltip("Contrast of the Trees density noise: higher values give denser groves and wider clearings.")]
        [Min(0f)]
        public float TreesDensityContrast = 2f;

        [Tooltip("Wavelength of the Undergrowth density noise in blocks.")]
        public float UndergrowthDensityWavelength = 48f;

        [Tooltip("Contrast of the Undergrowth density noise.")]
        [Min(0f)]
        public float UndergrowthDensityContrast = 2f;

        [Tooltip("Wavelength of the Flowers density noise in blocks.")]
        public float FlowersDensityWavelength = 24f;

        [Tooltip("Contrast of the Flowers density noise.")]
        [Min(0f)]
        public float FlowersDensityContrast = 2f;

        [Tooltip("Wavelength of the Ground details density noise in blocks (rocks, boulders, mushrooms).")]
        public float GroundDetailsDensityWavelength = 64f;

        [Tooltip("Contrast of the Ground details density noise.")]
        [Min(0f)]
        public float GroundDetailsDensityContrast = 2f;

        [Header("Caves")]
        [Tooltip("Caves, lava, ores and the bedrock floor below the surface.")]
        public CaveSettings Caves = new();

        [Header("Geology")]
        // §10.11
        [Tooltip("Feature types: salt domes, plutons and later volcanoes, as data rows like the ore rules.")]
        public List<FeatureType> Features = new();

        // §10.10
        [Tooltip("The rock layers: the datum and the strata rules P6b writes over the rock hosts.")]
        public StrataSettings Strata = new();

        // §10.18
        [Tooltip("The land volcanoes' cone rock and the nests inside it.")]
        public VolcanoBodySettings Volcano = new();

        [Header("Assets")]
        [Tooltip("Active biomes. Indices in jobs are indices into this set.")]
        public BiomeSet Biomes;

        private void OnValidate(){
            if (TreeSpacingRadius < 0)
                Debug.LogWarning($"{name}: TreeSpacingRadius must not be negative, got {TreeSpacingRadius}.", this);
            foreach ((string field, float value) in InvalidScales())
                Debug.LogWarning($"{name}: {field} must be positive and finite, got {value}.", this);
            if (Caves != null)
                foreach ((string field, string problem) in Caves.InvalidRanges())
                    Debug.LogWarning($"{name}: Caves.{field} {problem}.", this);
            foreach (string problem in FeatureRules.Errors(Features))
                Debug.LogWarning($"{name}: {problem}.", this);
            foreach (string problem in FeatureRules.DressErrors(Features, Volcano, Caves))
                Debug.LogWarning($"{name}: {problem}.", this);
            foreach (string problem in StrataRules.Errors(Strata, Geology.Strata.SurfaceTops(Biomes), Features, Caves?.BedrockVoxel))
                Debug.LogWarning($"{name}: {problem}.", this);
        }

        /// <summary>
        ///     Every wavelength (in blocks) the passes divide by, and the width of the DistanceBlend when it is on, that is
        ///     not positive and finite. They are reported rather than clamped.
        /// </summary>
        internal IEnumerable<(string field, float value)> InvalidScales(){
            if (MaterialMethod == BlendMethod.DistanceBlend && !IsPositiveFinite(MaterialBlendWidth))
                yield return (nameof(MaterialBlendWidth), MaterialBlendWidth);
            if (!IsPositiveFinite(TreesDensityWavelength)) yield return (nameof(TreesDensityWavelength), TreesDensityWavelength);
            if (!IsPositiveFinite(UndergrowthDensityWavelength))
                yield return (nameof(UndergrowthDensityWavelength), UndergrowthDensityWavelength);
            if (!IsPositiveFinite(FlowersDensityWavelength)) yield return (nameof(FlowersDensityWavelength), FlowersDensityWavelength);
            if (!IsPositiveFinite(GroundDetailsDensityWavelength))
                yield return (nameof(GroundDetailsDensityWavelength), GroundDetailsDensityWavelength);
            if (Caves != null)
                foreach ((string field, float value) in Caves.InvalidScales())
                    yield return (nameof(Caves) + "." + field, value);
        }

        private static bool IsPositiveFinite(float value){
            // NaN fails the comparison.
            return value > 0f && !float.IsPositiveInfinity(value);
        }

        // --- Burst mirror ------------------------------------------------------------------------------------------

        /// <summary>
        ///     Builds the Burst-side <see cref="WorldGenConfig" />. The caller owns the result and must dispose it;
        ///     <c>GeneratorConfig.Dispose</c> does so for the engine.
        /// </summary>
        /// <param name="seed">World seed.</param>
        /// <param name="registry">Voxel registry for block ids; null leaves the block ids at 0 (tests, preview).</param>
        /// <param name="allocator">Allocator of the flattened arrays.</param>
        public WorldGenConfig ToConfig(int seed, VoxelRegistry registry = null, Allocator allocator = Allocator.Persistent){
            Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId = null;
            Func<ushort, byte, ushort> variantOf = null;
            Func<ushort, ushort> inLiquidOf = null;
            Func<ushort, int, ushort> layersOf = null;
            if (registry != null){
                voxelId = v => registry.PlacedForm(registry.GetIdOrThrow(v.GetFullName()));
                // A turned in-liquid voxel (a wall fan under water) is the in-liquid form of the turned dry voxel.
                variantOf = (id, orientation) => {
                    ushort dry = registry.DryOf(id);
                    ushort turned = registry.VariantOf(dry, orientation);
                    if (dry == id) return turned;
                    ushort wet = registry.InLiquidOf(turned);
                    return wet != 0 ? wet : turned;
                };
                inLiquidOf = registry.InLiquidOf;
                layersOf = registry.WithLayers;
            }

            return ToConfigWithVoxelIds(seed, voxelId, allocator, variantOf, inLiquidOf, layersOf);
        }

        /// <summary>
        ///     <see cref="ToConfig(int,VoxelRegistry,Allocator)" /> with block ids from <paramref name="voxelId" />
        ///     (the registry, or a test's own id table); null leaves every block and flora voxel id at 0. Lying logs
        ///     come from <paramref name="variantOf" /> (base id, orientation → variant id); null keeps them upright.
        ///     In-liquid forms (a slab in a spring's pool) come from <paramref name="inLiquidOf" /> (dry id → its
        ///     in-liquid variant, 0: none); null leaves them out. The heights of a layered voxel come from
        ///     <paramref name="layersOf" /> (base id, layers → id); null leaves one height.
        /// </summary>
        internal WorldGenConfig ToConfigWithVoxelIds(int seed, Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId,
            Allocator allocator = Allocator.Persistent, Func<ushort, byte, ushort> variantOf = null, Func<ushort, ushort> inLiquidOf = null,
            Func<ushort, int, ushort> layersOf = null){
            return WorldGenConfigBuilder.Build(this, seed, voxelId, variantOf, allocator, inLiquidOf, layersOf);
        }

        /// <summary>The active biomes in index order, at most <see cref="BiomeSet.MaxBiomes" />. Null slots throw.</summary>
        internal List<Biome> ActiveBiomes(){
            List<Biome> result = new();
            if (Biomes == null || Biomes.Biomes == null) return result;
            int count = Mathf.Min(Biomes.Count, BiomeSet.MaxBiomes);
            for (int i = 0; i < count; i++){
                Biome biome = Biomes.Biomes[i];
                if (!biome) throw new InvalidOperationException($"{Biomes.name}: biome slot {i} is empty.");
                result.Add(biome);
            }

            return result;
        }

        // --- Canonical JSON ----------------------------------------------------------------------------------------

        /// <summary>
        ///     Deterministic JSON of every parameter that influences generation, with the <see cref="BiomeSet" />'s contents
        ///     inlined and the hashes of the noise graph, the surface rules and the template sets. Sorted keys, invariant culture,
        ///     round-trip floats: identical settings give identical text.
        /// </summary>
        public string ToCanonicalJson(){
            return WorldGenSettingsJson.Serialize(this, null);
        }

        /// <summary>
        ///     Tells whether two worlds of one seed were made with the same settings: SHA-1 of <see cref="ToCanonicalJson()" />, as
        ///     <c>sha1:</c> and 40 hex digits. The code of the generator is not in it (<see cref="WorldGenerators.DensityVersion" />).
        ///     Reads about 1 MB of text: ask once per world, not per chunk.
        /// </summary>
        public string SettingsHash(){
            return WorldGenSettingsJson.Hash(ToCanonicalJson());
        }

        /// <summary>Same as <see cref="ToCanonicalJson()" /> plus the world seed, for experiment manifests.</summary>
        public string ToCanonicalJson(int seed){
            return WorldGenSettingsJson.Serialize(this, seed);
        }
    }
}
