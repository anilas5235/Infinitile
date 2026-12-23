using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Noise;
using Unity.Collections;
using UnityEngine;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     World-generation settings: architecture, blend methods and widths, classification
    ///     weights, height range, water level, detail octaves, the climate instances T, F, C, E, W with their
    ///     couplings, the active <see cref="BiomeSet" /> and the Terrain-first <see cref="TerrainSplineSet" />.
    ///     This asset is the only generation input. <see cref="ToConfig" /> builds the Burst mirror
    ///     (<see cref="WorldGenConfigBuilder" />), <see cref="ToCanonicalJson()" /> the experiment manifest
    ///     (<see cref="WorldGenSettingsJson" />).
    /// </summary>
    [CreateAssetMenu(fileName = "WorldGenSettings", menuName = "Voxel/WorldGenSettings", order = 0)]
    public class WorldGenSettings : ScriptableObject{
        [Header("Architecture")]
        [Tooltip("Terrain-first (spline height, 6D classification) or Biome-first (5D classification, per-biome height).")]
        public GenArchitecture Architecture = GenArchitecture.BiomeFirst;

        // §5
        [Tooltip("Height field (v1) or the v2 density generator.")]
        public WorldGenerator Generator = WorldGenerator.HeightField;

        [Tooltip("Stone of the density generator's placeholder fill; empty takes the first biome's stone block.")]
        public VoxelConfig.Data.Voxel.Voxel DensityStoneVoxel;

        [Header("Blending")]
        public BlendMethod MaterialMethod = BlendMethod.None;

        [Tooltip("B_mat: material blend width in blocks (DistanceBlend only; material-stage DistortedBoundary is a one-hot warp).")]
        public float MaterialBlendWidth = 32f;

        [Tooltip("Wavelength in blocks of the border noise: inside a blend zone the surface material follows this noise, " +
                 "so two materials meet in tongues and patches of about half this size. 0: a per-block mix (white noise).")]
        [Min(0f)]
        public float MaterialBorderWavelength = 28f;

        [Tooltip("σ_mat: material blend width in normalised parameter units (ParameterSpaceWeighting).")]
        public float MaterialSigma = 0.04f;

        [Tooltip("Biome-first only.")]
        public BlendMethod HeightMethod = BlendMethod.None;

        [Tooltip("B_h: height blend width in blocks (Biome-first).")]
        public float HeightBlendWidth = 32f;

        [Tooltip("σ_h: height blend width in normalised parameter units (Biome-first).")]
        public float HeightSigma = 0.04f;

        [Tooltip("A: boundary-warp amplitude in blocks, shared by both stages.")]
        public float WarpAmplitude = 24f;

        [Tooltip("λ_d: boundary-warp wavelength in blocks.")]
        public float WarpWavelength = 96f;

        [Tooltip("Boundary-warp octaves.")]
        public int WarpOctaves = 2;

        [Header("Classification weights λ")]
        public float LambdaTemperature = 1f;

        public float LambdaHumidity = 1f;
        public float LambdaContinental = 2f;
        public float LambdaErosion = 1f;
        public float LambdaPV = 0.5f;

        [Tooltip("λ_h: weight of normalised height, Terrain-first only.")]
        public float LambdaHeight = 1f;

        [Tooltip("Terrain-first: standard deviation in blocks of the Gaussian that smooths the height the biome " +
                 "classification reads (0 = the column's own height). The smoothed height is the spline height with " +
                 "only the first BiomeHeightOctaves detail octaves (and the peaks with BiomeHeightPeaks), so a biome " +
                 "follows the broad land and not every hill. At most 149 blocks.")]
        [Range(0f, 149f)]
        public float BiomeHeightSmoothing;

        [Tooltip("Detail octaves in the smoothed classification height (the widest ones first).")]
        [Min(0)]
        public int BiomeHeightOctaves = 2;

        [Tooltip("The peak noise enters the smoothed classification height, so a massif counts as high as its " +
                 "summits and its slopes keep the high biomes.")]
        public bool BiomeHeightPeaks;

        [Header("Height")]
        public float HeightMin = 40f;

        public float HeightMax = 250f;

        [Tooltip("Band below HeightMax in which H bends smoothly towards HeightMax instead of being cut flat there " +
                 "(blocks, 0 = hard clamp). H above HeightMax − band is compressed and never reaches HeightMax.")]
        [Min(0f)]
        public float HeightSoftBand;

        /// <summary>The shipped water level; also the default of the column samplers' wetness test (AD-40).</summary>
        public const int DefaultWaterLevel = 127;

        /// <summary>
        ///     The water level of the v1 height-field generator, whatever <see cref="WaterLevel" /> says: v1 keeps its
        ///     sea until it is deleted, so its tests and hashes do not move (AD-39).
        /// </summary>
        public const int LegacyWaterLevel = 124;

        [Tooltip("Water surface level in world Y. Water fills every column up to this level.")]
        public int WaterLevel = DefaultWaterLevel;

        [Tooltip("Voxel that fills every column up to the water level.")]
        public VoxelConfig.Data.Voxel.Voxel WaterVoxel;

        [Tooltip("Wavelength of detail octave i in blocks. Length = K.")]
        public float[] OctaveWavelengths ={ 512f, 256f, 128f, 64f, 32f, 16f };

        [Tooltip("Global octave weights g_i of Terrain-first. Length = K.")]
        public float[] GlobalOctaveWeights ={ 1f, 0.5f, 0.25f, 0.125f, 0.0625f, 0.03125f };

        [Tooltip("Wavelength of the peak noise P in blocks.")]
        public float PeakWavelength = 192f;

        [Header("Climate")]
        [Tooltip("Gain applied to the zero-centred weirdness fBm before clamping to [-1,1].")]
        public float WGain = 1.6f;

        [Tooltip("Global frequency multiplier for T, F, C, E and W.")]
        public float ClimateFrequencyScale = 1f;

        [Tooltip("Temperature T: fBm, default scale 900.")]
        public NoiseProfileSettings temperatureProfile = new(){
            scale = 900f,
            persistance = 0.5f,
            lacunarity = 2f,
            octaves = 3
        };

        [Tooltip("Humidity F: fBm, default scale 700.")]
        public NoiseProfileSettings humidityProfile = new(){
            scale = 700f,
            persistance = 0.5f,
            lacunarity = 2f,
            octaves = 3
        };

        [Tooltip("Continentalness C: warped fBm with redistribution curve, default scale 2500, warp 400.")]
        public WarpedNoiseLayerSettings continentalLayer = new(){
            baseNoise = new NoiseProfileSettings{
                scale = 2500f,
                persistance = 0.5f,
                lacunarity = 2f,
                octaves = 5
            },
            warpNoise = new NoiseProfileSettings{
                scale = 1800f,
                persistance = 0.5f,
                lacunarity = 2f,
                octaves = 2
            },
            warpStrength = 400f,
            redistributionCurve = new AnimationCurve(
                new Keyframe(0f, 0.02f),
                new Keyframe(0.3f, 0.12f),
                new Keyframe(0.4f, 0.28f),
                new Keyframe(0.5f, 0.42f),
                new Keyframe(0.6f, 0.55f),
                new Keyframe(0.8f, 0.78f),
                new Keyframe(1f, 1f)
            )
        };

        [Tooltip("How much a high continental value (inland) dries out humidity.")]
        [Range(-1f, 1f)]
        public float ContinentalHumidityInfluence = 0.4f;

        [Tooltip("How much a high continental value widens the temperature swing around the middle.")]
        [Range(0f, 2f)]
        public float ContinentalTemperatureInfluence = 0.6f;

        public NoiseProfileSettings erosionProfile = new(){
            scale = 1200f,
            persistance = 0.5f,
            lacunarity = 2f,
            octaves = 4
        };

        public NoiseProfileSettings weirdnessProfile = new(){
            scale = 500f,
            persistance = 0.5f,
            lacunarity = 2f,
            octaves = 3
        };

        [Header("Snow and ice")]
        [Tooltip("Run the snow and ice overrides after terrain fill.")]
        public bool EnableClimateOverrides = true;

        [Tooltip("Voxel of the frozen water surface.")]
        public VoxelConfig.Data.Voxel.Voxel IceVoxel;

        [Tooltip("Water of a biome with Freezes Water turns to ice where the effective temperature lies below this.")]
        [Range(0f, 1f)]
        public float FreezeTemperature = 0.2f;

        [Tooltip("Snow line in blocks: dry columns of a biome with a snow block take it where their top face reaches this " +
                 "height, plus the snow line noise. Snow caps the peaks only.")]
        public float SnowLineHeight = 210f;

        [Tooltip("Amplitude in blocks of the noise on the snow line, so its edge is no straight contour.")]
        [Min(0f)]
        public float SnowLineNoiseAmplitude = 6f;

        [Tooltip("Wavelength of the snow line noise in blocks.")]
        public float SnowLineNoiseWavelength = 48f;

        [Tooltip("Tree line in blocks: flora rules with Stops At Tree Line grow only where the top face of their column " +
                 "lies below this height, plus the tree line noise. Keep it below the snow line. 0: no tree line.")]
        [Min(0f)]
        public float TreeLineHeight = 195f;

        [Tooltip("Amplitude in blocks of the noise on the tree line, so the forest edge is no straight contour.")]
        [Min(0f)]
        public float TreeLineNoiseAmplitude = 8f;

        [Tooltip("Wavelength of the tree line noise in blocks.")]
        public float TreeLineNoiseWavelength = 64f;

        [Tooltip("Amplitude of the noise on the effective temperature; it makes ice edges ragged.")]
        [Min(0f)]
        public float FreezeNoiseAmplitude = 0.04f;

        [Tooltip("Wavelength of that noise in blocks.")]
        public float FreezeNoiseWavelength = 24f;

        [Header("Strata")]
        [Tooltip("Height of one strata cycle in blocks; 0 turns strata off.")]
        [Min(0)]
        public int StrataPeriod = 7;

        [Tooltip("Blocks of the biome's strata block per cycle.")]
        [Min(0)]
        public int StrataThickness = 2;

        [Tooltip("How far the bands rise and fall, in blocks.")]
        [Min(0f)]
        public float StrataWarpAmplitude = 4f;

        [Tooltip("Wavelength of that rise and fall in blocks.")]
        public float StrataWarpWavelength = 64f;

        [Header("Beaches")]
        [Tooltip("Wavelength of the beach noise in blocks: the length of beach and beachless stretches along a shore.")]
        public float BeachWavelength = 128f;

        [Tooltip("Beach noise value (0…1) below which a shore has no beach; about half of the shores at 0.45.")]
        [Range(0f, 1f)]
        public float BeachThreshold = .45f;

        [Tooltip("How far the beach noise rises above the threshold until a beach reaches the biome's full beach height.")]
        [Range(.01f, 1f)]
        public float BeachRamp = .15f;

        [Tooltip("A beach column needs water within this many blocks, so low flats away from any water stay dry; "
                 + "probed on a lattice every 4 blocks. 0: no test.")]
        [Min(0)]
        public int BeachWaterDistance = 16;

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

        [Tooltip("Terrain-first splines; required when Architecture is TerrainFirst.")]
        public TerrainSplineSet Splines;

        /// <summary>Number of detail octaves K.</summary>
        public int OctaveCount => OctaveWavelengths?.Length ?? 0;

        private void OnValidate(){
            continentalLayer?.EnsureSevenLinearKeys();
            if (OctaveWavelengths == null || OctaveWavelengths.Length == 0)
                Debug.LogWarning($"{name}: OctaveWavelengths must hold at least one octave.", this);
            else if (OctaveWavelengths.Length > DetailOctaves.MaxOctaves)
                Debug.LogWarning($"{name}: at most {DetailOctaves.MaxOctaves} detail octaves are supported.", this);
            if (GlobalOctaveWeights != null && OctaveWavelengths != null && GlobalOctaveWeights.Length != OctaveWavelengths.Length)
                Debug.LogWarning($"{name}: GlobalOctaveWeights ({GlobalOctaveWeights.Length}) and OctaveWavelengths ({OctaveWavelengths.Length}) differ in length.", this);
            if (HeightMin >= HeightMax)
                Debug.LogWarning($"{name}: HeightMin must be below HeightMax.", this);
            if (!(HeightSoftBand >= 0f) || HeightSoftBand > HeightMax - HeightMin)
                Debug.LogWarning($"{name}: HeightSoftBand must lie in [0, HeightMax − HeightMin], got {HeightSoftBand}.", this);
            if (TreeSpacingRadius < 0)
                Debug.LogWarning($"{name}: TreeSpacingRadius must not be negative, got {TreeSpacingRadius}.", this);
            foreach ((string field, float value) in InvalidScales())
                Debug.LogWarning($"{name}: {field} must be positive and finite, got {value}.", this);
            foreach ((string field, float value) in InvalidBlendStrengths(HeightMethod))
                Debug.LogWarning($"{name}: {field} is invalid for the selected blend method, got {value}.", this);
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
        ///     Every wavelength (in blocks) the samplers divide by, and the climate frequency multiplier, that is not
        ///     positive and finite, and every climate octave count below one (no octave normalises by zero, a NaN
        ///     climate). They are reported rather than clamped.
        /// </summary>
        internal IEnumerable<(string field, float value)> InvalidScales(){
            if (OctaveWavelengths != null)
                for (int i = 0; i < OctaveWavelengths.Length; i++)
                    if (!IsPositiveFinite(OctaveWavelengths[i])) yield return ($"OctaveWavelengths[{i}]", OctaveWavelengths[i]);
            if (!IsPositiveFinite(PeakWavelength)) yield return (nameof(PeakWavelength), PeakWavelength);
            if (!IsPositiveFinite(WarpWavelength)) yield return (nameof(WarpWavelength), WarpWavelength);
            if (!IsPositiveFinite(FreezeNoiseWavelength)) yield return (nameof(FreezeNoiseWavelength), FreezeNoiseWavelength);
            if (!IsPositiveFinite(SnowLineNoiseWavelength))
                yield return (nameof(SnowLineNoiseWavelength), SnowLineNoiseWavelength);
            if (!IsPositiveFinite(TreeLineNoiseWavelength))
                yield return (nameof(TreeLineNoiseWavelength), TreeLineNoiseWavelength);
            if (!IsPositiveFinite(StrataWarpWavelength)) yield return (nameof(StrataWarpWavelength), StrataWarpWavelength);
            if (!IsPositiveFinite(BeachWavelength)) yield return (nameof(BeachWavelength), BeachWavelength);
            if (!IsPositiveFinite(TreesDensityWavelength)) yield return (nameof(TreesDensityWavelength), TreesDensityWavelength);
            if (!IsPositiveFinite(UndergrowthDensityWavelength))
                yield return (nameof(UndergrowthDensityWavelength), UndergrowthDensityWavelength);
            if (!IsPositiveFinite(FlowersDensityWavelength)) yield return (nameof(FlowersDensityWavelength), FlowersDensityWavelength);
            if (!IsPositiveFinite(GroundDetailsDensityWavelength))
                yield return (nameof(GroundDetailsDensityWavelength), GroundDetailsDensityWavelength);
            if (Caves != null)
                foreach ((string field, float value) in Caves.InvalidScales())
                    yield return (nameof(Caves) + "." + field, value);
            // Not a divisor, but 0 flattens every climate field and a negative value mirrors the world.
            if (!IsPositiveFinite(ClimateFrequencyScale)) yield return (nameof(ClimateFrequencyScale), ClimateFrequencyScale);

            foreach ((string field, NoiseProfileSettings profile) in ClimateProfiles()){
                if (profile == null) continue;
                if (!IsPositiveFinite(profile.scale)) yield return (field + ".scale", profile.scale);
                if (profile.octaves < 1) yield return (field + ".octaves", profile.octaves);
            }
        }

        internal (string field, NoiseProfileSettings profile)[] ClimateProfiles(){
            return new[]{
                (nameof(temperatureProfile), temperatureProfile),
                (nameof(humidityProfile), humidityProfile),
                (nameof(continentalLayer) + ".baseNoise", continentalLayer?.baseNoise),
                (nameof(continentalLayer) + ".warpNoise", continentalLayer?.warpNoise),
                (nameof(erosionProfile), erosionProfile),
                (nameof(weirdnessProfile), weirdnessProfile)
            };
        }

        /// <summary>
        ///     Blend strengths the selected methods use that would break them: B ≤ 0 leaves the kernel empty,
        ///     σ ≤ 0 divides by zero, a non-finite or negative A or fewer than one warp octave has no meaning. Unused
        ///     strengths are not checked. Reported, not clamped.
        /// </summary>
        internal IEnumerable<(string field, float value)> InvalidBlendStrengths(BlendMethod heightMethod){
            bool biomeFirst = Architecture == GenArchitecture.BiomeFirst;
            bool heightUsed = biomeFirst && heightMethod != BlendMethod.None;
            if (MaterialMethod == BlendMethod.DistanceBlend && !IsPositiveFinite(MaterialBlendWidth))
                yield return (nameof(MaterialBlendWidth), MaterialBlendWidth);
            // 0 is allowed: the per-block mix.
            if (MaterialMethod != BlendMethod.None && !(MaterialBorderWavelength >= 0f && !float.IsInfinity(MaterialBorderWavelength)))
                yield return (nameof(MaterialBorderWavelength), MaterialBorderWavelength);
            if (heightUsed && heightMethod is BlendMethod.DistanceBlend or BlendMethod.DistortedBoundary && !IsPositiveFinite(HeightBlendWidth))
                yield return (nameof(HeightBlendWidth), HeightBlendWidth);
            if (MaterialMethod == BlendMethod.ParameterSpaceWeighting && !IsPositiveFinite(MaterialSigma))
                yield return (nameof(MaterialSigma), MaterialSigma);
            if (heightUsed && heightMethod == BlendMethod.ParameterSpaceWeighting && !IsPositiveFinite(HeightSigma))
                yield return (nameof(HeightSigma), HeightSigma);
            bool warpUsed = MaterialMethod == BlendMethod.DistortedBoundary || heightUsed && heightMethod == BlendMethod.DistortedBoundary;
            if (warpUsed && (!(WarpAmplitude >= 0f) || float.IsPositiveInfinity(WarpAmplitude)))
                yield return (nameof(WarpAmplitude), WarpAmplitude);
            if (warpUsed && WarpOctaves < 1) yield return (nameof(WarpOctaves), WarpOctaves);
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

        /// <summary>
        ///     Flora species id → name; element 0 is "none", element i the species with id i (a voxel or a
        ///     structure asset name), as <c>ColumnSample.FloraSpecies</c> reports it.
        /// </summary>
        public string[] FloraSpeciesNames(){
            List<UnityEngine.Object> species = FloraConfigBuilder.CollectSpecies(ActiveBiomes());
            string[] names = new string[species.Count + 1];
            names[0] = "none";
            for (int i = 0; i < species.Count; i++) names[i + 1] = species[i].name;
            return names;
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
        ///     Deterministic JSON of every parameter that influences generation, with the <see cref="BiomeSet" /> and
        ///     <see cref="TerrainSplineSet" /> contents inlined. Sorted keys, invariant culture, round-trip
        ///     floats: identical settings give identical text.
        /// </summary>
        public string ToCanonicalJson(){
            return WorldGenSettingsJson.Serialize(this, null);
        }

        /// <summary>Same as <see cref="ToCanonicalJson()" /> plus the world seed, for experiment manifests.</summary>
        public string ToCanonicalJson(int seed){
            return WorldGenSettingsJson.Serialize(this, seed);
        }
    }
}
