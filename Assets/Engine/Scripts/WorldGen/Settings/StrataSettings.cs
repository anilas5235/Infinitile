using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using UnityEngine;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Settings{
    /// <summary>Where a strata rule's top is measured from (§10.10).</summary>
    public enum StrataReference : byte{
        /// <summary>The column's top terrain voxel; the host check keeps the soil.</summary>
        Surface = 0,

        /// <summary>The smooth datum of P1g (AD-80) plus the fold term.</summary>
        Datum = 1,

        /// <summary>World y.</summary>
        Absolute = 2
    }

    /// <summary>
    ///     The rock layers of WorldGen v2 (§10.10, V6g G3): the datum and the strata rule list. P6b
    ///     (<see cref="Geology.Strata.Run" />) rewrites the host voxels of each column by the rules, first rule first.
    /// </summary>
    [Serializable]
    public class StrataSettings{
        [Tooltip("Stride of the datum's control grid in blocks (AD-80): a multiple of 4, 16…256. Larger is smoother.")]
        public int DatumStride = 64;

        [Tooltip("World y of strata_datum_source 0: the constant that preliminary_surface adds to terrain_offset (127, the sea).")]
        public float DatumBase = 127f;

        [Tooltip("Height of the fold term in blocks at full weight (folded province, fold biomes).")]
        [Min(0f)]
        public float FoldAmplitude = 12f;

        [Tooltip("Wavelength of the fold noise in blocks.")]
        [Min(16f)]
        public float FoldWavelength = 320f;

        [Tooltip("Biomes whose blend weight adds the fold term (Mountain).")]
        public List<Biome> FoldBiomes = new();

        [Tooltip("Biomes without the 2-voxel rock skin on gentle bare rock, where the strata are meant to show (Badlands, DEC-342).")]
        public List<Biome> NoSkinBiomes = new();

        [Tooltip("Voxels kept on gentle bare rock (the biome rock skin) over the strata (DEC-342).")]
        [Min(0)]
        public int SkinDepth = 2;

        [Tooltip("Biomes whose surface stays free of ores, large veins and geodes (Badlands, DEC-367).")]
        public List<Biome> OreFreeBiomes = new();

        [Tooltip("Blocks under the lowest surface of a column and its eight neighbours that stay free of ores, large veins and geodes in the ore-free biomes (DEC-367).")]
        [Min(0)]
        public int OreFreeDepth = 6;

        [Tooltip("The rules in list order: where two overlap, the first one wins.")]
        public List<StrataRule> Rules = new();
    }

    /// <summary>
    ///     One rock layer (§10.10, AD-82): a voxel between a top and a thickness measured from a reference, written over
    ///     its hosts only. Lens, tilt and thickness come from 2D noises; the condition reads lattice outputs, the province
    ///     and blended biome weights with an edge noise, never the hard biome id.
    /// </summary>
    [Serializable]
    public class StrataRule{
        public string Name = "layer";
        public VoxelAsset Voxel;
        public StrataReference Reference = StrataReference.Datum;

        [Tooltip("Top of the layer relative to the reference, in blocks (negative: below).")]
        public float Top;

        [Min(0f)] public float ThicknessMin = 4f;
        [Min(0f)] public float ThicknessMax = 8f;

        [Tooltip("Wavelength of the thickness noise in blocks.")]
        [Min(8f)]
        public float ThicknessWavelength = 96f;

        [Tooltip("0: the layer once. Otherwise the layer repeats every Period blocks downwards (the Badlands bands).")]
        [Min(0)]
        public int Period;

        [Tooltip("0: no lens. Otherwise the layer pinches out where its lens noise lies below LensThreshold.")]
        [Min(0f)]
        public float LensWavelength;

        [Range(-1f, 1f)] public float LensThreshold;

        [Tooltip("Height of a slow noise added to the top, in blocks (tilted layers).")]
        [Min(0f)]
        public float Tilt;

        [Min(16f)] public float TiltWavelength = 400f;

        [Tooltip("The layer keeps within this depth under the column top (0: no limit); between min and max by noise.")]
        [Min(0f)]
        public float DepthMin;

        [Min(0f)] public float DepthMax;

        [Tooltip("Provinces of the layer; none: any.")]
        public ProvinceMask Provinces;

        [Tooltip("Biomes whose summed blend weight (plus the edge noise) must reach BiomeMinWeight; empty: any.")]
        public List<Biome> Biomes = new();

        [Range(0f, 1f)] public float BiomeMinWeight = .5f;

        [Tooltip("Amplitude of the edge noise added to the biome weight, so the edges are ragged.")]
        [Range(0f, .5f)]
        public float BiomeEdge = .15f;

        [Tooltip("Ranges of lattice outputs at the column.")]
        public List<FeatureCondition> Conditions = new();

        [Tooltip("Voxels the layer may replace; empty: the rock hosts of the caves settings.")]
        public List<VoxelAsset> Hosts = new();

        [Tooltip("The unconformity cut (G5): the layer only below datum + CutOffset.")]
        public bool UseCut;

        public float CutOffset;

        [Tooltip("Hash salt of the rule's noises: distinct per rule.")]
        public int Salt = 1;
    }

    /// <summary>The checks of the strata settings (§10.10, AD-86): the builder refuses them, the asset warns.</summary>
    internal static class StrataRules{
        public const int MinStride = 16, MaxStride = 256, MaxRules = 32, MaxConditions = 16, MaxHosts = 64;

        /// <summary>
        ///     Every problem, as "Strata.Field: problem". <paramref name="surfaceTops" /> are the voxels a surface rule or a
        ///     biome puts on top (soil, sand, snow, ice): no rule may host them (DEC-312).
        /// </summary>
        public static IEnumerable<string> Errors(StrataSettings s, ICollection<VoxelAsset> surfaceTops){
            if (s == null) yield break;
            if (s.DatumStride < MinStride || s.DatumStride > MaxStride || s.DatumStride % GraphPoints.Stride != 0)
                yield return $"Strata.DatumStride must be a multiple of {GraphPoints.Stride} in [{MinStride}, {MaxStride}], got {s.DatumStride}";
            if (s.SkinDepth > 16) yield return $"Strata.SkinDepth must be at most 16, got {s.SkinDepth}";
            if (s.OreFreeDepth > 32) yield return $"Strata.OreFreeDepth must be at most 32, got {s.OreFreeDepth}";
            if (s.Rules == null) yield break;
            if (s.Rules.Count > MaxRules) yield return $"Strata.Rules: at most {MaxRules} rules, got {s.Rules.Count}";
            int conditions = 0, hosts = 0;
            HashSet<int> salts = new();
            for (int i = 0; i < s.Rules.Count; i++){
                StrataRule r = s.Rules[i];
                string at = $"Strata.Rules[{i}]";
                if (r == null){
                    yield return at + " is empty";
                    continue;
                }

                if (!r.Voxel) yield return at + ".Voxel is missing";
                if (!salts.Add(r.Salt)) yield return $"{at}.Salt {r.Salt} is used twice";
                if (!(r.ThicknessMin >= 0f && r.ThicknessMax >= r.ThicknessMin)) yield return $"{at} must have 0 ≤ ThicknessMin ≤ ThicknessMax";
                if (r.Period > 0 && r.ThicknessMax >= r.Period) yield return $"{at}.ThicknessMax must be below the Period {r.Period}";
                // The chunk drops a rule whose biomes are absent from it; a column with no weight must then fail the test too.
                if (r.Biomes is{ Count: > 0 } && !(r.BiomeMinWeight > r.BiomeEdge))
                    yield return $"{at}.BiomeMinWeight {r.BiomeMinWeight} must be above BiomeEdge {r.BiomeEdge} (the per-chunk cull assumes it)";
                if (!(r.DepthMin >= 0f && r.DepthMax >= r.DepthMin)) yield return $"{at} must have 0 ≤ DepthMin ≤ DepthMax";
                if (((int)r.Provinces & ~((1 << GeologyLayer.ProvinceCount) - 1)) != 0) yield return $"{at}.Provinces holds an unknown province";
                if (r.Conditions != null){
                    conditions += r.Conditions.Count;
                    for (int c = 0; c < r.Conditions.Count; c++){
                        FeatureCondition cond = r.Conditions[c];
                        if (cond == null || string.IsNullOrEmpty(cond.Output)) yield return $"{at}.Conditions[{c}].Output is empty";
                        else if (FeatureRules.IsFeatureOutput(cond.Output))
                            yield return $"{at}.Conditions[{c}].Output \"{cond.Output}\" is a feature output (AD-68)";
                        else if (!(cond.Min <= cond.Max)) yield return $"{at}.Conditions[{c}] must have Min ≤ Max";
                    }
                }

                if (r.Hosts != null){
                    hosts += r.Hosts.Count;
                    if (surfaceTops != null)
                        foreach (VoxelAsset h in r.Hosts)
                            if (h && surfaceTops.Contains(h))
                                yield return $"{at}.Hosts holds {h.name}, a surface-top voxel: strata never replace soil, sand, snow or ice (AD-86)";
                }
            }

            if (conditions > MaxConditions) yield return $"Strata.Rules: at most {MaxConditions} conditions in all, got {conditions}";
            if (hosts > MaxHosts) yield return $"Strata.Rules: at most {MaxHosts} explicit hosts in all, got {hosts}";
        }
    }
}
