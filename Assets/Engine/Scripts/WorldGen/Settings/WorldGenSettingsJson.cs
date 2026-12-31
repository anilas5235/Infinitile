using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Surface;
using UnityEngine;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     Canonical JSON tree of a <see cref="WorldGenSettings" /> asset: every parameter that influences generation,
    ///     with the <see cref="BiomeSet" />'s contents inlined and the hash of every file the generator reads beside the asset. Saved
    ///     worlds keep the hash of the text, so a renamed key or a new one marks every one of them as made with other
    ///     settings: write a new field only when it differs from its neutral value. A test changes every field of the settings and
    ///     fails for one that is missing here.
    /// </summary>
    internal static class WorldGenSettingsJson{
        /// <summary>
        ///     Serialized tree of <paramref name="settings" />; <paramref name="seed" /> adds the world seed. Without
        ///     <paramref name="files" /> only the asset's own fields, for a test that asks a thousand times.
        /// </summary>
        internal static string Serialize(WorldGenSettings settings, int? seed, bool files = true){
            return CanonicalJson.Serialize(ToTree(settings, seed, files));
        }

        /// <summary>SHA-1 of a text as <c>sha1:</c> and 40 hex digits; the line ends of the file do not count.</summary>
        internal static string Hash(string text){
            if (text == null) return null;
            using SHA1 sha = SHA1.Create();
            StringBuilder hex = new("sha1:");
            foreach (byte b in sha.ComputeHash(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")))) hex.Append(b.ToString("x2"));
            return hex.ToString();
        }

        /// <summary>The hash of every template set the settings use, with its templates, by <see cref="FileName" />.</summary>
        private static Dictionary<string, object> TemplateTree(WorldGenSettings s){
            Dictionary<string, object> sets = new();
            if (s.Volcano != null){
                Add(s.Volcano.DeadTrees);
                Add(s.Volcano.PalmTrees);
            }

            if (s.Biomes != null && s.Biomes.Biomes != null)
                foreach (Biome biome in s.Biomes.Biomes)
                    if (biome && biome.FloraRules != null)
                        foreach (FloraRule rule in biome.FloraRules) Add(rule.TemplateSet);
            return sets;

            void Add(TextAsset set){
                if (set && !sets.ContainsKey(FileName(set))) sets.Add(FileName(set), Hash(PlantTemplateLibrary.SetText(set)));
            }
        }

        /// <summary>A template set's name with its package, as two packages may have sets of one name.</summary>
        private static string FileName(TextAsset file){
            return file ? PlantTemplateLibrary.PackageOf(file) + "/" + file.name : null;
        }

        private static List<object> Pair(Vector2 v){
            return new List<object>{ v.x, v.y };
        }

        private static Dictionary<string, object> ToTree(WorldGenSettings s, int? seed, bool files){
            Dictionary<string, object> tree = new(){
                ["DensityStoneVoxel"] = VoxelName(s.DensityStoneVoxel),
                ["MaterialMethod"] = s.MaterialMethod,
                ["MaterialBlendWidth"] = s.MaterialBlendWidth,
                ["WaterLevel"] = s.WaterLevel,
                ["WaterVoxel"] = VoxelName(s.WaterVoxel),
                ["IceVoxel"] = VoxelName(s.IceVoxel),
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
                ["Features"] = FeatureTree(s.Features),
                ["Strata"] = StrataTree(s.Strata),
                ["Volcano"] = VolcanoTree(s.Volcano)
            };
            if (files){
                tree["NoiseGraph"] = Hash(ShippedNoiseGraph.LoadJson());
                tree["SurfaceRules"] = Hash(SurfaceRuleSet.LoadShippedJson());
                tree["Templates"] = TemplateTree(s);
            }

            if (seed.HasValue) tree["Seed"] = seed.Value;
            return tree;
        }

        private static List<object> FeatureTree(List<FeatureType> rows){
            List<object> list = new();
            if (rows == null) return list;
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



        private static Dictionary<string, object> VolcanoTree(VolcanoBodySettings v){
            if (v == null) return null;
            return new Dictionary<string, object>{
                ["Rock"] = VoxelName(v.Rock), ["FootRock"] = VoxelName(v.FootRock), ["Obsidian"] = VoxelName(v.Obsidian), ["Sulfur"] = VoxelName(v.Sulfur),
                ["Ash"] = VoxelName(v.Ash), ["Scoria"] = VoxelName(v.Scoria), ["DarkScoria"] = VoxelName(v.DarkScoria), ["Magma"] = VoxelName(v.Magma),
                ["Glow"] = VoxelName(v.Glow), ["Columns"] = VoxelName(v.Columns), ["VentChimney"] = VoxelName(v.VentChimney), ["VentWorms"] = VoxelName(v.VentWorms),
                ["Sinter"] = VoxelName(v.Sinter), ["SpringFloor"] = VoxelName(v.SpringFloor), ["MatYellow"] = VoxelName(v.MatYellow),
                ["MatOrange"] = VoxelName(v.MatOrange), ["Travertine"] = VoxelName(v.Travertine), ["DirtCoarse"] = VoxelName(v.DirtCoarse),
                ["DeadGrass"] = VoxelName(v.DeadGrass), ["DeadBush"] = VoxelName(v.DeadBush), ["DryGrass"] = VoxelName(v.DryGrass),
                ["TravertineSlab"] = VoxelName(v.TravertineSlab), ["MatYellowSlab"] = VoxelName(v.MatYellowSlab), ["MatOrangeSlab"] = VoxelName(v.MatOrangeSlab),
                ["SpringFloorSlab"] = VoxelName(v.SpringFloorSlab), ["DeadTrees"] = FileName(v.DeadTrees), ["PalmTrees"] = FileName(v.PalmTrees),
                ["PalmBiomes"] = BiomeNames(v.PalmBiomes), ["SparseBiomes"] = BiomeNames(v.SparseBiomes)
            };
        }

        private static Dictionary<string, object> PondTree(PondSettings p){
            if (p == null) return null;
            List<object> biomes = new();
            if (p.Biomes != null)
                foreach (PondBiome b in p.Biomes)
                    biomes.Add(b == null ? null : new Dictionary<string, object>{ ["Biome"] = b.Biome ? b.Biome.name : null, ["Floor"] = VoxelName(b.Floor), ["Dry"] = b.Dry });
            return new Dictionary<string, object>{
                ["Biomes"] = biomes, ["Chance"] = p.Chance, ["Attempts"] = p.Attempts, ["Radius"] = new[]{ p.RadiusMin, p.RadiusMax }
            };
        }

        private static Dictionary<string, object> LogTree(PetrifiedLogSettings l){
            if (l == null) return null;
            return new Dictionary<string, object>{
                ["Voxel"] = VoxelName(l.Voxel), ["Biomes"] = BiomeNames(l.Biomes), ["Hosts"] = VoxelNames(l.Hosts), ["Buried"] = l.Buried,
                ["Length"] = new[]{ l.LengthMin, l.LengthMax }, ["Depth"] = new[]{ l.DepthMin, l.DepthMax }, ["Surface"] = l.Surface,
                ["SurfaceLength"] = new[]{ l.SurfaceLengthMin, l.SurfaceLengthMax }
            };
        }

        private static Dictionary<string, object> StrataTree(StrataSettings s){
            if (s == null) return null;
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
                    ["KeepTop"] = r.KeepTop,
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
                ["Ribbons"] = ribbons,
                ["Ponds"] = PondTree(s.Ponds),
                ["Logs"] = LogTree(s.Logs)
            };
        }

        private static List<object> OreTree(List<OreRule> rules){
            List<object> ores = new();
            if (rules == null) return ores;
            foreach (OreRule rule in rules){
                if (rule == null){
                    ores.Add(null);
                    continue;
                }

                ores.Add(new Dictionary<string, object>{
                    ["Ore"] = VoxelName(rule.Ore),
                    ["Host"] = VoxelName(rule.Host),
                    ["MinY"] = rule.MinY,
                    ["MaxY"] = rule.MaxY,
                    ["VeinsPerCell"] = rule.VeinsPerCell,
                    ["VeinSize"] = Range(rule.VeinSize),
                    ["Shape"] = rule.Shape.ToString(),
                    ["Hosts"] = rule.Hosts.ToString(),
                    ["DeepOre"] = VoxelName(rule.DeepOre),
                    ["Distribution"] = rule.Distribution.ToString(),
                    ["AirExposureDiscard"] = rule.AirExposureDiscard,
                    ["Biomes"] = BiomeNames(rule.Biomes),
                    ["PreferHosts"] = VoxelNames(rule.PreferHosts),
                    ["PreferWeight"] = rule.PreferWeight,
                    ["Region"] = rule.Region ?? "",
                    ["Salt"] = rule.Salt
                });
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
            return new Dictionary<string, object>{
                ["Enabled"] = c.Enabled,
                ["LavaVoxel"] = VoxelName(c.LavaVoxel),
                ["ObsidianVoxel"] = VoxelName(c.ObsidianVoxel),
                ["LavaLevel"] = c.LavaLevel,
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
                ["DensityOres"] = OreTree(c.DensityOres),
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
        ///     Adds the position conditions of <paramref name="rule" /> to its tree, each only when it is
        ///     set, so the text of a rule without them stays as it was.
        /// </summary>
        private static Dictionary<string, object> WithPositionConditions(FloraRule rule, Dictionary<string, object> tree){
            if (rule.LeavesEmpty) tree["LeavesEmpty"] = true;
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
            if (rule.StackTopVoxel) tree["StackTopVoxel"] = VoxelName(rule.StackTopVoxel);
            if (rule.TemplateSet) tree["TemplateSet"] = FileName(rule.TemplateSet);
            if (rule.TemplateSwaps is{ Length: > 0 }){
                List<object> swaps = new();
                foreach (TemplateSwap swap in rule.TemplateSwaps)
                    swaps.Add(new Dictionary<string, object>{ ["From"] = VoxelName(swap.From), ["To"] = VoxelName(swap.To) });
                tree["TemplateSwaps"] = swaps;
            }

            return tree;
        }

        private static Dictionary<string, object> BiomeTree(Biome b){
            List<object> flora = new();
            if (b.FloraRules != null)
                foreach (FloraRule rule in b.FloraRules)
                    flora.Add(WithPositionConditions(rule, new Dictionary<string, object>{
                        ["SpeciesVoxel"] = VoxelName(rule.SpeciesVoxel),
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

            List<object> boxes = new();
            if (b.Boxes != null)
                foreach (Biomes.BiomeBox box in b.Boxes)
                    boxes.Add(box == null
                        ? null
                        : new Dictionary<string, object>{
                            ["Temperature"] = Pair(box.TemperatureRange), ["Humidity"] = Pair(box.HumidityRange), ["Continentalness"] = Pair(box.ContinentalnessRange),
                            ["Erosion"] = Pair(box.ErosionRange), ["Weirdness"] = Pair(box.WeirdnessRange), ["Depth"] = Pair(box.DepthRange)
                        });

            return new Dictionary<string, object>{
                ["Name"] = b.name,
                ["Boxes"] = boxes,
                ["TopBlock"] = VoxelName(b.TopBlock),
                ["UnderwaterTopBlock"] = VoxelName(b.UnderwaterTopBlock),
                ["UnderBlock"] = VoxelName(b.UnderBlock),
                ["StoneBlock"] = VoxelName(b.StoneBlock),
                ["SnowTopBlock"] = VoxelName(b.SnowTopBlock),
                ["RockBlock"] = VoxelName(b.RockBlock),
                ["NeverSnows"] = b.NeverSnows,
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
                ["IsUnderwaterBiome"] = b.IsUnderwaterBiome,
                ["FloraRules"] = flora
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
