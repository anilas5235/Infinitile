using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Unity.Collections;
using UnityEngine;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>
    ///     One feature type (WorldGen v2 §10.11, AD-67): a data row like the ore rules, so a mod adds one without
    ///     code. A cell of <see cref="CellSize" />² columns holds one candidate with the chance <see cref="Rarity" />, at a
    ///     hashed lattice column inside the cell. A candidate is dropped when a candidate of the same type with a higher
    ///     hash priority lies closer than <see cref="Spacing" /> (whether or not that one passes its conditions), and then
    ///     when the candidate column fails a condition. Tuning one type moves no other.
    /// </summary>
    [Serializable]
    public class FeatureType{
        [Tooltip("Name for locate, the overlay and the report: lower case, unique, at most 31 bytes.")]
        public string Name = "feature";

        [Tooltip("Side of a candidate cell in blocks: a multiple of 4 (the lattice step), at least 16.")]
        public int CellSize = 512;

        [Tooltip("Chance that a cell holds a candidate, before spacing and conditions.")]
        [Range(0f, 1f)]
        public float Rarity = .5f;

        [Tooltip("Smallest distance in blocks between two features of this type (0: none). Candidates of other types do not count.")]
        [Min(0)]
        public int Spacing;

        [Tooltip("Radius range in blocks, hashed per feature.")]
        [Min(0)]
        public int RadiusMin = 16;

        [Min(0)] public int RadiusMax = 32;

        [Tooltip("Hash salt of the type: distinct per row, so two rows never share their candidates.")]
        public int Salt = 1;

        [Tooltip("Provinces the candidate column must lie in; none: any.")]
        public ProvinceMask Provinces;

        [Tooltip("Biomes of the main-layout lookup at the candidate column (no wetness test); empty: any.")]
        public List<Biome> Biomes = new();

        [Tooltip("Ranges of lattice outputs at the candidate column (for example preliminary_surface for the height).")]
        public List<FeatureCondition> Conditions = new();

        [Tooltip("The candidate must lie inside the fault region within this many blocks of a fault trace (hot springs); 0: anywhere.")]
        [Min(0f)]
        public float NearFault;

        [Tooltip("Read the conditions before the spacing: a candidate that fails them blocks no other (node rows such as volcanoes).")]
        public bool ConditionsFirst;

        [Tooltip("The shape the feature draws into the feature channels and the local fluid; None: a list-only row.")]
        public FeatureShape Shape;

        [Tooltip("A shaped row's shape radius range R in blocks, hashed per feature; at most RadiusMax.")]
        [Min(0)]
        public int ShapeRadiusMin;

        [Min(0)] public int ShapeRadiusMax;

        [Tooltip("A shaped row's list radius ⌈scale · R + add⌉, at most RadiusMax: how far its effects reach.")]
        [Min(0f)]
        public float ListRadiusScale = 1f;

        [Min(0)] public int ListRadiusAdd;

        [Tooltip("A shaped row's variant weights (at most 4); empty: variant 0.")]
        public List<float> VariantWeights = new();

        [Tooltip("A shaped row's activity weights (at most 4); empty: activity 0.")]
        public List<float> ActivityWeights = new();

        [Tooltip("The fluid a shaped row's shape holds above its floor (lakes, lava lakes); None: no fluid.")]
        public LocalFluidKind Fluid;

        [Tooltip("The fluid's level: it fills the open blocks below this height inside the shape.")]
        public int FluidLevel;

        [Tooltip("A shaped row's distance from volcanoes: a feature is dropped where a volcano's shape radius plus this reaches its centre; 0: none.")]
        [Min(0)]
        public int AvoidVolcano;

        [Tooltip("A vent row's distance from the islands of the hot-spot chains: a feature is dropped where an island's centre lies closer to its own; 0: none.")]
        [Min(0)]
        public int AvoidIslands;
    }

    /// <summary>A set of provinces (bit p for <see cref="Province" /> p); none means any province.</summary>
    [Flags]
    public enum ProvinceMask{
        Shield = 1 << (int)Province.Shield,
        OldSea = 1 << (int)Province.OldSea,
        Folded = 1 << (int)Province.Folded,
        Volcanic = 1 << (int)Province.Volcanic
    }

    /// <summary>A lattice output of the noise graph that must lie in [<see cref="Min" />, <see cref="Max" />] at the candidate column.</summary>
    [Serializable]
    public class FeatureCondition{
        // AD-68
        [Tooltip("A 2D lattice output of the noise graph that no feature channel reaches, or one flagged placement; never a feature output (feature_…).")]
        public string Output = GraphOutputs.PreliminarySurface;

        public float Min;
        public float Max = 1f;
    }

    /// <summary>The checks on the feature rows (§10.11): the builder refuses rows with an error, the asset warns about them.</summary>
    internal static class FeatureRules{
        /// <summary>How far a row's list reach may pass RadiusMax by float rounding alone (1.6f · 800 + 80 is 1360.00002); the list radius is clamped to RadiusMax.</summary>
        private const float ReachSlack = .01f;

        /// <summary>
        ///     The output-name prefix of feature outputs (AD-68): graph outputs that read the feature list (the volcanoes'
        ///     <c>feature_volcano</c>). A condition must not read one, or the list would depend on itself.
        /// </summary>
        public const string FeatureOutputPrefix = "feature_";

        public static bool IsFeatureOutput(string output){
            return output != null && output.StartsWith(FeatureOutputPrefix, StringComparison.Ordinal);
        }

        /// <summary>
        ///     How many list entries a feature of a row with <paramref name="shape" /> takes at most: a volcano lists its cinder
        ///     cones and geothermal fields after it, a field its springs and geysers (AD-133, AD-234), a hot-spot chain's middle
        ///     island the other islands of its line.
        /// </summary>
        public static int Listed(byte shape){
            return shape switch{
                (byte)FeatureShape.Volcano => 1 + VolcanoShapes.CinderMax + RelativeShapes.VolcanoFieldsMax * (1 + ColourSprings.PartsMax),
                (byte)FeatureShape.Geothermal => 1 + ColourSprings.PartsMax,
                (byte)FeatureShape.Hotspot => IslandShapes.ChainMax,
                _ => 1
            };
        }

        /// <summary>
        ///     How far a relative's avoid distance plus its RadiusMax may reach (AD-225): the volcano row's list margin minus
        ///     the largest volcano, so every volcano that drops a feature is listed wherever the feature is.
        /// </summary>
        public static int AvoidReach(FeatureType volcano){
            return volcano.RadiusMax - VolcanoShapes.StratoRadiusMax;
        }

        /// <summary>
        ///     The RadiusMax a hot-spot row needs so that every chain with an island that drops a feature of <paramref name="t" />
        ///     (<see cref="FeatureType.AvoidIslands" />) is listed wherever the feature is.
        /// </summary>
        public static int AvoidIslandsReach(FeatureType t){
            return t.AvoidIslands + t.RadiusMax + IslandShapes.ChainCentreMax;
        }

        /// <summary>The cumulative weights of a row's variants or activities, normalised; (1, 1, 1, 1) when none are given.</summary>
        public static Unity.Mathematics.float4 Cdf(List<float> weights){
            Unity.Mathematics.float4 cdf = 1f;
            if (weights == null || weights.Count == 0) return cdf;
            float sum = 0f;
            for (int i = 0; i < weights.Count && i < 4; i++) sum += Mathf.Max(0f, weights[i]);
            if (!(sum > 0f)) return cdf;
            float run = 0f;
            for (int i = 0; i < weights.Count && i < 3; i++){
                run += Mathf.Max(0f, weights[i]);
                cdf[i] = run / sum;
            }

            for (int i = weights.Count; i < 4; i++) cdf[i] = 1f;
            return cdf;
        }

        private static IEnumerable<string> WeightErrors(string at, List<float> weights){
            if (weights == null || weights.Count == 0) yield break;
            if (weights.Count > 4) yield return $"{at} holds at most 4 weights, got {weights.Count}";
            if (weights.Any(w => !(w >= 0f))) yield return $"{at} must not hold a negative weight";
            else if (!(weights.Sum() > 0f)) yield return $"{at} must hold a weight above 0";
        }

        /// <summary>
        ///     The most entries a row can put in one chunk's list: the most fields of the row whose list radius can reach the
        ///     chunk (by cell count, or by the spacing's disc packing, a proven upper bound) times the entries each lists with
        ///     its members (<see cref="Listed" />); 0 for a row the validator rejects on its cells.
        /// </summary>
        public static int ChunkListed(FeatureType t){
            if (t == null || t.CellSize < FeatureList.MinCellSize || t.Spacing < 0 || t.RadiusMax < 0) return 0;
            FeatureTypeDef def = new(){ CellSize = t.CellSize, Spacing = t.Spacing, RadiusMax = t.RadiusMax };
            return FeatureList.ChunkListed(def.ListMargin, def.CellSize, t.Spacing) * Listed((byte)t.Shape);
        }

        /// <summary>
        ///     The worst case of one chunk's list over <paramref name="rows" />: the sum of <see cref="ChunkListed(FeatureType)" />.
        ///     The validator rejects rows whose sum passes <see cref="FeatureList.ChunkCapacity" />, so a list never overflows.
        /// </summary>
        public static int WorstChunkList(IReadOnlyList<FeatureType> rows){
            int sum = 0;
            if (rows != null)
                foreach (FeatureType t in rows) sum += ChunkListed(t);
            return sum;
        }

        /// <summary>The rows of <paramref name="rows" /> that place something the voxels of <paramref name="volcano" /> cannot build: a warning, the world still generates.</summary>
        public static IEnumerable<string> DressErrors(IReadOnlyList<FeatureType> rows, VolcanoBodySettings volcano, CaveSettings caves){
            if (rows == null) yield break;
            for (int i = 0; i < rows.Count; i++)
                if (rows[i] is{ Shape: FeatureShape.Doline, Rarity: > 0f }){
                    if (caves is not{ Enabled: true }) yield return $"Features[{i}] ({rows[i].Name}) needs Caves.Enabled, or its shafts end in solid rock";
                    else if (caves.Decor == null || !caves.Decor.DolineRock) yield return $"Features[{i}] ({rows[i].Name}) needs Caves.Decor.DolineRock, or its bowls have no limestone";
                }
                else if (rows[i] is{ Shape: FeatureShape.Highlight, Rarity: > 0f }){
                    if (caves is not{ Enabled: true }) yield return $"Features[{i}] ({rows[i].Name}) needs Caves.Enabled, or its rooms are never carved";
                    else{
                        if (caves.Decor == null || !caves.Decor.CrystalLining || !caves.Decor.Crystal || !caves.Decor.CrystalCluster)
                            yield return $"Features[{i}] ({rows[i].Name}) needs Caves.Decor.CrystalLining, Crystal and CrystalCluster, or its crystal caves are bare rock";
                        // The rooms' lowest floors and lakes are fixed heights over the caves' lava.
                        if (caves.LavaLevel > HighlightShapes.FloorMin - 3)
                            yield return $"Features[{i}] ({rows[i].Name}) needs Caves.LavaLevel at {HighlightShapes.FloorMin - 3} or lower, or lava stands in its rooms, got {caves.LavaLevel}";
                        if (caves.Aquifers && caves.AquiferLavaMaxLevel > HighlightShapes.LakeMin - 3)
                            yield return $"Features[{i}] ({rows[i].Name}) needs Caves.AquiferLavaMaxLevel at {HighlightShapes.LakeMin - 3} or lower, or its lakes lie beside lava, got {caves.AquiferLavaMaxLevel}";
                    }
                }
                else if (!(volcano != null && volcano.Rock) && rows[i] is{ Shape: FeatureShape.Vent, Rarity: > 0f })
                    yield return $"Features[{i}] ({rows[i].Name}) needs Volcano.Rock, or its vent fields are bare rises without rock, magma and chimneys";
        }

        /// <summary>Every problem of <paramref name="rows" />, as "Features[i].Field: problem".</summary>
        public static IEnumerable<string> Errors(IReadOnlyList<FeatureType> rows){
            if (rows == null) yield break;
            if (rows.Count > FeatureList.MaxTypes) yield return $"Features: at most {FeatureList.MaxTypes} rows, got {rows.Count}";
            int conditions = 0, chunkList = 0;
            HashSet<string> names = new();
            HashSet<int> salts = new();
            for (int i = 0; i < rows.Count; i++){
                FeatureType t = rows[i];
                string at = $"Features[{i}]";
                if (t == null){
                    yield return at + " is empty";
                    continue;
                }

                if (string.IsNullOrEmpty(t.Name) || t.Name != t.Name.ToLowerInvariant() || t.Name.Any(char.IsWhiteSpace))
                    yield return $"{at}.Name must be a lower-case name without spaces, got \"{t.Name}\"";
                else if (System.Text.Encoding.UTF8.GetByteCount(t.Name) > FixedString32Bytes.UTF8MaxLengthInBytes)
                    yield return $"{at}.Name must be at most {FixedString32Bytes.UTF8MaxLengthInBytes} bytes, got \"{t.Name}\"";
                else if (!names.Add(t.Name)) yield return $"{at}.Name \"{t.Name}\" is used twice";
                if (!salts.Add(t.Salt)) yield return $"{at}.Salt {t.Salt} is used twice";
                if (t.CellSize < FeatureList.MinCellSize || t.CellSize % GraphPoints.Stride != 0)
                    yield return $"{at}.CellSize must be a multiple of {GraphPoints.Stride} and at least {FeatureList.MinCellSize}, got {t.CellSize}";
                if (!(t.Rarity >= 0f && t.Rarity <= 1f)) yield return $"{at}.Rarity must lie in [0, 1], got {t.Rarity}";
                if (t.Spacing < 0 || t.Spacing > FeatureList.MaxReach) yield return $"{at}.Spacing must lie in [0, {FeatureList.MaxReach}], got {t.Spacing}";
                if (t.RadiusMin < 0 || t.RadiusMax < t.RadiusMin || t.RadiusMax > FeatureList.MaxReach)
                    yield return $"{at}.RadiusMin must be 0 ≤ min ≤ max ≤ {FeatureList.MaxReach}, got {t.RadiusMin}…{t.RadiusMax}";
                if (((int)t.Provinces & ~((1 << GeologyLayer.ProvinceCount) - 1)) != 0)
                    yield return $"{at}.Provinces holds an unknown province ({(int)t.Provinces})";
                if (!(t.NearFault >= 0f && t.NearFault < GeologyLayer.MaxFaultDistance))
                    yield return $"{at}.NearFault must lie in [0, {GeologyLayer.MaxFaultDistance}), got {t.NearFault}";
                if (t.Conditions != null){
                    conditions += t.Conditions.Count;
                    for (int c = 0; c < t.Conditions.Count; c++){
                        FeatureCondition cond = t.Conditions[c];
                        string where = $"{at}.Conditions[{c}]";
                        if (cond == null) yield return where + " is empty";
                        else if (string.IsNullOrEmpty(cond.Output)) yield return where + ".Output is empty";
                        else if (IsFeatureOutput(cond.Output))
                            yield return $"{where}.Output \"{cond.Output}\" is a feature output: a feature cannot depend on the feature list";
                        else if (System.Text.Encoding.UTF8.GetByteCount(cond.Output) > FixedString32Bytes.UTF8MaxLengthInBytes)
                            yield return $"{where}.Output must be at most {FixedString32Bytes.UTF8MaxLengthInBytes} bytes";
                        else if (!(cond.Min <= cond.Max)) yield return $"{where} must have Min ≤ Max, got {cond.Min}…{cond.Max}";
                    }
                }

                if (t.Shape != FeatureShape.None){
                    if (t.ShapeRadiusMin < 1 || t.ShapeRadiusMax < t.ShapeRadiusMin || t.ShapeRadiusMax > t.RadiusMax)
                        yield return $"{at}.ShapeRadiusMin must be 1 ≤ min ≤ max ≤ RadiusMax ({t.RadiusMax}), got {t.ShapeRadiusMin}…{t.ShapeRadiusMax}";
                    else if (!(t.ListRadiusScale >= 1f) || t.ListRadiusAdd < 0 || t.ListRadiusScale * t.ShapeRadiusMax + t.ListRadiusAdd > t.RadiusMax + ReachSlack)
                        yield return $"{at}.ListRadiusScale must be ≥ 1 with ListRadiusAdd ≥ 0, and scale · ShapeRadiusMax + add at most RadiusMax " +
                                     $"({t.RadiusMax}), got {t.ListRadiusScale} · {t.ShapeRadiusMax} + {t.ListRadiusAdd}";
                    if (t.Shape == FeatureShape.Volcano){
                        // The volcano draws its own radius (VolcanoShapes); its list radius must cover the largest one and
                        // the cinder cones round it (ring 1.6 R, radius 80).
                        int r = VolcanoShapes.StratoRadiusMax;
                        if (t.ListRadiusScale < VolcanoShapes.CinderRingMax || t.ListRadiusAdd < VolcanoShapes.CinderRadiusMax ||
                            t.ListRadiusScale * r + t.ListRadiusAdd > t.RadiusMax + ReachSlack)
                            yield return $"{at}: a volcano row needs ListRadiusScale ≥ {VolcanoShapes.CinderRingMax}, ListRadiusAdd ≥ {VolcanoShapes.CinderRadiusMax} " +
                                         $"and scale · {r} + add at most RadiusMax ({t.RadiusMax})";
                        if (t.Fluid != LocalFluidKind.None) yield return $"{at}.Fluid must be None: a volcano holds its own lake";
                    }
                    else if (t.Shape != FeatureShape.Disc && t.Fluid != LocalFluidKind.None)
                        yield return $"{at}.Fluid must be None: only a disc takes its fluid from the row";

                    if (t.Shape == FeatureShape.Hotspot && t.RadiusMax < IslandShapes.ChainReachMax)
                        yield return $"{at}.RadiusMax must cover the whole chain round its middle island: at least {IslandShapes.ChainReachMax}, got {t.RadiusMax}";
                    if (t.Shape == FeatureShape.Hotspot && (t.VariantWeights?.Count > 0 || t.ActivityWeights?.Count > 0))
                        yield return $"{at}: a hot-spot row takes no variant or activity weights: an island's age decides both";
                    if (t.Shape == FeatureShape.Plug && t.ShapeRadiusMin < RelativeShapes.PlugTalusRatio * (RelativeShapes.PlugWall + 2f))
                        yield return $"{at}.ShapeRadiusMin must leave the plug a talus: at least {RelativeShapes.PlugTalusRatio * (RelativeShapes.PlugWall + 2f)}";
                    if (t.AvoidVolcano > 0 && t.Shape == FeatureShape.Volcano)
                        yield return $"{at}.AvoidVolcano must be 0 on a volcano row: only its relatives keep clear of volcanoes";
                    else if (t.AvoidVolcano > 0)
                        foreach (FeatureType v in rows)
                            if (v != null && v.Shape == FeatureShape.Volcano && t.AvoidVolcano + t.RadiusMax > AvoidReach(v))
                                yield return $"{at}: AvoidVolcano + RadiusMax ({t.AvoidVolcano} + {t.RadiusMax}) must stay within the volcano row \"{v.Name}\"'s " +
                                             $"RadiusMax − {VolcanoShapes.StratoRadiusMax} ({AvoidReach(v)}), or a chunk could miss the volcano that drops it";

                    if (t.Shape == FeatureShape.Vent && t.ShapeRadiusMax > VentShapes.ClearRadius)
                        yield return $"{at}.ShapeRadiusMax must lie inside the vent field's clearance ring ({VentShapes.ClearRadius}), got {t.ShapeRadiusMax}";
                    if (t.Shape == FeatureShape.Vent && (t.VariantWeights?.Count > 0 || t.ActivityWeights?.Count > 0))
                        yield return $"{at}: a vent row takes no variant or activity weights";
                    if (t.Shape == FeatureShape.Doline && (t.ShapeRadiusMin < 8 || t.ShapeRadiusMax > DolineShapes.RadiusMax))
                        yield return $"{at}.ShapeRadiusMin must lie in [8, {DolineShapes.RadiusMax}] on a doline row, got {t.ShapeRadiusMin}…{t.ShapeRadiusMax}";
                    if (t.Shape == FeatureShape.Doline && t.ListRadiusAdd < DolineShapes.MoveReach + 2)
                        yield return $"{at}.ListRadiusAdd must be at least {DolineShapes.MoveReach + 2} on a doline row (it moves to a gallery), got {t.ListRadiusAdd}";
                    if (t.Shape == FeatureShape.Doline && (t.VariantWeights?.Count > 0 || t.ActivityWeights?.Count > 0))
                        yield return $"{at}: a doline row takes no variant or activity weights";
                    if (t.Shape == FeatureShape.Highlight){
                        if (t.RadiusMax < HighlightShapes.ReachMax)
                            yield return $"{at}.RadiusMax must cover the largest room with its tube on a highlight row: at least {HighlightShapes.ReachMax}, got {t.RadiusMax}";
                        if (t.Spacing < 2 * HighlightShapes.ReachMax)
                            yield return $"{at}.Spacing must keep two rooms apart on a highlight row: at least {2 * HighlightShapes.ReachMax}, got {t.Spacing}";
                        if (t.VariantWeights?.Count > 0 || t.ActivityWeights?.Count > 0)
                            yield return $"{at}: a highlight row takes no variant or activity weights: the caves round it decide its kind";
                        for (int j = 0; j < i; j++)
                            if (t.Rarity > 0f && rows[j] is{ Shape: FeatureShape.Highlight, Rarity: > 0f })
                                yield return $"{at}: only one highlight row may be active, \"{rows[j].Name}\" is one already: Spacing keeps two rooms of one row apart, not of two";
                    }

                    if (t.AvoidIslands > 0 && t.Shape != FeatureShape.Vent) yield return $"{at}.AvoidIslands needs the Vent shape";
                    else if (t.AvoidIslands > 0)
                        foreach (FeatureType h in rows)
                            if (h != null && h.Shape == FeatureShape.Hotspot && AvoidIslandsReach(t) > h.RadiusMax)
                                yield return $"{at}: AvoidIslands + RadiusMax ({t.AvoidIslands} + {t.RadiusMax}) needs the hot-spot row \"{h.Name}\" to have a RadiusMax of at least " +
                                             $"{AvoidIslandsReach(t)}, got {h.RadiusMax}, or a chunk could miss the chain that drops it";

                    foreach (string e in WeightErrors($"{at}.VariantWeights", t.VariantWeights)) yield return e;
                    foreach (string e in WeightErrors($"{at}.ActivityWeights", t.ActivityWeights)) yield return e;
                    if (t.Shape == FeatureShape.Geothermal && t.VariantWeights != null && t.VariantWeights.Count > 1)
                        yield return $"{at}.VariantWeights takes at most one entry on a geothermal row: a field's variant marks its parts";
                }
                else{
                    if (t.Fluid != LocalFluidKind.None) yield return $"{at}.Fluid needs a Shape: a list-only row holds no fluid";
                    if (t.AvoidVolcano > 0) yield return $"{at}.AvoidVolcano needs a Shape: a list-only row is never dropped";
                    if (t.AvoidIslands > 0) yield return $"{at}.AvoidIslands needs the Vent shape";
                }

                if (t.Fluid != LocalFluidKind.None && (t.FluidLevel < 1 || t.FluidLevel >= GraphLimits.WorldHeight))
                    yield return $"{at}.FluidLevel must lie in [1, {GraphLimits.WorldHeight}), got {t.FluidLevel}";

                if (t.CellSize < FeatureList.MinCellSize || t.Spacing < 0 || t.RadiusMax < 0) continue;
                FeatureTypeDef def = new(){ CellSize = t.CellSize, Spacing = t.Spacing, RadiusMax = t.RadiusMax };
                int raw = FeatureList.ChunkCells(def.SearchMargin, def.CellSize);
                if (raw > FeatureList.ChunkRawCells)
                    yield return $"{at}: a chunk searches {raw} cells of {t.CellSize} (radius {t.RadiusMax} + {FeatureList.Padding} + spacing {t.Spacing}), "
                                 + $"more than {FeatureList.ChunkRawCells}; use larger cells";
                chunkList += ChunkListed(t);
            }

            if (conditions > FeatureList.MaxConditions) yield return $"Features: at most {FeatureList.MaxConditions} conditions in all, got {conditions}";
            if (chunkList > FeatureList.ChunkCapacity)
                yield return $"Features: a chunk's list may hold {chunkList} features, more than {FeatureList.ChunkCapacity}; use larger cells or smaller radii";
        }
    }
}
