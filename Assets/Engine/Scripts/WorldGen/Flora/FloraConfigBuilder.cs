using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Object = UnityEngine.Object;
using VoxelSo = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Flora{
    /// <summary>
    ///     Builds the flora part of <see cref="WorldGenConfig" /> from the active biomes: the flattened
    ///     rules with their cumulative intervals, the species table, the expanded structures, the tree variants and
    ///     the voxel replace classes. Managed, once per settings change.
    /// </summary>
    internal static class FloraConfigBuilder{
        /// <summary>
        ///     Species in id order (id = index + 1): every distinct voxel, structure or tree species named by a valid
        ///     rule of an active biome, in biome and rule order.
        /// </summary>
        internal static List<Object> CollectSpecies(IReadOnlyList<Biome> biomes){
            List<Object> species = new();
            foreach (Biome biome in biomes){
                if (biome.FloraRules == null) continue;
                foreach (FloraRule rule in biome.FloraRules){
                    if (rule == null || !rule.IsValid) continue;
                    Object key = Species(rule);
                    if (!species.Contains(key)) species.Add(key);
                }
            }

            return species;
        }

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

        /// <summary>The density generator's position conditions a rule asks for (<see cref="FloraRuleDef.PositionChecks" />).</summary>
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

        private static Object Species(FloraRule rule){
            if (rule.SpeciesTree) return rule.SpeciesTree;
            return rule.SpeciesStructure ? rule.SpeciesStructure : rule.SpeciesVoxel;
        }

        /// <summary>
        ///     Fills the flora fields of <paramref name="cfg" /> and the rule ranges of <c>cfg.Biomes</c> (which must
        ///     already hold the biome structs). <paramref name="voxelId" /> null leaves every voxel id at 0 (preview):
        ///     the decision (species, source) is still complete, only stamping needs ids. <paramref name="densityNoise" />
        ///     false sets every rule's density influence to 0, so every rule is spread evenly. <paramref name="variantOf" />
        ///     (base id, orientation → variant id) gives the lying logs of the trees; null keeps every log upright.
        ///     <paramref name="templates" /> true (the density generator) places a rule's template set where it has one. A tree
        ///     or structure rule without a usable set places nothing there: a missing set is logged as a warning, a set
        ///     that fails to load or validate as an error. Single voxels and stacks need no set. The position conditions
        ///     (AD-180) are the density generator's; without <paramref name="templates" /> a foot-belt or tree-line-band rule
        ///     is left out, and the others grow without their fade or temperature limit.
        /// </summary>
        internal static void Build(IReadOnlyList<Biome> biomes, Func<VoxelSo, ushort> voxelId,
            Func<ushort, byte, ushort> variantOf, int treeSpacingRadius,
            bool densityNoise, Allocator allocator, ref WorldGenConfig cfg, Object owner, bool templates = false, TextAsset deadTrees = null, TextAsset palmTrees = null,
            uint palmBiomes = 0, Func<ushort, ushort> inLiquidOf = null){
            List<Object> species = CollectSpecies(biomes);
            List<FloraRuleDef> rules = new();
            List<FloraStructureDef> structures = new();
            List<FloraVoxel> voxels = new();
            List<float2> multiBlockIntervals = new();
            List<int> denseMultiBlockBiomes = new();
            List<TreeSpeciesDef> trees = new();
            List<TreeVariantDef> variants = new();
            Dictionary<VoxelStructure, int> structureIndex = new();
            Dictionary<TreeSpecies, int> treeIndex = new();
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
                            Debug.LogWarning($"{biome.name}: flora rule {r} needs exactly one of SpeciesVoxel, SpeciesStructure and SpeciesTree (a tree with at least one variant); it is skipped.", owner);
                            continue;
                        }

                        if (rule.TreeLineBand > 0 && !rule.StopsAtTreeLine){
                            Debug.LogWarning($"{biome.name}: flora rule {r} ({Species(rule).name}) has a tree-line band but does not stop at the tree line; it is skipped.", owner);
                            continue;
                        }

                        if ((rule.TemperatureRange.x != 0f || rule.TemperatureRange.y != 0f) && rule.TemperatureRange.x >= rule.TemperatureRange.y)
                            Debug.LogWarning($"{biome.name}: flora rule {r} ({Species(rule).name}) has an empty temperature range [{rule.TemperatureRange.x}, {rule.TemperatureRange.y}); it never grows.", owner);

                        if (rule.MaxShoreDistance > 0 && !rule.RequiresBankGround)
                            Debug.LogWarning($"{biome.name}: flora rule {r} ({Species(rule).name}) has a largest shore distance but does not need bank ground; the distance is ignored.", owner);

                        // v1 has no foot field, no tree-line band and no bank test; such a rule would grow everywhere there.
                        if (!templates && (rule.OnlyInFootBelt || rule.TreeLineBand > 0 || rule.RequiresBankGround || rule.OnlyAtWideWater || rule.GroupCell > 0)) continue;

                        // Cumulative per-column probabilities; both bounds are stored, so every reader compares
                        // against the same floats.
                        float start = cumulative;
                        cumulative += math.max(rule.Probability, 0f);
                        FloraRuleDef d = new(){
                            Species = (ushort)(species.IndexOf(Species(rule)) + 1),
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
                            GroundChecks = (byte)((rule.RequiresBeachGround ? FloraRuleDef.CheckBeach : 0) |
                                                  (rule.StopsAtTreeLine ? FloraRuleDef.CheckTreeLine : 0) |
                                                  (rule.RequiresSoil ? FloraRuleDef.CheckSoil : 0)),
                            TreeLineFade = math.max(rule.TreeLineFade, 0),
                            TreeLineBand = math.max(rule.TreeLineBand, 0),
                            GroupCell = math.max(rule.GroupCell, 0),
                            MaxShoreDistance = math.clamp(rule.MaxShoreDistance, 0, FloraRule.MaxShoreDistanceLimit),
                            TreeLineCeiling = math.max(rule.TreeLineCeiling, 0),
                            TemperatureRange = new float2(rule.TemperatureRange.x, rule.TemperatureRange.y),
                            PositionChecks = PositionChecks(rule),
                            Structure = -1,
                            Tree = -1,
                            TemplateSet = -1,
                            AnyGround = rule.SpeciesStructure ? (byte)1 : (byte)0,
                            MinStackHeight = math.max(1, math.min(rule.MinStackHeight, rule.MaxStackHeight)),
                            MaxStackHeight = math.max(1, math.max(rule.MinStackHeight, rule.MaxStackHeight)),
                            InWater = rule.InWater ? (byte)1 : (byte)0,
                            DrawnHeight = DrawnHeight(rule.SpeciesVoxel)
                        };

                        if (templates && rule.TemplateSet && (d.TemplateSet = AddTemplateSet(rule, templateBuilder, templateErrors, biome, r, owner)) >= 0){
                            TemplateSetDef set = templateBuilder.Sets[d.TemplateSet];
                            d.MultiBlock = 1;
                            reach = math.max(reach, set.Reach);
                            spacing = math.max(spacing, set.Spacing);
                        }
                        else if (templates && (rule.SpeciesStructure || rule.SpeciesTree)){
                            // The density generator grows trees and structures only from template sets; the rule's
                            // interval stays rolled, so its share of the columns stays empty.
                            if (!rule.TemplateSet)
                                Debug.LogWarning($"{biome.name}: flora rule {r} ({Species(rule).name}) has no template set; the density generator places nothing for it.", owner);
                            continue;
                        }
                        else if (rule.SpeciesStructure){
                            if (!structureIndex.TryGetValue(rule.SpeciesStructure, out d.Structure)){
                                d.Structure = structures.Count;
                                structureIndex.Add(rule.SpeciesStructure, d.Structure);
                                structures.Add(AddStructure(rule.SpeciesStructure, voxelId, voxels, classes));
                            }

                            reach = math.max(reach, structures[d.Structure].Reach);
                            spacing = math.max(spacing, treeSpacingRadius);
                        }
                        else if (rule.SpeciesTree){
                            if (!treeIndex.TryGetValue(rule.SpeciesTree, out d.Tree)){
                                d.Tree = trees.Count;
                                treeIndex.Add(rule.SpeciesTree, d.Tree);
                                trees.Add(AddTree(rule.SpeciesTree, voxelId, variantOf, variants, classes, owner));
                            }

                            TreeSpeciesDef tree = trees[d.Tree];
                            for (int v = tree.VariantStart; v < tree.VariantStart + tree.VariantCount; v++){
                                reach = math.max(reach, variants[v].Reach);
                                spacing = math.max(spacing, variants[v].SpacingRadius);
                            }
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
                                Debug.LogWarning($"{biome.name}: flora rule {r} ({Species(rule).name}) grows no tall form; it needs both TallVoxel and TallTopVoxel, on a plant one block tall that grows on land.", owner);
                            if (rule.TallVoxel && rule.TallTopVoxel && !rule.IsMultiBlock && !rule.InWater){
                                d.TallVoxel = voxelId?.Invoke(rule.TallVoxel) ?? 0;
                                d.TallTopVoxel = voxelId?.Invoke(rule.TallTopVoxel) ?? 0;
                                d.TallWetVoxel = inLiquidOf?.Invoke(d.TallVoxel) ?? 0;
                                if (inLiquidOf != null && d.TallWetVoxel == 0)
                                    Debug.LogWarning($"{biome.name}: flora rule {r} ({Species(rule).name}): {rule.TallVoxel.name} has no in-water form, so the plant does not stand in water.", owner);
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
                if (cumulative > 1f && templates && def.floraDensity != 0){
                    def.floraShoreRules = shoreRules;
                    if (bankInside)
                        Debug.LogWarning($"{biome.name}: flora probabilities sum to {cumulative}, and some rules that need bank ground stand before other rules; move them to the end of the list, or they make the other plants rarer away from the water too.", owner);
                }

                float rolled = def.floraDensity != 0 ? cumulative - groupSum : cumulative;
                if (rolled > 1f)
                    Debug.LogWarning($"{biome.name}: flora probabilities sum to {rolled}; rules past 1 are partly or never rolled.", owner);
                def.floraRuleCount = rules.Count - def.floraRuleStart;
                AddMultiBlockIntervals(rules, def, multiBlockIntervals);
                if (def.floraDensity != 0 && HasMultiBlockRule(rules, def)) denseMultiBlockBiomes.Add(b);
                cfg.Biomes[b] = def;
            }

            // The geothermal fields' dead trees (DEC-858): a rule of no biome, picked only where a field drops a tree, so
            // only where some biome has a multi-block rule.
            cfg.FloraDeadTree = 0;
            if (templates && anyMultiBlock && deadTrees){
                templateErrors.Clear();
                int set = templateBuilder.Add(deadTrees, templateErrors);
                if (set >= 0){
                    TemplateSetDef s = templateBuilder.Sets[set];
                    // A species of its own, after every biome's.
                    rules.Add(new FloraRuleDef{
                        Species = (ushort)(species.Count + 1), MultiBlock = 1, AnyGround = 1, TemplateSet = set, Structure = -1, Tree = -1, MinStackHeight = 1, MaxStackHeight = 1, MinHeightAboveWater = 1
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
            if (templates && anyMultiBlock && palmTrees && palmBiomes != 0){
                templateErrors.Clear();
                int set = templateBuilder.Add(palmTrees, templateErrors);
                if (set >= 0){
                    TemplateSetDef s = templateBuilder.Sets[set];
                    rules.Add(new FloraRuleDef{
                        Species = (ushort)(species.Count + 2), MultiBlock = 1, AnyGround = 1, TemplateSet = set, Structure = -1, Tree = -1, MinStackHeight = 1, MaxStackHeight = 1, MinHeightAboveWater = 1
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
            cfg.FloraStructures = ToNative(structures, allocator);
            cfg.FloraVoxels = ToNative(voxels, allocator);
            cfg.TreeSpecies = ToNative(trees, allocator);
            cfg.TreeVariants = ToNative(variants, allocator);
            cfg.FloraMultiBlockIntervals = ToNative(multiBlockIntervals, allocator);
            cfg.FloraDenseMultiBlockBiomes = ToNative(denseMultiBlockBiomes, allocator);
            cfg.Templates = templateBuilder.ToConfig(allocator);
            if (templates && cfg.FloraPadding > Density.DensityLayout.FloraRing)
                Debug.LogError($"The flora reaches {cfg.FloraPadding} columns beyond a chunk (reach {reach} + spacing {spacing}); the density generator's ring holds " +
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
                Debug.LogError($"{biome.name}: flora rule {index}'s template set {rule.TemplateSet.name} is not used; the density generator places nothing for the rule.\n" +
                               string.Join("\n", errors), owner);
            return set;
        }

        /// <summary>
        ///     The pre-filter intervals of the multi-block rules of biome <paramref name="def" /> without density noise:
        ///     the rules' own intervals. A biome with density noise adds none; the pre-filter computes its intervals
        ///     per column instead (<see cref="FloraPlacement.MayBeMultiBlock" />).
        /// </summary>
        private static void AddMultiBlockIntervals(List<FloraRuleDef> rules, in Biome.BiomeDef def, List<float2> intervals){
            if (def.floraDensity != 0) return;
            for (int r = def.floraRuleStart; r < def.floraRuleStart + def.floraRuleCount; r++)
                if (rules[r].MultiBlock != 0 && rules[r].CumulativeEnd > rules[r].CumulativeStart)
                    intervals.Add(new float2(rules[r].CumulativeStart, rules[r].CumulativeEnd));
        }

        private static bool HasMultiBlockRule(List<FloraRuleDef> rules, in Biome.BiomeDef def){
            for (int r = def.floraRuleStart; r < def.floraRuleStart + def.floraRuleCount; r++)
                if (rules[r].MultiBlock != 0 && rules[r].Probability > 0f)
                    return true;
            return false;
        }

        private static NativeArray<T> ToNative<T>(List<T> list, Allocator allocator) where T : unmanaged{
            NativeArray<T> array = new(list.Count, allocator);
            for (int i = 0; i < list.Count; i++) array[i] = list[i];
            return array;
        }

        /// <summary>
        ///     Appends the sanitised variants of <paramref name="species" /> with cumulative weights (all equal when
        ///     every weight is 0) and their reach. Missing voxels are id 0 of class air, so they are never stamped;
        ///     <paramref name="warn" /> false skips their warnings (the species gallery redraws on every edit). The lying
        ///     trunk voxels come from <paramref name="variantOf" /> (base id, orientation → variant id) when the trunk
        ///     voxel has the axis mode; otherwise, or when it is null, they are the trunk voxel itself.
        /// </summary>
        internal static TreeSpeciesDef AddTree(TreeSpecies species, Func<VoxelSo, ushort> voxelId,
            Func<ushort, byte, ushort> variantOf, List<TreeVariantDef> variants, Dictionary<ushort, byte> classes,
            Object owner, bool warn = true){
            TreeSpeciesDef def = new(){ VariantStart = variants.Count, VariantCount = species.Variants.Count };
            float total = 0f;
            int lastWeighted = species.Variants.Count - 1; // from here on the bound is 1, so rounding never picks a weight-0 tail
            for (int i = 0; i < species.Variants.Count; i++){
                float w = species.Variants[i] == null ? 0f : math.max(species.Variants[i].Weight, 0f);
                total += w;
                if (w > 0f) lastWeighted = i;
            }

            float cumulative = 0f;
            for (int i = 0; i < species.Variants.Count; i++){
                TreeVariant v = species.Variants[i] ?? new TreeVariant{ Weight = 0f };
                cumulative += total > 0f ? math.max(v.Weight, 0f) / total : 1f / species.Variants.Count;
                TreeVariantDef d = new(){
                    CumulativeEnd = i >= lastWeighted ? 1f : cumulative,
                    TrunkHeight = Range(v.TrunkHeight),
                    TrunkWidth = math.clamp(v.TrunkWidth, 1, 2),
                    LeanPerMille = (int)math.round(math.clamp(v.MaxLean, 0f, .25f) * 1000f),
                    Crown = v.CrownShape,
                    CrownRadius = Range(v.CrownRadius),
                    CrownTopRadius = Range(v.CrownTopRadius),
                    CrownHeight = Range(v.CrownHeight),
                    CrownBase = v.CrownBase,
                    CrownMinBase = v.CrownMinBase,
                    BranchChance = math.saturate(v.BranchChance),
                    BranchCount = v.BranchChance > 0f ? math.min(Range(v.BranchCount), TreeShape.MaxBranches) : int2.zero,
                    Branches = v.BranchStyle,
                    BranchLength = math.max(Range(v.BranchLength), 1),
                    BranchBand = new int2(PerMille(math.min(v.BranchBandMin, v.BranchBandMax)),
                        PerMille(math.max(v.BranchBandMin, v.BranchBandMax))),
                    ClusterRadius = Range(v.BranchLeafRadius),
                    HoleChance = math.saturate(v.HoleChance),
                    BumpChance = math.saturate(v.BumpChance),
                    HangChance = math.saturate(v.HangChance),
                    AltLeafChance = math.saturate(v.AltLeafChance),
                    Sink = Range(v.Sink),
                    SpacingRadius = math.max(v.SpacingRadius, 0)
                };
                if (v.Lying){
                    // A lying trunk is a line of trunk voxels and nothing else.
                    d.Lying = 1;
                    d.TrunkWidth = 1;
                    d.LeanPerMille = 0;
                    d.Crown = CrownShape.None;
                    d.BranchCount = int2.zero;
                    d.ClusterRadius = int2.zero;
                }

                d.TrunkVoxel = Voxel(v.TrunkVoxel, voxelId, classes, out d.TrunkClass);
                d.TrunkVoxelX = LyingVoxel(v.TrunkVoxel, d.TrunkVoxel, VoxelOrientation.AxisX, variantOf, classes, d.TrunkClass);
                d.TrunkVoxelZ = LyingVoxel(v.TrunkVoxel, d.TrunkVoxel, VoxelOrientation.AxisZ, variantOf, classes, d.TrunkClass);
                d.LeafVoxel = Voxel(v.LeafVoxel, voxelId, classes, out d.LeafClass);
                d.AltLeafVoxel = Voxel(v.AltLeafVoxel, voxelId, classes, out d.AltLeafClass);
                if (warn && !v.TrunkVoxel && (d.TrunkHeight.y > 0 || d.BranchCount.y > 0))
                    Debug.LogWarning($"{species.name}: variant {i} has a trunk but no trunk voxel; the trunk is left out.", owner);
                if (warn && !v.LeafVoxel && (d.Crown != CrownShape.None || d.ClusterRadius.y > 0))
                    Debug.LogWarning($"{species.name}: variant {i} has a crown but no leaf voxel; the leaves are left out.", owner);
                d.Reach = Reach(d);
                variants.Add(d);
            }

            return def;
        }

        /// <summary>
        ///     Largest horizontal reach of a variant from the range maxima: lean and trunk width, plus the crown radius,
        ///     or the branch length (Arm: 1) and tip cluster; crown bumps add one block. A lying trunk reaches its
        ///     length - 1.
        /// </summary>
        internal static int Reach(in TreeVariantDef d){
            if (d.Lying != 0) return math.max(d.TrunkHeight.y - 1, 0);
            int lean = d.TrunkHeight.y * d.LeanPerMille / 1000;
            int trunk = lean + d.TrunkWidth - 1;
            int bump = d.BumpChance > 0f ? 1 : 0;
            int reach = trunk;
            if (d.Crown != CrownShape.None){
                int radius = d.Crown is CrownShape.Cone or CrownShape.Tiered ? math.max(d.CrownRadius.y, d.CrownTopRadius.y) : d.CrownRadius.y;
                reach = math.max(reach, trunk + radius + bump);
            }

            if (d.BranchCount.y > 0 && d.TrunkHeight.y > 0){
                int length = d.Branches == BranchStyle.Arm ? 1 : d.BranchLength.y;
                int cluster = d.ClusterRadius.y > 0 ? d.ClusterRadius.y + bump : 0;
                reach = math.max(reach, trunk + length + cluster);
            }

            return reach;
        }

        private static int2 Range(IntRange range){
            int min = math.max(0, math.min(range.Min, range.Max));
            return new int2(min, math.max(min, math.max(range.Min, range.Max)));
        }

        private static int PerMille(float fraction){
            return (int)math.round(math.saturate(fraction) * 1000f);
        }

        private static ushort Voxel(VoxelSo voxel, Func<VoxelSo, ushort> voxelId, Dictionary<ushort, byte> classes, out byte cls){
            if (!voxel){
                cls = FloraVoxelClass.Air;
                return 0;
            }

            ushort id = voxelId?.Invoke(voxel) ?? 0;
            cls = FloraVoxelClass.Of(voxel.meshLayer, voxel.collision);
            classes[id] = cls;
            return id;
        }

        /// <summary>The axis variant <paramref name="axis" /> of a trunk voxel, with the trunk's replace class.</summary>
        private static ushort LyingVoxel(VoxelSo voxel, ushort id, byte axis, Func<ushort, byte, ushort> variantOf,
            Dictionary<ushort, byte> classes, byte cls){
            if (id == 0 || variantOf == null || voxel.facing != VoxelFacing.Axis) return id;
            ushort variant = variantOf(id, VoxelOrientation.Make(axis, false));
            classes[variant] = cls;
            return variant;
        }

        private static FloraStructureDef AddStructure(VoxelStructure structure, Func<VoxelSo, ushort> voxelId,
            List<FloraVoxel> voxels, Dictionary<ushort, byte> classes){
            FloraStructureDef def = new(){ Start = voxels.Count };
            if (structure.parts != null){
                foreach (StructurePart part in structure.parts){
                    if (part == null || !part.voxel || part.placements == null) continue;
                    ushort id = voxelId?.Invoke(part.voxel) ?? 0;
                    byte cls = FloraVoxelClass.Of(part.voxel.meshLayer, part.voxel.collision);
                    classes[id] = cls;
                    foreach (VoxelPlacement placement in part.placements)
                    foreach (int3 offset in Expand(placement)){
                        voxels.Add(new FloraVoxel{ Offset = offset, Voxel = id, Class = cls });
                        def.Reach = math.max(def.Reach, math.max(math.abs(offset.x), math.abs(offset.z)));
                    }
                }
            }

            def.Count = voxels.Count - def.Start;
            return def;
        }

        /// <summary>
        ///     The voxel offsets of one placement, relative to the first voxel above the anchor's top block (see
        ///     <see cref="VoxelStructure" />): Single = origin; Line = origin to end inclusive; Box = size centred on
        ///     origin (from origin − size/2), filled or a shell; Circle = horizontal disc of radius r at origin.y (a
        ///     one-block ring when not filled); Cylinder = that circle on <c>height</c> layers upwards.
        /// </summary>
        internal static IEnumerable<int3> Expand(VoxelPlacement p){
            int3 origin = new(p.origin.x, p.origin.y, p.origin.z);
            switch (p.shape){
                case PlacementShape.Single:
                    yield return origin;
                    break;
                case PlacementShape.Line:{
                    int3 delta = new int3(p.end.x, p.end.y, p.end.z) - origin;
                    int steps = math.cmax(math.abs(delta));
                    for (int i = 0; i <= steps; i++)
                        yield return steps == 0 ? origin : origin + RoundDiv(delta * i, steps);
                    break;
                }
                case PlacementShape.Box:{
                    int3 size = new(p.size.x, p.size.y, p.size.z);
                    if (math.any(size <= 0)) yield break;
                    int3 min = origin - size / 2;
                    for (int x = 0; x < size.x; x++)
                    for (int y = 0; y < size.y; y++)
                    for (int z = 0; z < size.z; z++){
                        bool shell = x == 0 || y == 0 || z == 0 || x == size.x - 1 || y == size.y - 1 || z == size.z - 1;
                        if (p.filled || shell) yield return min + new int3(x, y, z);
                    }

                    break;
                }
                case PlacementShape.Circle:
                case PlacementShape.Cylinder:{
                    int layers = p.shape == PlacementShape.Circle ? 1 : p.height;
                    int r = p.radius;
                    if (r < 0) yield break;
                    for (int y = 0; y < layers; y++)
                    for (int dx = -r; dx <= r; dx++)
                    for (int dz = -r; dz <= r; dz++){
                        int d2 = dx * dx + dz * dz;
                        if (d2 > r * r) continue;
                        if (!p.filled && r > 0 && d2 <= (r - 1) * (r - 1)) continue;
                        yield return origin + new int3(dx, y, dz);
                    }

                    break;
                }
            }
        }

        /// <summary>Component-wise round(a / b) for b &gt; 0, halves away from zero, in integers.</summary>
        private static int3 RoundDiv(int3 a, int b){
            return new int3(RoundDiv(a.x, b), RoundDiv(a.y, b), RoundDiv(a.z, b));
        }

        private static int RoundDiv(int a, int b){
            return a >= 0 ? (2 * a + b) / (2 * b) : -((-2 * a + b) / (2 * b));
        }
    }
}
