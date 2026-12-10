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
    ///     One feature type (WorldGen v2 §10.11, AD-67, V6g G2): a data row like the ore rules, so a mod adds one without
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

        [Tooltip("G5: the candidate must lie inside the fault region within this many blocks of a fault trace (hot springs); 0: anywhere.")]
        [Min(0f)]
        public float NearFault;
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
        [Tooltip("A 2D lattice output of the noise graph; never a feature output (feature_…).")]
        public string Output = GraphOutputs.PreliminarySurface;

        public float Min;
        public float Max = 1f;
    }

    /// <summary>The checks on the feature rows (§10.11): the builder refuses rows with an error, the asset warns about them.</summary>
    internal static class FeatureRules{
        /// <summary>
        ///     The output-name prefix of feature outputs (AD-68): graph outputs that read the feature list (V6v's
        ///     <c>feature_volcano</c>). A condition must not read one, or the list would depend on itself.
        /// </summary>
        public const string FeatureOutputPrefix = "feature_";

        public static bool IsFeatureOutput(string output){
            return output != null && output.StartsWith(FeatureOutputPrefix, StringComparison.Ordinal);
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

                if (t.CellSize < FeatureList.MinCellSize || t.Spacing < 0 || t.RadiusMax < 0) continue;
                FeatureTypeDef def = new(){ CellSize = t.CellSize, Spacing = t.Spacing, RadiusMax = t.RadiusMax };
                int raw = FeatureList.ChunkCells(def.SearchMargin, def.CellSize);
                if (raw > FeatureList.ChunkRawCells)
                    yield return $"{at}: a chunk searches {raw} cells of {t.CellSize} (radius {t.RadiusMax} + {FeatureList.Padding} + spacing {t.Spacing}), "
                                 + $"more than {FeatureList.ChunkRawCells}; use larger cells";
                chunkList += FeatureList.ChunkCells(def.ListMargin, def.CellSize);
            }

            if (conditions > FeatureList.MaxConditions) yield return $"Features: at most {FeatureList.MaxConditions} conditions in all, got {conditions}";
            if (chunkList > FeatureList.ChunkCapacity)
                yield return $"Features: a chunk's list may hold {chunkList} features, more than {FeatureList.ChunkCapacity}; use larger cells or smaller radii";
        }
    }
}
