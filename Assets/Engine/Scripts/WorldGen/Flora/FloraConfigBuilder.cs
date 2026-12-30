using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Object = UnityEngine.Object;
using VoxelSo = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Flora{
    /// <summary>
    ///     Builds the flora part of <see cref="WorldGenConfig" /> from the active biomes: the flattened
    ///     rules with their cumulative intervals, the template sets and the voxel replace classes. Managed, once per
    ///     settings change.
    /// </summary>
    internal static class FloraConfigBuilder{
        /// <summary>
        ///     How many voxels a species voxel's model is drawn over, from its highest box; 1 without a readable model. It
        ///     reads the dry model only, so a rule in water that grows a voxel with an <see cref="VoxelSo.inLiquidModel" /> of
        ///     another height would reckon with the wrong one; the in-liquid models are one block high.
        /// </summary>
        private static byte DrawnHeight(VoxelSo voxel){
            float top = 1f;
            if (voxel && voxel.model)
                try{
                    top = math.max(top, VoxelConfig.Data.Mesh.VoxelModel.Parse(voxel.model.text, voxel.model.name).Top);
                }
                catch (FormatException){
                    // The registry reports a broken model; the plant counts as one voxel tall.
                }

            return (byte)math.clamp((int)math.ceil(top - 0.001f), 1, 8);
        }

        /// <summary>The position conditions a rule asks for (<see cref="FloraRuleDef.PositionChecks" />).</summary>
        private static byte PositionChecks(FloraRule rule){
            int checks = 0;
            if (rule.TreeLineFade > 0) checks |= FloraRuleDef.CheckFade;
            if (rule.TreeLineBand > 0) checks |= FloraRuleDef.CheckBand;
            if (rule.TemperatureRange.x != 0f || rule.TemperatureRange.y != 0f) checks |= FloraRuleDef.CheckTemperature;
            if (rule.OnlyInFootBelt) checks |= FloraRuleDef.CheckFootBelt;
            if (rule.TreeLineCeiling > 0) checks |= FloraRuleDef.CheckCeiling;
            if (rule.RequiresBankGround) checks |= FloraRuleDef.CheckBank;
            if (rule.OnlyAtWideWater) checks |= FloraRuleDef.CheckWideWater;
            if (rule.GroupCell > 0) checks |= FloraRuleDef.CheckGroupCell;
            return (byte)checks;
        }

        /// <summary>What a rule grows, for the messages.</summary>
        private static string Name(FloraRule rule){
            return rule.LeavesEmpty ? "empty" : rule.SpeciesVoxel ? rule.SpeciesVoxel.name : rule.TemplateSet.name;
        }

        /// <summary>
        ///     Fills the flora fields of <paramref name="cfg" /> and the rule ranges of <c>cfg.Biomes</c> (which must
        ///     already hold the biome structs). <paramref name="voxelId" /> null leaves every voxel id at 0 (preview):
        ///     the decision (species, source) is still complete, only stamping needs ids. <paramref name="densityNoise" />
        ///     false sets every rule's density influence to 0, so every rule is spread evenly. <paramref name="variantOf" />
        ///     (base id, orientation → variant id) gives the lying logs of the trees; null keeps every log upright.
        ///     A template set that fails to load or validate is logged as an error; a rule with nothing but that set then
        ///     places nothing.
        /// </summary>
        internal static void Build(IReadOnlyList<Biome> biomes, Func<VoxelSo, ushort> voxelId,
            Func<ushort, byte, ushort> variantOf, int treeSpacingRadius,
            bool densityNoise, Allocator allocator, ref WorldGenConfig cfg, Object owner, TextAsset deadTrees = null, TextAsset palmTrees = null,
            uint palmBiomes = 0, Func<ushort, ushort> inLiquidOf = null){
            List<FloraRuleDef> rules = new();
            Dictionary<ushort, byte> classes = new();
            PlantTemplateBuilder templateBuilder = new(voxelId, variantOf, classes);
            List<string> templateErrors = new();
            int reach = 0;
            int spacing = 0;
            bool anyMultiBlock = false;
            cfg.FloraFootBelt = false;

            for (int b = 0; b < biomes.Count; b++){
                Biome biome = biomes[b];
                Biome.BiomeDef def = cfg.Biomes[b];
                def.floraRuleStart = rules.Count;
                float cumulative = 0f, groupSum = 0f;
                int shoreRules = 0;
                bool bankInside = false;
                if (biome.FloraRules != null){
                    for (int r = 0; r < biome.FloraRules.Count; r++){
                        FloraRule rule = biome.FloraRules[r];
                        if (rule == null || !rule.IsValid){
                            Debug.LogWarning($"{biome.name}: flora rule {r} needs a SpeciesVoxel or a TemplateSet; it is skipped.", owner);
                            continue;
                        }

                        if (rule.LeavesEmpty && (rule.SpeciesVoxel || rule.TemplateSet))
                            Debug.LogWarning($"{biome.name}: flora rule {r} leaves its share empty; its voxel and its template set are ignored.", owner);

                        if (rule.TreeLineBand > 0 && !rule.StopsAtTreeLine){
                            Debug.LogWarning($"{biome.name}: flora rule {r} ({Name(rule)}) has a tree-line band but does not stop at the tree line; it is skipped.", owner);
                            continue;
                        }

                        if ((rule.TemperatureRange.x != 0f || rule.TemperatureRange.y != 0f) && rule.TemperatureRange.x >= rule.TemperatureRange.y)
                            Debug.LogWarning($"{biome.name}: flora rule {r} ({Name(rule)}) has an empty temperature range [{rule.TemperatureRange.x}, {rule.TemperatureRange.y}); it never grows.", owner);

                        if (rule.MaxShoreDistance > 0 && !rule.RequiresBankGround)
                            Debug.LogWarning($"{biome.name}: flora rule {r} ({Name(rule)}) has a largest shore distance but does not need bank ground; the distance is ignored.", owner);

                        // Cumulative per-column probabilities; both bounds are stored, so every reader compares
                        // against the same floats.
                        float start = cumulative;
                        cumulative += math.max(rule.Probability, 0f);
                        FloraRuleDef d = new(){
                            CumulativeStart = start,
                            CumulativeEnd = cumulative,
                            Probability = math.max(rule.Probability, 0f),
                            DensityNoise = (byte)math.clamp((int)rule.DensityNoise, 0, 3),
                            Influence = densityNoise ? math.saturate(rule.DensityInfluence) : 0f,
                            DensityMin = math.clamp(rule.DensityMin, 0f, 2f),
                            RequiresSurfaceFromSameBiome = rule.RequiresSurfaceFromSameBiome ? (byte)1 : (byte)0,
                            BeachGround = rule.RequiresBeachGround ? (byte)1 : (byte)0,
                            MultiBlock = rule.IsMultiBlock ? (byte)1 : (byte)0,
                            MinHeightAboveWater = rule.MinHeightAboveWater,
                            WaterGround = rule.RequiresWaterGround ? (byte)1 : (byte)0,
                            TreeLine = rule.StopsAtTreeLine ? (byte)1 : (byte)0,
                            Soil = rule.RequiresSoil ? (byte)1 : (byte)0,
                            TreeLineFade = math.max(rule.TreeLineFade, 0),
                            TreeLineBand = math.max(rule.TreeLineBand, 0),
                            GroupCell = math.max(rule.GroupCell, 0),
                            MaxShoreDistance = math.clamp(rule.MaxShoreDistance, 0, FloraRule.MaxShoreDistanceLimit),
                            TreeLineCeiling = math.max(rule.TreeLineCeiling, 0),
                            TemperatureRange = new float2(rule.TemperatureRange.x, rule.TemperatureRange.y),
                            PositionChecks = PositionChecks(rule),
                            TemplateSet = -1,
                            MinStackHeight = math.max(1, math.min(rule.MinStackHeight, rule.MaxStackHeight)),
                            MaxStackHeight = math.max(1, math.max(rule.MinStackHeight, rule.MaxStackHeight)),
                            InWater = rule.InWater ? (byte)1 : (byte)0,
                            DrawnHeight = DrawnHeight(rule.SpeciesVoxel)
                        };

                        if (rule.LeavesEmpty){
                            // Rolled like any other rule, but no ground is high enough for it.
                            d.MultiBlock = 0;
                            d.MinHeightAboveWater = int.MaxValue;
                        }
                        else if (rule.TemplateSet && (d.TemplateSet = AddTemplateSet(rule, templateBuilder, templateErrors, biome, r, owner)) >= 0){
                            TemplateSetDef set = templateBuilder.Sets[d.TemplateSet];
                            d.MultiBlock = 1;
                            reach = math.max(reach, set.Reach);
                            spacing = math.max(spacing, set.Spacing);
                        }
                        else if (!rule.SpeciesVoxel){
                            // The rule's interval stays rolled, so its share of the columns stays empty.
                            continue;
                        }
                        else{
                            d.Voxel = voxelId?.Invoke(rule.SpeciesVoxel) ?? 0;
                            d.VoxelClass = FloraVoxelClass.Of(rule.SpeciesVoxel.meshLayer, rule.SpeciesVoxel.collision);
                            classes[d.Voxel] = d.VoxelClass;
                            if (rule.StackTopVoxel){
                                d.TopVoxel = voxelId?.Invoke(rule.StackTopVoxel) ?? 0;
                                classes[d.TopVoxel] = FloraVoxelClass.Of(rule.StackTopVoxel.meshLayer, rule.StackTopVoxel.collision);
                            }

                            if ((rule.TallVoxel || rule.TallTopVoxel) && (!rule.TallVoxel || !rule.TallTopVoxel || rule.IsMultiBlock || rule.InWater))
                                Debug.LogWarning($"{biome.name}: flora rule {r} ({Name(rule)}) grows no tall form; it needs both TallVoxel and TallTopVoxel, on a plant one block tall that grows on land.", owner);
                            if (rule.TallVoxel && rule.TallTopVoxel && !rule.IsMultiBlock && !rule.InWater){
                                d.TallVoxel = voxelId?.Invoke(rule.TallVoxel) ?? 0;
                                d.TallTopVoxel = voxelId?.Invoke(rule.TallTopVoxel) ?? 0;
                                d.TallWetVoxel = inLiquidOf?.Invoke(d.TallVoxel) ?? 0;
                                if (inLiquidOf != null && d.TallWetVoxel == 0)
                                    Debug.LogWarning($"{biome.name}: flora rule {r} ({Name(rule)}): {rule.TallVoxel.name} has no in-water form, so the plant does not stand in water.", owner);
                                byte cls = FloraVoxelClass.Of(rule.TallVoxel.meshLayer, rule.TallVoxel.collision);
                                classes[d.TallVoxel] = classes[d.TallTopVoxel] = cls;
                                if (d.TallWetVoxel != 0) classes[d.TallWetVoxel] = cls;
                            }

                            if (rule.IsMultiBlock) spacing = math.max(spacing, treeSpacingRadius);
                        }

                        if (d.MultiBlock != 0) anyMultiBlock = true;
                        if ((d.PositionChecks & FloraRuleDef.CheckFootBelt) != 0) cfg.FloraFootBelt = true;
                        if (d.Influence > 0f) def.floraDensity = 1;
                        // The bank rules at the end of the list.
                        bool bank = (d.PositionChecks & FloraRuleDef.CheckBank) != 0;
                        bankInside |= !bank && shoreRules > 0;
                        shoreRules = bank ? shoreRules + 1 : 0;
                        if (d.GroupCell > 0) groupSum += d.Probability;
                        rules.Add(d);
                    }
                }

                // Rules that sum above 1 are scaled down together: then the bank rules at the end of the list join the roll
                // only at the shore. A group rule counts only in its few patches.
                if (cumulative > 1f && def.floraDensity != 0){
                    def.floraShoreRules = shoreRules;
                    if (bankInside)
                        Debug.LogWarning($"{biome.name}: flora probabilities sum to {cumulative}, and some rules that need bank ground stand before other rules; move them to the end of the list, or they make the other plants rarer away from the water too.", owner);
                }

                float rolled = def.floraDensity != 0 ? cumulative - groupSum : cumulative;
                if (rolled > 1f)
                    Debug.LogWarning($"{biome.name}: flora probabilities sum to {rolled}; rules past 1 are partly or never rolled.", owner);
                def.floraRuleCount = rules.Count - def.floraRuleStart;
                cfg.Biomes[b] = def;
            }

            // The geothermal fields' dead trees (DEC-858): a rule of no biome, picked only where a field drops a tree, so
            // only where some biome has a multi-block rule.
            cfg.FloraDeadTree = 0;
            if (anyMultiBlock && deadTrees){
                templateErrors.Clear();
                int set = templateBuilder.Add(deadTrees, templateErrors);
                if (set >= 0){
                    TemplateSetDef s = templateBuilder.Sets[set];
                    rules.Add(new FloraRuleDef{
                        MultiBlock = 1, AnyGround = 1, TemplateSet = set, MinStackHeight = 1, MaxStackHeight = 1, MinHeightAboveWater = 1
                    });
                    cfg.FloraDeadTree = rules.Count;
                    reach = math.max(reach, s.Reach);
                    spacing = math.max(spacing, s.Spacing);
                }
                else if (templateErrors.Count > 0)
                    Debug.LogError($"The dead-tree set {deadTrees.name} is not used; the geothermal fields stand no dead trees.\n" + string.Join("\n", templateErrors), owner);
            }

            // The warm islands' palms (DEC-869): a rule of no biome, picked only where a sea island turns a tree into one.
            cfg.FloraPalm = 0;
            cfg.FloraPalmBiomes = 0;
            if (anyMultiBlock && palmTrees && palmBiomes != 0){
                templateErrors.Clear();
                int set = templateBuilder.Add(palmTrees, templateErrors);
                if (set >= 0){
                    TemplateSetDef s = templateBuilder.Sets[set];
                    rules.Add(new FloraRuleDef{
                        MultiBlock = 1, AnyGround = 1, TemplateSet = set, MinStackHeight = 1, MaxStackHeight = 1, MinHeightAboveWater = 1
                    });
                    cfg.FloraPalm = rules.Count;
                    cfg.FloraPalmBiomes = palmBiomes;
                    reach = math.max(reach, s.Reach);
                    spacing = math.max(spacing, s.Spacing);
                }
                else if (templateErrors.Count > 0)
                    Debug.LogError($"The palm set {palmTrees.name} is not used; the sea islands stand no palms.\n" + string.Join("\n", templateErrors), owner);
            }

            cfg.TreeSpacingRadius = treeSpacingRadius;
            cfg.FloraReach = reach;
            cfg.FloraSpacingMax = anyMultiBlock ? spacing : 0;
            cfg.FloraPadding = anyMultiBlock ? reach + spacing : 0;
            cfg.FloraRules = ToNative(rules, allocator);
            cfg.Templates = templateBuilder.ToConfig(allocator);
            if (cfg.FloraPadding > Density.DensityLayout.FloraRing)
                Debug.LogError($"The flora reaches {cfg.FloraPadding} columns beyond a chunk (reach {reach} + spacing {spacing}); the ring around a chunk holds " +
                               $"{Density.DensityLayout.FloraRing}, so it places no multi-block plants. Shrink the widest plant or its spacing.", owner);

            // Ids absent from the table (terrain, water) are solid; air (0) is never a flora voxel.
            classes.Remove(0);
            int maxId = 0;
            foreach (ushort id in classes.Keys) maxId = math.max(maxId, id);
            cfg.VoxelClasses = new NativeArray<byte>(maxId + 1, allocator);
            for (int i = 1; i <= maxId; i++) cfg.VoxelClasses[i] = FloraVoxelClass.Solid;
            foreach (KeyValuePair<ushort, byte> entry in classes) cfg.VoxelClasses[entry.Key] = entry.Value;
        }

        /// <summary>
        ///     The index of a rule's template set with its palette swaps in <paramref name="builder" />, or -1 after logging
        ///     why it cannot be used.
        /// </summary>
        private static int AddTemplateSet(FloraRule rule, PlantTemplateBuilder builder, List<string> errors, Biome biome, int index, Object owner){
            errors.Clear();
            List<(string, string)> swaps = null;
            if (rule.TemplateSwaps != null)
                foreach (TemplateSwap s in rule.TemplateSwaps)
                    if (s.From && s.To)
                        (swaps ??= new List<(string, string)>()).Add((PlantTemplatePalette.FullName(s.From), PlantTemplatePalette.FullName(s.To)));
            int set = builder.Add(rule.TemplateSet, errors, swaps);
            if (set < 0 && errors.Count > 0)
                Debug.LogError($"{biome.name}: flora rule {index}'s template set {rule.TemplateSet.name} is not used; {(rule.SpeciesVoxel ? "its voxel grows alone" : "nothing grows for the rule")}.\n" +
                               string.Join("\n", errors), owner);
            return set;
        }

        private static NativeArray<T> ToNative<T>(List<T> list, Allocator allocator) where T : unmanaged{
            NativeArray<T> array = new(list.Count, allocator);
            for (int i = 0; i < list.Count; i++) array[i] = list[i];
            return array;
        }
    }
}
