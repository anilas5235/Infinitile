using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Flora;
using UnityEngine;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     Canonical JSON tree of a <see cref="WorldGenSettings" /> asset: every parameter that influences generation,
    ///     with the <see cref="BiomeSet" /> and <see cref="TerrainSplineSet" /> contents inlined. Run manifests hash
    ///     the text, so keys and values must not change for unchanged settings.
    /// </summary>
    internal static class WorldGenSettingsJson{
        /// <summary>Serialized tree of <paramref name="settings" />; <paramref name="seed" /> adds the world seed.</summary>
        internal static string Serialize(WorldGenSettings settings, int? seed){
            return CanonicalJson.Serialize(ToTree(settings, seed));
        }

        private static Dictionary<string, object> ToTree(WorldGenSettings s, int? seed){
            Dictionary<string, object> tree = new(){
                ["Architecture"] = s.Architecture,
                ["MaterialMethod"] = s.MaterialMethod,
                ["MaterialBlendWidth"] = s.MaterialBlendWidth,
                ["MaterialBorderWavelength"] = s.MaterialBorderWavelength,
                ["MaterialSigma"] = s.MaterialSigma,
                ["HeightMethod"] = s.HeightMethod,
                ["HeightBlendWidth"] = s.HeightBlendWidth,
                ["HeightSigma"] = s.HeightSigma,
                ["WarpAmplitude"] = s.WarpAmplitude,
                ["WarpWavelength"] = s.WarpWavelength,
                ["WarpOctaves"] = s.WarpOctaves,
                ["LambdaTemperature"] = s.LambdaTemperature,
                ["LambdaHumidity"] = s.LambdaHumidity,
                ["LambdaContinental"] = s.LambdaContinental,
                ["LambdaErosion"] = s.LambdaErosion,
                ["LambdaPV"] = s.LambdaPV,
                ["BiomeHeightSmoothing"] = s.BiomeHeightSmoothing,
                ["BiomeHeightOctaves"] = s.BiomeHeightOctaves,
                ["BiomeHeightPeaks"] = s.BiomeHeightPeaks,
                ["LambdaHeight"] = s.LambdaHeight,
                ["HeightMin"] = s.HeightMin,
                ["HeightMax"] = s.HeightMax,
                ["HeightSoftBand"] = s.HeightSoftBand,
                ["WaterLevel"] = s.WaterLevel,
                ["WaterVoxel"] = VoxelName(s.WaterVoxel),
                ["IceVoxel"] = VoxelName(s.IceVoxel),
                ["OctaveWavelengths"] = s.OctaveWavelengths ?? Array.Empty<float>(),
                ["GlobalOctaveWeights"] = s.GlobalOctaveWeights ?? Array.Empty<float>(),
                ["PeakWavelength"] = s.PeakWavelength,
                ["WGain"] = s.WGain,
                ["ClimateFrequencyScale"] = s.ClimateFrequencyScale,
                ["TemperatureProfile"] = ProfileTree(s.temperatureProfile),
                ["HumidityProfile"] = ProfileTree(s.humidityProfile),
                ["ContinentalLayer"] = LayerTree(s.continentalLayer),
                ["ContinentalHumidityInfluence"] = s.ContinentalHumidityInfluence,
                ["ContinentalTemperatureInfluence"] = s.ContinentalTemperatureInfluence,
                ["ErosionProfile"] = ProfileTree(s.erosionProfile),
                ["WeirdnessProfile"] = ProfileTree(s.weirdnessProfile),
                ["EnableClimateOverrides"] = s.EnableClimateOverrides,
                ["FreezeTemperature"] = s.FreezeTemperature,
                ["SnowLineHeight"] = s.SnowLineHeight,
                ["SnowLineNoiseAmplitude"] = s.SnowLineNoiseAmplitude,
                ["SnowLineNoiseWavelength"] = s.SnowLineNoiseWavelength,
                ["TreeLineHeight"] = s.TreeLineHeight,
                ["TreeLineNoiseAmplitude"] = s.TreeLineNoiseAmplitude,
                ["TreeLineNoiseWavelength"] = s.TreeLineNoiseWavelength,
                ["FreezeNoiseAmplitude"] = s.FreezeNoiseAmplitude,
                ["FreezeNoiseWavelength"] = s.FreezeNoiseWavelength,
                ["StrataPeriod"] = s.StrataPeriod,
                ["StrataThickness"] = s.StrataThickness,
                ["StrataWarpAmplitude"] = s.StrataWarpAmplitude,
                ["StrataWarpWavelength"] = s.StrataWarpWavelength,
                ["BeachWavelength"] = s.BeachWavelength,
                ["BeachThreshold"] = s.BeachThreshold,
                ["BeachRamp"] = s.BeachRamp,
                ["BeachWaterDistance"] = s.BeachWaterDistance,
                ["TreeSpacingRadius"] = s.TreeSpacingRadius,
                ["FloraDensityNoise"] = s.FloraDensityNoise,
                ["TreesDensityWavelength"] = s.TreesDensityWavelength,
                ["TreesDensityContrast"] = s.TreesDensityContrast,
                ["UndergrowthDensityWavelength"] = s.UndergrowthDensityWavelength,
                ["UndergrowthDensityContrast"] = s.UndergrowthDensityContrast,
                ["FlowersDensityWavelength"] = s.FlowersDensityWavelength,
                ["FlowersDensityContrast"] = s.FlowersDensityContrast,
                ["GroundDetailsDensityWavelength"] = s.GroundDetailsDensityWavelength,
                ["GroundDetailsDensityContrast"] = s.GroundDetailsDensityContrast,
                ["Caves"] = CaveTree(s.Caves),
                ["Biomes"] = BiomeSetTree(s.Biomes),
                ["Splines"] = s.Splines ? s.Splines.ToTree() : null
            };
            // The v2 keys are written only off their defaults, so the manifests of v1 runs keep their hash.
            if (s.Generator != WorldGenerator.HeightField){
                tree["Generator"] = s.Generator;
                tree["DensityStoneVoxel"] = VoxelName(s.DensityStoneVoxel);
            }

            // Written only when there are feature rows, so the manifests of earlier runs keep their hash.
            if (s.Features is{ Count: > 0 }) tree["Features"] = FeatureTree(s.Features);
            // Likewise only with strata rules.
            if (s.Strata != null && (s.Strata.Rules is{ Count: > 0 } || s.Strata.Bodies is{ Count: > 0 } || s.Strata.Ribbons is{ Count: > 0 }))
                tree["Strata"] = StrataTree(s.Strata);
            // Likewise only with a cone rock.
            if (s.Volcano != null && s.Volcano.Rock)
                tree["Volcano"] = new Dictionary<string, object>{
                    ["Rock"] = VoxelName(s.Volcano.Rock), ["FootRock"] = VoxelName(s.Volcano.FootRock), ["Obsidian"] = VoxelName(s.Volcano.Obsidian),
                    ["Sulfur"] = VoxelName(s.Volcano.Sulfur), ["Ash"] = VoxelName(s.Volcano.Ash)
                };
            // Likewise only with a surface dress.
            if (s.Volcano != null && (s.Volcano.Scoria || s.Volcano.Magma || s.Volcano.Glow || s.Volcano.Columns))
                tree["VolcanoDress"] = new Dictionary<string, object>{
                    ["Scoria"] = VoxelName(s.Volcano.Scoria), ["DarkScoria"] = VoxelName(s.Volcano.DarkScoria), ["Magma"] = VoxelName(s.Volcano.Magma),
                    ["Glow"] = VoxelName(s.Volcano.Glow), ["Columns"] = VoxelName(s.Volcano.Columns)
                };
            // Likewise only with vent fields.
            if (s.Volcano != null && (s.Volcano.VentChimney || s.Volcano.VentWorms))
                tree["VentDress"] = new Dictionary<string, object>{ ["Chimney"] = VoxelName(s.Volcano.VentChimney), ["Worms"] = VoxelName(s.Volcano.VentWorms) };

            if (seed.HasValue) tree["Seed"] = seed.Value;
            return tree;
        }

        private static Dictionary<string, object> ProfileTree(NoiseProfileSettings p){
            if (p == null) return null;
            return new Dictionary<string, object>{
                ["Scale"] = p.scale,
                ["Persistance"] = p.persistance,
                ["Lacunarity"] = p.lacunarity,
                ["Octaves"] = p.octaves
            };
        }

        private static Dictionary<string, object> LayerTree(WarpedNoiseLayerSettings l){
            if (l == null) return null;
            List<object> curve = new();
            if (l.redistributionCurve != null)
                foreach (Keyframe k in l.redistributionCurve.keys) curve.Add(new[]{ k.time, k.value });
            return new Dictionary<string, object>{
                ["BaseNoise"] = ProfileTree(l.baseNoise),
                ["WarpNoise"] = ProfileTree(l.warpNoise),
                ["WarpStrength"] = l.warpStrength,
                ["RedistributionCurve"] = curve
            };
        }

        private static List<object> FeatureTree(List<FeatureType> rows){
            List<object> list = new();
            foreach (FeatureType t in rows){
                if (t == null){
                    list.Add(null);
                    continue;
                }

                List<object> provinces = new(), biomes = new(), conditions = new();
                for (int p = 0; p < Geology.GeologyLayer.ProvinceCount; p++)
                    if (((int)t.Provinces & (1 << p)) != 0) provinces.Add(((Geology.Province)p).ToString());
                if (t.Biomes != null)
                    foreach (Biome b in t.Biomes) biomes.Add(b ? b.name : null);
                if (t.Conditions != null)
                    foreach (FeatureCondition c in t.Conditions)
                        conditions.Add(c == null ? null : new Dictionary<string, object>{ ["Output"] = c.Output, ["Min"] = c.Min, ["Max"] = c.Max });
                Dictionary<string, object> row = new(){
                    ["Name"] = t.Name,
                    ["CellSize"] = t.CellSize,
                    ["Rarity"] = t.Rarity,
                    ["Spacing"] = t.Spacing,
                    ["RadiusMin"] = t.RadiusMin,
                    ["RadiusMax"] = t.RadiusMax,
                    ["Salt"] = t.Salt,
                    ["Provinces"] = provinces,
                    ["Biomes"] = biomes,
                    ["Conditions"] = conditions,
                    ["NearFault"] = t.NearFault
                };
                // Written only when set, so the manifests of rows without them keep their hash.
                if (t.Shape != Geology.FeatureShape.None){
                    row["Shape"] = t.Shape.ToString();
                    row["ShapeRadius"] = new[]{ t.ShapeRadiusMin, t.ShapeRadiusMax };
                    row["ListRadius"] = new Dictionary<string, object>{ ["Scale"] = t.ListRadiusScale, ["Add"] = t.ListRadiusAdd };
                    if (t.VariantWeights is{ Count: > 0 }) row["VariantWeights"] = t.VariantWeights.ToArray();
                    if (t.ActivityWeights is{ Count: > 0 }) row["ActivityWeights"] = t.ActivityWeights.ToArray();
                    if (t.Fluid != Geology.LocalFluidKind.None) row["Fluid"] = new Dictionary<string, object>{ ["Kind"] = t.Fluid.ToString(), ["Level"] = t.FluidLevel };
                }

                if (t.ConditionsFirst) row["ConditionsFirst"] = true;
                if (t.AvoidVolcano > 0) row["AvoidVolcano"] = t.AvoidVolcano;
                if (t.AvoidIslands > 0) row["AvoidIslands"] = t.AvoidIslands;
                list.Add(row);
            }

            return list;
        }

        private static List<object> Provinces(ProvinceMask mask){
            List<object> provinces = new();
            for (int p = 0; p < Geology.GeologyLayer.ProvinceCount; p++)
                if (((int)mask & (1 << p)) != 0) provinces.Add(((Geology.Province)p).ToString());
            return provinces;
        }

        private static List<object> BiomeNames(List<Biome> biomes){
            List<object> names = new();
            if (biomes != null)
                foreach (Biome b in biomes) names.Add(b ? b.name : null);
            return names;
        }

        private static List<object> Conditions(List<FeatureCondition> list){
            List<object> conditions = new();
            if (list != null)
                foreach (FeatureCondition c in list)
                    conditions.Add(c == null ? null : new Dictionary<string, object>{ ["Output"] = c.Output, ["Min"] = c.Min, ["Max"] = c.Max });
            return conditions;
        }



        private static Dictionary<string, object> StrataTree(StrataSettings s){
            List<object> bodies = new(), ribbons = new();
            if (s.Bodies != null)
                foreach (StrataBody b in s.Bodies)
                    bodies.Add(b == null
                        ? null
                        : new Dictionary<string, object>{
                            ["Name"] = b.Name,
                            ["Feature"] = b.Feature,
                            ["Shape"] = b.Shape.ToString(),
                            ["Voxel"] = VoxelName(b.Voxel),
                            ["Bottom"] = b.Bottom,
                            ["Top"] = new[]{ b.TopMin, b.TopMax },
                            ["Drop"] = b.Drop,
                            ["Wobble"] = b.Wobble,
                            ["WobbleWavelength"] = b.WobbleWavelength,
                            ["Drift"] = b.Drift,
                            ["Lobe"] = b.Lobe,
                            ["ShapeWavelength"] = b.ShapeWavelength,
                            ["Halo"] = VoxelName(b.Halo),
                            ["HaloThickness"] = new[]{ b.HaloMin, b.HaloMax },
                            ["DatumBend"] = b.DatumBend,
                            ["Taper"] = b.Taper,
                            ["Hosts"] = VoxelNames(b.Hosts),
                            ["Salt"] = b.Salt
                        });
            if (s.Ribbons != null)
                foreach (StrataRibbon r in s.Ribbons)
                    ribbons.Add(r == null
                        ? null
                        : new Dictionary<string, object>{
                            ["Name"] = r.Name,
                            ["Voxel"] = VoxelName(r.Voxel),
                            ["Wavelength"] = r.Wavelength,
                            ["Width"] = new[]{ r.WidthMin, r.WidthMax },
                            ["WidthWavelength"] = r.WidthWavelength,
                            ["PieceWavelength"] = r.PieceWavelength,
                            ["PieceThreshold"] = r.PieceThreshold,
                            ["Bottom"] = r.Bottom,
                            ["TopDepth"] = r.TopDepth,
                            ["Provinces"] = Provinces(r.Provinces),
                            ["Biomes"] = BiomeNames(r.Biomes),
                            ["BiomeMinWeight"] = r.BiomeMinWeight,
                            ["BiomeEdge"] = r.BiomeEdge,
                            ["Conditions"] = Conditions(r.Conditions),
                            ["Hosts"] = VoxelNames(r.Hosts),
                            ["Salt"] = r.Salt
                        });
            List<object> rules = new();
            foreach (StrataRule r in s.Rules ?? new List<StrataRule>()){
                if (r == null){
                    rules.Add(null);
                    continue;
                }

                List<object> conditions = new(), hosts = new();
                if (r.Conditions != null)
                    foreach (FeatureCondition c in r.Conditions)
                        conditions.Add(c == null ? null : new Dictionary<string, object>{ ["Output"] = c.Output, ["Min"] = c.Min, ["Max"] = c.Max });
                if (r.Hosts != null)
                    foreach (VoxelConfig.Data.Voxel.Voxel h in r.Hosts) hosts.Add(VoxelName(h));
                rules.Add(new Dictionary<string, object>{
                    ["Name"] = r.Name,
                    ["Voxel"] = VoxelName(r.Voxel),
                    ["Reference"] = r.Reference.ToString(),
                    ["Top"] = r.Top,
                    ["Thickness"] = new[]{ r.ThicknessMin, r.ThicknessMax },
                    ["ThicknessWavelength"] = r.ThicknessWavelength,
                    ["Period"] = r.Period,
                    ["LensWavelength"] = r.LensWavelength,
                    ["LensThreshold"] = r.LensThreshold,
                    ["Tilt"] = r.Tilt,
                    ["TiltWavelength"] = r.TiltWavelength,
                    ["Depth"] = new[]{ r.DepthMin, r.DepthMax },
                    ["Buried"] = r.Buried,
                    ["Provinces"] = Provinces(r.Provinces),
                    ["Biomes"] = BiomeNames(r.Biomes),
                    ["BiomeMinWeight"] = r.BiomeMinWeight,
                    ["BiomeEdge"] = r.BiomeEdge,
                    ["Conditions"] = conditions,
                    ["Hosts"] = hosts,
                    ["UseCut"] = r.UseCut,
                    ["CutAbove"] = r.CutAbove,
                    ["CutOffset"] = r.CutOffset,
                    ["Salt"] = r.Salt
                });
            }

            return new Dictionary<string, object>{
                ["DatumStride"] = s.DatumStride,
                ["DatumBase"] = s.DatumBase,
                ["FoldAmplitude"] = s.FoldAmplitude,
                ["FoldWavelength"] = s.FoldWavelength,
                ["FoldBiomes"] = BiomeNames(s.FoldBiomes),
                ["NoSkinBiomes"] = BiomeNames(s.NoSkinBiomes),
                ["SkinDepth"] = s.SkinDepth,
                ["OreFreeBiomes"] = BiomeNames(s.OreFreeBiomes),
                ["OreFreeDepth"] = s.OreFreeDepth,
                ["Rules"] = rules,
                ["Bodies"] = bodies,
                ["Ribbons"] = ribbons
            };
        }

        private static List<object> OreTree(List<OreRule> rules, bool shape){
            List<object> ores = new();
            if (rules == null) return ores;
            foreach (OreRule rule in rules){
                if (rule == null){
                    ores.Add(null);
                    continue;
                }

                Dictionary<string, object> o = new(){
                    ["Ore"] = VoxelName(rule.Ore),
                    ["Host"] = VoxelName(rule.Host),
                    ["MinY"] = rule.MinY,
                    ["MaxY"] = rule.MaxY,
                    ["VeinsPerCell"] = rule.VeinsPerCell,
                    ["VeinSize"] = Range(rule.VeinSize)
                };
                if (shape){
                    o["Shape"] = rule.Shape.ToString();
                    o["Hosts"] = rule.Hosts.ToString();
                    o["DeepOre"] = VoxelName(rule.DeepOre);
                    o["Distribution"] = rule.Distribution.ToString();
                    o["AirExposureDiscard"] = rule.AirExposureDiscard;
                    List<object> biomes = new();
                    if (rule.Biomes != null)
                        foreach (Biome b in rule.Biomes) biomes.Add(b ? b.name : null);
                    o["Biomes"] = biomes;
                    List<object> prefer = new();
                    if (rule.PreferHosts != null)
                        foreach (VoxelConfig.Data.Voxel.Voxel v in rule.PreferHosts) prefer.Add(VoxelName(v));
                    o["PreferHosts"] = prefer;
                    o["PreferWeight"] = rule.PreferWeight;
                    o["Region"] = rule.Region ?? "";
                    o["Salt"] = rule.Salt;
                }

                ores.Add(o);
            }

            return ores;
        }

        private static List<object> RegionTree(List<OreRegion> rows){
            List<object> regions = new();
            if (rows == null) return regions;
            foreach (OreRegion row in rows)
                regions.Add(row == null
                    ? null
                    : new Dictionary<string, object>{
                        ["Name"] = row.Name ?? "",
                        ["Wavelength"] = row.Wavelength,
                        ["Strength"] = row.Strength,
                        ["Spread"] = row.Spread
                    });
            return regions;
        }

        private static Dictionary<string, object> CaveTree(CaveSettings c){
            if (c == null) return null;
            List<object> ores = OreTree(c.Ores, false), densityOres = OreTree(c.DensityOres, true);

            return new Dictionary<string, object>{
                ["Enabled"] = c.Enabled,
                ["Cover"] = c.Cover,
                ["CavernWavelength"] = c.CavernWavelength,
                ["CavernVerticalWavelength"] = c.CavernVerticalWavelength,
                ["CavernThreshold"] = c.CavernThreshold,
                ["CavernEdgeRise"] = c.CavernEdgeRise,
                ["CavernFloorRise"] = c.CavernFloorRise,
                ["CavernBandMin"] = c.CavernBandMin,
                ["CavernBandMax"] = c.CavernBandMax,
                ["CavernMaskWavelength"] = c.CavernMaskWavelength,
                ["CavernMaskThreshold"] = c.CavernMaskThreshold,
                ["PillarWavelength"] = c.PillarWavelength,
                ["PillarVerticalWavelength"] = c.PillarVerticalWavelength,
                ["PillarThreshold"] = c.PillarThreshold,
                ["CavernDetailWavelength"] = c.CavernDetailWavelength,
                ["CavernDetailAmplitude"] = c.CavernDetailAmplitude,
                ["CavernDetailRidged"] = c.CavernDetailRidged,
                ["CavernWarpWavelength"] = c.CavernWarpWavelength,
                ["CavernWarpAmplitude"] = c.CavernWarpAmplitude,
                ["WormCellSize"] = c.WormCellSize,
                ["WormsPerCell"] = c.WormsPerCell,
                ["WormStartMinY"] = c.WormStartMinY,
                ["WormLength"] = Range(c.WormLength),
                ["WormMinRadius"] = c.WormMinRadius,
                ["WormMaxRadius"] = c.WormMaxRadius,
                ["WormRadiusPeriod"] = c.WormRadiusPeriod,
                ["WormReach"] = c.WormReach,
                ["WormMaxPitch"] = c.WormMaxPitch,
                ["WormYawJitter"] = c.WormYawJitter,
                ["WormPitchJitter"] = c.WormPitchJitter,
                ["WormTurnDamping"] = c.WormTurnDamping,
                ["WormBranchChance"] = c.WormBranchChance,
                ["WormMinY"] = c.WormMinY,
                ["WormLinks"] = c.WormLinks,
                ["WormHallLinks"] = c.WormHallLinks,
                ["WormSteer"] = c.WormSteer,
                ["EntranceWavelength"] = c.EntranceWavelength,
                ["EntranceThreshold"] = c.EntranceThreshold,
                ["EntranceStartDepth"] = c.EntranceStartDepth,
                ["LavaVoxel"] = VoxelName(c.LavaVoxel),
                ["ObsidianVoxel"] = VoxelName(c.ObsidianVoxel),
                ["LavaLevel"] = c.LavaLevel,
                ["LavaMaskWavelength"] = c.LavaMaskWavelength,
                ["LavaMaskThreshold"] = c.LavaMaskThreshold,
                ["LavaPocketWavelength"] = c.LavaPocketWavelength,
                ["LavaPocketVerticalWavelength"] = c.LavaPocketVerticalWavelength,
                ["LavaPocketThreshold"] = c.LavaPocketThreshold,
                ["LavaPocketEdgeRise"] = c.LavaPocketEdgeRise,
                ["LavaPocketBandMin"] = c.LavaPocketBandMin,
                ["LavaPocketBandMax"] = c.LavaPocketBandMax,
                ["Aquifers"] = c.Aquifers,
                ["AquiferFloodThreshold"] = c.AquiferFloodThreshold,
                ["AquiferSurfaceDepth"] = c.AquiferSurfaceDepth,
                ["AquiferLavaMaxLevel"] = c.AquiferLavaMaxLevel,
                ["AquiferLavaThreshold"] = c.AquiferLavaThreshold,
                ["AquiferWaterMinLevel"] = c.AquiferWaterMinLevel,
                ["Canyons"] = c.Canyons,
                ["CanyonChance"] = c.CanyonChance,
                ["CanyonLengthMin"] = c.CanyonLengthMin,
                ["CanyonLengthMax"] = c.CanyonLengthMax,
                ["CanyonMaxRadius"] = c.CanyonMaxRadius,
                ["CanyonVerticalFactor"] = c.CanyonVerticalFactor,
                ["CanyonWidthJitter"] = c.CanyonWidthJitter,
                ["CanyonWidthSmoothness"] = c.CanyonWidthSmoothness,
                ["CanyonWallFlatness"] = c.CanyonWallFlatness,
                ["CanyonMaxPitch"] = c.CanyonMaxPitch,
                ["CanyonMaxTurn"] = c.CanyonMaxTurn,
                ["CanyonGroundShare"] = c.CanyonGroundShare,
                ["CanyonDepthMin"] = c.CanyonDepthMin,
                ["CanyonDepthMax"] = c.CanyonDepthMax,
                ["CanyonStartYMin"] = c.CanyonStartYMin,
                ["CanyonStartYMax"] = c.CanyonStartYMax,
                ["CanyonRoofUnderWater"] = c.CanyonRoofUnderWater,
                ["Carver"] = c.Carver,
                ["CarverChance"] = c.CarverChance,
                ["CarverBound"] = c.CarverBound,
                ["CarverYMin"] = c.CarverYMin,
                ["CarverYMax"] = c.CarverYMax,
                ["CarverRange"] = c.CarverRange,
                ["CarverHorizontalMin"] = c.CarverHorizontalMin,
                ["CarverHorizontalMax"] = c.CarverHorizontalMax,
                ["CarverVerticalMin"] = c.CarverVerticalMin,
                ["CarverVerticalMax"] = c.CarverVerticalMax,
                ["CarverFloorMin"] = c.CarverFloorMin,
                ["CarverFloorMax"] = c.CarverFloorMax,
                ["CarverRoomYScaleMin"] = c.CarverRoomYScaleMin,
                ["CarverRoomYScaleMax"] = c.CarverRoomYScaleMax,
                ["CarverRoofUnderWater"] = c.CarverRoofUnderWater,
                ["DeepCarverChance"] = c.DeepCarverChance,
                ["DeepCarverYMin"] = c.DeepCarverYMin,
                ["DeepCarverYMax"] = c.DeepCarverYMax,
                ["CanyonWaterDistance"] = c.CanyonWaterDistance,
                ["CanyonRiverWet"] = c.CanyonRiverWet,
                ["CanyonMinLength"] = c.CanyonMinLength,
                ["WaterSkinMin"] = c.WaterSkinMin,
                ["WaterSkinMax"] = c.WaterSkinMax,
                ["SeaCaves"] = c.SeaCaves,
                ["SeaCaveChance"] = c.SeaCaveChance,
                ["SeaCaveLengthMin"] = c.SeaCaveLengthMin,
                ["SeaCaveLengthMax"] = c.SeaCaveLengthMax,
                ["SeaCaveHeightMin"] = c.SeaCaveHeightMin,
                ["SeaCaveHeightMax"] = c.SeaCaveHeightMax,
                ["SeaCaveMinWater"] = c.SeaCaveMinWater,
                ["SurfCaveChance"] = c.SurfCaveChance,
                ["SurfCaveLinkChance"] = c.SurfCaveLinkChance,
                ["SeaHoleChance"] = c.SeaHoleChance,
                ["FloorPools"] = c.FloorPools,
                ["FloorPoolChance"] = c.FloorPoolChance,
                ["FloorPoolLargeChance"] = c.FloorPoolLargeChance,
                ["FloorPoolMinY"] = c.FloorPoolMinY,
                ["Dressing"] = c.Dressing,
                ["DressRows"] = DressRowsTree(c.DressRows),
                ["SwapRows"] = SwapRowsTree(c.SwapRows),
                ["Decor"] = DecorTree(c.Decor),
                ["DressPatchCell"] = c.DressPatchCell,
                ["MossyPoolChance"] = c.MossyPoolChance,
                ["PoolClay"] = VoxelName(c.PoolClay),
                ["PoolIce"] = VoxelName(c.PoolIce),
                ["RimstoneChance"] = c.RimstoneChance,
                ["RiverChance"] = c.RiverChance,
                ["RimstoneVoxel"] = VoxelName(c.RimstoneVoxel),
                ["SinterVoxel"] = VoxelName(c.SinterVoxel),
                ["VolcanicGeodeFactor"] = c.VolcanicGeodeFactor,
                ["VentReach"] = c.VentReach,
                ["Ores"] = ores,
                ["DensityOres"] = densityOres,
                ["OreRegions"] = RegionTree(c.OreRegions),
                ["RockHosts"] = VoxelNames(c.RockHosts),
                ["DeepRockHosts"] = VoxelNames(c.DeepRockHosts),
                ["LimeRocks"] = VoxelNames(c.LimeRocks),
                ["LimeOres"] = LimeOreTree(c.LimeOres),
                ["DeepSlateVoxel"] = VoxelName(c.DeepSlateVoxel),
                ["DeepSlateHost"] = VoxelName(c.DeepSlateHost),
                ["DeepSlateTop"] = c.DeepSlateTop,
                ["DeepSlateFull"] = c.DeepSlateFull,
                ["LargeVeins"] = c.LargeVeins,
                ["VeinToggleWavelength"] = c.VeinToggleWavelength,
                ["VeinRidgeWavelength"] = c.VeinRidgeWavelength,
                ["VeinGapWavelength"] = c.VeinGapWavelength,
                ["VeinToggleThreshold"] = c.VeinToggleThreshold,
                ["VeinRidgeWidth"] = c.VeinRidgeWidth,
                ["VeinSolidness"] = c.VeinSolidness,
                ["VeinRichness"] = new List<object>{ c.VeinRichness.x, c.VeinRichness.y },
                ["VeinGapThreshold"] = c.VeinGapThreshold,
                ["VeinEdgeFade"] = c.VeinEdgeFade,
                ["PositiveVein"] = VeinTree(c.PositiveVein),
                ["NegativeVein"] = VeinTree(c.NegativeVein),
                ["ThirdVein"] = VeinTree(c.ThirdVein),
                ["ThirdVeinPositive"] = c.ThirdVeinPositive,
                ["VeinRawChance"] = c.VeinRawChance,
                ["Geodes"] = c.Geodes,
                ["GeodeChance"] = c.GeodeChance,
                ["GeodeCellSize"] = c.GeodeCellSize,
                ["GeodeMinY"] = c.GeodeMinY,
                ["GeodeMaxY"] = c.GeodeMaxY,
                ["GeodeCrackChance"] = c.GeodeCrackChance,
                ["GeodeCrystals"] = VoxelNames(c.GeodeCrystals),
                ["GeodeClusters"] = VoxelNames(c.GeodeClusters),
                ["GeodeClusterChance"] = c.GeodeClusterChance,
                ["GeodeMiddle"] = VoxelName(c.GeodeMiddle),
                ["GeodeOuter"] = VoxelName(c.GeodeOuter),
                ["BedrockVoxel"] = VoxelName(c.BedrockVoxel),
                ["BedrockChance1"] = c.BedrockChance1,
                ["BedrockChance2"] = c.BedrockChance2
            };
        }

        private static List<object> DressRowsTree(List<CaveDressRow> rows){
            List<object> list = new();
            if (rows != null)
                foreach (CaveDressRow r in rows)
                    if (r != null)
                        list.Add(new Dictionary<string, object>{
                            ["Biome"] = r.Biome.ToString(), ["Face"] = r.Face.ToString(), ["Depth"] = r.Depth, ["Voxel"] = VoxelName(r.Voxel),
                            ["PatchMin"] = r.PatchMin, ["PatchMax"] = r.PatchMax, ["Chance"] = r.Chance, ["NearVent"] = r.NearVent,
                            ["NearLava"] = r.NearLava, ["FromLava"] = r.FromLava
                        });
            return list;
        }

        private static Dictionary<string, object> DecorTree(CaveDecorSettings d){
            if (d == null) return null;
            List<object> speleothems = new(), plants = new();
            if (d.Speleothems != null)
                foreach (CaveSpeleothemRow r in d.Speleothems)
                    if (r != null)
                        speleothems.Add(new Dictionary<string, object>{
                            ["Biome"] = r.Biome.ToString(), ["Block"] = VoxelName(r.Block), ["PieceBase"] = VoxelName(r.PieceBase), ["PieceMiddle"] = VoxelName(r.PieceMiddle),
                            ["PieceFrustum"] = VoxelName(r.PieceFrustum), ["PieceTip"] = VoxelName(r.PieceTip), ["ColumnChance"] = r.ColumnChance,
                            ["ClusterChance"] = r.ClusterChance, ["MaxRadius"] = r.MaxRadius
                        });
            if (d.Plants != null)
                foreach (CavePlantRow r in d.Plants)
                    if (r != null)
                        plants.Add(new Dictionary<string, object>{
                            ["Biome"] = r.Biome.ToString(), ["NearMouth"] = r.NearMouth, ["Place"] = r.Place.ToString(), ["Voxel"] = VoxelName(r.Voxel),
                            ["PatchMin"] = r.PatchMin, ["PatchMax"] = r.PatchMax, ["Chance"] = r.Chance
                        });
            return new Dictionary<string, object>{
                ["Enabled"] = d.Enabled, ["Speleothems"] = speleothems, ["StoneColumnChance"] = d.StoneColumnChance, ["Plants"] = plants,
                ["GlowWorm"] = VoxelName(d.GlowWorm), ["GlowColonyChance"] = d.GlowColonyChance, ["GlowThreads"] = new List<object>{ d.GlowThreads.x, d.GlowThreads.y },
                ["DriftLayer"] = VoxelName(d.DriftLayer), ["DriftBlock"] = VoxelName(d.DriftBlock), ["DriftChance"] = d.DriftChance,
                ["ColumnBlock"] = VoxelName(d.ColumnBlock), ["ColumnPatchMin"] = d.ColumnPatchMin, ["AshBlock"] = VoxelName(d.AshBlock), ["AshPatchMin"] = d.AshPatchMin,
                ["RootSoil"] = VoxelName(d.RootSoil), ["Roots"] = VoxelName(d.Roots), ["RootsBase"] = VoxelName(d.RootsBase), ["RootsTip"] = VoxelName(d.RootsTip),
                ["DolineRock"] = VoxelName(d.DolineRock),
                ["CrystalLining"] = VoxelName(d.CrystalLining), ["Crystal"] = VoxelName(d.Crystal), ["CrystalCluster"] = VoxelName(d.CrystalCluster),
                ["SeaCaves"] = SeaCaveDressTree(d.SeaCaves)
            };
        }

        private static Dictionary<string, object> SeaCaveDressTree(SeaCaveDressSettings s){
            if (s == null) return null;
            return new Dictionary<string, object>{
                ["Gravel"] = VoxelName(s.Gravel), ["Sand"] = VoxelName(s.Sand), ["CoralBlocks"] = VoxelNames(s.CoralBlocks), ["CoralBranches"] = VoxelNames(s.CoralBranches),
                ["CoralFans"] = VoxelNames(s.CoralFans), ["CoralWallFans"] = VoxelNames(s.CoralWallFans), ["Sponge"] = VoxelName(s.Sponge), ["TubeSponge"] = VoxelName(s.TubeSponge),
                ["Seagrass"] = VoxelNames(s.Seagrass), ["Pickles"] = VoxelNames(s.Pickles)
            };
        }

        private static List<object> SwapRowsTree(List<CaveSwapRow> rows){
            List<object> list = new();
            if (rows != null)
                foreach (CaveSwapRow r in rows)
                    if (r != null)
                        list.Add(new Dictionary<string, object>{
                            ["Biome"] = r.Biome.ToString(), ["Voxel"] = VoxelName(r.Voxel), ["Wavelength"] = r.Wavelength, ["Height"] = r.Height,
                            ["Threshold"] = r.Threshold, ["NearVent"] = r.NearVent, ["Priority"] = r.Priority, ["Salt"] = r.Salt
                        });
            return list;
        }

        private static Dictionary<string, object> VeinTree(LargeVeinType v){
            if (v == null) return null;
            return new Dictionary<string, object>{
                ["Ore"] = VoxelName(v.Ore), ["DeepOre"] = VoxelName(v.DeepOre), ["Filler"] = VoxelName(v.Filler), ["MinY"] = v.MinY, ["MaxY"] = v.MaxY,
                ["Raw"] = VoxelName(v.Raw), ["Richness"] = new List<object>{ v.Richness.x, v.Richness.y }, ["Biomes"] = BiomeNames(v.Biomes),
                ["Provinces"] = Provinces(v.Provinces), ["FaultReach"] = v.FaultReach
            };
        }

        private static List<object> LimeOreTree(List<LimeOreRow> rows){
            List<object> list = new();
            if (rows != null)
                foreach (LimeOreRow r in rows)
                    list.Add(r == null ? null : new Dictionary<string, object>{ ["Ore"] = VoxelName(r.Ore), ["LimeOre"] = VoxelName(r.LimeOre) });
            return list;
        }

        private static List<object> VoxelNames(List<VoxelConfig.Data.Voxel.Voxel> voxels){
            List<object> list = new();
            if (voxels != null)
                foreach (VoxelConfig.Data.Voxel.Voxel v in voxels) list.Add(VoxelName(v));
            return list;
        }

        private static List<object> BiomeSetTree(BiomeSet biomes){
            List<object> list = new();
            if (biomes == null || biomes.Biomes == null) return list;
            foreach (Biome biome in biomes.Biomes) list.Add(biome ? BiomeTree(biome) : null);
            return list;
        }

        private static List<object> StrataPalette(Biome b){
            List<object> palette = new();
            if (b.StrataPalette != null)
                foreach (VoxelConfig.Data.Voxel.Voxel band in b.StrataPalette)
                    palette.Add(VoxelName(band));
            return palette;
        }

        /// <summary>
        ///     Adds the density generator's position conditions of <paramref name="rule" /> to its tree, each only when it is
        ///     set, so the text of a rule without them stays as it was.
        /// </summary>
        private static Dictionary<string, object> WithPositionConditions(FloraRule rule, Dictionary<string, object> tree){
            if (rule.TreeLineFade != 0) tree["TreeLineFade"] = rule.TreeLineFade;
            if (rule.TreeLineBand != 0) tree["TreeLineBand"] = rule.TreeLineBand;
            if (rule.TreeLineCeiling != 0) tree["TreeLineCeiling"] = rule.TreeLineCeiling;
            if (rule.TemperatureRange != Vector2.zero) tree["TemperatureRange"] = new List<object>{ rule.TemperatureRange.x, rule.TemperatureRange.y };
            if (rule.OnlyInFootBelt) tree["OnlyInFootBelt"] = true;
            if (rule.RequiresBankGround) tree["RequiresBankGround"] = true;
            if (rule.OnlyAtWideWater) tree["OnlyAtWideWater"] = true;
            if (rule.MaxShoreDistance != 0) tree["MaxShoreDistance"] = rule.MaxShoreDistance;
            if (rule.GroupCell != 0) tree["GroupCell"] = rule.GroupCell;
            if (rule.TallVoxel) tree["TallVoxel"] = VoxelName(rule.TallVoxel);
            if (rule.TallTopVoxel) tree["TallTopVoxel"] = VoxelName(rule.TallTopVoxel);
            return tree;
        }

        private static Dictionary<string, object> BiomeTree(Biome b){
            List<object> flora = new();
            if (b.FloraRules != null)
                foreach (FloraRule rule in b.FloraRules)
                    flora.Add(WithPositionConditions(rule, new Dictionary<string, object>{
                        ["SpeciesVoxel"] = VoxelName(rule.SpeciesVoxel),
                        ["SpeciesStructure"] = rule.SpeciesStructure ? rule.SpeciesStructure.name : null,
                        ["SpeciesTree"] = rule.SpeciesTree ? TreeTree(rule.SpeciesTree) : null,
                        ["Probability"] = rule.Probability,
                        ["RequiresSurfaceFromSameBiome"] = rule.RequiresSurfaceFromSameBiome,
                        ["RequiresBeachGround"] = rule.RequiresBeachGround,
                        ["MinHeightAboveWater"] = rule.MinHeightAboveWater,
                        ["RequiresWaterGround"] = rule.RequiresWaterGround,
                        ["StopsAtTreeLine"] = rule.StopsAtTreeLine,
                        ["RequiresSoil"] = rule.RequiresSoil,
                        ["DensityNoise"] = rule.DensityNoise.ToString(),
                        ["DensityInfluence"] = rule.DensityInfluence,
                        ["DensityMin"] = rule.DensityMin,
                        ["MinStackHeight"] = rule.MinStackHeight,
                        ["MaxStackHeight"] = rule.MaxStackHeight
                    }));

            return new Dictionary<string, object>{
                ["Name"] = b.name,
                ["TopBlock"] = VoxelName(b.TopBlock),
                ["UnderwaterTopBlock"] = VoxelName(b.UnderwaterTopBlock),
                ["UnderBlock"] = VoxelName(b.UnderBlock),
                ["StoneBlock"] = VoxelName(b.StoneBlock),
                ["SnowTopBlock"] = VoxelName(b.SnowTopBlock),
                ["FreezesWater"] = b.FreezesWater,
                ["OwnSeaIce"] = b.OwnSeaIce,
                ["SeaIceTemperature"] = b.SeaIceTemperature,
                ["SeaIceWobble"] = b.SeaIceWobble,
                ["StrataBlock"] = VoxelName(b.StrataBlock),
                ["StrataPalette"] = StrataPalette(b),
                ["ForestFloorBlock"] = VoxelName(b.ForestFloorBlock),
                ["ForestFloorDensity"] = b.ForestFloorDensity,
                ["MeadowBlock"] = VoxelName(b.MeadowBlock),
                ["BeachBlock"] = VoxelName(b.BeachBlock),
                ["BeachHeight"] = b.BeachHeight,
                ["TargetTemperature"] = b.TargetTemperature,
                ["TargetHumidity"] = b.TargetHumidity,
                ["TargetContinental"] = b.TargetContinental,
                ["TargetErosion"] = b.TargetErosion,
                ["TargetPV"] = b.TargetPV,
                ["TargetHeight"] = b.TargetHeight,
                ["TargetHeightIsFloor"] = b.TargetHeightIsFloor,
                ["IsUnderwaterBiome"] = b.IsUnderwaterBiome,
                ["HeightOffset"] = b.HeightOffset,
                ["HeightAmplitude"] = b.HeightAmplitude,
                ["OctaveWeights"] = b.OctaveWeights ?? Array.Empty<float>(),
                ["Jaggedness"] = b.Jaggedness,
                ["FloraRules"] = flora
            };
        }

        /// <summary>A tree species with all its variants inlined: their values shape the world like the biome fields.</summary>
        private static Dictionary<string, object> TreeTree(TreeSpecies species){
            List<object> variants = new();
            if (species.Variants != null)
                foreach (TreeVariant v in species.Variants)
                    variants.Add(v == null
                        ? null
                        : new Dictionary<string, object>{
                            ["Name"] = v.Name,
                            ["Weight"] = v.Weight,
                            ["TrunkVoxel"] = VoxelName(v.TrunkVoxel),
                            ["TrunkHeight"] = Range(v.TrunkHeight),
                            ["TrunkWidth"] = v.TrunkWidth,
                            ["MaxLean"] = v.MaxLean,
                            ["Lying"] = v.Lying,
                            ["CrownShape"] = v.CrownShape.ToString(),
                            ["LeafVoxel"] = VoxelName(v.LeafVoxel),
                            ["AltLeafVoxel"] = VoxelName(v.AltLeafVoxel),
                            ["CrownRadius"] = Range(v.CrownRadius),
                            ["CrownTopRadius"] = Range(v.CrownTopRadius),
                            ["CrownHeight"] = Range(v.CrownHeight),
                            ["CrownBase"] = v.CrownBase,
                            ["CrownMinBase"] = v.CrownMinBase,
                            ["BranchChance"] = v.BranchChance,
                            ["BranchCount"] = Range(v.BranchCount),
                            ["BranchStyle"] = v.BranchStyle.ToString(),
                            ["BranchLength"] = Range(v.BranchLength),
                            ["BranchBandMin"] = v.BranchBandMin,
                            ["BranchBandMax"] = v.BranchBandMax,
                            ["BranchLeafRadius"] = Range(v.BranchLeafRadius),
                            ["HoleChance"] = v.HoleChance,
                            ["BumpChance"] = v.BumpChance,
                            ["HangChance"] = v.HangChance,
                            ["AltLeafChance"] = v.AltLeafChance,
                            ["Sink"] = Range(v.Sink),
                            ["SpacingRadius"] = v.SpacingRadius
                        });

            return new Dictionary<string, object>{
                ["Name"] = species.name,
                ["Variants"] = variants
            };
        }

        private static int[] Range(IntRange range){
            return new[]{ range.Min, range.Max };
        }

        private static string VoxelName(VoxelConfig.Data.Voxel.Voxel voxel){
            if (!voxel) return null;
            return voxel.package ? voxel.GetFullName().ToString() : voxel.name;
        }
    }
}
