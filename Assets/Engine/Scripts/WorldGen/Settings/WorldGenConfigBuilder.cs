using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Blending;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Height;
using Engine.Scripts.WorldGen.Noise;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     Builds the Burst-side <see cref="WorldGenConfig" /> from a <see cref="WorldGenSettings" /> asset: checks
    ///     the settings, flattens climate, octaves, biomes, splines, blend kernels and flora, and frees everything
    ///     allocated so far when a step throws.
    /// </summary>
    internal static class WorldGenConfigBuilder{
        /// <summary>
        ///     <see cref="WorldGenSettings.ToConfig" /> with block ids from <paramref name="voxelId" /> (the
        ///     registry, or a test's own id table); null leaves every block and flora voxel id at 0. Lying logs come
        ///     from <paramref name="variantOf" /> (base id, orientation → variant id); null keeps them upright. The
        ///     caller owns the result and must dispose it.
        /// </summary>
        internal static WorldGenConfig Build(WorldGenSettings settings, int seed,
            Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId, Func<ushort, byte, ushort> variantOf, Allocator allocator, Func<ushort, ushort> inLiquidOf = null,
            Func<ushort, int, ushort> layersOf = null){
            string name = settings.name;
            int octaveCount = settings.OctaveCount;
            if (octaveCount == 0) throw new InvalidOperationException($"{name}: OctaveWavelengths is empty.");
            if (octaveCount > DetailOctaves.MaxOctaves)
                throw new InvalidOperationException($"{name}: more than {DetailOctaves.MaxOctaves} detail octaves.");
            foreach ((string field, NoiseProfileSettings profile) in settings.ClimateProfiles())
                if (profile == null) throw new InvalidOperationException($"{name}: {field} is not set.");
            foreach ((string field, float value) in settings.InvalidScales())
                throw new InvalidOperationException($"{name}: {field} must be positive and finite, got {value}.");
            // h = (H - Hmin)/(Hmax - Hmin) is a classification dimension: an empty range gives NaN.
            if (!(settings.HeightMin < settings.HeightMax) || float.IsInfinity(settings.HeightMin) ||
                float.IsInfinity(settings.HeightMax))
                throw new InvalidOperationException(
                    $"{name}: HeightMin ({settings.HeightMin}) must be finite and below HeightMax ({settings.HeightMax}).");
            if (!(settings.HeightSoftBand >= 0f) || settings.HeightSoftBand > settings.HeightMax - settings.HeightMin)
                throw new InvalidOperationException(
                    $"{name}: HeightSoftBand ({settings.HeightSoftBand}) must lie in [0, HeightMax − HeightMin].");
            if (settings.TreeSpacingRadius < 0)
                throw new InvalidOperationException(
                    $"{name}: TreeSpacingRadius must not be negative, got {settings.TreeSpacingRadius}.");

            CaveSettings caves = settings.Caves ?? throw new InvalidOperationException($"{name}: Caves is not set.");
            foreach ((string field, string problem) in caves.InvalidRanges())
                throw new InvalidOperationException($"{name}: Caves.{field} {problem}.");

            List<Biome> active = settings.ActiveBiomes();

            // The height stage does not exist in Terrain-first; a configured method is reported and ignored.
            BlendMethod heightMethod = settings.HeightMethod;
            if (settings.Architecture == GenArchitecture.TerrainFirst && heightMethod != BlendMethod.None){
                Debug.LogWarning($"{name}: HeightMethod {heightMethod} is ignored in Terrain-first; the height is already continuous.", settings);
                heightMethod = BlendMethod.None;
            }

            if (settings.Architecture == GenArchitecture.TerrainFirst && !settings.Splines)
                throw new InvalidOperationException($"{name}: Terrain-first needs a TerrainSplineSet.");
            foreach ((string field, float value) in settings.InvalidBlendStrengths(heightMethod))
                throw new InvalidOperationException($"{name}: {field} is invalid for the selected blend method, got {value}.");

            WorldGenConfig cfg = new(){
                Seed = (uint)seed,
                Architecture = settings.Architecture,
                Generator = settings.Generator,
                DensityStoneVoxel = Id(settings.DensityStoneVoxel, voxelId),
                MaterialMethod = settings.MaterialMethod,
                MaterialBlendWidth = settings.MaterialBlendWidth,
                MaterialBorderWavelength = settings.MaterialBorderWavelength,
                MaterialSigma = settings.MaterialSigma,
                HeightMethod = heightMethod,
                HeightBlendWidth = settings.HeightBlendWidth,
                HeightSigma = settings.HeightSigma,
                WarpAmplitude = settings.WarpAmplitude,
                WarpWavelength = settings.WarpWavelength,
                WarpOctaves = settings.WarpOctaves,
                LambdaTemperature = settings.LambdaTemperature,
                LambdaHumidity = settings.LambdaHumidity,
                LambdaContinental = settings.LambdaContinental,
                LambdaErosion = settings.LambdaErosion,
                LambdaPV = settings.LambdaPV,
                LambdaHeight = settings.LambdaHeight,
                ClassHeightWeights = Classify.ClassHeight.Weights(settings.BiomeHeightSmoothing),
                ClassHeightOctaves = settings.BiomeHeightOctaves,
                ClassHeightPeaks = settings.BiomeHeightPeaks,
                HeightMin = settings.HeightMin,
                HeightMax = settings.HeightMax,
                HeightSoftBand = settings.HeightSoftBand,
                PeakWavelength = settings.PeakWavelength,
                WaterLevel = settings.Generator == WorldGenerator.Density ? settings.WaterLevel : WorldGenSettings.LegacyWaterLevel,
                WaterVoxel = Id(settings.WaterVoxel, voxelId),
                IceVoxel = Id(settings.IceVoxel, voxelId),
                EnableClimateOverrides = settings.EnableClimateOverrides,
                FreezeTemperature = settings.FreezeTemperature,
                SnowLineHeight = settings.SnowLineHeight,
                SnowLineNoiseAmplitude = settings.SnowLineNoiseAmplitude,
                SnowLineNoiseWavelength = settings.SnowLineNoiseWavelength,
                TreeLineHeight = settings.TreeLineHeight,
                TreeLineNoiseAmplitude = settings.TreeLineNoiseAmplitude,
                TreeLineNoiseWavelength = settings.TreeLineNoiseWavelength,
                FreezeNoiseAmplitude = settings.FreezeNoiseAmplitude,
                FreezeNoiseWavelength = settings.FreezeNoiseWavelength,
                StrataPeriod = settings.StrataPeriod,
                StrataThickness = settings.StrataThickness,
                StrataWarpAmplitude = settings.StrataWarpAmplitude,
                StrataWarpWavelength = settings.StrataWarpWavelength,
                BeachWavelength = settings.BeachWavelength,
                BeachThreshold = math.saturate(settings.BeachThreshold),
                BeachRamp = math.max(settings.BeachRamp, .01f),
                BeachWaterDistance = math.max(settings.BeachWaterDistance, 0),
                FloraDensityWavelength = new float4(settings.TreesDensityWavelength, settings.UndergrowthDensityWavelength,
                    settings.FlowersDensityWavelength, settings.GroundDetailsDensityWavelength),
                FloraDensityContrast = new float4(settings.TreesDensityContrast, settings.UndergrowthDensityContrast,
                    settings.FlowersDensityContrast, settings.GroundDetailsDensityContrast)
            };

            // Biome.ToStruct and TerrainSplineSet.Flatten throw on bad data; free what was allocated so far before
            // rethrowing. Every allocation is stored in cfg as soon as it exists, so Dispose finds it.
            try{
                BuildClimate(settings, seed, ref cfg.Climate);
                cfg.OctaveWavelengths = new NativeArray<float>(settings.OctaveWavelengths, allocator);
                cfg.GlobalOctaveWeights = new NativeArray<float>(octaveCount, allocator);
                cfg.Biomes = new NativeArray<Biome.BiomeDef>(active.Count, allocator);
                cfg.OctaveCoefficients = new NativeArray<float>(active.Count * octaveCount, allocator);

                if (settings.Splines){
                    settings.Splines.Flatten(allocator, out cfg.SplineNodes, out cfg.SplinePoints,
                        out cfg.OffsetSpline, out cfg.AmpSpline, out cfg.JaggednessSpline);
                }
                else{
                    cfg.SplineNodes = new NativeArray<SplineNode>(0, allocator);
                    cfg.SplinePoints = new NativeArray<SplinePoint>(0, allocator);
                }

                BuildKernels(settings, heightMethod, allocator, ref cfg);

                float[] globalWeights = settings.GlobalOctaveWeights;
                for (int i = 0; i < octaveCount; i++)
                    cfg.GlobalOctaveWeights[i] = globalWeights != null && i < globalWeights.Length
                        ? globalWeights[i]
                        : 0f;

                for (int b = 0; b < active.Count; b++){
                    Biome biome = active[b];
                    cfg.Biomes[b] = voxelId != null ? biome.ToStruct(voxelId) : biome.ToStruct();
                    if (cfg.Biomes[b].beachHeight != 0) cfg.HasBeaches = true;
                    if (b == 0 && cfg.DensityStoneVoxel == 0) cfg.DensityStoneVoxel = cfg.Biomes[0].stoneBlock;
                    for (int i = 0; i < octaveCount; i++){
                        // a_{b,i} = HeightAmplitude_b × OctaveWeights_{b,i}; missing weights count as 0.
                        float w = biome.OctaveWeights != null && i < biome.OctaveWeights.Length ? biome.OctaveWeights[i] : 0f;
                        cfg.OctaveCoefficients[b * octaveCount + i] = biome.HeightAmplitude * w;
                    }
                }

                // Flora rules, species, structures.
                uint palmBiomes = 0;
                if (settings.Volcano?.PalmBiomes != null)
                    for (int b = 0; b < active.Count && b < 32; b++)
                        if (settings.Volcano.PalmBiomes.Contains(active[b]))
                            palmBiomes |= 1u << b;
                FloraConfigBuilder.Build(active, voxelId, variantOf, settings.TreeSpacingRadius, settings.FloraDensityNoise, allocator, ref cfg, settings,
                    settings.Generator == WorldGenerator.Density, settings.Volcano?.DeadTrees, settings.Volcano?.PalmTrees, palmBiomes, inLiquidOf);
                cfg.FloraSparseBiomes = 0;
                if (settings.Volcano?.SparseBiomes != null)
                    for (int b = 0; b < active.Count && b < 32; b++)
                        if (settings.Volcano.SparseBiomes.Contains(active[b]))
                            cfg.FloraSparseBiomes |= 1u << b;

                BuildCaves(caves, settings.Generator == WorldGenerator.Density, settings.Biomes, settings.Volcano, voxelId, variantOf, layersOf, inLiquidOf, allocator, ref cfg.Caves);

                // The feature rows (§10.11); their conditions are bound where the graph is compiled. v1 has none.
                cfg.Features = settings.Generator == WorldGenerator.Density
                    ? Geology.FeatureConfig.Create(settings.Features, settings.Biomes, allocator)
                    : Geology.FeatureConfig.Empty(allocator);

                // The strata rules (§10.10); bound with the features. A rule without a voxel id (no registry) is left out.
                cfg.Strata = settings.Generator == WorldGenerator.Density
                    ? Geology.StrataConfig.Create(settings.Strata, settings.Biomes, voxelId, allocator, settings.Features, variantOf)
                    : Geology.StrataConfig.Empty(allocator);

                // The volcanoes' cone rock (§10.18): its foreign rock comes from the caves, the strata and the biomes just built.
                cfg.VolcanoDress = settings.Generator == WorldGenerator.Density ? Geology.VolcanoDressConfig.Create(settings.Volcano, voxelId) : default;
                cfg.VentDress = settings.Generator == WorldGenerator.Density ? Geology.VentDressConfig.Create(settings.Volcano, voxelId, inLiquidOf) : default;
                cfg.VolcanoBody = settings.Generator == WorldGenerator.Density
                    ? Geology.VolcanoBodyConfig.Create(settings.Volcano, cfg.VolcanoDress, cfg.Caves, cfg.Strata, voxelId, allocator, cfg.Biomes, inLiquidOf)
                    : Geology.VolcanoBodyConfig.Empty(allocator);

                // WorldGen v2: the base game's layout from the BiomeSet; the validator runs where the graph is (§6.6).
                // Other generators get an empty layout, so the jobs that carry the config see valid containers.
                cfg.Layout = settings.Generator == WorldGenerator.Density
                    ? Engine.Scripts.WorldGen.Biomes.BiomeLayoutData.Create(Engine.Scripts.WorldGen.Biomes.BiomeLayout.FromBiomeSet(settings.Biomes), voxelId, allocator)
                    : Engine.Scripts.WorldGen.Biomes.BiomeLayoutData.Empty(allocator);

                // The surface rules need the compiled noise graph: the chunk scheduler (or a test) replaces this empty set.
                cfg.SurfaceRules = Engine.Scripts.WorldGen.Surface.SurfaceRules.Empty(allocator);
                // The plant ground needs the voxel registry: the chunk scheduler (or a fixture) replaces this empty table.
                cfg.PlantGround = new NativeArray<byte>(0, allocator);
            }
            catch{
                cfg.Dispose();
                throw;
            }

            return cfg;
        }

        /// <summary>The first four preferred hosts of <paramref name="rule" /> (AD-70).</summary>
        private static VoxelIds4 PreferHosts(OreRule rule, Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId){
            ushort[] ids = new ushort[4];
            int n = 0;
            if (rule.PreferHosts != null)
                foreach (VoxelConfig.Data.Voxel.Voxel v in rule.PreferHosts)
                    if (v && n < 4) ids[n++] = Id(v, voxelId);
            if (rule.PreferHosts is{ Count: > 4 }) throw new InvalidOperationException($"Ore rule {rule.Ore?.name}: at most 4 PreferHosts, got {rule.PreferHosts.Count}.");
            return new VoxelIds4{ X = ids[0], Y = ids[1], Z = ids[2], W = ids[3] };
        }

        private static ushort Id(VoxelConfig.Data.Voxel.Voxel voxel, Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId){
            return voxel && voxelId != null ? voxelId(voxel) : (ushort)0;
        }

        private static LargeVeinDef Vein(LargeVeinType v, CaveSettings s, BiomeSet biomeSet, Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId){
            if (v == null) return default;
            Vector2 richness = v.Richness == Vector2.zero ? s.VeinRichness : v.Richness;
            bool filtered = biomeSet != null;
            uint biomes = filtered ? BiomeMask(v.Biomes, biomeSet, "Large vein") : uint.MaxValue;
            return new LargeVeinDef{
                Ore = Id(v.Ore, voxelId), DeepOre = Id(v.DeepOre, voxelId), Filler = Id(v.Filler, voxelId), Raw = Id(v.Raw, voxelId), MinY = v.MinY,
                MaxY = v.MaxY, Richness = math.saturate(new float2(richness.x, richness.y)), BiomeMask = biomes == uint.MaxValue ? 0u : biomes,
                Provinces = filtered ? (uint)v.Provinces : 0u, FaultReach = filtered ? math.max(0f, v.FaultReach) : 0f
            };
        }

        /// <summary>
        ///     The cave passes' values, with angles in radians and the ore rules flattened; a rule without its ore or
        ///     host voxel is left out.
        /// </summary>
        private static void BuildCaves(CaveSettings s, bool density, BiomeSet biomeSet, VolcanoBodySettings volcano, Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId,
            Func<ushort, byte, ushort> variantOf, Func<ushort, int, ushort> layersOf, Func<ushort, ushort> inLiquidOf, Allocator allocator, ref CaveConfig caves){
            caves = new CaveConfig{
                Enabled = s.Enabled,
                Cover = math.max(s.Cover, 0),
                CavernWavelength = new float2(s.CavernWavelength, s.CavernVerticalWavelength),
                CavernThreshold = s.CavernThreshold,
                CavernEdgeRise = math.max(s.CavernEdgeRise, 0f),
                CavernFloorRise = s.CavernFloorRise,
                CavernBandMin = math.max(s.CavernBandMin, BottomLayer.Height),
                CavernBandMax = s.CavernBandMax,
                CavernMaskWavelength = s.CavernMaskWavelength,
                CavernMaskThreshold = s.CavernMaskThreshold,
                PillarWavelength = new float2(s.PillarWavelength, s.PillarVerticalWavelength),
                PillarThreshold = s.PillarThreshold,
                CavernDetailWavelength = s.CavernDetailWavelength,
                CavernDetailAmplitude = math.max(s.CavernDetailAmplitude, 0f),
                CavernDetailRidged = s.CavernDetailRidged,
                CavernWarpWavelength = s.CavernWarpWavelength,
                CavernWarpAmplitude = math.max(s.CavernWarpAmplitude, 0f),
                WormCellSize = s.WormCellSize,
                WormsPerCell = math.clamp(s.WormsPerCell, 0f, 2f),
                WormStartMinY = s.WormStartMinY,
                WormLength = new int2(s.WormLength.Min, s.WormLength.Max),
                WormMinRadius = s.WormMinRadius,
                WormMaxRadius = s.WormMaxRadius,
                WormRadiusPeriod = s.WormRadiusPeriod,
                WormReach = s.WormReach,
                WormMaxPitch = math.radians(math.clamp(s.WormMaxPitch, 0f, 89f)),
                WormYawJitter = math.radians(math.max(s.WormYawJitter, 0f)),
                WormPitchJitter = math.radians(math.max(s.WormPitchJitter, 0f)),
                WormTurnDamping = math.saturate(s.WormTurnDamping),
                WormBranchChance = math.saturate(s.WormBranchChance),
                WormMinY = math.max(s.WormMinY, BottomLayer.Height),
                WormSteer = math.saturate(s.WormSteer),
                WormLinks = s.WormLinks,
                WormHallLinks = s.WormHallLinks,
                EntranceWavelength = s.EntranceWavelength,
                EntranceThreshold = s.EntranceThreshold,
                EntranceStartDepth = math.max(s.EntranceStartDepth, 0),
                LavaVoxel = Id(s.LavaVoxel, voxelId),
                ObsidianVoxel = density ? Id(s.ObsidianVoxel, voxelId) : (ushort)0,
                LavaLevel = s.LavaLevel,
                LavaMaskWavelength = s.LavaMaskWavelength,
                LavaMaskThreshold = s.LavaMaskThreshold,
                LavaPocketWavelength = new float2(s.LavaPocketWavelength, s.LavaPocketVerticalWavelength),
                LavaPocketThreshold = s.LavaPocketThreshold,
                LavaPocketEdgeRise = math.max(s.LavaPocketEdgeRise, 0f),
                LavaPocketBandMin = math.max(s.LavaPocketBandMin, BottomLayer.Height),
                LavaPocketBandMax = s.LavaPocketBandMax,
                Aquifers = density && s.Aquifers,
                AquiferFloodThreshold = s.AquiferFloodThreshold,
                AquiferSurfaceDepth = math.max(s.AquiferSurfaceDepth, 0),
                AquiferLavaMaxLevel = s.AquiferLavaMaxLevel,
                AquiferLavaThreshold = math.max(s.AquiferLavaThreshold, 0f),
                AquiferWaterMinLevel = s.AquiferWaterMinLevel,
                Canyons = density && s.Canyons,
                CanyonChance = math.saturate(s.CanyonChance),
                CanyonLength = new int2(math.max(1, s.CanyonLengthMin), math.max(math.max(1, s.CanyonLengthMin), s.CanyonLengthMax)),
                CanyonMaxRadius = math.clamp(s.CanyonMaxRadius, 1f, CanyonPath.MaxRadiusLimit),
                CanyonVerticalFactor = math.clamp(s.CanyonVerticalFactor, 1f, CanyonPath.MaxVerticalFactor),
                CanyonWidthJitter = math.saturate(s.CanyonWidthJitter),
                CanyonWidthSmoothness = math.max(1, s.CanyonWidthSmoothness),
                CanyonWallFlatness = math.clamp(s.CanyonWallFlatness, 1f, 16f),
                CanyonMaxPitch = math.saturate(s.CanyonMaxPitch),
                CanyonMaxTurn = math.clamp(s.CanyonMaxTurn, 0f, .5f),
                CanyonGroundShare = math.saturate(s.CanyonGroundShare),
                CanyonDepth = new int2(math.max(0, s.CanyonDepthMin), math.max(math.max(0, s.CanyonDepthMin), s.CanyonDepthMax)),
                CanyonStartY = new int2(s.CanyonStartYMin, math.max(s.CanyonStartYMin, s.CanyonStartYMax)),
                CanyonRoofUnderWater = math.max(s.CanyonRoofUnderWater, 0),
                Carver = density && s.Carver,
                CarverChance = math.saturate(s.CarverChance),
                CarverBound = math.clamp(s.CarverBound, 1, 32),
                CarverY = new int2(math.max(CavePass.FloorY + 1, s.CarverYMin), math.max(math.max(CavePass.FloorY + 1, s.CarverYMin), s.CarverYMax)),
                CarverRange = math.clamp(s.CarverRange, 8, CaveCarver.MaxRangeLimit),
                CarverHorizontal = Ordered(s.CarverHorizontalMin, s.CarverHorizontalMax, .1f, CaveCarver.MaxMultiplierLimit),
                CarverVertical = Ordered(s.CarverVerticalMin, s.CarverVerticalMax, .1f, CaveCarver.MaxMultiplierLimit),
                CarverFloor = Ordered(s.CarverFloorMin, s.CarverFloorMax, -1f, 0f),
                CarverRoomYScale = Ordered(s.CarverRoomYScaleMin, s.CarverRoomYScaleMax, .05f, 1f),
                CarverRoofUnderWater = math.max(s.CarverRoofUnderWater, 0),
                DeepCarverChance = math.saturate(s.DeepCarverChance),
                DeepCarverY = new int2(math.max(CavePass.FloorY + 1, s.DeepCarverYMin),
                    math.max(math.max(CavePass.FloorY + 1, s.DeepCarverYMin), s.DeepCarverYMax)),
                CanyonWaterDistance = math.clamp(s.CanyonWaterDistance, 0, CanyonPass.MaxWaterDistance),
                CanyonRiverWet = math.saturate(s.CanyonRiverWet),
                CanyonMinLength = math.max(0, s.CanyonMinLength),
                WaterSkin = new float2(math.clamp(s.WaterSkinMin, 0f, WaterSkinPass.MaxReach),
                    math.clamp(math.max(s.WaterSkinMin, s.WaterSkinMax), 0f, WaterSkinPass.MaxReach)),
                SeaCaves = density && s.SeaCaves,
                SeaCaveChance = math.saturate(s.SeaCaveChance),
                SeaCaveLength = new int2(math.clamp(s.SeaCaveLengthMin, 2, SeaCavePath.MaxLength),
                    math.clamp(math.max(s.SeaCaveLengthMin, s.SeaCaveLengthMax), 2, SeaCavePath.MaxLength)),
                SeaCaveHeight = new int2(math.clamp(s.SeaCaveHeightMin, 2, SeaCavePath.MaxHeight),
                    math.clamp(math.max(s.SeaCaveHeightMin, s.SeaCaveHeightMax), 2, SeaCavePath.MaxHeight)),
                SeaCaveMinWater = math.max(0, s.SeaCaveMinWater),
                SurfCaveChance = math.saturate(s.SurfCaveChance),
                SurfCaveLinkChance = math.saturate(s.SurfCaveLinkChance),
                SeaHoleChance = math.saturate(s.SeaHoleChance),
                FloorPools = density && s.FloorPools,
                FloorPoolChance = math.saturate(s.FloorPoolChance),
                FloorPoolLargeChance = math.saturate(s.FloorPoolLargeChance),
                FloorPoolMinY = math.max(0, s.FloorPoolMinY),
                Dressing = density && s.Dressing,
                DressPatchCell = math.clamp(s.DressPatchCell, 4, 64),
                MossyPoolChance = math.saturate(s.MossyPoolChance),
                PoolClay = density ? Id(s.PoolClay, voxelId) : (ushort)0,
                PoolIce = density ? Id(s.PoolIce, voxelId) : (ushort)0,
                RimstoneChance = math.saturate(s.RimstoneChance),
                RiverChance = math.saturate(s.RiverChance),
                RimstoneVoxel = density ? Id(s.RimstoneVoxel, voxelId) : (ushort)0,
                SinterVoxel = density ? Id(s.SinterVoxel, voxelId) : (ushort)0,
                VolcanicGeodeFactor = math.max(1f, s.VolcanicGeodeFactor),
                VentReach = math.saturate(s.VentReach),
                BedrockVoxel = Id(s.BedrockVoxel, voxelId),
                BedrockChance1 = math.saturate(s.BedrockChance1),
                BedrockChance2 = math.saturate(s.BedrockChance2),
                DeepSlateVoxel = density ? Id(s.DeepSlateVoxel, voxelId) : (ushort)0,
                DeepSlateHost = Id(s.DeepSlateHost, voxelId),
                DeepSlateTop = s.DeepSlateTop,
                DeepSlateFull = math.min(s.DeepSlateFull, s.DeepSlateTop),
                LargeVeins = density && s.LargeVeins,
                VeinToggleFrequency = 1f / s.VeinToggleWavelength,
                VeinRidgeFrequency = 1f / s.VeinRidgeWavelength,
                VeinGapFrequency = 1f / s.VeinGapWavelength,
                VeinToggleThreshold = math.saturate(s.VeinToggleThreshold),
                VeinRidgeWidth = math.max(s.VeinRidgeWidth, 0f),
                VeinSolidness = math.saturate(s.VeinSolidness),
                VeinRichness = math.saturate(new float2(s.VeinRichness.x, s.VeinRichness.y)),
                VeinGapThreshold = s.VeinGapThreshold,
                VeinEdgeFade = math.max(s.VeinEdgeFade, 1),
                VeinPositive = Vein(s.PositiveVein, s, null, voxelId),
                VeinNegative = Vein(s.NegativeVein, s, null, voxelId),
                VeinThird = Vein(s.ThirdVein, s, biomeSet, voxelId),
                VeinThirdPositive = s.ThirdVeinPositive,
                VeinRawChance = math.saturate(s.VeinRawChance),
                GeodeChance = math.saturate(s.GeodeChance),
                GeodeCellSize = math.max(s.GeodeCellSize, 24),
                GeodeMinY = s.GeodeMinY,
                GeodeMaxY = s.GeodeMaxY,
                GeodeCrackChance = math.saturate(s.GeodeCrackChance),
                GeodeMiddle = Id(s.GeodeMiddle, voxelId),
                GeodeOuter = Id(s.GeodeOuter, voxelId)
            };

            if (density && s.Geodes && s.GeodeCrystals != null){
                ushort[] crystals = new ushort[4];
                foreach (VoxelConfig.Data.Voxel.Voxel v in s.GeodeCrystals)
                    if (v && caves.GeodeCrystalCount < 4)
                        crystals[caves.GeodeCrystalCount++] = Id(v, voxelId);
                caves.GeodeCrystals = new VoxelIds4{ X = crystals[0], Y = crystals[1], Z = crystals[2], W = crystals[3] };
                caves.Geodes = caves.GeodeCrystalCount > 0 && caves.GeodeMiddle != 0 && caves.GeodeOuter != 0;
            }

            BuildClusters(s, density, voxelId, variantOf, allocator, ref caves);

            List<OreRuleDef> ores = new();
            List<OreRule> rules = density ? s.DensityOres : s.Ores;
            if (rules != null)
                for (int i = 0; i < rules.Count; i++){
                    OreRule rule = rules[i];
                    if (rule == null || !rule.Ore || (!rule.Host && (!density || rule.Hosts == OreHosts.Host))) continue;
                    OreRegion region = density ? FindRegion(rule, s.OreRegions) : null;
                    float strength = region != null ? math.saturate(region.Strength) : 0f;
                    ores.Add(new OreRuleDef{
                        Salt = rule.Salt >= 0 ? rule.Salt : i, // the place in the list, as the validator reads it
                        Ore = Id(rule.Ore, voxelId),
                        Host = Id(rule.Host, voxelId),
                        MinY = rule.MinY,
                        MaxY = rule.MaxY,
                        // With a region the cells hold the richest land's count and the region keeps its share (OreVeins.RegionShare).
                        VeinsPerCell = math.max(rule.VeinsPerCell, 0f) * (1f + strength),
                        VeinSize = new int2(rule.VeinSize.Min, rule.VeinSize.Max),
                        Shape = density ? rule.Shape : OreShape.Walk,
                        // The legacy generator keeps v1's single-host walks (AD-39).
                        DeepOre = density ? Id(rule.DeepOre, voxelId) : (ushort)0,
                        Hosts = density ? rule.Hosts : OreHosts.Host,
                        Distribution = density ? rule.Distribution : OreDistribution.Uniform,
                        AirExposureDiscard = density ? math.saturate(rule.AirExposureDiscard) : 0f,
                        BiomeMask = density ? BiomeMask(rule, biomeSet) : uint.MaxValue,
                        PreferHosts = density ? PreferHosts(rule, voxelId) : default,
                        PreferDrop = density && rule.PreferHosts is{ Count: > 0 } ? 1f - 1f / math.max(1f, rule.PreferWeight) : 0f,
                        RegionStrength = strength,
                        RegionInvWavelength = strength > 0f ? 1f / region.Wavelength : 0f,
                        RegionInvSpread = strength > 0f ? 1f / math.max(region.Spread, .05f) : 0f,
                        RegionSalt = strength > 0f ? RegionSalt(region.Name) : 0u
                    });
                }

            // A biome filter reads the padded biome map at the seed column, so a filtered vein must not reach further.
            foreach (OreRuleDef def in ores){
                int reach = def.Shape == OreShape.Walk ? def.VeinSize.y - 1 : OreVeins.BlobReach(def.VeinSize.y);
                if (def.FiltersBiomes && reach > Density.DensityLayout.BiomePadding)
                    throw new InvalidOperationException(
                        $"An ore rule with a biome filter reaches {reach} blocks from its seed, more than the biome map padding {Density.DensityLayout.BiomePadding}.");
            }

            caves.Ores = new NativeArray<OreRuleDef>(ores.ToArray(), allocator);

            // Host classes by voxel id (§10.6); deep rock wins when a voxel is in both lists.
            List<(ushort id, byte kind)> hosts = new();
            if (density){
                if (s.RockHosts != null)
                    foreach (VoxelConfig.Data.Voxel.Voxel v in s.RockHosts)
                        if (v) hosts.Add((Id(v, voxelId), CaveConfig.RockHost));
                if (s.DeepRockHosts != null)
                    foreach (VoxelConfig.Data.Voxel.Voxel v in s.DeepRockHosts)
                        if (v) hosts.Add((Id(v, voxelId), CaveConfig.DeepRockHost));
            }

            int length = 1;
            foreach ((ushort id, byte _) in hosts) length = math.max(length, id + 1);
            byte[] hostClass = new byte[length];
            foreach ((ushort id, byte kind) in hosts)
                if (id != 0) hostClass[id] = Math.Max(hostClass[id], kind);
            caves.HostClass = new NativeArray<byte>(hostClass, allocator);
            BuildLime(s, density, voxelId, hostClass, allocator, ref caves);
            BuildDressing(s, density, biomeSet, voxelId, hostClass, allocator, ref caves);
            BuildDecor(s.Decor, density && s.Dressing, volcano, voxelId, variantOf, layersOf, inLiquidOf, allocator, ref caves);
        }

        /// <summary>
        ///     The pale rocks and the limestone versions of the ores (<see cref="CaveConfig.LimeRock" />, <see cref="CaveConfig.LimeOre" />).
        ///     The deep ore of a rule or a large vein takes the version of its ore. Without a version for any ore the rocks stay empty.
        /// </summary>
        private static void BuildLime(CaveSettings s, bool density, Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId, byte[] hostClass, Allocator allocator,
            ref CaveConfig caves){
            Dictionary<ushort, ushort> ores = new();
            if (density && s.LimeOres != null)
                foreach (LimeOreRow row in s.LimeOres){
                    ushort ore = row != null ? Id(row.Ore, voxelId) : (ushort)0, lime = row != null ? Id(row.LimeOre, voxelId) : (ushort)0;
                    if (ore != 0 && lime != 0) ores[ore] = lime;
                }

            void Deep(ushort ore, ushort deepOre){
                if (deepOre != 0 && ores.TryGetValue(ore, out ushort lime)) ores[deepOre] = lime;
            }

            foreach (OreRuleDef rule in caves.Ores) Deep(rule.Ore, rule.DeepOre);
            foreach (LargeVeinDef vein in new[]{ caves.VeinPositive, caves.VeinNegative, caves.VeinThird }) Deep(vein.Ore, vein.DeepOre);
            Dictionary<ushort, byte> rocks = new();
            if (ores.Count > 0 && s.LimeRocks != null)
                foreach (VoxelConfig.Data.Voxel.Voxel v in s.LimeRocks){
                    ushort id = Id(v, voxelId);
                    if (id != 0) rocks[id] = id < hostClass.Length && hostClass[id] != 0 ? CaveConfig.LimeHost : CaveConfig.LimeLens;
                }

            int rockLength = 1, oreLength = 1;
            foreach (ushort id in rocks.Keys) rockLength = math.max(rockLength, id + 1);
            foreach (ushort id in ores.Keys) oreLength = math.max(oreLength, id + 1);
            byte[] limeRock = new byte[rockLength];
            ushort[] limeOre = new ushort[oreLength];
            foreach (KeyValuePair<ushort, byte> e in rocks) limeRock[e.Key] = e.Value;
            foreach (KeyValuePair<ushort, ushort> e in ores) limeOre[e.Key] = e.Value;
            caves.LimeRock = new NativeArray<byte>(limeRock, allocator);
            caves.LimeOre = new NativeArray<ushort>(limeOre, allocator);
        }

        /// <summary>The forms of the crystal clusters (<see cref="CaveConfig.Clusters" />): each geode crystal's own kind, then the crystal caves'.</summary>
        private static void BuildClusters(CaveSettings s, bool density, Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId, Func<ushort, byte, ushort> variantOf, Allocator allocator,
            ref CaveConfig caves){
            ushort[] forms = new ushort[ClusterForms.Kinds * ClusterForms.Count];
            void Add(int kind, VoxelConfig.Data.Voxel.Voxel voxel){
                ushort id = Id(voxel, voxelId);
                if (id == 0) return;
                for (int form = 0; form < ClusterForms.Count; form++)
                    forms[kind * ClusterForms.Count + form] = variantOf != null ? variantOf(id, VoxelConfig.Data.Voxel.VoxelOrientation.Make(form >> 1, (form & 1) != 0)) : id;
            }

            if (density && s.Geodes && s.GeodeCrystals != null && s.GeodeClusters != null){
                int kind = 0;
                for (int i = 0; i < s.GeodeCrystals.Count && kind < 4; i++)
                    if (s.GeodeCrystals[i]){
                        if (i < s.GeodeClusters.Count) Add(kind, s.GeodeClusters[i]);
                        kind++;
                    }

                caves.GeodeClusterChance = math.saturate(s.GeodeClusterChance);
            }

            if (density && s.Dressing && s.Decor is{ Enabled: true }) Add(ClusterForms.Gypsum, s.Decor.CrystalCluster);
            caves.Clusters = new NativeArray<ushort>(forms, allocator);
        }

        /// <summary>
        ///     The cave decor (§10.19) over the dressing's rows: the hanging pieces and the turned wall plants from
        ///     <paramref name="variantOf" />, the heights of the snow drifts from <paramref name="layersOf" /> (base id, layers →
        ///     id); without them every piece keeps its base voxel.
        /// </summary>
        private static void BuildDecor(CaveDecorSettings s, bool on, VolcanoBodySettings volcano, Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId, Func<ushort, byte, ushort> variantOf,
            Func<ushort, int, ushort> layersOf, Func<ushort, ushort> inLiquidOf, Allocator allocator, ref CaveConfig caves){
            on = on && s is{ Enabled: true } && voxelId != null;
            List<CaveSpeleothemDef> speleothems = new();
            List<CavePlantDef> plants = new();
            byte[] support = new byte[1];
            CaveDecorConfig d = new(){ Enabled = on };
            if (on){
                ushort Turned(ushort id, byte orientation){
                    return id != 0 && variantOf != null ? variantOf(id, orientation) : id;
                }

                if (s.Speleothems != null)
                    foreach (CaveSpeleothemRow r in s.Speleothems){
                        if (r == null) continue;
                        ushort[] up ={ Id(r.PieceBase, voxelId), Id(r.PieceMiddle, voxelId), Id(r.PieceFrustum, voxelId), Id(r.PieceTip, voxelId) };
                        ushort[] down = Array.ConvertAll(up, id => Turned(id, VoxelConfig.Data.Voxel.VoxelOrientation.UpsideDown));
                        speleothems.Add(new CaveSpeleothemDef{
                            Biome = (byte)r.Biome, MaxRadius = (byte)math.clamp(r.MaxRadius, 0, CaveDecor.MaxRadius), Block = Id(r.Block, voxelId),
                            Up = new VoxelIds4{ X = up[0], Y = up[1], Z = up[2], W = up[3] }, Down = new VoxelIds4{ X = down[0], Y = down[1], Z = down[2], W = down[3] },
                            ColumnChance = math.saturate(r.ColumnChance), ClusterChance = math.saturate(r.ClusterChance)
                        });
                    }

                if (s.Plants != null)
                    foreach (CavePlantRow r in s.Plants){
                        ushort id = r != null ? Id(r.Voxel, voxelId) : (ushort)0;
                        if (id == 0) continue;
                        bool wall = r.Place == CavePlantPlace.Wall;
                        // The front points out of the rock.
                        VoxelIds4 turned = new(){
                            X = id, Y = wall ? Turned(id, VoxelConfig.Data.Voxel.VoxelOrientation.FrontPosX) : id,
                            Z = wall ? Turned(id, VoxelConfig.Data.Voxel.VoxelOrientation.FrontNegZ) : id, W = wall ? Turned(id, VoxelConfig.Data.Voxel.VoxelOrientation.FrontNegX) : id
                        };
                        plants.Add(new CavePlantDef{
                            Biome = (byte)r.Biome, NearMouth = r.NearMouth ? (byte)1 : (byte)0, Place = (byte)r.Place, Voxels = turned, PatchMin = r.PatchMin,
                            PatchMax = r.PatchMax, Chance = math.saturate(r.Chance)
                        });
                    }

                d.StoneColumnChance = math.saturate(s.StoneColumnChance);
                d.GlowWorm = Id(s.GlowWorm, voxelId);
                d.GlowColonyChance = math.saturate(s.GlowColonyChance);
                int threads = math.clamp(s.GlowThreads.x, 0, CaveDecor.MaxThreads);
                d.GlowThreads = new int2(threads, math.clamp(s.GlowThreads.y, threads, CaveDecor.MaxThreads));
                d.DriftLayer = Id(s.DriftLayer, voxelId);
                d.DriftBlock = Id(s.DriftBlock, voxelId);
                d.DriftLayers = d.DriftLayer != 0 && layersOf != null ? math.clamp(s.DriftLayer.layers, 1, 7) : 1;
                d.DriftTwoLayers = d.DriftLayers > 1 ? layersOf(d.DriftLayer, 2) : (ushort)0;
                if (d.DriftTwoLayers == 0) d.DriftLayers = 1;
                d.DriftChance = math.saturate(s.DriftChance);
                d.Column = Id(s.ColumnBlock, voxelId);
                d.Ash = Id(s.AshBlock, voxelId);
                d.ColumnPatchMin = s.ColumnPatchMin;
                d.AshPatchMin = s.AshPatchMin;
                d.RootSoil = Id(s.RootSoil, voxelId);
                d.Roots = Id(s.Roots, voxelId);
                d.RootsBase = s.RootsBase != null ? Id(s.RootsBase, voxelId) : d.Roots;
                d.RootsTip = s.RootsTip != null ? Id(s.RootsTip, voxelId) : d.Roots;
                d.DolineRock = Id(s.DolineRock, voxelId);
                d.CrystalLining = Id(s.CrystalLining, voxelId);
                d.Crystal = Id(s.Crystal, voxelId);
                d.SeaCaves = SeaCaveDressConfig.Create(s.SeaCaves, voxelId, variantOf, inLiquidOf);
                support = DecorSupport(caves, d, Id(volcano?.Rock, voxelId), Id(volcano?.FootRock, voxelId), Id(volcano?.Scoria, voxelId), Id(volcano?.DarkScoria, voxelId));
            }

            d.Speleothems = new NativeArray<CaveSpeleothemDef>(speleothems.ToArray(), allocator);
            d.Plants = new NativeArray<CavePlantDef>(plants.ToArray(), allocator);
            d.Support = new NativeArray<byte>(support, allocator);
            caves.Decor = d;
        }

        /// <summary>
        ///     What may carry cave decor (<see cref="CaveDecorConfig.Support" />), from the dressing's hosts, rows and swaps and
        ///     the ores. The rock of the volcanoes' cones (<paramref name="coneRock" />, <paramref name="coneFoot" />), which took
        ///     the dressing back, carries nothing of the mossy, karst and ice caves; the plants at a mouth and snow do lie on it.
        ///     So it is on the scoria of their tubes' floors (<paramref name="scoria" />, <paramref name="darkScoria" />).
        ///     This goes by the voxel, not by the place, so the same basalt in a stratum or round a geode carries none either.
        /// </summary>
        private static byte[] DecorSupport(in CaveConfig caves, in CaveDecorConfig decor, ushort coneRock, ushort coneFoot, ushort scoria, ushort darkScoria){
            Dictionary<ushort, byte> bits = new();
            void Add(ushort id, int b){
                if (id == 0) return;
                bits.TryGetValue(id, out byte old);
                bits[id] = (byte)(old | b);
            }

            const int every = (1 << CaveBiomes.Count) - 1;
            for (int id = 1; id < caves.DressHost.Length; id++)
                if (caves.DressHost[id] != 0)
                    Add((ushort)id, every | CaveDecorConfig.Host | CaveDecorConfig.Field);
            foreach (OreRuleDef o in caves.Ores){
                Add(o.Ore, every | CaveDecorConfig.Host);
                Add(o.DeepOre, every | CaveDecorConfig.Host);
            }

            foreach (ushort lime in caves.LimeOre) Add(lime, every | CaveDecorConfig.Host);

            foreach (CaveDressDef r in caves.DressRows)
                Add(r.Voxel, 1 << r.Biome | (r.Biome == (byte)CaveBiome.Volcanic && r.NearVent == 0 && r.NearLava == 0 ? CaveDecorConfig.Field : 0));
            foreach (CaveSwapDef r in caves.SwapRows)
                Add(r.Voxel, 1 << r.Biome | (r.Biome == (byte)CaveBiome.Volcanic && r.NearVent == 0 ? CaveDecorConfig.Field : 0));
            Add(caves.PoolClay, 1 << (int)CaveBiome.Mossy);
            Add(caves.PoolIce, 1 << (int)CaveBiome.Ice);
            Add(caves.RimstoneVoxel, 1 << (int)CaveBiome.Karst);
            Add(caves.SinterVoxel, 1 << (int)CaveBiome.Volcanic);
            // The volcanic floors the decor itself lays, for the basalt columns and tips on them.
            Add(decor.Column, 1 << (int)CaveBiome.Volcanic);
            Add(decor.Ash, 1 << (int)CaveBiome.Volcanic);
            // Nothing stands on or hangs from what the dressing puts beside lava: it is too hot there.
            foreach (CaveDressDef r in caves.DressRows)
                if (r.NearLava > 0) bits.Remove(r.Voxel);
            const int cool = 1 << (int)CaveBiome.Mossy | 1 << (int)CaveBiome.Karst | 1 << (int)CaveBiome.Ice;
            foreach (ushort cone in new[]{ coneRock, coneFoot })
                if (bits.TryGetValue(cone, out byte carries)) bits[cone] = (byte)(carries & ~cool);
            Add(scoria, CaveDecorConfig.Host);
            Add(darkScoria, CaveDecorConfig.Host);
            int length = 1;
            foreach (ushort id in bits.Keys) length = math.max(length, id + 1);
            byte[] support = new byte[length];
            foreach (KeyValuePair<ushort, byte> e in bits) support[e.Key] = e.Value;
            return support;
        }

        /// <summary>
        ///     The cave dressing's rows, swap rows and hosts (§10.19): the rock and deep rock hosts without the voxels a biome
        ///     puts on top or under its top (AD-86, AD-116). A row without a voxel id (no registry) is left out.
        /// </summary>
        private static void BuildDressing(CaveSettings s, bool density, BiomeSet biomeSet, Func<VoxelConfig.Data.Voxel.Voxel, ushort> voxelId, byte[] hostClass,
            Allocator allocator, ref CaveConfig caves){
            List<CaveDressDef> rows = new();
            List<CaveSwapDef> swaps = new();
            List<(int priority, CaveSwapDef row)> ranked = new();
            byte[] dressHost = new byte[hostClass.Length];
            if (density && s.Dressing){
                // The rows near lava from the smallest distance on, then the others, each floors, then ceilings, then walls:
                // the pass tries a biome's rows in this order, so a ledge over lava, ceiling and wall at once, still gets its margin.
                const int faces = (int)CaveDressFace.LowWall + 1;
                if (s.DressRows != null)
                    for (int k = 0; k < (CaveDressing.MaxLavaReach + 1) * faces; k++)
                        foreach (CaveDressRow r in s.DressRows){
                            // The last round holds the rows that ask for no lava.
                            if (r == null || (int)r.Face != k % faces || (math.clamp(r.NearLava, 0, CaveDressing.MaxLavaReach) + CaveDressing.MaxLavaReach) % (CaveDressing.MaxLavaReach + 1) != k / faces) continue;
                            ushort id = Id(r.Voxel, voxelId);
                            if (id == 0) continue;
                            rows.Add(new CaveDressDef{
                                Biome = (byte)r.Biome, Face = (byte)r.Face, Depth = (byte)(r.Face >= CaveDressFace.Wall ? 1 : math.clamp(r.Depth, 1, 3)),
                                NearVent = r.NearVent ? (byte)1 : (byte)0, NearLava = (byte)math.clamp(r.NearLava, 0, CaveDressing.MaxLavaReach),
                                FromLava = (byte)math.clamp(r.FromLava, 0, CaveDressing.MaxLavaReach - 1), Voxel = id, PatchMin = r.PatchMin, PatchMax = r.PatchMax, Chance = math.saturate(r.Chance)
                            });
                        }

                if (s.SwapRows != null)
                    for (int i = 0; i < s.SwapRows.Count; i++){
                        CaveSwapRow r = s.SwapRows[i];
                        ushort id = r != null ? Id(r.Voxel, voxelId) : (ushort)0;
                        if (id == 0) continue;
                        ranked.Add((r.Priority, new CaveSwapDef{
                            Biome = (byte)r.Biome, NearVent = r.NearVent ? (byte)1 : (byte)0, Voxel = id, Cell = math.max(4, r.Wavelength), CellY = math.max(2, r.Height),
                            Threshold = r.Threshold, Salt = Core.HashSalts.CaveSwap ^ (uint)((r.Salt >= 0 ? r.Salt : i) + 1) * 0x9E3779B9u
                        }));
                    }

                // A stable sort: rows of one priority keep the order of the settings.
                foreach ((int _, CaveSwapDef row) in System.Linq.Enumerable.OrderByDescending(ranked, e => e.priority)) swaps.Add(row);

                HashSet<VoxelConfig.Data.Voxel.Voxel> tops = Geology.Strata.SurfaceTops(biomeSet);
                HashSet<ushort> topIds = new();
                foreach (VoxelConfig.Data.Voxel.Voxel v in tops) topIds.Add(Id(v, voxelId));
                for (int id = 1; id < hostClass.Length; id++)
                    if (hostClass[id] != 0 && !topIds.Contains((ushort)id))
                        dressHost[id] = 1;
            }

            caves.DressRows = new NativeArray<CaveDressDef>(rows.ToArray(), allocator);
            caves.SwapRows = new NativeArray<CaveSwapDef>(swaps.ToArray(), allocator);
            caves.DressHost = new NativeArray<byte>(dressHost, allocator);
        }

        /// <summary>
        ///     The bits of the BiomeSet indices of <paramref name="rule" />'s biomes (the ids of the hard biome map);
        ///     every bit when the list is empty. A listed biome that is not in the set is reported.
        /// </summary>
        /// <summary>A smallest and largest value, each clamped to [<paramref name="lo" />, <paramref name="hi" />], the largest at least the smallest.</summary>
        private static float2 Ordered(float min, float max, float lo, float hi){
            float a = math.clamp(min, lo, hi);
            return new float2(a, math.clamp(math.max(a, max), lo, hi));
        }

        /// <summary>The <see cref="CaveSettings.OreRegions" /> row <paramref name="rule" /> names; null for none or an empty name.</summary>
        private static OreRegion FindRegion(OreRule rule, List<OreRegion> regions){
            if (string.IsNullOrEmpty(rule.Region)) return null;
            OreRegion row = regions?.Find(r => r != null && r.Name == rule.Region);
            if (row == null) throw new InvalidOperationException($"Ore rule {(rule.Ore ? rule.Ore.name : "?")}: no ore region '{rule.Region}'.");
            if (!(row.Wavelength > 0f) || float.IsPositiveInfinity(row.Wavelength))
                throw new InvalidOperationException($"Ore region '{row.Name}': the wavelength must be positive and finite, got {row.Wavelength}.");
            return row;
        }

        /// <summary>The noise salt of an ore region: its name's FNV-1a hash with <see cref="HashSalts.OreRegion" />, so it does not move with the row order.</summary>
        internal static uint RegionSalt(string name){
            uint h = 2166136261u;
            foreach (char ch in name){
                h ^= ch;
                h *= 16777619u;
            }

            return h ^ HashSalts.OreRegion;
        }

        private static uint BiomeMask(OreRule rule, BiomeSet set){
            return BiomeMask(rule.Biomes, set, $"Ore rule {(rule.Ore ? rule.Ore.name : "?")}");
        }

        /// <summary>The BiomeSet indices of <paramref name="biomes" /> as bits; none: every biome (all bits).</summary>
        private static uint BiomeMask(List<Biome> biomes, BiomeSet set, string owner){
            if (biomes == null || biomes.Count == 0) return uint.MaxValue;
            uint mask = 0;
            foreach (Biome biome in biomes){
                if (!biome) continue;
                int index = set && set.Biomes != null ? set.Biomes.IndexOf(biome) : -1;
                if (index < 0 || index >= 32)
                    throw new InvalidOperationException($"{owner}: biome {biome.name} is not in the BiomeSet.");
                mask |= 1u << index;
            }

            return mask;
        }

        /// <summary>
        ///     Climate instances T, F, C, E, W from the asset. Each instance gets its own gradient salt. Fills
        ///     <paramref name="climate" /> one profile at a time, so a throw leaves only disposable state.
        /// </summary>
        private static void BuildClimate(WorldGenSettings settings, int seed, ref ClimateParams climate){
            climate.ContinentalHumidityInfluence = settings.ContinentalHumidityInfluence;
            climate.ContinentalTemperatureInfluence = settings.ContinentalTemperatureInfluence;
            climate.WGain = settings.WGain;
            climate.FrequencyScale = settings.ClimateFrequencyScale;
            climate.Temperature = new NoiseProfile(settings.temperatureProfile.ToStruct(seed, HashSalts.TemperatureNoise));
            climate.Humidity = new NoiseProfile(settings.humidityProfile.ToStruct(seed, HashSalts.HumidityNoise));
            climate.Continental = new WarpedNoiseLayer(settings.continentalLayer.ToStruct(seed,
                HashSalts.ContinentalNoise, HashSalts.ContinentalWarpX, HashSalts.ContinentalWarpY));
            climate.Erosion = new NoiseProfile(settings.erosionProfile.ToStruct(seed, HashSalts.ErosionNoise));
            climate.Weirdness = new NoiseProfile(settings.weirdnessProfile.ToStruct(seed, HashSalts.WeirdnessNoise));
        }

        /// <summary>
        ///     Kernel taps once per settings change; empty arrays for stages without a spatial kernel. Also decides
        ///     whether both stages can share one set of weights.
        /// </summary>
        private static void BuildKernels(WorldGenSettings settings, BlendMethod heightMethod, Allocator allocator,
            ref WorldGenConfig cfg){
            bool biomeFirst = settings.Architecture == GenArchitecture.BiomeFirst;
            BlendMethod materialMethod = settings.MaterialMethod;
            if (materialMethod == BlendMethod.DistanceBlend)
                cfg.MaterialKernel = KernelSet.Build(settings.MaterialBlendWidth, allocator, out cfg.MaterialTaps);
            else cfg.MaterialTaps = new NativeArray<KernelTap>(0, allocator);
            if (biomeFirst && heightMethod is BlendMethod.DistanceBlend or BlendMethod.DistortedBoundary)
                cfg.HeightKernel = KernelSet.Build(settings.HeightBlendWidth, allocator, out cfg.HeightTaps);
            else cfg.HeightTaps = new NativeArray<KernelTap>(0, allocator);
            cfg.StagesShareWeights = biomeFirst && materialMethod == heightMethod && materialMethod switch{
                BlendMethod.None => true,
                BlendMethod.DistanceBlend => settings.MaterialBlendWidth == settings.HeightBlendWidth,
                BlendMethod.ParameterSpaceWeighting => settings.MaterialSigma == settings.HeightSigma,
                _ => false // DistortedBoundary: warp only (material) vs. warp + distance blend (height)
            };
        }
    }
}
